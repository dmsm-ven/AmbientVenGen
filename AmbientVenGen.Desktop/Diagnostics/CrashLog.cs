using System;
using System.IO;
using System.Text;

namespace AmbientVenGen.Desktop.Diagnostics;

/// <summary>Small crash/diagnostic log used to find failures during project creation and loading.</summary>
internal static class CrashLog
{
    private static readonly object Sync = new();

    public static string FilePath
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "AmbientForge", "Logs", "crash.log");
        }
    }

    public static void Write(string message)
    {
        try
        {
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [T{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
            lock (Sync)
            {
                string? directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Diagnostics must never be able to crash the application.
        }
    }

    public static void WriteException(string source, Exception exception)
    {
        Write($"{source}: {exception}");
    }
}
