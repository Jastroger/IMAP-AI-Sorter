using System.Threading.Channels;
using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;
using MailKit;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Workers;

public sealed class EmailWorker : BackgroundService
{
    private readonly IImapService _imapService;
    private readonly IAiClassificationService _aiClassificationService;
    private readonly IOptionsMonitor<ImapOptions> _imapOptions;
    private readonly IOptionsMonitor<AiOptions> _aiOptions;
    private readonly AppStatusService _statusService;
    private readonly SorterControlService _controlService;
    private readonly ILogger<EmailWorker> _logger;

    public EmailWorker(
        IImapService imapService,
        IAiClassificationService aiClassificationService,
        IOptionsMonitor<ImapOptions> imapOptions,
        IOptionsMonitor<AiOptions> aiOptions,
        AppStatusService statusService,
        SorterControlService controlService,
        ILogger<EmailWorker> logger)
    {
        _imapService = imapService;
        _aiClassificationService = aiClassificationService;
        _imapOptions = imapOptions;
        _aiOptions = aiOptions;
        _statusService = statusService;
        _controlService = controlService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _statusService.WorkerStarted();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _controlService.WaitUntilRunningAsync(stoppingToken);
                var cycleCompleted = await ProcessCycleAsync(stoppingToken);
                if (cycleCompleted)
                {
                    _statusService.CycleCompleted();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Processing cycle failed");
                _statusService.ReportError("Verarbeitungslauf fehlgeschlagen", ex);
            }

            try
            {
                if (!_controlService.IsRunning)
                {
                    continue;
                }

                var delay = TimeSpan.FromSeconds(Math.Max(1, _imapOptions.CurrentValue.PollIntervalSeconds));
                await _controlService.WaitForDelayOrSignalAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _statusService.WorkerStopped();
    }

    private async Task<bool> ProcessCycleAsync(CancellationToken cancellationToken)
    {
        _statusService.CycleStarted();

        if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
        {
            return false;
        }

        var includeRead = _controlService.TakeResortRequest();
        var messageIds = await _imapService.SearchInboxIdsAsync(includeRead, cancellationToken);
        _logger.LogInformation("Found {UnreadCount} messages for sorting", messageIds.Count);
        if (!includeRead) _statusService.UnreadFetched(messageIds.Count);

        if (messageIds.Count == 0)
        {
            return true;
        }

        if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
        {
            return false;
        }

        var availableFolders = await _imapService.GetAvailableFolderNamesAsync(cancellationToken);
        _logger.LogInformation("Fetched {FolderCount} available folders", availableFolders.Count);
        _statusService.FoldersFetched(availableFolders.Count);

        var options = _aiOptions.CurrentValue;
        var batchSize = Math.Clamp(options.ClassificationBatchSize, 1, 50);
        var maxClassificationBatches = Math.Clamp(options.MaxConcurrentClassificationBatches, 1, 8);
        _statusService.ReportProgress($"Pipeline gestartet: Batchgröße {batchSize}, {maxClassificationBatches} KI-Batch(es) parallel");

        var folderRegistry = new FolderRegistry(availableFolders);
        var progress = new CycleProgress(messageIds.Count, _statusService);
        var classifiedChannel = Channel.CreateUnbounded<ClassifiedEmailBatch>(new UnboundedChannelOptions
        {
            SingleWriter = false,
            SingleReader = true,
        });
        using var classificationSlots = new SemaphoreSlim(maxClassificationBatches, maxClassificationBatches);
        var classificationTasks = new List<Task>();
        var moveTask = MoveClassifiedBatchesAsync(classifiedChannel.Reader, folderRegistry, progress, cancellationToken);

        try
        {
            await FetchAndQueueEmailBatchesAsync(
                messageIds,
                batchSize,
                folderRegistry,
                classifiedChannel.Writer,
                classificationSlots,
                classificationTasks,
                progress,
                cancellationToken);

            await Task.WhenAll(classificationTasks);
            classifiedChannel.Writer.TryComplete();
            await moveTask;
        }
        catch (Exception ex)
        {
            classifiedChannel.Writer.TryComplete(ex);
            throw;
        }

        _statusService.SetProgress(progress.CompletedCount, messageIds.Count, $"{progress.CompletedCount} / {messageIds.Count} bearbeitet");
        return !_controlService.IsStopped;
    }

    private async Task FetchAndQueueEmailBatchesAsync(
        IReadOnlyList<UniqueId> messageIds,
        int batchSize,
        FolderRegistry folderRegistry,
        ChannelWriter<ClassifiedEmailBatch> classifiedWriter,
        SemaphoreSlim classificationSlots,
        ICollection<Task> classificationTasks,
        CycleProgress progress,
        CancellationToken cancellationToken)
    {
        var pendingEmails = new List<EmailDto>(batchSize);
        var batchNumber = 1;

        for (var index = 0; index < messageIds.Count; index++)
        {
            if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
            {
                return;
            }

            var uid = messageIds[index];
            var position = index + 1;
            _statusService.SetProgress(progress.CompletedCount, messageIds.Count, $"E-Mail {position} / {messageIds.Count} wird geladen");

            var email = await _imapService.FetchEmailAsync(uid, position, messageIds.Count, cancellationToken);
            if (email is null)
            {
                progress.CompleteOne("E-Mail konnte nicht geladen werden");
                continue;
            }

            pendingEmails.Add(email);
            if (pendingEmails.Count >= batchSize)
            {
                if (!await QueueEmailBatchForClassificationAsync(
                        batchNumber++,
                        pendingEmails,
                        folderRegistry,
                        classifiedWriter,
                        classificationSlots,
                        classificationTasks,
                        cancellationToken))
                {
                    return;
                }

                pendingEmails.Clear();
            }
        }

        if (pendingEmails.Count > 0 &&
            await _controlService.WaitForCycleContinuationAsync(cancellationToken))
        {
            await QueueEmailBatchForClassificationAsync(
                batchNumber,
                pendingEmails,
                folderRegistry,
                classifiedWriter,
                classificationSlots,
                classificationTasks,
                cancellationToken);
        }
    }

    private async Task<bool> QueueEmailBatchForClassificationAsync(
        int batchNumber,
        IReadOnlyList<EmailDto> emails,
        FolderRegistry folderRegistry,
        ChannelWriter<ClassifiedEmailBatch> writer,
        SemaphoreSlim classificationSlots,
        ICollection<Task> classificationTasks,
        CancellationToken cancellationToken)
    {
        var batchEmails = emails.ToArray();
        var batch = new EmailBatch(batchNumber, batchEmails);
        _statusService.ReportProgress($"KI-Batch {batch.Number} startet sofort ({batchEmails.Length} ungelesene E-Mail(s))");

        if (!await WaitForClassificationSlotAsync(classificationSlots, cancellationToken))
        {
            return false;
        }

        classificationTasks.Add(ClassifyEmailBatchAsync(batch, folderRegistry, writer, classificationSlots, cancellationToken));
        return true;
    }

    private async Task ClassifyEmailBatchAsync(
        EmailBatch batch,
        FolderRegistry folderRegistry,
        ChannelWriter<ClassifiedEmailBatch> writer,
        SemaphoreSlim classificationSlots,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
            {
                return;
            }

            foreach (var email in batch.Emails)
            {
                _statusService.ProcessingEmail(email);
                _logger.LogInformation(
                    "Processing unread email {UniqueId} from {From} with subject {Subject}",
                    email.UniqueId,
                    email.From,
                    email.Subject);
            }

            _statusService.ReportProgress($"KI klassifiziert Batch {batch.Number} ({batch.Emails.Count} ungelesene E-Mail(s))");
            var folderSnapshot = folderRegistry.Snapshot();
            var targetFolders = await _aiClassificationService.ClassifyEmailsAsync(batch.Emails, folderSnapshot, cancellationToken);

            if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
            {
                return;
            }

            await writer.WriteAsync(new ClassifiedEmailBatch(batch.Number, batch.Emails, targetFolders), cancellationToken);
        }
        finally
        {
            classificationSlots.Release();
        }
    }

