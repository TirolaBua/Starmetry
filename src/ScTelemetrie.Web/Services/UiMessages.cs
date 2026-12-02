namespace ScTelemetrie.Web.Services;

public enum UiMessageKind
{
    Info,
    Ok,
    Fail,
    Warn,
}

/// <summary>Entry in the message log (a click on the message line shows the latest messages with timestamps).</summary>
public sealed record UiLogEntry(DateTime Time, string Text, string? Detail, UiMessageKind Kind);

/// <summary>
/// Message line in the header – per browser connection (scoped). Pages set the message,
/// the header shows it until it expires. Every message also goes into the log (newest first).
/// </summary>
public sealed class UiMessages
{
    public const int MaxLogEntries = 100;

    private readonly object _gate = new();
    private readonly List<UiLogEntry> _log = [];

    public string? Text { get; private set; }
    public UiMessageKind Kind { get; private set; }
    public DateTime UntilUtc { get; private set; }

    public bool IsActive => Text is not null && DateTime.UtcNow < UntilUtc;

    /// <summary>Log panel below the message line is open.</summary>
    public bool LogOpen { get; private set; }

    /// <summary>Latest messages, newest first.</summary>
    public IReadOnlyList<UiLogEntry> Log
    {
        get { lock (_gate) return _log.ToArray(); }
    }

    public event Action? Changed;

    /// <param name="detail">Only visible in the log, e.g. action name and status from the game.</param>
    public void Set(string text, UiMessageKind kind, TimeSpan duration, string? detail = null)
    {
        Text = text;
        Kind = kind;
        UntilUtc = DateTime.UtcNow + duration;
        lock (_gate)
        {
            _log.Insert(0, new UiLogEntry(DateTime.Now, text, detail, kind));
            if (_log.Count > MaxLogEntries) _log.RemoveRange(MaxLogEntries, _log.Count - MaxLogEntries);
        }
        Changed?.Invoke();
    }

    public void ToggleLog()
    {
        LogOpen = !LogOpen;
        Changed?.Invoke();
    }
}
