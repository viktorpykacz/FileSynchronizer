using System.IO;

namespace FileSynchronizer.Core.Diagnostics;

public enum SyncLogLevel { Info, Warning, Error }

public sealed record SyncLogEntry(DateTime TimeLocal, SyncLogLevel Level, string Message, Exception? Exception);

public interface ISyncLog
{
    /// <summary>Must not throw.</summary>
    void Write(SyncLogEntry entry);
}

/// <summary>
/// Diagnostic log for Core. Core has many static helpers (scanner, trash, path resolver), so the log is ambient:
/// each entry point sets <see cref="Sink"/> once at startup (UI: app.log, CLI: cli.log); without it entries go nowhere.
/// Use it instead of an empty <c>catch { }</c> wherever an error is deliberately swallowed.
/// Tests observe entries of their own async flow with <see cref="BeginCapture"/> (safe with parallel tests).
/// </summary>
public static class SyncLog
{
    private static ISyncLog? _sink;
    private static readonly AsyncLocal<SyncLogCapture?> CurrentCapture = new();

    public static ISyncLog? Sink
    {
        get => Volatile.Read(ref _sink);
        set => Volatile.Write(ref _sink, value);
    }

    public static void Info(string message) => Write(SyncLogLevel.Info, message, null);

    public static void Warn(string message, Exception? exception = null) => Write(SyncLogLevel.Warning, message, exception);

    public static void Error(string message, Exception? exception = null) => Write(SyncLogLevel.Error, message, exception);

    public static void Write(SyncLogLevel level, string message, Exception? exception)
    {
        var entry = new SyncLogEntry(DateTime.Now, level, message, exception);
        CurrentCapture.Value?.Add(entry);
        try
        {
            Sink?.Write(entry);
        }
        catch
        {
            // Logging must never break the operation that is being logged.
        }
    }

    /// <summary>Collects entries written in the current async flow (and tasks started from it) until disposed.</summary>
    public static SyncLogCapture BeginCapture()
    {
        var capture = new SyncLogCapture(CurrentCapture.Value, c => CurrentCapture.Value = c);
        CurrentCapture.Value = capture;
        return capture;
    }

    /// <summary>One line: "[2026-12-17 14:30:00.123] WARN: message | IOException: details".</summary>
    public static string FormatLine(SyncLogEntry entry)
    {
        var level = entry.Level switch
        {
            SyncLogLevel.Warning => "WARN: ",
            SyncLogLevel.Error => "ERROR: ",
            _ => string.Empty
        };
        var exception = entry.Exception == null ? string.Empty : $" | {entry.Exception.GetType().Name}: {entry.Exception.Message}";
        return $"[{entry.TimeLocal:yyyy-MM-dd HH:mm:ss.fff}] {level}{entry.Message}{exception}";
    }
}

public sealed class SyncLogCapture : IDisposable
{
    private readonly List<SyncLogEntry> _entries = new();
    private readonly SyncLogCapture? _previous;
    private readonly Action<SyncLogCapture?> _restore;

    internal SyncLogCapture(SyncLogCapture? previous, Action<SyncLogCapture?> restore)
    {
        _previous = previous;
        _restore = restore;
    }

    public IReadOnlyList<SyncLogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }

    internal void Add(SyncLogEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
        _previous?.Add(entry);
    }

    public void Dispose() => _restore(_previous);
}

/// <summary>Appends formatted lines to a text file; thread-safe, never throws.</summary>
public sealed class FileSyncLog : ISyncLog
{
    private readonly object _lock = new();

    public FileSyncLog(string path)
    {
        Path = path;
    }

    public string Path { get; }

    public void Write(SyncLogEntry entry) => WriteLine(SyncLog.FormatLine(entry));

    public void WriteLine(string line)
    {
        lock (_lock)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.AppendAllText(Path, line + Environment.NewLine);
            }
            catch
            {
                // The log file is best effort (locked by an editor, disk full) - never fail the caller.
            }
        }
    }
}
