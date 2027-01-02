using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using JellyfinClient.Models;

namespace JellyfinClient.Services;

public sealed class JellyfinApiClient : IDisposable
{
    public const string ClientName = "CStream";
    public const string ClientVersion = "1.0.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private string _serverUrl = string.Empty;
    private string _userId = string.Empty;
    private string _accessToken = string.Empty;
    private string _deviceId = Guid.NewGuid().ToString("N");

    public JellyfinApiClient(HttpMessageHandler? handler = null)
    {
        if (handler is null)
        {
            var sockets = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            _http = new HttpClient(sockets);
        }
        else
        {
            _http = new HttpClient(handler);
        }
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public event Action? SessionExpired;

    public string ServerUrl => _serverUrl;
    public string UserId => _userId;
    public string AccessToken => _accessToken;
    public string DeviceId => _deviceId;

    public static string NormalizeServerUrl(string rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var hostPart = trimmed.Split('/')[0].Split(':')[0];
            var useHttp = string.Equals(hostPart, "localhost", StringComparison.OrdinalIgnoreCase) ||
                          hostPart.Equals("127.0.0.1", StringComparison.Ordinal) ||
                          hostPart.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                          IsPrivateLanHost(hostPart);
            trimmed = (useHttp ? "http://" : "https://") + trimmed;
        }

        return trimmed;
    }

    private static bool IsPrivateLanHost(string host)
    {
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4) return false;
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    private static string SanitizeHeaderValue(string? value) =>
        (value ?? string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Replace("\"", string.Empty);

    public void ConfigureSession(SessionData session)
    {
        _serverUrl = NormalizeServerUrl(session.ServerUrl);
        _userId = session.UserId;
        _accessToken = session.AccessToken;
        _deviceId = string.IsNullOrWhiteSpace(session.DeviceId)
            ? Guid.NewGuid().ToString("N")
            : session.DeviceId;
        UpdateAuthorizationHeader();
    }

    public string BuildAuthorizationHeader()
    {
        var device = SanitizeHeaderValue(Environment.MachineName);
        var deviceId = SanitizeHeaderValue(_deviceId);
        var baseHeader =
            $"MediaBrowser Client=\"{ClientName}\", Device=\"{device}\", DeviceId=\"{deviceId}\", Version=\"{ClientVersion}\"";

        if (!string.IsNullOrWhiteSpace(_accessToken))
        {
            return $"{baseHeader}, Token=\"{SanitizeHeaderValue(_accessToken)}\"";
        }

        return baseHeader;
    }

    private void UpdateAuthorizationHeader()
    {
        _http.DefaultRequestHeaders.Remove("Authorization");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", BuildAuthorizationHeader());
    }

    public async Task<AuthResponse> AuthenticateByNameAsync(
        string serverUrl,
        string username,
        string password,
        string deviceId,
        CancellationToken ct = default)
    {
        _serverUrl = NormalizeServerUrl(serverUrl);
        _deviceId = string.IsNullOrWhiteSpace(deviceId) ? Guid.NewGuid().ToString("N") : deviceId;
        _accessToken = string.Empty;
        _userId = string.Empty;
        UpdateAuthorizationHeader();

        if (string.IsNullOrWhiteSpace(_serverUrl))
        {
            throw new ArgumentException("Introduce la URL del servidor Jellyfin.");
        }

        var url = $"{_serverUrl}/Users/AuthenticateByName";
        var payload = new AuthRequest { Username = username, Pw = password };
        using var response = await _http.PostAsJsonAsync(url, payload, JsonOptions, ct);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            throw status is 401 or 403
                ? new InvalidOperationException("Usuario o contraseña incorrectos.")
                : new InvalidOperationException($"El servidor respondió con HTTP {status}.");
        }

        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions, ct)
                   ?? throw new InvalidOperationException("Respuesta vacía del servidor.");

