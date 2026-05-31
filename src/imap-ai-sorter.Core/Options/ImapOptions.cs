using System.ComponentModel.DataAnnotations;

namespace imap_ai_sorter.Options;

public sealed class ImapOptions
{
    [Required]
    public string Host { get; init; } = string.Empty;

    [Range(1, 65535)]
    public int Port { get; init; } = 993;

    public bool UseSsl { get; init; } = true;

    [Required]
    public string Username { get; init; } = string.Empty;

    [Required]
    public string Password { get; init; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int PollIntervalSeconds { get; init; } = 300;
}
