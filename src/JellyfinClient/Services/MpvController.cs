using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using JellyfinClient.Models;

namespace JellyfinClient.Services;

public sealed class MpvController : IAsyncDisposable
{
    private Process? _process;
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private int _requestId;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string? _pipeName;

    public event Action<double>? PositionChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PauseChanged;
    public event Action<double>? VolumeChanged;
    public event Action<bool>? MuteChanged;
    public event Action<bool>? EofReached;
    public event Action<bool>? BufferingChanged;
    public event Action<double>? SpeedChanged;
    public event Action<List<MpvTrack>>? TracksChanged;
    public event Action<List<MpvChapter>>? ChaptersChanged;
    public event Action<MpvStatsSnapshot>? StatsUpdated;
    public event Action<string>? ErrorOccurred;

    private readonly MpvStatsSnapshot _stats = new();
    public event Action? PlaybackStarted;
    public event Action? ProcessExited;

    public bool IsRunning => _process is { HasExited: false };

    public static string? FindMpvExecutable(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
        {
            return customPath;
        }

        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var localCandidates = new[]
        {
            Path.Combine(baseDir, "mpv", "mpv.exe"),
            Path.Combine(baseDir, "mpv.exe"),
            @"C:\Program Files\MPV Player\mpv.exe",
            @"C:\Program Files (x86)\MPV Player\mpv.exe",
            @"C:\Program Files\mpv\mpv.exe",
            @"C:\Program Files (x86)\mpv\mpv.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MPV Player", "mpv.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "mpv", "mpv.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "mpv.exe")
        };

        foreach (var candidate in localCandidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var exe = Path.Combine(dir.Trim(), "mpv.exe");
                    if (File.Exists(exe))
                    {
                        return exe;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        // Also inspect WinGet Packages folder for shinchiro.mpv or mpv installs.
        var wingetPackages = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetPackages))
        {
            try
            {
                var found = Directory.EnumerateFiles(wingetPackages, "mpv.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(found))
                {
                    return found;
                }
            }
            catch
            {
                // Ignore permission errors.
            }
        }

        return null;
    }

    public async Task<bool> StartAsync(IntPtr parentHwnd, string? customMpvPath = null, double initialVolume = 100, CancellationToken ct = default)
    {
        await StopAsync();

        var mpvPath = FindMpvExecutable(customMpvPath);
        if (mpvPath is null)
        {
            ErrorOccurred?.Invoke(
                "No se encontró mpv.exe. Instálalo con 'winget install shinchiro.mpv' o coloca mpv.exe en la carpeta 'mpv' junto a la aplicación.");
            return false;
        }

        _pipeName = $"jellyfin-mpv-{Environment.ProcessId}-{Guid.NewGuid():N}";
        var fullPipePath = $@"\\.\pipe\{_pipeName}";

        var args = new List<string>
        {
            "--idle=yes",
            "--force-window=yes",
            "--keep-open=no",
            $"--wid={parentHwnd.ToInt64()}",
            $"--input-ipc-server={fullPipePath}",
            "--no-osc",
            "--osd-level=0",
            "--no-input-default-bindings",
            "--input-vo-keyboard=no",
            "--hwdec=auto-safe",
            "--scale=spline36",
            "--cscale=spline36",
            "--dscale=mitchell",
            "--correct-downscaling=yes",
            "--linear-downscaling=yes",
            "--sigmoid-upscaling=yes",
            "--sub-ass=yes",
            "--sub-ass-override=no",
            "--embeddedfonts=yes",
            "--sub-auto=fuzzy",
            "--volume-max=150",
            $"--volume={Math.Clamp(initialVolume, 0, 150):0}",
            "--msg-level=all=warn",
            "--ytdl=no"
        };

        var psi = new ProcessStartInfo
        {
            FileName = mpvPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = false
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            _process = Process.Start(psi);
            if (_process is null)
            {
                ErrorOccurred?.Invoke("No se pudo iniciar el proceso mpv.");
                return false;
            }

            _process.EnableRaisingEvents = true;
            _process.ErrorDataReceived += (_, _) => { /* Drain stderr to prevent buffer deadlock */ };
            _process.Exited += (_, _) => ProcessExited?.Invoke();
            _process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke($"Error iniciando mpv: {ex.Message}");
            return false;
        }

        _pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        var connected = false;
        for (var attempt = 0; attempt < 40 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await _pipe.ConnectAsync(150, ct);
                connected = true;
                break;
            }
            catch (TimeoutException)
            {
                await Task.Delay(75, ct);
            }
            catch (IOException)
            {
                await Task.Delay(75, ct);
            }
        }

        if (!connected)
        {
            ErrorOccurred?.Invoke("No se pudo conectar al canal IPC de mpv.");
            await StopAsync();
            return false;
        }