        _accessToken = auth.AccessToken;
        _userId = auth.User?.Id ?? string.Empty;
        UpdateAuthorizationHeader();
        return auth;
    }

    public async Task<List<BaseItemDto>> GetViewsAsync(CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Users/{_userId}/Views";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        return items
            .Where(i => string.IsNullOrWhiteSpace(i.CollectionType) ||
                        i.CollectionType is "movies" or "tvshows" or "boxsets" or "homevideos" or "mixed")
            .ToList();
    }

    public async Task<List<BaseItemDto>> GetResumeItemsAsync(int limit = 16, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items/Resume?Limit={limit}&Recursive=true&Fields=Overview,Genres,MediaSources,PrimaryImageAspectRatio&MediaTypes=Video";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetNextUpAsync(int limit = 16, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Shows/NextUp?UserId={Uri.EscapeDataString(_userId)}&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio&EnableRewatching=false";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetLatestItemsAsync(string parentId, int limit = 16, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items/Latest?ParentId={Uri.EscapeDataString(parentId)}&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio&IncludeItemTypes=Movie,Series";
        var items = await GetJsonSafeAsync<List<BaseItemDto>>(url, ct) ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<ItemsResponse> GetLibraryItemsPageAsync(
        string parentId,
        string sortBy = "SortName",
        string sortOrder = "Ascending",
        int limit = 120,
        int startIndex = 0,
        string? filter = null,
        string? genre = null,
        int? year = null,
        string? nameStartsWith = null,
        CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?ParentId={Uri.EscapeDataString(parentId)}&IncludeItemTypes=Movie,Series&Recursive=true&SortBy={Uri.EscapeDataString(sortBy)}&SortOrder={Uri.EscapeDataString(sortOrder)}&StartIndex={startIndex}&Limit={limit}&Fields=Overview,Genres,MediaSources,PrimaryImageAspectRatio";
        if (!string.IsNullOrWhiteSpace(filter) && !string.Equals(filter, "All", StringComparison.OrdinalIgnoreCase))
        {
            url += $"&Filters={Uri.EscapeDataString(filter)}";
        }
        if (!string.IsNullOrWhiteSpace(genre) && !string.Equals(genre, "Todos", StringComparison.OrdinalIgnoreCase))
        {
            url += $"&Genres={Uri.EscapeDataString(genre)}";
        }
        if (year.HasValue)
        {
            url += $"&Years={year.Value}";
        }
        if (!string.IsNullOrWhiteSpace(nameStartsWith))
        {
            url += nameStartsWith == "#"
                ? "&NameLessThan=A"
                : $"&NameStartsWith={Uri.EscapeDataString(nameStartsWith)}";
        }

        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct) ?? new ItemsResponse();
        PopulateImageUrls(result.Items);
        return result;
    }

    public async Task<BaseItemDto?> GetRandomUnplayedItemAsync(string? parentId = null, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?IncludeItemTypes=Movie,Episode&Recursive=true&Filters=IsUnplayed&SortBy=Random&Limit=1&Fields=Overview,Genres,MediaSources,PrimaryImageAspectRatio";
        if (!string.IsNullOrWhiteSpace(parentId))
        {
            url += $"&ParentId={Uri.EscapeDataString(parentId)}";
        }

        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var item = result?.Items.FirstOrDefault();
        if (item is not null)
        {
            PopulateImageUrls(item);
        }
        return item;
    }

    public async Task<List<string>> GetGenresAsync(string parentId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Genres?UserId={Uri.EscapeDataString(_userId)}&ParentId={Uri.EscapeDataString(parentId)}&SortBy=SortName&SortOrder=Ascending";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        return result?.Items.Select(i => i.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
               ?? new List<string>();
    }

    public async Task<List<MediaSegmentDto>> GetMediaSegmentsAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var segments = new List<MediaSegmentDto>();

        // 1. Native Jellyfin 10.10+ MediaSegments API (omit comma-separated includeSegmentTypes which causes HTTP 400 in ASP.NET Core)
        try
        {
            var url = $"{_serverUrl}/MediaSegments/{Uri.EscapeDataString(itemId)}";
            var result = await GetJsonSafeAsync<MediaSegmentsResponse>(url, ct);
            if (result?.Items is { Count: > 0 })
            {
                AppLogger.Info($"MediaSegments: {result.Items.Count} segmento(s) encontrados para {itemId}.");
                return result.Items;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"MediaSegments no disponible para {itemId}: {ex.Message}");
        }

        // 2. Fallback: Intro Skipper plugin (/Episode/{id}/IntroSkipperSegments)
        try
        {
            var url = $"{_serverUrl}/Episode/{Uri.EscapeDataString(itemId)}/IntroSkipperSegments";
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                segments = ParseIntroSkipperJson(itemId, json);
                if (segments.Count > 0)
                {
                    AppLogger.Info($"IntroSkipperSegments: {segments.Count} segmento(s) encontrados para {itemId}.");
                    return segments;
                }
            }
        }
        catch
        {
            // Optional plugin endpoint.
        }

        // 3. Legacy fallback: Intro Skipper (/Episode/{id}/IntroTimestamps)
        try
        {
            var url = $"{_serverUrl}/Episode/{Uri.EscapeDataString(itemId)}/IntroTimestamps";
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                segments = ParseIntroSkipperJson(itemId, json);
                if (segments.Count > 0)
                {
                    AppLogger.Info($"IntroTimestamps: {segments.Count} segmento(s) encontrados para {itemId}.");
                }
            }
        }
        catch
        {
            // Optional plugin endpoint.
        }

        return segments;
    }

    public static List<MediaSegmentDto> ParseIntroSkipperJson(string itemId, string json)
    {
        var list = new List<MediaSegmentDto>();
        if (string.IsNullOrWhiteSpace(json)) return list;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return list;

            static bool TryGetDoubleCI(System.Text.Json.JsonElement obj, out double val, params string[] names)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    foreach (var n in names)
                    {
                        if (string.Equals(prop.Name, n, StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetDouble(out val))
                        {
                            return true;
                        }
                    }
                }
                val = 0;
                return false;
            }

            static void TryAddSegment(List<MediaSegmentDto> dest, string id, string type, System.Text.Json.JsonElement el)
            {
                if (el.ValueKind != System.Text.Json.JsonValueKind.Object) return;
                if (TryGetDoubleCI(el, out var start, "IntroStart", "Start", "StartSeconds") &&
                    TryGetDoubleCI(el, out var end, "IntroEnd", "End", "EndSeconds") &&
                    end > start + 2)
                {
                    dest.Add(new MediaSegmentDto
                    {
                        Id = $"is-{type.ToLowerInvariant()}-{id}",
                        ItemId = id,
                        Type = type,
                        StartTicks = TimeSpan.FromSeconds(Math.Max(0, start)).Ticks,
                        EndTicks = TimeSpan.FromSeconds(end).Ticks
                    });
                }
            }

            // Modern IntroSkipperSegments dictionary (case-insensitive keys)
            foreach (var prop in root.EnumerateObject())
            {
                var k = prop.Name.ToLowerInvariant();
                if (k is "introduction" or "intro") TryAddSegment(list, itemId, "Intro", prop.Value);
                else if (k is "credits" or "outro") TryAddSegment(list, itemId, "Outro", prop.Value);
                else if (k is "recap") TryAddSegment(list, itemId, "Recap", prop.Value);
            }

            // Legacy IntroTimestamps flat object: { "IntroStart": 10.5, "IntroEnd": 95.0 }
            if (list.Count == 0)
            {
                TryAddSegment(list, itemId, "Intro", root);
            }
        }
        catch
        {
            // Ignore malformed plugin payloads.
        }

        return list;
    }

    public async Task<List<BaseItemDto>> GetLibraryItemsAsync(
        string parentId,
        string sortBy = "SortName",
        string sortOrder = "Ascending",
        int limit = 200,
        int startIndex = 0,
        CancellationToken ct = default)
    {
        var page = await GetLibraryItemsPageAsync(parentId, sortBy, sortOrder, limit, startIndex, ct: ct);
        return page.Items;
    }

    public async Task<List<BaseItemDto>> SearchAsync(
        string query,
        int limit = 40,
        CancellationToken ct = default,
        string includeItemTypes = "Movie,Series,Episode")
    {
        EnsureAuthenticated();
        if (string.IsNullOrWhiteSpace(query))
        {
            return new List<BaseItemDto>();
        }

        var url =
            $"{_serverUrl}/Users/{_userId}/Items?SearchTerm={Uri.EscapeDataString(query.Trim())}&IncludeItemTypes={Uri.EscapeDataString(includeItemTypes)}&Recursive=true&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetCollectionsAsync(int limit = 120, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?IncludeItemTypes=BoxSet&Recursive=true&SortBy=SortName&SortOrder=Ascending&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetCollectionItemsAsync(string boxSetId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?ParentId={Uri.EscapeDataString(boxSetId)}&Recursive=true&SortBy=PremiereDate,SortName&SortOrder=Ascending&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<BaseItemDto> GetItemAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Users/{_userId}/Items/{Uri.EscapeDataString(itemId)}?Fields=Overview,Genres,People,MediaSources,MediaStreams,PrimaryImageAspectRatio,Trickplay,RemoteTrailers,LocalTrailerCount";
        var item = await GetJsonSafeAsync<BaseItemDto>(url, ct)
                   ?? throw new InvalidOperationException("No se pudo obtener la información del elemento.");
        PopulateImageUrls(item);
        return item;
    }

    public async Task<List<BaseItemDto>> GetLocalTrailersAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Users/{_userId}/Items/{Uri.EscapeDataString(itemId)}/LocalTrailers";
        var items = await GetJsonSafeAsync<List<BaseItemDto>>(url, ct) ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetSeasonsAsync(string seriesId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Shows/{Uri.EscapeDataString(seriesId)}/Seasons?UserId={Uri.EscapeDataString(_userId)}&Fields=PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetEpisodesAsync(string seriesId, string? seasonId = null, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Shows/{Uri.EscapeDataString(seriesId)}/Episodes?UserId={Uri.EscapeDataString(_userId)}&Fields=Overview,MediaSources,MediaStreams,PrimaryImageAspectRatio";
        if (!string.IsNullOrWhiteSpace(seasonId))
        {
            url += $"&SeasonId={Uri.EscapeDataString(seasonId)}";
        }

        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetSimilarItemsAsync(string itemId, int limit = 12, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Items/{Uri.EscapeDataString(itemId)}/Similar?UserId={Uri.EscapeDataString(_userId)}&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<(BaseItemDto? Previous, BaseItemDto? Next)> GetAdjacentEpisodesAsync(BaseItemDto currentEpisode, CancellationToken ct = default)
    {
        if (!currentEpisode.IsEpisode || string.IsNullOrWhiteSpace(currentEpisode.SeriesId))
        {
            return (null, null);
        }

        var episodes = await GetEpisodesAsync(currentEpisode.SeriesId, ct: ct);
        var idx = episodes.FindIndex(e => string.Equals(e.Id, currentEpisode.Id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return (null, null);
        }

        var prev = idx > 0 ? episodes[idx - 1] : null;
        var next = idx + 1 < episodes.Count ? episodes[idx + 1] : null;
        return (prev, next);
    }

    public async Task<BaseItemDto?> GetPreviousEpisodeAsync(BaseItemDto currentEpisode, CancellationToken ct = default)
    {
        if (!currentEpisode.IsEpisode || string.IsNullOrWhiteSpace(currentEpisode.SeriesId))
        {
            return null;
        }

        var episodes = await GetEpisodesAsync(currentEpisode.SeriesId, ct: ct);
        var idx = episodes.FindIndex(e => string.Equals(e.Id, currentEpisode.Id, StringComparison.OrdinalIgnoreCase));
        if (idx > 0)
        {
            return episodes[idx - 1];
        }

        return null;
    }

    public async Task<BaseItemDto?> GetSeriesNextUpAsync(string seriesId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Shows/NextUp?UserId={Uri.EscapeDataString(_userId)}&SeriesId={Uri.EscapeDataString(seriesId)}&Limit=1&Fields=Overview,MediaSources,MediaStreams,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var item = result?.Items.FirstOrDefault();
        if (item is not null)
        {
            PopulateImageUrls(item);
        }
        return item;
    }

    public List<(string Url, string? Title, string? Lang)> GetExternalSubtitleUrls(BaseItemDto item, string? mediaSourceId = null)
    {
        var result = new List<(string Url, string? Title, string? Lang)>();
        if (string.IsNullOrWhiteSpace(_serverUrl) || string.IsNullOrWhiteSpace(_accessToken))
        {
            return result;
        }

        var source = item.MediaSources.FirstOrDefault(s => mediaSourceId is null || s.Id == mediaSourceId)
                     ?? item.MediaSources.FirstOrDefault();
        var streams = source?.MediaStreams is { Count: > 0 } ? source.MediaStreams : item.MediaStreams;
        var msId = source?.Id ?? mediaSourceId ?? item.Id;

        foreach (var s in streams)
        {
            if (s.IsExternal && string.Equals(s.Type, "Subtitle", StringComparison.OrdinalIgnoreCase))
            {
                var ext = NormalizeSubtitleExtension(s.Codec);
                var url =
                    $"{_serverUrl}/Videos/{Uri.EscapeDataString(item.Id)}/{Uri.EscapeDataString(msId)}/Subtitles/{s.Index}/Stream.{ext}?api_key={Uri.EscapeDataString(_accessToken)}";
                result.Add((url, s.DisplayTitle ?? s.Title, s.Language));
            }
        }

        return result;
    }

    private static string NormalizeSubtitleExtension(string? codec)
    {
        return (codec ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "subrip" or "srt" => "srt",
            "ass" => "ass",
            "ssa" => "ssa",
            "webvtt" or "vtt" => "vtt",
            "pgssub" or "pgs" => "sup",
            _ => "srt"
        };
    }

    private async Task<T?> GetJsonSafeAsync<T>(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            SessionExpired?.Invoke();
            throw new InvalidOperationException("La sesión ha caducado. Vuelve a iniciar sesión.");
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
    }

    public async Task<BaseItemDto?> GetNextEpisodeAsync(BaseItemDto currentEpisode, CancellationToken ct = default)
    {
        if (!currentEpisode.IsEpisode || string.IsNullOrWhiteSpace(currentEpisode.SeriesId))
        {
            return null;
        }

        var episodes = await GetEpisodesAsync(currentEpisode.SeriesId, ct: ct);
        var idx = episodes.FindIndex(e => string.Equals(e.Id, currentEpisode.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && idx + 1 < episodes.Count)
        {
            return episodes[idx + 1];
        }

        return null;
    }

    public string GetTrickplayTileUrl(string itemId, int width, int tileIndex, string? mediaSourceId = null)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Videos/{Uri.EscapeDataString(itemId)}/Trickplay/{width}/{tileIndex}.jpg?api_key={Uri.EscapeDataString(_accessToken)}";
        if (!string.IsNullOrWhiteSpace(mediaSourceId))
        {
            url += $"&mediaSourceId={Uri.EscapeDataString(mediaSourceId)}";
        }
        return url;
    }

    public string GetDirectPlayUrl(string itemId, string? mediaSourceId = null)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Videos/{Uri.EscapeDataString(itemId)}/stream?static=true&api_key={Uri.EscapeDataString(_accessToken)}";
        if (!string.IsNullOrWhiteSpace(mediaSourceId))
        {
            url += $"&MediaSourceId={Uri.EscapeDataString(mediaSourceId)}";
        }

        return url;
    }

    public string GetHlsStreamUrl(string itemId, string? mediaSourceId, int maxBitrateMbps)
    {
        EnsureAuthenticated();
        var bps = Math.Max(1, maxBitrateMbps) * 1_000_000;
        var url =
            $"{_serverUrl}/Videos/{Uri.EscapeDataString(itemId)}/master.m3u8?api_key={Uri.EscapeDataString(_accessToken)}&VideoCodec=h264&AudioCodec=aac&MaxStreamingBitrate={bps}&TranscodingMaxAudioChannels=2";
        if (!string.IsNullOrWhiteSpace(mediaSourceId))
        {
            url += $"&MediaSourceId={Uri.EscapeDataString(mediaSourceId)}";
        }
        return url;
    }

    public string GetImageUrl(string itemId, string imageType = "Primary", int maxWidth = 420, string? tag = null)
    {
        if (string.IsNullOrWhiteSpace(_serverUrl) || string.IsNullOrWhiteSpace(itemId))
        {
            return string.Empty;
        }

        var url = $"{_serverUrl}/Items/{Uri.EscapeDataString(itemId)}/Images/{imageType}?maxWidth={maxWidth}&quality=90";
        if (!string.IsNullOrWhiteSpace(tag))
        {
            url += $"&tag={Uri.EscapeDataString(tag)}";
        }

        return url;
    }

    public void PopulateImageUrls(IEnumerable<BaseItemDto> items)
    {
        foreach (var item in items)
        {
            PopulateImageUrls(item);
        }
    }

    public void PopulateImageUrls(BaseItemDto item)
    {
        if (item.ImageTags.TryGetValue("Primary", out var primaryTag))
        {
            item.PosterUrl = GetImageUrl(item.Id, "Primary", 420, primaryTag);
            if (item.IsEpisode)
            {
                item.EpisodeThumbUrl = GetImageUrl(item.Id, "Primary", 320, primaryTag);
            }
        }
        else if (item.IsEpisode && !string.IsNullOrWhiteSpace(item.SeriesId))
        {
            item.PosterUrl = GetImageUrl(item.SeriesId, "Primary", 420, item.SeriesPrimaryImageTag);
        }

        if (item.BackdropImageTags.Count > 0)
        {
            item.BackdropUrl = GetImageUrl(item.Id, "Backdrop", 1600, item.BackdropImageTags[0]);
        }
        else if (!string.IsNullOrWhiteSpace(item.ParentBackdropItemId) && item.ParentBackdropImageTags.Count > 0)
        {
            item.BackdropUrl = GetImageUrl(item.ParentBackdropItemId, "Backdrop", 1600, item.ParentBackdropImageTags[0]);
        }
        else if (item.IsEpisode && !string.IsNullOrWhiteSpace(item.SeriesId))
        {
            item.BackdropUrl = GetImageUrl(item.SeriesId, "Backdrop", 1600);
        }

        foreach (var person in item.People)
        {
            if (!string.IsNullOrWhiteSpace(person.Id) && !string.IsNullOrWhiteSpace(person.PrimaryImageTag))
            {
                person.PhotoUrl = GetImageUrl(person.Id, "Primary", 180, person.PrimaryImageTag);
            }
        }
    }

    public async Task ReportPlaybackStartAsync(PlaybackStartInfo info, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.PostAsJsonAsync($"{_serverUrl}/Sessions/Playing", info, JsonOptions, ct);
    }

    public async Task ReportPlaybackProgressAsync(PlaybackProgressInfo info, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.PostAsJsonAsync($"{_serverUrl}/Sessions/Playing/Progress", info, JsonOptions, ct);
    }

    public async Task ReportPlaybackStoppedAsync(PlaybackStopInfo info, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.PostAsJsonAsync($"{_serverUrl}/Sessions/Playing/Stopped", info, JsonOptions, ct);
    }

    public async Task MarkPlayedAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.PostAsync($"{_serverUrl}/Users/{_userId}/PlayedItems/{Uri.EscapeDataString(itemId)}", null, ct);
    }

    public async Task MarkUnplayedAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.DeleteAsync($"{_serverUrl}/Users/{_userId}/PlayedItems/{Uri.EscapeDataString(itemId)}", ct);
    }

    public async Task<List<BaseItemDto>> GetFavoritesAsync(int limit = 100, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?Filters=IsFavorite&IncludeItemTypes=Movie,Series,Episode&Recursive=true&SortBy=SortName&SortOrder=Ascending&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetRecentlyPlayedAsync(int limit = 16, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?Filters=IsPlayed&IncludeItemTypes=Movie,Episode&Recursive=true&SortBy=DatePlayed&SortOrder=Descending&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetItemsByPersonAsync(string personId, int limit = 60, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?PersonIds={Uri.EscapeDataString(personId)}&IncludeItemTypes=Movie,Series&Recursive=true&SortBy=PremiereDate,SortName&SortOrder=Descending&Limit={limit}&Fields=Overview,Genres,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task<List<BaseItemDto>> GetPlaylistsAsync(int limit = 100, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url =
            $"{_serverUrl}/Users/{_userId}/Items?IncludeItemTypes=Playlist&Recursive=true&SortBy=SortName&SortOrder=Ascending&Limit={limit}&Fields=Overview,PrimaryImageAspectRatio";
        var result = await GetJsonSafeAsync<ItemsResponse>(url, ct);
        var items = result?.Items ?? new List<BaseItemDto>();
        PopulateImageUrls(items);
        return items;
    }

    public async Task CreatePlaylistAsync(string name, string? initialItemId = null, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Playlists?Name={Uri.EscapeDataString(name)}&UserId={Uri.EscapeDataString(_userId)}";
        if (!string.IsNullOrWhiteSpace(initialItemId))
        {
            url += $"&Ids={Uri.EscapeDataString(initialItemId)}";
        }
        using var _ = await _http.PostAsync(url, null, ct);
    }

    public async Task AddToPlaylistAsync(string playlistId, string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Playlists/{Uri.EscapeDataString(playlistId)}/Items?Ids={Uri.EscapeDataString(itemId)}&UserId={Uri.EscapeDataString(_userId)}";
        using var _ = await _http.PostAsync(url, null, ct);
    }

    public async Task<(int Movies, int Episodes, int Favorites, double TotalHours)> GetWatchStatsAsync(CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var playedUrl =
            $"{_serverUrl}/Users/{_userId}/Items?Filters=IsPlayed&IncludeItemTypes=Movie,Episode&Recursive=true&Fields=RunTimeTicks&Limit=1000";
        var favUrl =
            $"{_serverUrl}/Users/{_userId}/Items?Filters=IsFavorite&IncludeItemTypes=Movie,Series&Recursive=true&Limit=1";
        var playedTask = GetJsonSafeAsync<ItemsResponse>(playedUrl, ct);
        var favTask = GetJsonSafeAsync<ItemsResponse>(favUrl, ct);
        await Task.WhenAll(playedTask, favTask).ConfigureAwait(false);
        var items = playedTask.Result?.Items ?? new List<BaseItemDto>();
        var movies = items.Count(i => i.IsMovie);
        var episodes = items.Count(i => i.IsEpisode);
        var favorites = favTask.Result?.TotalRecordCount ?? favTask.Result?.Items?.Count ?? 0;
        var ticks = items.Sum(i => i.RunTimeTicks ?? 0);
        return (movies, episodes, favorites, TimeSpan.FromTicks(ticks).TotalHours);
    }

    public async Task MarkFavoriteAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.PostAsync($"{_serverUrl}/Users/{_userId}/FavoriteItems/{Uri.EscapeDataString(itemId)}", null, ct);
    }

    public async Task UnmarkFavoriteAsync(string itemId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        using var _ = await _http.DeleteAsync($"{_serverUrl}/Users/{_userId}/FavoriteItems/{Uri.EscapeDataString(itemId)}", ct);
    }

    public async Task ReportCapabilitiesAsync(CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var payload = new
        {
            PlayableMediaTypes = new[] { "Video" },
            SupportedCommands = new[]
            {
                "PlayPause", "Pause", "Unpause", "Stop", "Seek",
                "Rewind", "FastForward", "NextTrack", "PreviousTrack",
                "VolumeUp", "VolumeDown", "SetVolume", "ToggleMute", "Mute", "Unmute"
            },
            SupportsMediaControl = true,
            SupportsPersistentIdentifier = true
        };
        using var response = await _http.PostAsJsonAsync($"{_serverUrl}/Sessions/Capabilities/Full", payload, JsonOptions, ct);
        if (!response.IsSuccessStatusCode)
        {
            AppLogger.Warn($"ReportCapabilitiesAsync HTTP {(int)response.StatusCode}");
        }
    }

    public static bool IsLanUrl(string url) =>
        url.Contains("://192.168.", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("://10.", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("://172.", StringComparison.OrdinalIgnoreCase) ||
        url.Contains(".local", StringComparison.OrdinalIgnoreCase);

    public async Task<long?> PingServerAsync(string rawUrl, CancellationToken ct = default)
    {
        var baseUrl = NormalizeServerUrl(rawUrl);
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        try
        {
            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pingCts.CancelAfter(TimeSpan.FromSeconds(3));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var resp = await _http.GetAsync($"{baseUrl}/System/Info/Public", pingCts.Token).ConfigureAwait(false);
            sw.Stop();
            return resp.IsSuccessStatusCode ? Math.Max(1, sw.ElapsedMilliseconds) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Pings active and fallback URLs (LAN vs Tailscale) in parallel; if a LAN IP is unreachable,
    /// performs a UDP port 7359 rediscovery scan and switches automatically.
    /// </summary>
    public async Task<string?> SelectBestOrRediscoverServerAsync(SessionData session, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(session.ServerUrl)) return null;

        var fallback = session.FallbackServerUrl?.Trim() ?? string.Empty;
        var currentTask = PingServerAsync(session.ServerUrl, ct);
        var fallbackTask = !string.IsNullOrWhiteSpace(fallback) && !string.Equals(fallback, session.ServerUrl, StringComparison.OrdinalIgnoreCase)
            ? PingServerAsync(fallback, ct)
            : Task.FromResult<long?>(null);

        await Task.WhenAll(currentTask, fallbackTask).ConfigureAwait(false);
        var currentMs = currentTask.Result;
        var fallbackMs = fallbackTask.Result;

        if (currentMs is null && IsLanUrl(session.ServerUrl) && !string.IsNullOrWhiteSpace(session.ServerId))
        {
            var discovered = await ServerDiscoveryService.DiscoverLocalServersAsync(2000, ct).ConfigureAwait(false);
            foreach (var srv in discovered)
            {
                if (string.Equals(srv.Address, session.ServerUrl, StringComparison.OrdinalIgnoreCase)) continue;
                // Only trust a UDP-discovered server if its ServerId matches the authenticated server.
                if (!string.Equals(srv.Id, session.ServerId, StringComparison.OrdinalIgnoreCase)) continue;
                var verifiedId = await GetPublicServerIdAsync(srv.Address, ct).ConfigureAwait(false);
                if (!string.Equals(verifiedId, session.ServerId, StringComparison.OrdinalIgnoreCase)) continue;

                var ping = await PingServerAsync(srv.Address, ct).ConfigureAwait(false);
                if (ping is not null)
                {
                    session.ServerUrl = srv.Address;
                    ConfigureSession(session);
                    return srv.Address;
                }
            }
        }

        if (fallbackMs is not null && (currentMs is null || fallbackMs + 15 < currentMs))
        {
            if (!string.IsNullOrWhiteSpace(session.ServerId))
            {
                var fallbackId = await GetPublicServerIdAsync(fallback, ct).ConfigureAwait(false);
                if (!string.Equals(fallbackId, session.ServerId, StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Warn("Fallback server ServerId mismatch; skipping automatic switch.");
                    return null;
                }
            }

            var old = session.ServerUrl;
            session.ServerUrl = fallback;
            session.FallbackServerUrl = old;
            ConfigureSession(session);
            return fallback;
        }

        return null;
    }

    private async Task<string?> GetPublicServerIdAsync(string rawUrl, CancellationToken ct = default)
    {
        try
        {
            var baseUrl = NormalizeServerUrl(rawUrl);
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            using var infoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            infoCts.CancelAfter(TimeSpan.FromMilliseconds(2000));
            using var resp = await _http.GetAsync($"{baseUrl}/System/Info/Public", infoCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(infoCts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: infoCts.Token).ConfigureAwait(false);
            return doc.RootElement.TryGetProperty("Id", out var idProp) ? idProp.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<RemoteSessionInfo>> GetActiveRemoteSessionsAsync(CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var list = await GetJsonSafeAsync<List<RemoteSessionInfo>>($"{_serverUrl}/Sessions", ct).ConfigureAwait(false);
        return (list ?? new List<RemoteSessionInfo>())
            .Where(s => !string.IsNullOrWhiteSpace(s.Id) && !string.Equals(s.DeviceId, _deviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public async Task<List<RemoteSessionInfo>> GetAllSessionsAsync(CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var list = await GetJsonSafeAsync<List<RemoteSessionInfo>>($"{_serverUrl}/Sessions", ct).ConfigureAwait(false);
        var result = (list ?? new List<RemoteSessionInfo>())
            .Where(s => !string.IsNullOrWhiteSpace(s.Id) || !string.IsNullOrWhiteSpace(s.DeviceId))
            .ToList();
        foreach (var s in result)
        {
            s.IsCurrentDevice = !string.IsNullOrWhiteSpace(_deviceId) &&
                string.Equals(s.DeviceId, _deviceId, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    public async Task<bool> DeleteDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        var url = $"{_serverUrl}/Devices?id={Uri.EscapeDataString(deviceId)}";
        using var response = await _http.DeleteAsync(url, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> SendPlaystateCommandAsync(string sessionId, string command, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(command)) return false;
        var url = $"{_serverUrl}/Sessions/{Uri.EscapeDataString(sessionId)}/Playing/{Uri.EscapeDataString(command)}";
        using var response = await _http.PostAsync(url, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> SendPlayToSessionAsync(string sessionId, string itemId, long startPositionTicks, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(itemId)) return false;
        var ticks = Math.Max(0L, startPositionTicks);
        var url = $"{_serverUrl}/Sessions/{Uri.EscapeDataString(sessionId)}/Playing?PlayCommand=PlayNow&ItemIds={Uri.EscapeDataString(itemId)}&StartPositionTicks={ticks}";
        using var response = await _http.PostAsync(url, null, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<List<RemoteSubtitleInfo>> SearchRemoteSubtitlesAsync(string itemId, string language = "spa", CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Items/{Uri.EscapeDataString(itemId)}/RemoteSearch/Subtitles/{Uri.EscapeDataString(language)}";
        return await GetJsonSafeAsync<List<RemoteSubtitleInfo>>(url, ct).ConfigureAwait(false) ?? new List<RemoteSubtitleInfo>();
    }

    public async Task DownloadRemoteSubtitleAsync(string itemId, string subtitleId, CancellationToken ct = default)
    {
        EnsureAuthenticated();
        var url = $"{_serverUrl}/Items/{Uri.EscapeDataString(itemId)}/RemoteSearch/Subtitles/{Uri.EscapeDataString(subtitleId)}";
        using var _ = await _http.PostAsync(url, null, ct).ConfigureAwait(false);
    }

    private void EnsureAuthenticated()
    {
        if (string.IsNullOrWhiteSpace(_serverUrl) || string.IsNullOrWhiteSpace(_userId) || string.IsNullOrWhiteSpace(_accessToken))
        {
            throw new InvalidOperationException("No hay una sesión activa de Jellyfin.");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
