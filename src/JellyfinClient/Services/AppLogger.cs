using System.IO;

namespace JellyfinClient.Services;

public static class AppLogger
{
    private static readonly object Gate = new();

    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JellyfinClient",
        "logs");

    public static string LogFilePath => Path.Combine(LogDirectory, "app.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
    {
        var text = ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", text);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                // Keep log file compact (~1 MB max)
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 1_048_576)
                {
                    var backup = LogFilePath + ".old";
                    File.Move(LogFilePath, backup, overwrite: true);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
