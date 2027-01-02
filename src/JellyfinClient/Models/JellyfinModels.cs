using System.Text.Json.Serialization;

namespace JellyfinClient.Models;

public sealed class SessionData
{
    public string ServerUrl { get; set; } = string.Empty;
    public string? ServerId { get; set; }
    public string FallbackServerUrl { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public double Volume { get; set; } = 100;
    public string? CustomMpvPath { get; set; }
    public int MaxStreamingBitrateMbps { get; set; } = 0; // 0 = Direct Play (Original)
    public bool AutoPlayNext { get; set; } = true;
    public bool AutoSkipIntro { get; set; } = false;
    public bool PauseOnVideoClick { get; set; } = true;
    public bool NormalizeAudio { get; set; } = false;
    public string? PreferredAudioLang { get; set; }
    public string? PreferredSubLang { get; set; }
    public Dictionary<string, SeriesTrackPreference> SeriesTrackPreferences { get; set; } = new();
    public List<SavedAccount> SavedAccounts { get; set; } = new();
    public List<string> HiddenContinueWatchingIds { get; set; } = new();
    public List<string> HomeShelfOrder { get; set; } = new();
    public List<string> HiddenHomeShelves { get; set; } = new();
    public List<SavedSmartView> SavedSmartViews { get; set; } = new();
    public List<SavedQueueItem> SavedQueueItems { get; set; } = new();
    public List<string> SearchHistory { get; set; } = new();
    public string? ProfilePinHash { get; set; }
    public double MiniPlayerOpacity { get; set; } = 1.0;
    public int PreferredMonitorIndex { get; set; } = -1;
    public Dictionary<string, string> CustomHotkeys { get; set; } = new();
    public string? GitHubRepo { get; set; } = Services.UpdateService.DefaultGitHubRepo;
    public string Theme { get; set; } = Services.ThemeService.DarkTheme;
    public string Skin { get; set; } = Services.ThemeService.ClassicSkin;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    [JsonIgnore]
    public bool IsAuthenticated =>
        !string.IsNullOrWhiteSpace(ServerUrl) &&
        !string.IsNullOrWhiteSpace(UserId) &&
        !string.IsNullOrWhiteSpace(AccessToken);
}

public sealed class AuthRequest
{
    public string Username { get; set; } = string.Empty;
    public string Pw { get; set; } = string.Empty;
}

public sealed class AuthResponse
{
    public UserDto? User { get; set; }
    public string AccessToken { get; set; } = string.Empty;
    public string ServerId { get; set; } = string.Empty;
}

public sealed class UserDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? PrimaryImageTag { get; set; }
}

public sealed class ItemsResponse
{
    public List<BaseItemDto> Items { get; set; } = new();
    public int TotalRecordCount { get; set; }
}

public sealed class BaseItemDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? OriginalTitle { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? CollectionType { get; set; }
    public string? Overview { get; set; }
    public int? ProductionYear { get; set; }
    public double? CommunityRating { get; set; }
    public string? OfficialRating { get; set; }
    public long? RunTimeTicks { get; set; }
    public int? IndexNumber { get; set; }
    public int? ParentIndexNumber { get; set; }
    public string? SeriesId { get; set; }
    public string? SeriesName { get; set; }
    public string? SeasonId { get; set; }
    public string? SeasonName { get; set; }
    public List<string> Genres { get; set; } = new();
    public Dictionary<string, string> ImageTags { get; set; } = new();
    public List<string> BackdropImageTags { get; set; } = new();
    public string? SeriesPrimaryImageTag { get; set; }
    public string? ParentBackdropItemId { get; set; }
    public List<string> ParentBackdropImageTags { get; set; } = new();
    public UserItemDataDto? UserData { get; set; }
    public List<MediaSourceDto> MediaSources { get; set; } = new();
    public List<MediaStreamDto> MediaStreams { get; set; } = new();
    public List<PersonDto> People { get; set; } = new();
    public Dictionary<string, Dictionary<string, TrickplayInfoDto>>? Trickplay { get; set; }
    public int? LocalTrailerCount { get; set; }
    public List<RemoteTrailerDto> RemoteTrailers { get; set; } = new();

