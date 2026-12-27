using System.Runtime.InteropServices;

namespace JellyfinClient.Services;

public static class NativePower
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    public static void PreventSleep()
    {
        try
        {
            SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired);
        }
        catch
        {
            // Ignore on unsupported environments.
        }
    }

    public static void AllowSleep()
    {
        try
        {
            SetThreadExecutionState(EsContinuous);
        }
        catch
        {
            // Ignore.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
