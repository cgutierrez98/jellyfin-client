using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace JellyfinClient.Services;

/// <summary>
/// Lightweight Win32 System Tray icon using Shell_NotifyIconW (no WinForms dependency).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const int WmUser = 0x0400;
    private const int TrayCallbackMsg = WmUser + 0x101;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _added;
    private bool _disposed;

    public event Action? RestoreRequested;
    public event Action? ContextMenuRequested;

    public void Initialize(Window ownerWindow, string tooltip = "Jellyfin Client")
    {
        if (_disposed || _added) return;

        var helper = new WindowInteropHelper(ownerWindow);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var small = new IntPtr[1];
            var large = new IntPtr[1];
            if (ExtractIconEx(exePath, 0, large, small, 1) > 0)
            {
                _hIcon = small[0] != IntPtr.Zero ? small[0] : large[0];
                if (large[0] != IntPtr.Zero && large[0] != _hIcon)
                {
                    DestroyIcon(large[0]);
                }
            }
        }

        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = TrayCallbackMsg,
            hIcon = _hIcon,
            szTip = Truncate(tooltip, 127)
        };

        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _disposed || _hwnd == IntPtr.Zero) return;
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifTip,
            szTip = Truncate(tooltip, 127)
        };
        Shell_NotifyIconW(NimModify, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == TrayCallbackMsg)
        {
            var eventId = lParam.ToInt32() & 0xFFFF;
            if (eventId == WmLButtonDblClk)
            {
                RestoreRequested?.Invoke();
                handled = true;
            }
            else if (eventId == WmRButtonUp || eventId == WmContextMenu)
            {
                if (_hwnd != IntPtr.Zero)
                {
                    SetForegroundWindow(_hwnd);
                }
                ContextMenuRequested?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _hwnd != IntPtr.Zero)
        {
            var data = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = 1
            };
            Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        _hwndSource?.RemoveHook(WndProc);
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