        _writer = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
        _readerCts = new CancellationTokenSource();
        _readerTask = Task.Run(() => ReadLoopAsync(_pipe, _readerCts.Token));

        await ObservePropertyAsync(1, "time-pos");
        await ObservePropertyAsync(2, "duration");
        await ObservePropertyAsync(3, "pause");
        await ObservePropertyAsync(4, "volume");
        await ObservePropertyAsync(5, "mute");
        await ObservePropertyAsync(6, "eof-reached");
        await ObservePropertyAsync(7, "track-list");
        await ObservePropertyAsync(8, "paused-for-cache");
        await ObservePropertyAsync(9, "speed");
        await ObservePropertyAsync(10, "chapter-list");
        await ObservePropertyAsync(11, "hwdec-current");
        await ObservePropertyAsync(12, "video-codec");
        await ObservePropertyAsync(13, "audio-codec-name");
        await ObservePropertyAsync(14, "width");
        await ObservePropertyAsync(15, "height");
        await ObservePropertyAsync(16, "frame-drop-count");

        return true;
    }

    public async Task LoadUrlAsync(string url, double startSeconds = 0, string? title = null)
    {
        if (startSeconds > 1)
        {
            var startInvariant = startSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            await SendCommandAsync("set_property", "start", startInvariant);
        }
        else
        {
            await SendCommandAsync("set_property", "start", "none");
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            await SendCommandAsync("set_property", "force-media-title", title);
        }

        await SendCommandAsync("loadfile", url, "replace");
        await SendCommandAsync("set_property", "pause", false);
    }

    public Task TogglePauseAsync() => SendCommandAsync("cycle", "pause");
    public Task SetPauseAsync(bool paused) => SendCommandAsync("set_property", "pause", paused);
    public Task SeekAbsoluteAsync(double seconds) => SendCommandAsync("seek", Math.Max(0, seconds), "absolute");
    public Task SeekRelativeAsync(double deltaSeconds) => SendCommandAsync("seek", deltaSeconds, "relative");
    public Task SetVolumeAsync(double volume) => SendCommandAsync("set_property", "volume", Math.Clamp(volume, 0, 150));
    public Task SetAudioNormalizationAsync(bool enabled) => SendCommandAsync("set_property", "af", enabled ? "lavfi=[dynaudnorm=f=150:g=15]" : string.Empty);

    public async Task<string> TakeScreenshotAsync(string? outputDirectory = null)
    {
        var dir = outputDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "JellyfinClient");
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, $"captura_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        await SendCommandAsync("screenshot-to-file", filePath, "video");
        return filePath;
    }

    public static string? GetMpvVersion(string? mpvPath)
    {
        if (string.IsNullOrWhiteSpace(mpvPath) || !File.Exists(mpvPath)) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = mpvPath,
                Arguments = "--version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return null;
            var line = p.StandardOutput.ReadLine();
            p.WaitForExit(1500);
            return string.IsNullOrWhiteSpace(line) ? null : line.Trim();
        }
        catch
        {
            return null;
        }
    }
    public Task ToggleMuteAsync() => SendCommandAsync("cycle", "mute");
    public Task StopPlaybackAsync() => SendCommandAsync("stop");
    public Task SetAudioTrackAsync(int trackId) => SendCommandAsync("set_property", "aid", trackId <= 0 ? "no" : trackId);
    public Task SetSubtitleTrackAsync(int trackId) => SendCommandAsync("set_property", "sid", trackId <= 0 ? "no" : trackId);
    public Task AddSubtitleFileAsync(string url, string? title = null, string? lang = null)
    {
        if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(lang))
        {
            return SendCommandAsync("sub-add", url, "auto", title ?? string.Empty, lang ?? string.Empty);
        }

        return SendCommandAsync("sub-add", url, "auto");
    }
    public Task SetSpeedAsync(double speed) => SendCommandAsync("set_property", "speed", Math.Clamp(speed, 0.25, 4.0));
    public Task SetSubtitleDelayAsync(double seconds) => SendCommandAsync("set_property", "sub-delay", seconds);
    public Task SetAudioDelayAsync(double seconds) => SendCommandAsync("set_property", "audio-delay", Math.Clamp(seconds, -5.0, 5.0));
    public async Task SetZoomModeAsync(int mode)
    {
        switch (mode % 3)
        {
            case 1: // Rellenar / Zoom (21:9)
                await SendCommandAsync("set_property", "keepaspect", true).ConfigureAwait(false);
                await SendCommandAsync("set_property", "panscan", 1.0).ConfigureAwait(false);
                break;
            case 2: // Estirar
                await SendCommandAsync("set_property", "panscan", 0.0).ConfigureAwait(false);
                await SendCommandAsync("set_property", "keepaspect", false).ConfigureAwait(false);
                break;
            default: // Ajustar (Original)
                await SendCommandAsync("set_property", "panscan", 0.0).ConfigureAwait(false);
                await SendCommandAsync("set_property", "keepaspect", true).ConfigureAwait(false);
                break;
        }
    }
    public Task SetSubtitleScaleAsync(double scale) => SendCommandAsync("set_property", "sub-scale", Math.Clamp(scale, 0.5, 2.5));
    public Task SetVideoEqAsync(string property, int value) => SendCommandAsync("set_property", property, Math.Clamp(value, -100, 100));

    private Task ObservePropertyAsync(int id, string propertyName) =>
        SendCommandAsync("observe_property", id, propertyName);

    public async Task SendCommandAsync(params object[] commandArgs)
    {
        if (_writer is null || _pipe is null || !_pipe.IsConnected)
        {
            return;
        }

        var id = Interlocked.Increment(ref _requestId);
        var payload = JsonSerializer.Serialize(new
        {
            command = commandArgs,
            request_id = id
        });

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_writer is not null && _pipe is { IsConnected: true })
            {
                await _writer.WriteLineAsync(payload).ConfigureAwait(false);
            }
        }
        catch
        {
            // Process may be closing.
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        while (!ct.IsCancellationRequested && pipe.IsConnected)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            ProcessIpcMessage(line);
        }
    }

    public void ProcessIpcMessage(string jsonLine)
    {
        if (string.IsNullOrEmpty(jsonLine) || jsonLine[0] != '{')
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var eventProp))
            {
                return;
            }

            var eventName = eventProp.GetString();
            if (eventName == "file-loaded")
            {
                PlaybackStarted?.Invoke();
                return;
            }

            if (eventName == "end-file")
            {
                if (root.TryGetProperty("reason", out var reasonProp) &&
                    string.Equals(reasonProp.GetString(), "eof", StringComparison.OrdinalIgnoreCase))
                {
                    EofReached?.Invoke(true);
                }
                return;
            }

            if (eventName != "property-change" || !root.TryGetProperty("name", out var nameProp))
            {
                return;
            }

            var name = nameProp.GetString();
            if (!root.TryGetProperty("data", out var dataProp) || dataProp.ValueKind == JsonValueKind.Null)
            {
                return;
            }

            switch (name)
            {
                case "time-pos" when dataProp.TryGetDouble(out var pos):
                    PositionChanged?.Invoke(pos);
                    break;
                case "duration" when dataProp.TryGetDouble(out var dur):
                    DurationChanged?.Invoke(dur);
                    break;
                case "pause" when dataProp.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    PauseChanged?.Invoke(dataProp.GetBoolean());
                    break;
                case "volume" when dataProp.TryGetDouble(out var vol):
                    VolumeChanged?.Invoke(vol);
                    break;
                case "mute" when dataProp.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    MuteChanged?.Invoke(dataProp.GetBoolean());
                    break;
                case "eof-reached" when dataProp.ValueKind is JsonValueKind.True or JsonValueKind.False && dataProp.GetBoolean():
                    EofReached?.Invoke(true);
                    break;
                case "paused-for-cache" when dataProp.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    BufferingChanged?.Invoke(dataProp.GetBoolean());
                    break;
                case "speed" when dataProp.TryGetDouble(out var spd):
                    SpeedChanged?.Invoke(spd);
                    break;
                case "track-list" when dataProp.ValueKind == JsonValueKind.Array:
                    TracksChanged?.Invoke(ParseTrackList(dataProp));
                    break;
                case "chapter-list" when dataProp.ValueKind == JsonValueKind.Array:
                    ChaptersChanged?.Invoke(ParseChapterList(dataProp));
                    break;
                case "hwdec-current":
                    _stats.HwDec = dataProp.ValueKind == JsonValueKind.String ? (dataProp.GetString() ?? "no") : "no";
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
                case "video-codec" when dataProp.ValueKind == JsonValueKind.String:
                    _stats.VideoCodec = dataProp.GetString() ?? string.Empty;
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
                case "audio-codec-name" when dataProp.ValueKind == JsonValueKind.String:
                    _stats.AudioCodec = dataProp.GetString() ?? string.Empty;
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
                case "width" when dataProp.TryGetInt32(out var w):
                    _stats.Width = w;
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
                case "height" when dataProp.TryGetInt32(out var h):
                    _stats.Height = h;
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
                case "frame-drop-count" when dataProp.TryGetInt32(out var drops):
                    _stats.DroppedFrames = drops;
                    StatsUpdated?.Invoke(_stats.Clone());
                    break;
            }
        }
        catch
        {
            // Ignore malformed IPC lines.
        }
    }

    public static List<MediaSegmentDto> ChaptersToSegments(List<MpvChapter> chapters, double durationSeconds)
    {
        var segments = new List<MediaSegmentDto>();
        if (chapters.Count == 0)
        {
            return segments;
        }

        for (var i = 0; i < chapters.Count; i++)
        {
            var ch = chapters[i];
            var type = ClassifyChapterType(ch.Title);
            if (type is null)
            {
                continue;
            }

            var start = Math.Max(0, ch.TimeSeconds);
            var end = i + 1 < chapters.Count
                ? chapters[i + 1].TimeSeconds
                : (durationSeconds > start ? durationSeconds : start + 90);

            if (end - start < 10)
            {
                continue;
            }

            segments.Add(new MediaSegmentDto
            {
                Id = $"mkv-ch-{i}",
                Type = type,
                StartTicks = TimeSpan.FromSeconds(start).Ticks,
                EndTicks = TimeSpan.FromSeconds(end).Ticks
            });
        }

        return segments;
    }

    private static string? ClassifyChapterType(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var tokens = title.ToLowerInvariant()
            .Split([' ', '-', '_', '.', ':', '/', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Any(t => t is "op" or "opening" or "intro" or "apertura" or "cabecera" or "introduccion" or "introducción"))
            return "Intro";
        if (tokens.Any(t => t is "ed" or "ending" or "outro" or "credits" or "créditos" or "creditos" or "cierre" or "epilogue"))
            return "Outro";
        if (tokens.Any(t => t is "recap" or "resumen" or "preview" or "avance"))
            return "Recap";

        return null;
    }

    public static List<MpvChapter> ParseChapterList(JsonElement arrayElement)
    {
        var list = new List<MpvChapter>();
        var idx = 1;
        foreach (var el in arrayElement.EnumerateArray())
        {
            var time = el.TryGetProperty("time", out var t) && t.TryGetDouble(out var tv) ? tv : 0;
            var title = el.TryGetProperty("title", out var ttl) ? ttl.GetString() : null;
            list.Add(new MpvChapter
            {
                Title = string.IsNullOrWhiteSpace(title) ? $"Capítulo {idx}" : title,
                TimeSeconds = time
            });
            idx++;
        }

        return list;
    }

    public static List<MpvTrack> ParseTrackList(JsonElement arrayElement)
    {
        var list = new List<MpvTrack>();
        foreach (var el in arrayElement.EnumerateArray())
        {
            var track = new MpvTrack
            {
                Id = el.TryGetProperty("id", out var id) && id.TryGetInt32(out var idVal) ? idVal : 0,
                Type = el.TryGetProperty("type", out var type) ? type.GetString() ?? string.Empty : string.Empty,
                Title = el.TryGetProperty("title", out var title) ? title.GetString() : null,
                Lang = el.TryGetProperty("lang", out var lang) ? lang.GetString() : null,
                Codec = el.TryGetProperty("codec", out var codec) ? codec.GetString() : null,
                IsSelected = el.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.True,
                IsDefault = el.TryGetProperty("default", out var def) && def.ValueKind == JsonValueKind.True,
                IsForced = el.TryGetProperty("forced", out var forced) && forced.ValueKind == JsonValueKind.True,
                IsExternal = el.TryGetProperty("external", out var ext) && ext.ValueKind == JsonValueKind.True
            };
            list.Add(track);
        }

        return list;
    }

    public async Task StopAsync()
    {
        try
        {
            if (_writer is not null && _pipe is { IsConnected: true })
            {
                await SendCommandAsync("quit");
            }
        }
        catch
        {
            // Ignore shutdown errors.
        }

        _readerCts?.Cancel();
        if (_readerTask is not null)
        {
            try
            {
                await Task.WhenAny(_readerTask, Task.Delay(150));
            }
            catch
            {
                // Ignore.
            }
        }

        _writer?.Dispose();
        _writer = null;
        _pipe?.Dispose();
        _pipe = null;
        _readerCts?.Dispose();
        _readerCts = null;
        _readerTask = null;

        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                {
                    if (!_process.WaitForExit(200))
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch
            {
                // Ignore.
            }
            finally
            {
                _process.Dispose();
                _process = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _writeLock.Dispose();
    }
}

public sealed class MpvStatsSnapshot
{
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string HwDec { get; set; } = "no";
    public int Width { get; set; }
    public int Height { get; set; }
    public int DroppedFrames { get; set; }

    public MpvStatsSnapshot Clone() => new()
    {
        VideoCodec = VideoCodec,
        AudioCodec = AudioCodec,
        HwDec = HwDec,
        Width = Width,
        Height = Height,
        DroppedFrames = DroppedFrames
    };
}