    [JsonIgnore]
    public bool HasTrailer => (LocalTrailerCount ?? 0) > 0 || RemoteTrailers.Any(t => !string.IsNullOrWhiteSpace(t.Url));

    [JsonIgnore]
    public string? PosterUrl { get; set; }

    [JsonIgnore]
    public string? EpisodeThumbUrl { get; set; }

    [JsonIgnore]
    public string? BackdropUrl { get; set; }

    [JsonIgnore]
    public int MaxVideoWidth
    {
        get
        {
            var source = MediaSources.FirstOrDefault();
            var streams = source?.MediaStreams is { Count: > 0 } ? source.MediaStreams : MediaStreams;
            var video = streams.FirstOrDefault(s => string.Equals(s.Type, "Video", StringComparison.OrdinalIgnoreCase));
            return video?.Width ?? 0;
        }
    }

    [JsonIgnore]
    public bool IsSeries => string.Equals(Type, "Series", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsSeason => string.Equals(Type, "Season", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsEpisode => string.Equals(Type, "Episode", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsMovie => string.Equals(Type, "Movie", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsBoxSet => string.Equals(Type, "BoxSet", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayTitle =>
        IsEpisode && ParentIndexNumber.HasValue && IndexNumber.HasValue
            ? $"T{ParentIndexNumber:00}E{IndexNumber:00} · {Name}"
            : Name;

    [JsonIgnore]
    public string CardTitle =>
        IsEpisode && !string.IsNullOrWhiteSpace(SeriesName) ? SeriesName : Name;

    [JsonIgnore]
    public string CardLine2 =>
        IsEpisode ? Name : (ProductionYear?.ToString() ?? Type switch
        {
            "Movie" => "Película",
            "Series" => "Serie",
            "Season" => "Temporada",
            _ => string.Empty
        });

    [JsonIgnore]
    public string CardLine3 =>
        IsEpisode && ParentIndexNumber.HasValue && IndexNumber.HasValue
            ? $"T{ParentIndexNumber} · E{IndexNumber}"
            : string.Empty;

    [JsonIgnore]
    public bool IsFavorite => UserData?.IsFavorite == true;

    [JsonIgnore]
    public string FavoriteButtonLabel => IsFavorite ? "✕  Quitar de la lista" : "🔖  Lista para ver";

    [JsonIgnore]
    public string FavoriteMenuLabel => IsFavorite ? "✕  Quitar de la lista" : "🔖  Añadir a la lista";

    [JsonIgnore]
    public string PlayedButtonLabel => UserData?.Played == true ? "✓  Visto" : "○  Marcar visto";

    [JsonIgnore]
    public bool IsPlayed => UserData?.Played == true;

    [JsonIgnore]
    public double EpisodeRowOpacity => IsPlayed ? 0.62 : 1.0;

    [JsonIgnore]
    public string GenresText => Genres.Count > 0 ? string.Join(" · ", Genres.Take(4)) : string.Empty;

    [JsonIgnore]
    public bool HasMultipleMediaSources => MediaSources.Count > 1;

    [JsonIgnore]
    public string TechInfoText
    {
        get
        {
            var source = MediaSources.FirstOrDefault();
            var streams = source?.MediaStreams is { Count: > 0 } ? source.MediaStreams : MediaStreams;
            var video = streams.FirstOrDefault(s => string.Equals(s.Type, "Video", StringComparison.OrdinalIgnoreCase));
            var audio = streams.FirstOrDefault(s => string.Equals(s.Type, "Audio", StringComparison.OrdinalIgnoreCase));
            var parts = new List<string>();

            if (video?.Width is int w && w > 0)
            {
                parts.Add(w >= 3800 ? "4K" : w >= 1900 ? "1080p" : w >= 1200 ? "720p" : $"{w}p");
            }
            if (!string.IsNullOrWhiteSpace(video?.Codec))
            {
                parts.Add(video.Codec.ToUpperInvariant());
            }
            if (!string.IsNullOrWhiteSpace(audio?.Codec))
            {
                var ch = audio.Channels switch { >= 8 => " 7.1", >= 6 => " 5.1", 2 => " 2.0", _ => "" };
                parts.Add(audio.Codec.ToUpperInvariant() + ch);
            }
            if (!string.IsNullOrWhiteSpace(source?.Container))
            {
                parts.Add(source.Container.ToUpperInvariant());
            }
            if (source?.Size is long bytes && bytes > 0)
            {
                var gb = bytes / (1024.0 * 1024.0 * 1024.0);
                parts.Add(gb >= 1 ? $"{gb:0.0} GB" : $"{bytes / (1024.0 * 1024.0):0} MB");
            }

            return string.Join(" · ", parts);
        }
    }

    [JsonIgnore]
    public string SubtitleText
    {
        get
        {
            if (IsEpisode && !string.IsNullOrWhiteSpace(SeriesName))
            {
                return ParentIndexNumber.HasValue && IndexNumber.HasValue
                    ? $"{SeriesName} · T{ParentIndexNumber}E{IndexNumber}"
                    : SeriesName;
            }

            if (ProductionYear.HasValue)
            {
                return ProductionYear.Value.ToString();
            }

            return Type switch
            {
                "Movie" => "Película",
                "Series" => "Serie",
                "Season" => "Temporada",
                _ => string.Empty
            };
        }
    }

    [JsonIgnore]
    public string DurationText
    {
        get
        {
            if (!RunTimeTicks.HasValue || RunTimeTicks.Value <= 0)
            {
                return string.Empty;
            }

            var ts = TimeSpan.FromTicks(RunTimeTicks.Value);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}h {ts.Minutes:00}m"
                : $"{Math.Max(1, (int)Math.Round(ts.TotalMinutes))} min";
        }
    }

    [JsonIgnore]
    public double ProgressPercent
    {
        get
        {
            if (UserData?.Played == true)
            {
                return 100;
            }

            if (UserData?.PlayedPercentage is double pct and > 0)
            {
                return Math.Clamp(pct, 0, 100);
            }

            if (UserData?.PlaybackPositionTicks > 0 && RunTimeTicks > 0)
            {
                return Math.Clamp((double)UserData.PlaybackPositionTicks / RunTimeTicks.Value * 100.0, 0, 100);
            }

            return 0;
        }
    }

    [JsonIgnore]
    public bool HasProgress => ProgressPercent > 1 && ProgressPercent < 99;

    [JsonIgnore]
    public string ResumeTimeText
    {
        get
        {
            var ticks = UserData?.PlaybackPositionTicks ?? 0;
            if (ticks <= 0) return string.Empty;
            var ts = TimeSpan.FromTicks(ticks);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
                : $"{ts.Minutes:00}:{ts.Seconds:00}";
        }
    }

    [JsonIgnore]
    public string PlayButtonLabel =>
        HasProgress && !string.IsNullOrEmpty(ResumeTimeText)
            ? $"▶   Reanudar ({ResumeTimeText})"
            : "▶   Reproducir";
}

public sealed class UserItemDataDto
{
    public long PlaybackPositionTicks { get; set; }
    public int PlayCount { get; set; }
    public bool IsFavorite { get; set; }
    public bool Played { get; set; }
    public double? PlayedPercentage { get; set; }
}

public sealed class MediaSourceDto
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Container { get; set; }
    public string? Path { get; set; }
    public long? Size { get; set; }
    public long? RunTimeTicks { get; set; }
    public int? Bitrate { get; set; }
    public bool SupportsDirectPlay { get; set; } = true;
    public bool SupportsDirectStream { get; set; } = true;
    public List<MediaStreamDto> MediaStreams { get; set; } = new();

    [JsonIgnore]
    public string DisplayLabel
    {
        get
        {
            var video = MediaStreams.FirstOrDefault(s => string.Equals(s.Type, "Video", StringComparison.OrdinalIgnoreCase));
            var res = video?.Width is int w && w > 0
                ? (w >= 3800 ? "4K" : w >= 1900 ? "1080p" : w >= 1200 ? "720p" : $"{w}p")
                : string.Empty;
            var codec = !string.IsNullOrWhiteSpace(video?.Codec) ? video.Codec.ToUpperInvariant() : string.Empty;
            var label = !string.IsNullOrWhiteSpace(Name) ? Name : (Container?.ToUpperInvariant() ?? "Versión");
            var extra = string.Join(" ", new[] { res, codec }.Where(s => !string.IsNullOrEmpty(s)));
            return string.IsNullOrEmpty(extra) ? label : $"{label} ({extra})";
        }
    }
}

public sealed class MediaStreamDto
{
    public int Index { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Codec { get; set; }
    public string? Language { get; set; }
    public string? Title { get; set; }
    public string? DisplayTitle { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsExternal { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Channels { get; set; }
}

public sealed class PlaybackStartInfo
{
    public string ItemId { get; set; } = string.Empty;
    public string? MediaSourceId { get; set; }
    public string PlayMethod { get; set; } = "DirectPlay";
    public bool CanSeek { get; set; } = true;
    public bool IsPaused { get; set; }
    public long PositionTicks { get; set; }
    public int? AudioStreamIndex { get; set; }
    public int? SubtitleStreamIndex { get; set; }
}

public sealed class PlaybackProgressInfo
{
    public string ItemId { get; set; } = string.Empty;
    public string? MediaSourceId { get; set; }
    public string PlayMethod { get; set; } = "DirectPlay";
    public bool CanSeek { get; set; } = true;
    public bool IsPaused { get; set; }
    public bool IsMuted { get; set; }
    public int VolumeLevel { get; set; } = 100;
    public long PositionTicks { get; set; }
    public int? AudioStreamIndex { get; set; }
    public int? SubtitleStreamIndex { get; set; }
}

public sealed class PlaybackStopInfo
{
    public string ItemId { get; set; } = string.Empty;
    public string? MediaSourceId { get; set; }
    public long PositionTicks { get; set; }
}

public sealed class SeriesTrackPreference
{
    public int? AudioTrackId { get; set; }
    public int? SubtitleTrackId { get; set; }
    public string? AudioLang { get; set; }
    public string? SubLang { get; set; }
}

public sealed class SavedAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ServerUrl { get; set; } = string.Empty;
    public string? ServerId { get; set; }
    public string FallbackServerUrl { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayLabel => $"{UserName} · {ServerUrl.Replace("http://", "").Replace("https://", "")}";
}

public sealed class MediaSegmentsResponse
{
    public List<MediaSegmentDto> Items { get; set; } = new();
}

public sealed class MediaSegmentDto
{
    public string Id { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty; // Intro, Outro, Recap, Preview, Commercial
    public long StartTicks { get; set; }
    public long EndTicks { get; set; }

    [JsonIgnore]
    public double StartSeconds => TimeSpan.FromTicks(StartTicks).TotalSeconds;

    [JsonIgnore]
    public double EndSeconds => TimeSpan.FromTicks(EndTicks).TotalSeconds;
}

public sealed class PersonDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string? Type { get; set; }
    public string? PrimaryImageTag { get; set; }

    [JsonIgnore]
    public string? PhotoUrl { get; set; }

    [JsonIgnore]
    public string DisplayRole => !string.IsNullOrWhiteSpace(Role) ? Role : (Type ?? string.Empty);
}

public sealed class TrickplayInfoDto
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int TileWidth { get; set; }
    public int TileHeight { get; set; }
    public int ThumbnailCount { get; set; }
    public int Interval { get; set; } // milliseconds
}

public sealed class MpvChapter
{
    public string Title { get; set; } = string.Empty;
    public double TimeSeconds { get; set; }
}

public sealed class MpvTrack
{
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Lang { get; set; }
    public string? Codec { get; set; }
    public bool IsSelected { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsExternal { get; set; }
    public bool IsDisabledPlaceholder { get; set; }

    public string DisplayName
    {
        get
        {
            if (IsDisabledPlaceholder)
            {
                return "Desactivado";
            }

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Title))
            {
                parts.Add(Title);
            }
            if (!string.IsNullOrWhiteSpace(Lang))
            {
                parts.Add(Lang.ToUpperInvariant());
            }
            if (!string.IsNullOrWhiteSpace(Codec))
            {
                parts.Add(Codec.ToUpperInvariant());
            }
            if (IsForced)
            {
                parts.Add("Forzado");
            }
            if (IsDefault)
            {
                parts.Add("Por defecto");
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : $"Pista {Id}";
        }
    }
}

public sealed class RemoteTrailerDto
{
    public string? Url { get; set; }
    public string? Name { get; set; }
}

public sealed class SavedSmartView
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string LibraryId { get; set; } = string.Empty;
    public string LibraryName { get; set; } = string.Empty;
    public string Filter { get; set; } = "All";
    public string Genre { get; set; } = "Todos";
    public string Year { get; set; } = "Todos";
    public string Resolution { get; set; } = "Todas";
    public string Sort { get; set; } = "SortName";

    [JsonIgnore]
    public string SummaryTooltip
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(LibraryName)) parts.Add(LibraryName);
            if (Filter != "All") parts.Add(Filter);
            if (Genre != "Todos") parts.Add(Genre);
            if (Year != "Todos") parts.Add(Year);
            if (Resolution != "Todas") parts.Add(Resolution);
            return parts.Count > 0 ? string.Join(" · ", parts) : Name;
        }
    }
}

public sealed class HomeShelfConfig
{
    public const string ContinueWatchingKey = "ContinueWatching";
    public const string LatestKey = "Latest";
    public const string RecentlyPlayedKey = "RecentlyPlayed";

