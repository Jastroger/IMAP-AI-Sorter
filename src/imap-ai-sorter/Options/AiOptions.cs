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
}
