using System.ComponentModel.DataAnnotations;

namespace imap_ai_sorter.Options;

public sealed class AiOptions
{
    [Required]
    public string EndpointUrl { get; init; } = string.Empty;

    [Required]
    public string ApiKey { get; init; } = string.Empty;

    [Required]
    public string Model { get; init; } = string.Empty;

    [Range(1, 50)]
    public int ClassificationBatchSize { get; init; } = 10;

    [Range(1, 8)]
    public int MaxConcurrentClassificationBatches { get; init; } = 2;

    [Range(0, 2000)]
    public int MaxPromptBodySnippetCharacters { get; init; } = 300;
}
