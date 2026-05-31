using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Services;

public sealed class AiClassificationService : IAiClassificationService
{
    private const string DefaultCategory = "SONSTIGES";

    private const string SystemPromptTemplate = """
Du bist ein präziser, automatisierter E-Mail-Klassifikator. 
Deine Aufgabe ist es, eingehende E-Mails basierend auf Absender, Betreff und einem Textauszug in EINE der vorgegebenen Kategorien einzuordnen.

Du darfst als Antwort AUSSCHLIESSLICH den exakten Namen der Kategorie ausgeben. Keine Begrüßung, keine Erklärungen, keine Satzzeichen.

Hier sind die erlaubten Kategorien:
- RECHNUNGEN: Rechnungen, Quittungen, Bestellbestätigungen, Zahlungsaufforderungen.
- NEWSLETTER: Werbung, allgemeine Rundschreiben, Social-Media-Benachrichtigungen.
- BOOT: Alles rund um Boote, Bayliner, Z-Antriebe, Liegeplätze, Bootsführerscheine (SBF, Bodenseeschifferpatent) oder Maritimes.
- AUTO: Themen rund um Werkstatt, Leasing, Reparaturen oder Ersatzteile (z.B. Ford, Nissan).
- HAUS_GARTEN: Handwerker, Baumaterial, Balkonumbau, Photovoltaik, Stromanbieter oder kommunale Themen (z.B. B31n).
- IT_DEV: GitHub-Benachrichtigungen, Server-Alerts (Debian, Nginx, Let's Encrypt), C#-Entwicklung oder Domain-Hosting.
- FAMILIE_PRIVAT: Private Konversationen, Schul-Infos (Sommertalschule), Urlaubsplanungen.
- SONSTIGES: Alles, was sich nicht eindeutig zuordnen lässt.

Hier sind die Daten der E-Mail:
Absender: {Sender}
Betreff: {Subject}
Textauszug: {BodySnippet}
""";

    private readonly HttpClient _httpClient;
    private readonly AiOptions _aiOptions;
    private readonly HashSet<string> _validCategories;
    private readonly ILogger<AiClassificationService> _logger;

    public AiClassificationService(
        HttpClient httpClient,
        IOptions<AiOptions> aiOptions,
        IOptions<FolderMappingOptions> folderMappings,
        ILogger<AiClassificationService> logger)
    {
        _httpClient = httpClient;
        _aiOptions = aiOptions.Value;
        _logger = logger;
        _validCategories = folderMappings.Value.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string> ClassifyEmailAsync(EmailDto email, CancellationToken cancellationToken)
    {
        try
        {
            var prompt = SystemPromptTemplate
                .Replace("{Sender}", email.From, StringComparison.Ordinal)
                .Replace("{Subject}", email.Subject, StringComparison.Ordinal)
                .Replace("{BodySnippet}", email.BodySnippet, StringComparison.Ordinal);

            var payload = new
            {
                model = _aiOptions.Model,
                messages = new[]
                {
                    new { role = "system", content = prompt }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, _aiOptions.EndpointUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _aiOptions.ApiKey);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AI API request failed with status code {StatusCode}", response.StatusCode);
                return DefaultCategory;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);
            var rawCategory = document.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;

            var normalized = Normalize(rawCategory);
            if (_validCategories.Contains(normalized))
            {
                _logger.LogInformation("AI classified email as {Category}", normalized);
                return normalized;
            }

            _logger.LogWarning("AI returned invalid category '{Category}', defaulting to {DefaultCategory}", normalized, DefaultCategory);
            return DefaultCategory;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI classification failed, defaulting to {DefaultCategory}", DefaultCategory);
            return DefaultCategory;
        }
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultCategory;
        }

        var compact = new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
        return compact.ToUpperInvariant();
    }
}
