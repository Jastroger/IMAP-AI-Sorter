namespace imap_ai_sorter.Options;

public sealed class ClassificationOverrideOptions
{
    public List<ClassificationOverrideRule> Rules { get; init; } = [];
}

public sealed class ClassificationOverrideRule
{
    public string? SenderContains { get; init; }

    public string? SenderDomain { get; init; }

    public string? SubjectContains { get; init; }

    public string TargetFolder { get; init; } = string.Empty;
}
