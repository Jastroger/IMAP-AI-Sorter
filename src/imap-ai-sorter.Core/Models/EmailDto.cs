using MailKit;

namespace imap_ai_sorter.Models;

public sealed record EmailDto(
    UniqueId UniqueId,
    string From,
    string Subject,
    string BodySnippet,
    DateTimeOffset? ReceivedAt = null);
