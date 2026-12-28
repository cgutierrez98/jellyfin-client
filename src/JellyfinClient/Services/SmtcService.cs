using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.Media;
using Windows.Storage.Streams;
using WinRT;

namespace JellyfinClient.Services;

/// <summary>
/// Integrates with Windows 10/11 System Media Transport Controls (SMTC)
/// so the OS volume/media flyout displays artwork, title, subtitle, and transport buttons.
/// </summary>
public sealed class SmtcService : IDisposable
{
    private SystemMediaTransportControls? _smtc;
    private bool _disposed;

    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? StopRequested;

    public void Initialize(Window window)
    {
        if (_disposed || _smtc is not null) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var interop = SystemMediaTransportControls.As<ISystemMediaTransportControlsInterop>();
            var iid = typeof(SystemMediaTransportControls).GUID;
            var ptr = interop.GetForWindow(hwnd, ref iid);
            if (ptr == IntPtr.Zero) return;

            _smtc = MarshalInspectable<SystemMediaTransportControls>.FromAbi(ptr);
            Marshal.Release(ptr);

            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            _smtc.ButtonPressed += Smtc_ButtonPressed;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"No se pudo inicializar SMTC: {ex.Message}");
        }
    }

    private void Smtc_ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
                PlayRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Pause:
                PauseRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Stop:
                StopRequested?.Invoke();
                break;
        }
    }

    public void UpdateMetadata(string title, string subtitle, string? artworkUrl)
    {
        if (_smtc is null || _disposed) return;
        try
        {
            var updater = _smtc.DisplayUpdater;
            updater.ClearAll();
            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = title ?? string.Empty;
            updater.VideoProperties.Subtitle = subtitle ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(artworkUrl) && Uri.TryCreate(artworkUrl, UriKind.Absolute, out var uri))
            {
                updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
            }
            updater.Update();
            _smtc.IsEnabled = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Error actualizando metadatos SMTC: {ex.Message}");
        }
    }

    public void UpdatePlaybackStatus(bool isPlaying, bool isActive = true)
    {
        if (_smtc is null || _disposed) return;
        try
        {
            _smtc.IsEnabled = isActive;
            _smtc.PlaybackStatus = !isActive
                ? MediaPlaybackStatus.Stopped
                : (isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused);
        }
        catch
        {
            // Ignore transient WinRT errors.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_smtc is not null)
        {
            try
            {
                _smtc.ButtonPressed -= Smtc_ButtonPressed;
                _smtc.IsEnabled = false;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            }
            catch
            {
                // Ignore on shutdown.
            }
            _smtc = null;
        }
    }

    [ComImport]
    [Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    private interface ISystemMediaTransportControlsInterop
    {
        IntPtr GetForWindow(IntPtr appWindow, ref Guid riid);
    }
}
