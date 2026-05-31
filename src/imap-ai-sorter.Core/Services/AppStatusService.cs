using imap_ai_sorter.Models;

namespace imap_ai_sorter.Services;

public sealed class AppStatusService
{
    private const int MaxEntries = 100;
    private readonly object _sync = new();
    private readonly List<ActivityLogEntry> _activity = [];

    private string _currentActivity = "Bereit";
    private DateTimeOffset _lastUpdatedAt = DateTimeOffset.Now;
    private DateTimeOffset? _lastCycleStartedAt;
    private DateTimeOffset? _lastCycleCompletedAt;
    private int _unreadCount;
    private int _folderCount;
    private int _processedThisCycle;
    private int _totalProcessed;
    private int _progressCurrent;
    private int _progressTotal;
    private string _progressText = "Kein aktiver Lauf";
    private string _lastEmailSubject = string.Empty;
    private string _lastTargetFolder = string.Empty;
    private string _lastError = string.Empty;

    public event EventHandler<AppStatusSnapshot>? StatusChanged;

    public AppStatusSnapshot Current => CreateSnapshot();

    public void WorkerStarted()
        => Update("Worker gestartet");

    public void WorkerStopped()
        => Update("Worker gestoppt");

    public void CycleStarted()
    {
        lock (_sync)
        {
            _lastCycleStartedAt = DateTimeOffset.Now;
            _processedThisCycle = 0;
            _progressCurrent = 0;
            _progressTotal = 0;
            _progressText = "Lauf startet";
        }

        Update("Posteingang wird geprüft");
    }

    public void UnreadFetched(int unreadCount)
    {
        lock (_sync)
        {
            _unreadCount = unreadCount;
            _progressCurrent = 0;
            _progressTotal = Math.Max(0, unreadCount);
            _progressText = unreadCount == 0
                ? "Keine ungelesenen E-Mails"
                : $"0 / {unreadCount} bearbeitet";
        }

        Update($"{unreadCount} ungelesene E-Mails gefunden");
    }

    public void FoldersFetched(int folderCount)
    {
        lock (_sync)
        {
            _folderCount = folderCount;
        }

        Update($"{folderCount} IMAP-Ordner gelesen");
    }

    public void ReportProgress(string activity)
        => Update(activity);

    public void SetProgress(int current, int total, string text)
    {
        AppStatusSnapshot snapshot;
        lock (_sync)
        {
            _progressTotal = Math.Max(0, total);
            _progressCurrent = _progressTotal == 0
                ? 0
                : Math.Clamp(current, 0, _progressTotal);
            _progressText = CleanStatusText(text);
            _lastUpdatedAt = DateTimeOffset.Now;
            snapshot = CreateSnapshotCore();
        }

        StatusChanged?.Invoke(this, snapshot);
    }

    public void ReportEmailProgress(EmailDto email, string action)
        => Update($"{action}: {FormatEmailContext(email)}");

    public void ProcessingEmail(EmailDto email)
    {
        lock (_sync)
        {
            _lastEmailSubject = CleanStatusText(email.Subject);
        }

        ReportEmailProgress(email, "Sortierung gestartet");
    }

    public void EmailMoved(EmailDto email, string targetFolder, bool existingFolder)
    {
        lock (_sync)
        {
            _processedThisCycle++;
            _totalProcessed++;
            _lastEmailSubject = CleanStatusText(email.Subject);
            _lastTargetFolder = CleanStatusText(targetFolder);
        }

        var folderStatus = existingFolder ? "bestehend" : "neu";
        ReportEmailProgress(email, $"Verschoben nach {targetFolder} ({folderStatus})");
    }

    public void CycleCompleted()
    {
        lock (_sync)
        {
            _lastCycleCompletedAt = DateTimeOffset.Now;
            if (_progressTotal > 0)
            {
                _progressCurrent = _progressTotal;
                _progressText = $"{_progressTotal} / {_progressTotal} abgeschlossen";
            }
        }

        Update("Warte auf den nächsten Lauf");
    }

    public void ReportError(string message, Exception? exception = null)
    {
        var fullMessage = CleanStatusText(exception is null ? message : $"{message}: {exception.Message}");
        lock (_sync)
        {
            _lastError = fullMessage;
        }

        Update(fullMessage);
    }

    public void DeveloperActionStarted(string action)
        => Update($"Entwicklertest gestartet: {action}");

    public void DeveloperActionCompleted(string action)
        => Update($"Entwicklertest abgeschlossen: {action}");

    public void SorterStateChanged(SorterRunState state)
    {
        var message = state switch
        {
            SorterRunState.Running => "Sortierung läuft",
            SorterRunState.Paused => "Sortierung pausiert",
            SorterRunState.Stopped => "Sortierung gestoppt",
            _ => "Sortierstatus geändert"
        };

        Update(message);
    }

    private static string FormatEmailContext(EmailDto email)
    {
        return $"{Shorten(email.From, 80)} | {ShortenSubject(email.Subject)}";
    }

    private static string ShortenSubject(string value)
    {
        var normalized = NormalizeText(value);
        return string.IsNullOrWhiteSpace(normalized)
            ? "(ohne Betreff)"
            : ShortenNormalized(normalized, 120);
    }

    private static string Shorten(string value, int maxLength)
    {
        var normalized = NormalizeText(value);
        return string.IsNullOrWhiteSpace(normalized)
            ? "(unbekannt)"
            : ShortenNormalized(normalized, maxLength);
    }

    private static string NormalizeText(string value)
    {
        return string.Join(
            ' ',
            value
                .Replace('\uFFFD', '?')
                .Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
    }

    private static string ShortenNormalized(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private void Update(string activity)
    {
        activity = CleanStatusText(activity);

        AppStatusSnapshot snapshot;
        lock (_sync)
        {
            _currentActivity = activity;
            _lastUpdatedAt = DateTimeOffset.Now;
            _activity.Insert(0, new ActivityLogEntry(_lastUpdatedAt, activity));
            if (_activity.Count > MaxEntries)
            {
                _activity.RemoveRange(MaxEntries, _activity.Count - MaxEntries);
            }

            snapshot = CreateSnapshotCore();
        }

        StatusChanged?.Invoke(this, snapshot);
    }

    private static string CleanStatusText(string value)
        => NormalizeText(value);

    private AppStatusSnapshot CreateSnapshot()
    {
        lock (_sync)
        {
            return CreateSnapshotCore();
        }
    }

    private AppStatusSnapshot CreateSnapshotCore()
    {
        return new AppStatusSnapshot(
            _currentActivity,
            _lastUpdatedAt,
            _lastCycleStartedAt,
            _lastCycleCompletedAt,
            _unreadCount,
            _folderCount,
            _processedThisCycle,
            _totalProcessed,
            _progressCurrent,
            _progressTotal,
            _progressText,
            _lastEmailSubject,
            _lastTargetFolder,
            _lastError,
            _activity.ToArray());
    }
}

public sealed record ActivityLogEntry(DateTimeOffset Timestamp, string Message);

public sealed record AppStatusSnapshot(
    string CurrentActivity,
    DateTimeOffset LastUpdatedAt,
    DateTimeOffset? LastCycleStartedAt,
    DateTimeOffset? LastCycleCompletedAt,
    int UnreadCount,
    int FolderCount,
    int ProcessedThisCycle,
    int TotalProcessed,
    int ProgressCurrent,
    int ProgressTotal,
    string ProgressText,
    string LastEmailSubject,
    string LastTargetFolder,
    string LastError,
    IReadOnlyList<ActivityLogEntry> Activity);