    private async Task<bool> WaitForClassificationSlotAsync(
        SemaphoreSlim classificationSlots,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
            {
                return false;
            }

            if (await classificationSlots.WaitAsync(TimeSpan.FromMilliseconds(100), cancellationToken))
            {
                return true;
            }
        }
    }

    private async Task MoveClassifiedBatchesAsync(
        ChannelReader<ClassifiedEmailBatch> reader,
        FolderRegistry folderRegistry,
        CycleProgress progress,
        CancellationToken cancellationToken)
    {
        await foreach (var batch in reader.ReadAllAsync(cancellationToken))
        {
            _statusService.ReportProgress($"Batch {batch.Number} wird verschoben");

            foreach (var email in batch.Emails)
            {
                if (!await _controlService.WaitForCycleContinuationAsync(cancellationToken))
                {
                    return;
                }

                try
                {
                    var targetFolder = batch.TargetFolders.TryGetValue(email.UniqueId, out var folder)
                        ? folder
                        : "INBOX";
                    var knownFolder = folderRegistry.Contains(targetFolder);

                    _statusService.ReportEmailProgress(email, $"Wird nach {targetFolder} verschoben");
                    await _imapService.MoveEmailToFolderAsync(email, targetFolder, cancellationToken);

                    if (!knownFolder)
                    {
                        folderRegistry.Add(targetFolder);
                    }

                    _logger.LogInformation(
                        "Moved email {UniqueId} to folder {TargetFolder} ({FolderStatus})",
                        email.UniqueId,
                        targetFolder,
                        knownFolder ? "existing" : "new");
                    _statusService.EmailMoved(email, targetFolder, knownFolder);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed processing email {UniqueId}", email.UniqueId);
                    _statusService.ReportEmailProgress(email, "Verarbeitung fehlgeschlagen");
                    _statusService.ReportError("E-Mail konnte nicht verarbeitet werden", ex);
                }
                finally
                {
                    progress.CompleteOne("bearbeitet");
                }
            }
        }
    }

    private sealed class CycleProgress
    {
        private readonly AppStatusService _statusService;
        private int _completedCount;

        public CycleProgress(int totalCount, AppStatusService statusService)
        {
            TotalCount = totalCount;
            _statusService = statusService;
        }

        public int TotalCount { get; }

        public int CompletedCount => Volatile.Read(ref _completedCount);

        public int CompleteOne(string text)
        {
            var completed = Interlocked.Increment(ref _completedCount);
            var progressText = string.IsNullOrWhiteSpace(text)
                ? $"{completed} / {TotalCount} bearbeitet"
                : $"{completed} / {TotalCount} bearbeitet - {text}";
            _statusService.SetProgress(completed, TotalCount, progressText);
            return completed;
        }
    }

    private sealed class FolderRegistry
    {
        private readonly object _sync = new();
        private readonly List<string> _folders;

        public FolderRegistry(IEnumerable<string> folders)
        {
            _folders = folders
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_sync)
            {
                return _folders.ToArray();
            }
        }

        public bool Contains(string folder)
        {
            lock (_sync)
            {
                return _folders.Any(existingFolder => string.Equals(existingFolder, folder, StringComparison.OrdinalIgnoreCase));
            }
        }

        public void Add(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            lock (_sync)
            {
                if (!_folders.Any(existingFolder => string.Equals(existingFolder, folder, StringComparison.OrdinalIgnoreCase)))
                {
                    _folders.Add(folder);
                }
            }
        }
    }

    private sealed record EmailBatch(int Number, IReadOnlyList<EmailDto> Emails);

    private sealed record ClassifiedEmailBatch(
        int Number,
        IReadOnlyList<EmailDto> Emails,
        IReadOnlyDictionary<UniqueId, string> TargetFolders);
}
