using System.Text.Json;
using imap_ai_sorter.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Services;

public sealed class LocalSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<ImapOptions> _imapOptions;
    private readonly IOptionsMonitor<AiOptions> _aiOptions;
    private readonly IOptionsMonitor<ClassificationOverrideOptions> _classificationOverrides;

    public LocalSettingsService(
        IHostEnvironment environment,
        IConfiguration configuration,
        IOptionsMonitor<ImapOptions> imapOptions,
        IOptionsMonitor<AiOptions> aiOptions,
        IOptionsMonitor<ClassificationOverrideOptions> classificationOverrides)
    {
        _environment = environment;
        _configuration = configuration;
        _imapOptions = imapOptions;
        _aiOptions = aiOptions;
        _classificationOverrides = classificationOverrides;
    }

    public string LocalSettingsPath => Path.Combine(_environment.ContentRootPath, "appsettings.Local.json");

    public LocalApplicationSettings Load()
    {
        return new LocalApplicationSettings
        {
            ImapSettings = _imapOptions.CurrentValue,
            AiSettings = _aiOptions.CurrentValue,
            ClassificationOverrides = _classificationOverrides.CurrentValue
        };
    }

    public void Save(LocalApplicationSettings settings)
    {
        var directory = Path.GetDirectoryName(LocalSettingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(LocalSettingsPath, json);
        if (_configuration is IConfigurationRoot configurationRoot)
        {
            configurationRoot.Reload();
        }
    }
}
