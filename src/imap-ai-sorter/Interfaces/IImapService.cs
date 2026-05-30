using MailKit;
using imap_ai_sorter.Models;

namespace imap_ai_sorter.Interfaces;

public interface IImapService
{
    Task<IReadOnlyList<EmailDto>> FetchUnreadEmailsAsync(CancellationToken cancellationToken);

    Task MoveEmailToFolderAsync(UniqueId uid, string targetFolderName, CancellationToken cancellationToken);
}
