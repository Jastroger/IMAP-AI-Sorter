using MailKit;
using imap_ai_sorter.Models;

namespace imap_ai_sorter.Interfaces;

public interface IImapService
{
    Task<IReadOnlyList<string>> GetAvailableFolderNamesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<UniqueId>> SearchInboxIdsAsync(bool includeRead, CancellationToken cancellationToken);

    Task<EmailDto?> FetchEmailAsync(UniqueId uid, int position, int totalCount, CancellationToken cancellationToken);

    Task MoveEmailToFolderAsync(EmailDto email, string targetFolderName, CancellationToken cancellationToken);

    Task<int> MarkInboxEmailsUnreadAsync(CancellationToken cancellationToken);
}
