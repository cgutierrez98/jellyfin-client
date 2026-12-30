using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace JellyfinClient.Services;

public sealed record RemotePlayCommand(string ItemId, double StartSeconds);

/// <summary>
/// Connects to Jellyfin's /socket WebSocket so the native Windows client can receive
/// remote control commands (PlayNow, PlayPause, Rewind, FastForward, Stop, Volume, etc.)
/// sent from CStream mobile or Jellyfin Web.
/// </summary>
public sealed class RemoteSessionService : IDisposable
{
    private readonly JellyfinApiClient _api;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private string _connectedKey = string.Empty;
    private bool _disposed;

    public event Action<RemotePlayCommand>? PlayRequested;
    public event Action<string, double?>? PlaystateCommandReceived;
    public event Action<string, string?>? GeneralCommandReceived;

    public RemoteSessionService(JellyfinApiClient api)
    {
        _api = api;
    }

    public void StartOrRestart()
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(_api.ServerUrl) ||
            string.IsNullOrWhiteSpace(_api.AccessToken) ||
            string.IsNullOrWhiteSpace(_api.DeviceId))
        {
            return;
        }

        var key = $"{_api.ServerUrl}|{_api.AccessToken}|{_api.DeviceId}";
        if (_loopTask is { IsCompleted: false } && _connectedKey == key)
        {
            return;
        }

        Stop();
        _connectedKey = key;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch
        {
            // Ignore shutdown races
        }
        _cts = null;
        _loopTask = null;
        _connectedKey = string.Empty;
    }

    private Uri BuildSocketUri()
    {
        var baseUrl = _api.ServerUrl.TrimEnd('/');
        var wsBase = baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "wss://" + baseUrl["https://".Length..]
            : baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "ws://" + baseUrl["http://".Length..]
                : "ws://" + baseUrl;
        var encodedToken = Uri.EscapeDataString(_api.AccessToken);
        var encodedDevice = Uri.EscapeDataString(_api.DeviceId);
        return new Uri($"{wsBase}/socket?api_key={encodedToken}&deviceId={encodedDevice}");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
                var uri = BuildSocketUri();
                await ws.ConnectAsync(uri, ct).ConfigureAwait(false);
                attempt = 0;
                AppLogger.Info($"RemoteSessionService: WebSocket conectado a {uri.Host}:{uri.Port}");

                try
                {
                    await _api.ReportCapabilitiesAsync(ct).ConfigureAwait(false);
                    AppLogger.Info("RemoteSessionService: capacidades reportadas al servidor");
                }
                catch (Exception ex)
                {
                    AppLogger.Error("RemoteSessionService capabilities report failed", ex);
                }

                await ReceiveLoopAsync(ws, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLogger.Error("RemoteSessionService WebSocket disconnected", ex);
            }

            if (ct.IsCancellationRequested) break;
            attempt++;
            var delaySec = attempt < 3 ? 3 : attempt < 6 ? 10 : 30;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var sb = new StringBuilder();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None).ConfigureAwait(false);
                break;
            }

            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage) continue;

            var payload = sb.ToString();
            sb.Clear();
            await HandleMessageAsync(ws, payload, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleMessageAsync(ClientWebSocket ws, string raw, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("MessageType", out var msgTypeProp)) return;
            var msgType = msgTypeProp.GetString() ?? string.Empty;

            if (msgType.Equals("ForceKeepAlive", StringComparison.OrdinalIgnoreCase))
            {
                var keepAlive = Encoding.UTF8.GetBytes("""{"MessageType":"KeepAlive"}""");
                await ws.SendAsync(keepAlive, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                return;
            }

            if (!root.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            switch (msgType.ToLowerInvariant())
            {
                case "play":
                    if (data.TryGetProperty("ItemIds", out var itemIds) &&
                        itemIds.ValueKind == JsonValueKind.Array &&
                        itemIds.GetArrayLength() > 0)
                    {
                        var itemId = itemIds[0].GetString() ?? string.Empty;
                        var startTicks = data.TryGetProperty("StartPositionTicks", out var ticksProp) && ticksProp.TryGetInt64(out var t) ? t : 0L;
                        if (!string.IsNullOrWhiteSpace(itemId))
                        {
                            AppLogger.Info($"RemoteSessionService: Play recibido ({itemId})");
                            PlayRequested?.Invoke(new RemotePlayCommand(itemId, startTicks / 10_000_000.0));
                        }
                    }
                    break;

                case "playstate":
                    if (data.TryGetProperty("Command", out var cmdProp))
                    {
                        var cmd = cmdProp.GetString() ?? string.Empty;
                        double? seekSec = null;
                        if (data.TryGetProperty("SeekPositionTicks", out var seekProp) && seekProp.TryGetInt64(out var st))
                        {
                            seekSec = st / 10_000_000.0;
                        }
                        if (!string.IsNullOrWhiteSpace(cmd))
                        {
                            AppLogger.Info($"RemoteSessionService: Playstate recibido ({cmd})");
                            PlaystateCommandReceived?.Invoke(cmd, seekSec);
                        }
                    }
                    break;

                case "generalcommand":
                    if (data.TryGetProperty("Name", out var nameProp))
                    {
                        var name = nameProp.GetString() ?? string.Empty;
                        string? argValue = null;
                        if (data.TryGetProperty("Arguments", out var argsProp) && argsProp.ValueKind == JsonValueKind.Object)
                        {
                            if (argsProp.TryGetProperty("Volume", out var volProp))
                            {
                                argValue = volProp.ValueKind == JsonValueKind.String ? volProp.GetString() : volProp.ToString();
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            AppLogger.Info($"RemoteSessionService: GeneralCommand recibido ({name})");
                            GeneralCommandReceived?.Invoke(name, argValue);
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("RemoteSessionService failed to parse message", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
