using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace JellyfinClient;

public partial class App : Application
{
    private const string MutexName = @"Local\JellyfinClient_SingleInstance";
    private const int SwRestore = 9;
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(true, MutexName, out var isNewInstance);
        if (!isNewInstance)
        {
            BringExistingInstanceToFront();
            Shutdown();
            return;
        }

        MigrateLegacyDataFolder();
        base.OnStartup(e);
    }

    private static void MigrateLegacyDataFolder()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var legacyDir = Path.Combine(localAppData, "JellyfinClient");
            var newDir = Path.Combine(localAppData, "CStream");

            if (!Directory.Exists(legacyDir) || Directory.Exists(newDir))
            {
                return;
            }

            Directory.Move(legacyDir, newDir);

            // Rewrite saved absolute paths in downloads.json if present.
            var downloadsIndex = Path.Combine(newDir, "downloads.json");
            if (File.Exists(downloadsIndex))
            {
                var content = File.ReadAllText(downloadsIndex);
                var updated = content
                    .Replace(legacyDir, newDir, StringComparison.OrdinalIgnoreCase)
                    .Replace(legacyDir.Replace("\\", "\\\\"), newDir.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(content, updated, StringComparison.Ordinal))
                {
                    File.WriteAllText(downloadsIndex, updated);
                }
            }
        }
        catch
        {
            // Best-effort migration; never block app startup.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread/process.
        }
        finally
        {
            _singleInstanceMutex?.Dispose();
        }

        base.OnExit(e);
    }

    private static void BringExistingInstanceToFront()
    {
        try
        {
            var current = Process.GetCurrentProcess();
            var other = Process.GetProcessesByName(current.ProcessName)
                .FirstOrDefault(p => p.Id != current.Id && p.MainWindowHandle != IntPtr.Zero);
            if (other is not null)
            {
                ShowWindow(other.MainWindowHandle, SwRestore);
                SetForegroundWindow(other.MainWindowHandle);
            }
        }
        catch
        {
            // Ignore activation errors.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
