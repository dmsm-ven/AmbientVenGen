using System.Diagnostics;
using System.IO;
using System.Text;

namespace AmbientVenGen.Core.Diagnostics;

/// <summary>
/// Lightweight timing diagnostics. Writes to the same local log folder as the desktop crash log,
/// without introducing a dependency from Core to the WPF application.
/// </summary>
public static class PerformanceLog
{
    private static readonly object Sync = new();
    private static long _nextId;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AmbientForge", "Logs", "performance.log");

    public static IDisposable Measure(string operation, string? details = null)
    {
        long id = Interlocked.Increment(ref _nextId);
        return new Measurement(id, operation, details);
    }

    public static void Write(string message)
    {
        try
        {
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [T{Environment.CurrentManagedThreadId}] [PERF] {message}{Environment.NewLine}";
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
            // Diagnostics must never interfere with audio processing or application work.
        }
    }

    private sealed class Measurement : IDisposable
    {
        private const double MinimumLoggedMilliseconds = 5.0;

        private readonly long _id;
        private readonly string _operation;
        private readonly string? _details;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private int _disposed;

        public Measurement(long id, string operation, string? details)
        {
            _id = id;
            _operation = operation;
            _details = details;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _clock.Stop();
            if (_clock.Elapsed.TotalMilliseconds < MinimumLoggedMilliseconds)
                return;

            Write($"DURATION id={_id} operation={_operation} elapsedMs={_clock.Elapsed.TotalMilliseconds:0.##}{(string.IsNullOrWhiteSpace(_details) ? "" : " " + _details)}");
        }
    }
}
