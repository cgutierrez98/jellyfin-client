using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace JellyfinClient.Services;

public enum GamepadAction
{
    Up,
    Down,
    Left,
    Right,
    A,
    B,
    X,
    Y,
    LeftShoulder,
    RightShoulder,
    Start,
    Back
}

/// <summary>
/// Lightweight XInput gamepad poller (Xbox / compatible Windows controllers).
/// Uses xinput1_4.dll with automatic fallback to xinput9_1_0.dll and zero external packages.
/// </summary>
public sealed class GamepadService : IDisposable
{
    private const ushort DpadUp = 0x0001;
    private const ushort DpadDown = 0x0002;
    private const ushort DpadLeft = 0x0004;
    private const ushort DpadRight = 0x0008;
    private const ushort BtnStart = 0x0010;
    private const ushort BtnBack = 0x0020;
    private const ushort BtnLeftShoulder = 0x0100;
    private const ushort BtnRightShoulder = 0x0200;
    private const ushort BtnA = 0x1000;
    private const ushort BtnB = 0x2000;
    private const ushort BtnX = 0x4000;
    private const ushort BtnY = 0x8000;
    private const short StickDeadzone = 16000;

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, ref XInputState pState);

    [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState13(uint dwUserIndex, ref XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState910(uint dwUserIndex, ref XInputState pState);

    private readonly DispatcherTimer _timer;
    private readonly Dictionary<GamepadAction, long> _lastRepeatTick = new();
    private HashSet<GamepadAction> _prevPressed = new();
    private int _dllTier; // 0 = xinput1_4, 1 = xinput1_3, 2 = xinput9_1_0
    private int _activeSlot = -1;
    private bool _unavailable;
    private bool _disposed;

    public event Action<GamepadAction>? ActionTriggered;

    public GamepadService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        if (!_disposed && !_unavailable)
        {
            _timer.Start();
        }
    }

    public void Stop() => _timer.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_unavailable || _disposed) return;

        var state = new XInputState();
        var foundSlot = -1;
        try
        {
            for (uint slot = 0; slot < 4; slot++)
            {
                var result = _dllTier switch
                {
                    0 => XInputGetState14(slot, ref state),
                    1 => XInputGetState13(slot, ref state),
                    _ => XInputGetState910(slot, ref state)
                };
                if (result == 0)
                {
                    foundSlot = (int)slot;
                    break;
                }
            }
        }
        catch (DllNotFoundException)
        {
            if (_dllTier < 2)
            {
                _dllTier++;
                AppLogger.Info($"GamepadService: switching XInput tier to {_dllTier}");
                return;
            }
            AppLogger.Error("GamepadService: no XInput DLL available");
            _unavailable = true;
            _timer.Stop();
            return;
        }
        catch (Exception ex)
        {
            AppLogger.Error("GamepadService: XInputGetState error", ex);
            _prevPressed.Clear();
            return;
        }

        if (foundSlot < 0)
        {
            if (_activeSlot >= 0)
            {
                AppLogger.Info($"GamepadService: controller disconnected from slot {_activeSlot}");
                _activeSlot = -1;
            }
            _prevPressed.Clear();
            return;
        }

        if (_activeSlot != foundSlot)
        {
            _activeSlot = foundSlot;
            AppLogger.Info($"GamepadService: controller connected on slot {foundSlot}");
        }

        var g = state.Gamepad;
        var pressed = new HashSet<GamepadAction>();

        if ((g.wButtons & DpadUp) != 0 || g.sThumbLY > StickDeadzone) pressed.Add(GamepadAction.Up);
        if ((g.wButtons & DpadDown) != 0 || g.sThumbLY < -StickDeadzone) pressed.Add(GamepadAction.Down);
        if ((g.wButtons & DpadLeft) != 0 || g.sThumbLX < -StickDeadzone) pressed.Add(GamepadAction.Left);
        if ((g.wButtons & DpadRight) != 0 || g.sThumbLX > StickDeadzone) pressed.Add(GamepadAction.Right);
        if ((g.wButtons & BtnA) != 0) pressed.Add(GamepadAction.A);
        if ((g.wButtons & BtnB) != 0) pressed.Add(GamepadAction.B);
        if ((g.wButtons & BtnX) != 0) pressed.Add(GamepadAction.X);
        if ((g.wButtons & BtnY) != 0) pressed.Add(GamepadAction.Y);
        if ((g.wButtons & BtnLeftShoulder) != 0) pressed.Add(GamepadAction.LeftShoulder);
        if ((g.wButtons & BtnRightShoulder) != 0) pressed.Add(GamepadAction.RightShoulder);
        if ((g.wButtons & BtnStart) != 0) pressed.Add(GamepadAction.Start);
        if ((g.wButtons & BtnBack) != 0) pressed.Add(GamepadAction.Back);

        var now = Environment.TickCount64;
        foreach (var action in pressed)
        {
            var isNew = !_prevPressed.Contains(action);
            var canRepeat = action is GamepadAction.Up or GamepadAction.Down or GamepadAction.Left or GamepadAction.Right
                            && _lastRepeatTick.TryGetValue(action, out var prevTick)
                            && now - prevTick >= 220;

            if (isNew || canRepeat)
            {
                _lastRepeatTick[action] = isNew ? now + 180 : now;
                ActionTriggered?.Invoke(action);
            }
        }

        _prevPressed = pressed;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
