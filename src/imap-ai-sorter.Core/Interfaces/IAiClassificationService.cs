using imap_ai_sorter.Models;
using MailKit;

namespace imap_ai_sorter.Interfaces;

public interface IAiClassificationService
{
    Task<string> ClassifyEmailAsync(
        EmailDto email,
        IReadOnlyCollection<string> availableFolders,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<UniqueId, string>> ClassifyEmailsAsync(
        IReadOnlyList<EmailDto> emails,
        IReadOnlyCollection<string> availableFolders,
        CancellationToken cancellationToken);
}
