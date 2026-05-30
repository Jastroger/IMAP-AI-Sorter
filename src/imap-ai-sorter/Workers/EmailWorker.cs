using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Options;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Workers;

public sealed class EmailWorker : BackgroundService
{
    private readonly IImapService _imapService;
    private readonly IAiClassificationService _aiClassificationService;
    private readonly FolderMappingOptions _folderMappings;
    private readonly ImapOptions _imapOptions;
    private readonly ILogger<EmailWorker> _logger;

    public EmailWorker(
        IImapService imapService,
        IAiClassificationService aiClassificationService,
        IOptions<FolderMappingOptions> folderMappings,
        IOptions<ImapOptions> imapOptions,
        ILogger<EmailWorker> logger)
    {
        _imapService = imapService;
        _aiClassificationService = aiClassificationService;
        _folderMappings = folderMappings.Value;
        _imapOptions = imapOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_imapOptions.PollIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Processing cycle failed");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProcessCycleAsync(CancellationToken cancellationToken)
    {
        var unreadEmails = await _imapService.FetchUnreadEmailsAsync(cancellationToken);
        _logger.LogInformation("Fetched {UnreadCount} unread emails", unreadEmails.Count);

        foreach (var email in unreadEmails)
        {
            try
            {
                _logger.LogInformation(
                    "Processing email {UniqueId} from {From} with subject {Subject}",
                    email.UniqueId,
                    email.From,
                    email.Subject);

                var category = await _aiClassificationService.ClassifyEmailAsync(email, cancellationToken);
                var targetFolder = ResolveTargetFolder(category);

                await _imapService.MoveEmailToFolderAsync(email.UniqueId, targetFolder, cancellationToken);

                _logger.LogInformation(
                    "Moved email {UniqueId} to folder {TargetFolder} (category {Category})",
                    email.UniqueId,
                    targetFolder,
                    category);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed processing email {UniqueId}", email.UniqueId);
            }
        }
    }

    private string ResolveTargetFolder(string category)
    {
        if (_folderMappings.TryGetValue(category, out var folderName))
        {
            return folderName;
        }

        if (_folderMappings.TryGetValue("SONSTIGES", out var fallbackFolder))
        {
            return fallbackFolder;
        }

        return "INBOX";
    }
}
