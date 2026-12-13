using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Text.RegularExpressions;
using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using MailKit;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Services;

public sealed class AiClassificationService : IAiClassificationService
{
    private const string DefaultFolder = "INBOX";
    private static readonly Regex SenderDomainRegex = new(@"@(?<domain>[A-Z0-9.-]+\.[A-Z]{2,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string SystemPromptTemplate = """
Du bist ein präziser, automatisierter E-Mail-Sortierer.
Deine Aufgabe ist es, ausschließlich die unten gelisteten ungelesenen E-Mails basierend auf Absender, Betreff, Empfangsdatum und Textauszug in genau EINEN IMAP-Zielordner einzuordnen.
Die IDs gelten nur für diesen aktuellen Batch. Triff keine Aussage über E-Mails, die nicht in diesem Batch stehen.

Nutze bevorzugt einen der vorhandenen Ordner, wenn er inhaltlich passt.
Erstelle nur dann einen neuen kurzen deutschen Ordnernamen, wenn keiner der vorhandenen Ordner wirklich passt.
Alle Zielordner werden technisch unterhalb von INBOX/Posteingang verwendet. Gib deshalb den fachlichen Ordnernamen oder einen vorhandenen INBOX-Unterordner zurück, nicht einen Konto-Root-Ordner.
Wenn vorhandene Ordner fachlich redundant wirken, wähle den besten gemeinsamen Zielordner. Die App darf bestehende passende Ordner später unter INBOX verschieben.
Kategorisiere nicht allein nach dem technischen Absender. Eine E-Mail von einem Newsletter-System kann trotzdem eine Rechnung, ein privates Thema oder ein Projekt betreffen.
Newsletter/Werbung nur wählen, wenn der Inhalt tatsächlich primär Newsletter, Werbung oder allgemeine Benachrichtigung ist.

Wenn eine Rechnung, Quittung, Buchungsbestätigung, Beitragsrechnung, Softwarelizenz, Weiterbildung, Arbeitsmittel, Fachliteratur, Fahrtkosten, Bewirtung oder sonstige Ausgabe steuerrelevant wirkt, sortiere sie bevorzugt in einen Steuer-Ordner mit Jahreszahl.
Nutze dafür einen vorhandenen passenden Ordner wie "Steuer 2026", falls er existiert. Wenn keiner existiert, erstelle einen kurzen neuen Ordnernamen im Format "Steuer YYYY".
Die Jahreszahl nimmst du zuerst aus Rechnung/Betreff/Text. Wenn dort kein Jahr erkennbar ist, nutze das Empfangsjahr der E-Mail.
Nicht steuerrelevante Rechnungen dürfen weiterhin in einen normalen Rechnungs- oder passenden Anbieter-/Projektordner.

Antworte AUSSCHLIESSLICH als JSON in diesem Format:
{"classifications":[{"id":1,"folder":"Zielordner"}]}
Nutze pro ID genau einen Ordnernamen. Keine Begrüßung, keine Erklärungen, kein Markdown.
Neue Ordnernamen müssen kurz sein und dürfen keine Pfadtrennzeichen enthalten.

Vorhandene Ordner:
{AvailableFolders}

Ungelesene E-Mails in diesem Batch:
{Emails}
""";

    private readonly HttpClient _httpClient;
    private readonly IOptionsMonitor<AiOptions> _aiOptions;
    private readonly IOptionsMonitor<ClassificationOverrideOptions> _classificationOverrides;
    private readonly AppStatusService _statusService;
    private readonly ILogger<AiClassificationService> _logger;

    public AiClassificationService(
        HttpClient httpClient,
        IOptionsMonitor<AiOptions> aiOptions,
        IOptionsMonitor<ClassificationOverrideOptions> classificationOverrides,
        AppStatusService statusService,
        ILogger<AiClassificationService> logger)
    {
        _httpClient = httpClient;
        _aiOptions = aiOptions;
        _classificationOverrides = classificationOverrides;
        _statusService = statusService;
        _logger = logger;
    }

    public async Task<string> ClassifyEmailAsync(
        EmailDto email,
        IReadOnlyCollection<string> availableFolders,
        CancellationToken cancellationToken)
    {
        var results = await ClassifyEmailsAsync([email], availableFolders, cancellationToken);
        return results.TryGetValue(email.UniqueId, out var folder) ? folder : DefaultFolder;
    }

    public async Task<IReadOnlyDictionary<UniqueId, string>> ClassifyEmailsAsync(
        IReadOnlyList<EmailDto> emails,
        IReadOnlyCollection<string> availableFolders,
        CancellationToken cancellationToken)
    {
        var results = new Dictionary<UniqueId, string>();
        var aiEmails = new List<EmailDto>();

        foreach (var email in emails)
        {
            if (TryApplyOverride(email, availableFolders, out var overrideFolder))
            {
                _statusService.ReportEmailProgress(email, $"Korrekturregel greift -> {overrideFolder}");
                _logger.LogInformation("Classification override matched. Routing email to {TargetFolder}", overrideFolder);
                results[email.UniqueId] = overrideFolder;
            }
            else
            {
                aiEmails.Add(email);
            }
        }

        if (aiEmails.Count == 0)
        {
            return results;
        }

        try
        {
            var options = _aiOptions.CurrentValue;
            _statusService.ReportProgress($"KI klassifiziert {aiEmails.Count} E-Mail(s) im Batch");

            var prompt = SystemPromptTemplate
                .Replace("{AvailableFolders}", FormatAvailableFolders(availableFolders), StringComparison.Ordinal)
                .Replace("{Emails}", FormatEmails(aiEmails, options.MaxPromptBodySnippetCharacters), StringComparison.Ordinal);

            var payload = new
            {
                model = options.Model,
                input = new[]
                {
                    new { role = "system", content = prompt }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, options.EndpointUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

            _statusService.ReportProgress($"KI-Batch-Anfrage läuft ({options.Model}, {aiEmails.Count} E-Mail(s))");
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _statusService.ReportProgress($"KI-Batch-Anfrage fehlgeschlagen: {(int)response.StatusCode}");
                _logger.LogWarning("AI API request failed with status code {StatusCode}", response.StatusCode);
                AddDefaultResults(aiEmails, results);
                return results;
            }

            _statusService.ReportProgress("KI-Batch-Antwort wird gelesen");
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);
            var rawText = ExtractText(document.RootElement);

            if (!TryExtractBatchFolders(rawText, aiEmails.Count, out var batchFolders))
            {
                if (aiEmails.Count == 1)
                {
                    batchFolders[1] = rawText;
                }
                else
                {
                    _logger.LogWarning("AI returned invalid batch classification JSON, defaulting batch to {DefaultFolder}", DefaultFolder);
                    AddDefaultResults(aiEmails, results);
                    return results;
                }
            }

            for (var index = 0; index < aiEmails.Count; index++)
            {
                var email = aiEmails[index];
                var rawFolder = batchFolders.TryGetValue(index + 1, out var value) ? value : DefaultFolder;
                var folder = NormalizeFolderName(rawFolder, availableFolders);
                results[email.UniqueId] = folder;
                _statusService.ReportEmailProgress(email, $"KI-Zielordner: {folder}");
            }
        }
        catch (Exception ex)
        {
            _statusService.ReportProgress($"KI-Batch-Klassifizierung fehlgeschlagen, nutze {DefaultFolder}");
            _logger.LogWarning(ex, "AI batch classification failed, defaulting to {DefaultFolder}", DefaultFolder);
            AddDefaultResults(aiEmails, results);
        }

        return results;
    }

    private bool TryApplyOverride(EmailDto email, IReadOnlyCollection<string> availableFolders, out string targetFolder)
    {
        foreach (var rule in _classificationOverrides.CurrentValue.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.TargetFolder))
            {
                continue;
            }

            if (RuleMatches(rule, email))
            {
                targetFolder = NormalizeFolderName(rule.TargetFolder, availableFolders);
                return true;
            }
        }

        targetFolder = string.Empty;
        return false;
    }

    private static bool RuleMatches(ClassificationOverrideRule rule, EmailDto email)
    {
        var hasCriteria = false;

        if (!string.IsNullOrWhiteSpace(rule.SenderContains))
        {
            hasCriteria = true;
            if (!email.From.Contains(rule.SenderContains, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.SenderDomain))
        {
            hasCriteria = true;
            var senderDomain = ExtractSenderDomain(email.From);
            if (!string.Equals(senderDomain, rule.SenderDomain.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.SubjectContains))
        {
            hasCriteria = true;
            if (!email.Subject.Contains(rule.SubjectContains, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return hasCriteria;
    }

    private static string ExtractSenderDomain(string sender)
    {
        var match = SenderDomainRegex.Match(sender);
        return match.Success ? match.Groups["domain"].Value : string.Empty;
    }

    private static string FormatAvailableFolders(IReadOnlyCollection<string> availableFolders)
    {
        if (availableFolders.Count == 0)
        {
            return $"- {DefaultFolder}";
        }

        return string.Join(
            Environment.NewLine,
            availableFolders
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(folder => $"- {folder}"));
    }

    private static string FormatReceivedAt(EmailDto email)
    {
        return email.ReceivedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "unbekannt";
    }

    private static string FormatEmails(IReadOnlyList<EmailDto> emails, int maxBodySnippetCharacters)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < emails.Count; index++)
        {
            var email = emails[index];
            builder
                .AppendLine($"ID: {index + 1}")
                .AppendLine($"Absender: {email.From}")
                .AppendLine($"Betreff: {email.Subject}")
                .AppendLine($"Empfangen am: {FormatReceivedAt(email)}")
                .AppendLine($"Textauszug: {ShortenForPrompt(email.BodySnippet, maxBodySnippetCharacters)}")
                .AppendLine();
        }

        return builder.ToString();
    }

    private static void AddDefaultResults(IEnumerable<EmailDto> emails, IDictionary<UniqueId, string> results)
    {
        foreach (var email in emails)
        {
            results.TryAdd(email.UniqueId, DefaultFolder);
        }
    }

    private static string ExtractText(JsonElement root)
    {
        if (TryExtractResponsesText(root, out var responsesText))
        {
            return responsesText;
        }

        if (TryExtractChatCompletionText(root, out var chatCompletionText))
        {
            return chatCompletionText;
        }

        return string.Empty;
    }

    private static bool TryExtractBatchFolders(string rawText, int expectedCount, out Dictionary<int, string> folders)
    {
        folders = [];

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        var json = ExtractJsonObject(rawText);
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("classifications", out var classifications) ||
                classifications.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var item in classifications.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProperty) ||
                    !item.TryGetProperty("folder", out var folderProperty) ||
                    idProperty.ValueKind != JsonValueKind.Number ||
                    folderProperty.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = idProperty.GetInt32();
                if (id >= 1 && id <= expectedCount)
                {
                    folders[id] = folderProperty.GetString() ?? string.Empty;
                }
            }

            return folders.Count > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ExtractJsonObject(string rawText)
    {
        var text = rawText.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = text.IndexOf('\n');
            if (firstLineEnd >= 0)
            {
                text = text[(firstLineEnd + 1)..].Trim();
            }

            if (text.EndsWith("```", StringComparison.Ordinal))
            {
                text = text[..^3].Trim();
            }
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }

    private static bool TryExtractResponsesText(JsonElement root, out string text)
    {
        if (root.TryGetProperty("output_text", out var outputText) &&
            outputText.ValueKind == JsonValueKind.String)
        {
            text = outputText.GetString() ?? string.Empty;
            return true;
        }

        if (!root.TryGetProperty("output", out var output) ||
            output.ValueKind != JsonValueKind.Array)
        {
            text = string.Empty;
            return false;
        }

        foreach (var outputItem in output.EnumerateArray())
        {
            if (!outputItem.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var contentItem in content.EnumerateArray())
            {
                if (contentItem.TryGetProperty("text", out var textProperty) &&
                    textProperty.ValueKind == JsonValueKind.String)
                {
                    text = textProperty.GetString() ?? string.Empty;
                    return true;
                }
            }
        }

        text = string.Empty;
        return false;
    }

    private static bool TryExtractChatCompletionText(JsonElement root, out string text)
    {
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array)
        {
            text = string.Empty;
            return false;
        }

        foreach (var choice in choices.EnumerateArray())
        {
            if (choice.TryGetProperty("message", out var message) &&
                message.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                text = content.GetString() ?? string.Empty;
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    private static string NormalizeFolderName(string value, IReadOnlyCollection<string> availableFolders)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultFolder;
        }

        var candidate = CleanModelOutput(value);
        var exactExistingFolder = availableFolders.FirstOrDefault(folder =>
            string.Equals(folder, candidate, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(exactExistingFolder))
        {
            return exactExistingFolder;
        }

        var uniqueLeafMatch = TryFindUniqueLeafFolder(candidate, availableFolders);
        if (!string.IsNullOrWhiteSpace(uniqueLeafMatch))
        {
            return uniqueLeafMatch;
        }

        var uniqueComparableMatch = TryFindUniqueComparableFolder(candidate, availableFolders);
        if (!string.IsNullOrWhiteSpace(uniqueComparableMatch))
        {
            return uniqueComparableMatch;
        }

        return SanitizeNewFolderName(candidate);
    }

    private static string CleanModelOutput(string value)
    {
        var firstLine = value
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;

        var cleaned = firstLine.Trim().Trim('"', '\'', '`');
        foreach (var prefix in new[] { "NEW:", "NEU:", "ORDNER:", "FOLDER:" })
        {
            if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[prefix.Length..].Trim();
                break;
            }
        }

        return cleaned.Trim().Trim('"', '\'', '`');
    }

    private static string? TryFindUniqueLeafFolder(string candidate, IReadOnlyCollection<string> availableFolders)
    {
        var matches = availableFolders
            .Where(folder => string.Equals(GetLeafFolderName(folder), candidate, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();

        return matches.Length == 1 ? matches[0] : null;
    }

    private static string? TryFindUniqueComparableFolder(string candidate, IReadOnlyCollection<string> availableFolders)
    {
        var candidateKey = BuildComparableFolderKey(candidate);
        if (string.IsNullOrWhiteSpace(candidateKey))
        {
            return null;
        }

        var matches = availableFolders
            .Where(folder => string.Equals(BuildComparableFolderKey(folder), candidateKey, StringComparison.Ordinal))
            .Take(2)
            .ToArray();

        return matches.Length == 1 ? matches[0] : null;
    }

    private static string BuildComparableFolderKey(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return string.Empty;
        }

        var normalized = folderName.Normalize(NormalizationForm.FormD);
        var key = new StringBuilder(normalized.Length);

        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                key.Append(char.ToLowerInvariant(character));
            }
        }

        return key.ToString();
    }

    private static string GetLeafFolderName(string folderName)
    {
        var normalized = folderName.Replace('\\', '/');
        var slashIndex = normalized.LastIndexOf('/');
        if (slashIndex >= 0 && slashIndex < normalized.Length - 1)
        {
            return normalized[(slashIndex + 1)..];
        }

        var dotIndex = normalized.LastIndexOf('.');
        return dotIndex >= 0 && dotIndex < normalized.Length - 1
            ? normalized[(dotIndex + 1)..]
            : normalized;
    }

    private static string SanitizeNewFolderName(string candidate)
    {
        var sanitized = candidate
            .Replace('\\', ' ')
            .Replace('/', ' ')
            .Replace(':', ' ')
            .Replace('*', ' ')
            .Replace('?', ' ')
            .Replace('"', ' ')
            .Replace('<', ' ')
            .Replace('>', ' ')
            .Replace('|', ' ');

        sanitized = string.Join(' ', sanitized.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (sanitized.Length > 60)
        {
            sanitized = sanitized[..60].Trim();
        }

        return string.IsNullOrWhiteSpace(sanitized) ? DefaultFolder : sanitized;
    }

    private static string ShortenForPrompt(string value, int maxLength)
    {
        if (maxLength <= 0 || string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = string.Join(
            ' ',
            value.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }

}
