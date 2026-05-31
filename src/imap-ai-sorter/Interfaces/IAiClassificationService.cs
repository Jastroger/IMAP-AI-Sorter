using imap_ai_sorter.Models;

namespace imap_ai_sorter.Interfaces;

public interface IAiClassificationService
{
    Task<string> ClassifyEmailAsync(EmailDto email, CancellationToken cancellationToken);
}
