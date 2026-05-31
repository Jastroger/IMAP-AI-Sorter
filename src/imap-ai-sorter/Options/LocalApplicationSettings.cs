namespace imap_ai_sorter.Options;

public sealed class LocalApplicationSettings
{
    public ImapOptions ImapSettings { get; init; } = new();

    public AiOptions AiSettings { get; init; } = new();

    public ClassificationOverrideOptions ClassificationOverrides { get; init; } = new();
}
