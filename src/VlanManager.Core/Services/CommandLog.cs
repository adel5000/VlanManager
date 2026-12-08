namespace VlanManager.Core.Services;

public enum LogLevel { Info, Command, Output, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Text)
{
    public override string ToString() => $"{Time:HH:mm:ss}  {Text}";
}

/// <summary>In-memory record of everything run on the user's behalf. Entries may arrive on any thread.</summary>
public sealed class CommandLog
{
    private const int Capacity = 2000;
    private readonly Queue<LogEntry> _entries = new();

    public event Action<LogEntry>? Added;

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_entries) return [.. _entries];
    }

    public void Clear()
    {
        lock (_entries) _entries.Clear();
    }

    public void Write(LogLevel level, string text)
    {
        var entry = new LogEntry(DateTime.Now, level, text);
        lock (_entries)
        {
            _entries.Enqueue(entry);
            if (_entries.Count > Capacity) _entries.Dequeue();
        }
        Added?.Invoke(entry);
    }
}
