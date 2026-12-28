using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.Media;
using Windows.Storage.Streams;
using WinRT;

namespace JellyfinClient.Services;

/// <summary>
/// Integrates with Windows 10/11 System Media Transport Controls (SMTC)
/// using combase RoGetActivationFactory + raw vtable call (compatible with .NET 10 built-in WinRT removal).
/// </summary>
public sealed class SmtcService : IDisposable
{
    private const string SmtcClassName = "Windows.Media.SystemMediaTransportControls";
    private static readonly Guid InteropIid = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");
    private static readonly Guid SmtcIid = new("99fa3ff4-1742-42a6-902e-087d41f965ec");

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
        IntPtr hString = IntPtr.Zero;
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr smtcPtr = IntPtr.Zero;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var hr = WindowsCreateString(SmtcClassName, SmtcClassName.Length, out hString);
            if (hr != 0 || hString == IntPtr.Zero) return;

            var interopIid = InteropIid;
            hr = RoGetActivationFactory(hString, ref interopIid, out factoryPtr);
            if (hr != 0 || factoryPtr == IntPtr.Zero) return;

            // Vtable slot 6 on ISystemMediaTransportControlsInterop is GetForWindow
            var vtable = Marshal.ReadIntPtr(factoryPtr);
            var getForWindowPtr = Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size);
            var getForWindow = Marshal.GetDelegateForFunctionPointer<GetForWindowDelegate>(getForWindowPtr);

            var smtcIid = SmtcIid;
            hr = getForWindow(factoryPtr, hwnd, ref smtcIid, out smtcPtr);
            if (hr != 0 || smtcPtr == IntPtr.Zero) return;

            _smtc = MarshalInspectable<SystemMediaTransportControls>.FromAbi(smtcPtr);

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
        finally
        {
            if (smtcPtr != IntPtr.Zero) Marshal.Release(smtcPtr);
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            if (hString != IntPtr.Zero) _ = WindowsDeleteString(hString);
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

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetForWindowDelegate(IntPtr self, IntPtr appWindow, ref Guid riid, out IntPtr mediaTransportControl);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