    public static readonly string[] DefaultOrder = [ContinueWatchingKey, LatestKey, RecentlyPlayedKey];

    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsVisible { get; set; } = true;
}

public sealed class SavedQueueItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? SeriesName { get; set; }
    public string Type { get; set; } = "Movie";
    public long? RunTimeTicks { get; set; }
}

public sealed class MonitorOption
{
    public int Index { get; set; } = -1;
    public string Label { get; set; } = "Automático (pantalla actual)";
    public override string ToString() => Label;
}

public sealed class RemoteNowPlayingItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
}

public sealed class RemotePlayState
{
    public long? PositionTicks { get; set; }
    public bool IsPaused { get; set; }
}

public sealed class RemoteSessionInfo
{
    public string Id { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string Client { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public bool SupportsRemoteControl { get; set; }
    public RemoteNowPlayingItem? NowPlayingItem { get; set; }
    public RemotePlayState? PlayState { get; set; }
    public string LastActivityDate { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsCurrentDevice { get; set; }

    [JsonIgnore]
    public bool CanDisconnect => !IsCurrentDevice && !string.IsNullOrWhiteSpace(DeviceId);

    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            var label = string.Join(" • ", new[] { DeviceName, Client }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (string.IsNullOrWhiteSpace(label)) label = string.IsNullOrWhiteSpace(DeviceId) ? Id : DeviceId;
            return IsCurrentDevice ? $"{label} (este)" : label;
        }
    }

    [JsonIgnore]
    public string DisplaySubtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(UserName)) parts.Add(UserName);
            if (!string.IsNullOrWhiteSpace(LastActivityDate))
            {
                var shortDate = LastActivityDate.Length >= 16
                    ? LastActivityDate.Substring(0, 16).Replace('T', ' ')
                    : LastActivityDate;
                parts.Add(shortDate);
            }
            if (!string.IsNullOrWhiteSpace(NowPlayingItem?.Name))
            {
                parts.Add($"Viendo: {NowPlayingItem.Name}");
            }
            return string.Join(" • ", parts);
        }
    }
}

public sealed class RemoteSubtitleInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string ThreeLetterISOLanguageName { get; set; } = string.Empty;
    public int? DownloadCount { get; set; }
    public bool IsHashMatch { get; set; }
}
