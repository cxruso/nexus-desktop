using System.Diagnostics;
using System.Text;

namespace NexusDesktop.Core.Logging;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Process-wide log. One file per run (nexus-yyyyMMdd-HHmmss.log), the newest <see cref="KeepFiles"/> are kept.
/// Thread-safe; never throws. Also keeps the last lines in memory for diagnostics.
/// </summary>
public static class Log
{
    public const int KeepFiles = 10;
    const int RecentLines = 200;
    const long MaxBytes = 20L * 1024 * 1024;

    static readonly object Gate = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly Queue<string> Recent = new();
    static StreamWriter? _writer;
    static long _written;

    public static LogLevel MinLevel { get; set; } = LogLevel.Info;
    public static string? FilePath { get; private set; }

    /// <summary>Milliseconds since process start; used for timings in log lines.</summary>
    public static long Ms => Clock.ElapsedMilliseconds;

    public static void Open(string directory)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                foreach (var old in new DirectoryInfo(directory).GetFiles("nexus-*.log").OrderByDescending(f => f.Name).Skip(KeepFiles - 1))
                    try { old.Delete(); } catch { }
                FilePath = Path.Combine(directory, $"nexus-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { _writer = null; }
        }
    }

    public static void Debug(string m) => Write(LogLevel.Debug, m);
    public static void Info(string m) => Write(LogLevel.Info, m);
    public static void Warn(string m) => Write(LogLevel.Warn, m);
    public static void Error(string m, Exception? ex = null) => Write(LogLevel.Error, ex == null ? m : $"{m}: {ex}");

    public static void Write(LogLevel level, string message)
    {
        if (level < MinLevel) return;
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{Ms,8}] {Tag(level)} {message}";
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (Recent.Count > RecentLines) Recent.Dequeue();
            if (_writer == null || _written > MaxBytes) return;
            try { _writer.WriteLine(line); _written += line.Length + 2; }
            catch { }
            if (_written > MaxBytes) try { _writer.WriteLine("log size limit reached; further lines are only kept in memory"); } catch { }
        }
        System.Diagnostics.Debug.WriteLine(line);
    }

    public static string[] Tail(int n)
    {
        lock (Gate) return Recent.Skip(Math.Max(0, Recent.Count - n)).ToArray();
    }

    public static void Close()
    {
        lock (Gate) { try { _writer?.Dispose(); } catch { } _writer = null; }
    }

    static string Tag(LogLevel l) => l switch { LogLevel.Debug => "DBG", LogLevel.Info => "INF", LogLevel.Warn => "WRN", _ => "ERR" };
}
