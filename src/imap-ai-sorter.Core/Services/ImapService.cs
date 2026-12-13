using System.Text;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;
using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Services;

public sealed class ImapService : IImapService, IAsyncDisposable
{
    private const int BodySnippetLength = 500;

    private static readonly Encoding AsciiEncoding = CreateReplacementEncoding(Encoding.ASCII);
    private static readonly Encoding BigEndianUnicodeEncoding = CreateReplacementEncoding(Encoding.BigEndianUnicode);
    private static readonly Encoding Latin1Encoding = CreateReplacementEncoding(Encoding.Latin1);
    private static readonly Encoding UnicodeEncoding = CreateReplacementEncoding(Encoding.Unicode);
    private static readonly Encoding Utf8Encoding = CreateReplacementEncoding(Encoding.UTF8);
    private static readonly Encoding Utf32Encoding = CreateReplacementEncoding(Encoding.UTF32);

    private readonly ImapClient _client = new();
    private readonly SemaphoreSlim _clientLock = new(1, 1);
    private readonly IOptionsMonitor<ImapOptions> _imapOptions;
    private readonly AppStatusService _statusService;
    private readonly ILogger<ImapService> _logger;
    private string _connectedOptionsKey = string.Empty;

    static ImapService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ImapService(
        IOptionsMonitor<ImapOptions> imapOptions,
        AppStatusService statusService,
        ILogger<ImapService> logger)
    {
        _imapOptions = imapOptions;
        _statusService = statusService;
        _logger = logger;
    }

    public async Task<IReadOnlyList<string>> GetAvailableFolderNamesAsync(CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            _statusService.ReportProgress("IMAP-Ordner werden gelesen");
            var folderNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                _client.Inbox.FullName
            };

            var personalRoot = GetPersonalRoot();
            await CollectFolderNamesAsync(personalRoot, folderNames, cancellationToken);

            return folderNames.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch IMAP folders");
            await ReconnectAsync(cancellationToken);
            return ["INBOX"];
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task<IReadOnlyList<UniqueId>> SearchInboxIdsAsync(bool includeRead, CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            _statusService.ReportProgress("INBOX wird geöffnet");
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

            _statusService.ReportProgress(includeRead ? "Alle INBOX-E-Mails werden gesucht" : "Ungelesene E-Mails werden gesucht");
            var uids = await inbox.SearchAsync(includeRead ? SearchQuery.All : SearchQuery.NotSeen, cancellationToken);
            _statusService.ReportProgress($"{uids.Count} E-Mails für diesen Lauf gefunden");
            return uids.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to search inbox");
            await ReconnectAsync(cancellationToken);
            return [];
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task<EmailDto?> FetchEmailAsync(UniqueId uid, int position, int totalCount, CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

            _statusService.ReportProgress($"Ungelesene E-Mail {position}/{totalCount} wird geladen");
            var message = await inbox.GetMessageAsync(uid, cancellationToken);

            var email = new EmailDto(
                uid,
                ReadMimeField(uid, "from", () => message.From.ToString()),
                ReadMimeField(uid, "subject", () => message.Subject ?? string.Empty),
                ExtractBodySnippet(message, uid, cancellationToken),
                message.Date);

            _statusService.ReportEmailProgress(email, $"Ungelesene E-Mail {position}/{totalCount} geladen");
            return email;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch message {Uid}", uid);
            _statusService.ReportProgress($"Ungelesene E-Mail {position}/{totalCount} konnte nicht geladen werden");
            await ReconnectAsync(cancellationToken);
            return null;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task MoveEmailToFolderAsync(EmailDto email, string targetFolderName, CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            _statusService.ReportEmailProgress(email, "INBOX wird zum Verschieben geöffnet");
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

            _statusService.ReportEmailProgress(email, $"Zielordner wird vorbereitet: {targetFolderName}");
            var destination = await GetOrCreateFolderAsync(targetFolderName, cancellationToken);
            if (string.Equals(destination.FullName, inbox.FullName, StringComparison.OrdinalIgnoreCase))
            {
                _statusService.ReportEmailProgress(email, "Bleibt in INBOX und wird als gelesen markiert");
                await inbox.AddFlagsAsync(email.UniqueId, MessageFlags.Seen, true, cancellationToken);
                return;
            }

            _statusService.ReportEmailProgress(email, $"Wird nach {destination.FullName} verschoben");
            await inbox.AddFlagsAsync(email.UniqueId, MessageFlags.Seen, true, cancellationToken);
            await inbox.MoveToAsync(email.UniqueId, destination, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move email {Uid} to folder {TargetFolder}", email.UniqueId, targetFolderName);
            await ReconnectAsync(cancellationToken);
            throw;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task<int> MarkInboxEmailsUnreadAsync(CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            _statusService.ReportProgress("INBOX wird für Entwicklertest geöffnet");
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

            _statusService.ReportProgress("Alle INBOX-E-Mails werden gesucht");
            var uids = await inbox.SearchAsync(SearchQuery.All, cancellationToken);
            if (uids.Count == 0)
            {
                return 0;
            }

            _statusService.ReportProgress($"{uids.Count} INBOX-E-Mails werden als ungelesen markiert");
            await inbox.RemoveFlagsAsync(uids, MessageFlags.Seen, true, cancellationToken);
            _logger.LogInformation("Marked {Count} INBOX emails as unread", uids.Count);
            return uids.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to mark INBOX emails as unread");
            await ReconnectAsync(cancellationToken);
            throw;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        var options = _imapOptions.CurrentValue;
        var optionsKey = $"{options.Host}|{options.Port}|{options.UseSsl}|{options.Username}|{options.Password}";

        if (_client.IsConnected && _client.IsAuthenticated && string.Equals(_connectedOptionsKey, optionsKey, StringComparison.Ordinal))
        {
            return;
        }

        if (_client.IsConnected)
        {
            _statusService.ReportProgress("Bestehende IMAP-Verbindung wird getrennt");
            await _client.DisconnectAsync(true, cancellationToken);
        }

        _statusService.ReportProgress($"Verbinde mit IMAP {options.Host}:{options.Port}");
        await _client.ConnectAsync(options.Host, options.Port, options.UseSsl, cancellationToken);

        _statusService.ReportProgress("IMAP-Anmeldung läuft");
        await _client.AuthenticateAsync(options.Username, options.Password, cancellationToken);
        _connectedOptionsKey = optionsKey;

        _statusService.ReportProgress("IMAP verbunden");
        _logger.LogInformation("Connected to IMAP server {Host}:{Port} as {Username}", options.Host, options.Port, options.Username);
    }

    private async Task<IMailFolder> GetOrCreateFolderAsync(string folderName, CancellationToken cancellationToken)
    {
        var normalizedFolderName = NormalizeFolderName(folderName);
        if (IsInboxFolderName(normalizedFolderName))
        {
            return _client.Inbox;
        }

        var inboxTargetName = NormalizeInboxChildTargetName(normalizedFolderName);
        var existingFolder = await FindInboxFolderAsync(inboxTargetName, cancellationToken);
        if (existingFolder is not null)
        {
            return existingFolder;
        }

        var existingFolderOutsideInbox = await FindFolderOutsideInboxAsync(inboxTargetName, cancellationToken);
        if (existingFolderOutsideInbox is not null)
        {
            var movedFolder = await MoveExistingFolderBelowInboxAsync(existingFolderOutsideInbox, inboxTargetName, cancellationToken);
            if (movedFolder is not null)
            {
                return movedFolder;
            }
        }

        var newFolderName = SanitizeNewFolderName(inboxTargetName);

        try
        {
            return await _client.Inbox.GetSubfolderAsync(newFolderName, cancellationToken);
        }
        catch (FolderNotFoundException)
        {
            _logger.LogInformation("Creating missing IMAP folder INBOX/{FolderName}", newFolderName);
            _statusService.ReportProgress($"IMAP-Unterordner wird erstellt: INBOX/{newFolderName}");
            return await _client.Inbox.CreateAsync(newFolderName, true, cancellationToken)
                ?? throw new InvalidOperationException($"Failed to create IMAP folder '{newFolderName}'.");
        }
    }

    private IMailFolder GetPersonalRoot()
    {
        return _client.PersonalNamespaces.FirstOrDefault() is { } personalNamespace
            ? _client.GetFolder(personalNamespace)
            : _client.Inbox.ParentFolder ?? _client.Inbox;
    }

    private static async Task CollectFolderNamesAsync(
        IMailFolder folder,
        ISet<string> folderNames,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(folder.FullName) &&
            !folder.Attributes.HasFlag(FolderAttributes.NoSelect))
        {
            folderNames.Add(folder.FullName);
        }

        foreach (var subfolder in await folder.GetSubfoldersAsync(false, cancellationToken))
        {
            await CollectFolderNamesAsync(subfolder, folderNames, cancellationToken);
        }
    }

    private async Task<IMailFolder?> FindInboxFolderAsync(string folderName, CancellationToken cancellationToken)
    {
        if (IsInboxFolderName(folderName))
        {
            return _client.Inbox;
        }

        var targetCandidates = BuildInboxTargetCandidates(folderName).ToArray();
        return await FindInboxFolderAsync(_client.Inbox, targetCandidates, cancellationToken);
    }

    private static async Task<IMailFolder?> FindInboxFolderAsync(
        IMailFolder folder,
        IReadOnlyCollection<string> targetCandidates,
        CancellationToken cancellationToken)
    {
        if ((targetCandidates.Contains(NormalizeFolderPath(folder.FullName, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase) ||
             targetCandidates.Contains(NormalizeFolderPath(folder.Name, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase) ||
             targetCandidates.Contains(GetLeafFolderName(folder.FullName, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase)) &&
            !folder.Attributes.HasFlag(FolderAttributes.NoSelect))
        {
            return folder;
        }

        foreach (var subfolder in await folder.GetSubfoldersAsync(false, cancellationToken))
        {
            var match = await FindInboxFolderAsync(subfolder, targetCandidates, cancellationToken);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private async Task<IMailFolder?> FindFolderOutsideInboxAsync(string folderName, CancellationToken cancellationToken)
    {
        var targetCandidates = BuildInboxTargetCandidates(folderName).ToArray();
        return await FindFolderOutsideInboxAsync(GetPersonalRoot(), targetCandidates, cancellationToken);
    }

    private async Task<IMailFolder?> FindFolderOutsideInboxAsync(
        IMailFolder folder,
        IReadOnlyCollection<string> targetCandidates,
        CancellationToken cancellationToken)
    {
        if (!IsFolderUnderInbox(folder) &&
            FolderMatches(folder, targetCandidates) &&
            !folder.Attributes.HasFlag(FolderAttributes.NoSelect))
        {
            return folder;
        }

        foreach (var subfolder in await folder.GetSubfoldersAsync(false, cancellationToken))
        {
            var match = await FindFolderOutsideInboxAsync(subfolder, targetCandidates, cancellationToken);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private async Task<IMailFolder?> MoveExistingFolderBelowInboxAsync(
        IMailFolder folder,
        string targetName,
        CancellationToken cancellationToken)
    {
        var newFolderName = SanitizeNewFolderName(targetName);

        try
        {
            _logger.LogInformation("Moving existing IMAP folder {FolderName} below INBOX as {TargetName}", folder.FullName, newFolderName);
            _statusService.ReportProgress($"Ordner wird unter INBOX verschoben: {folder.FullName} -> INBOX/{newFolderName}");
            await folder.RenameAsync(_client.Inbox, newFolderName, cancellationToken);
            return await _client.Inbox.GetSubfolderAsync(newFolderName, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to move existing IMAP folder {FolderName} below INBOX", folder.FullName);
            _statusService.ReportProgress($"Bestehender Ordner konnte nicht unter INBOX verschoben werden: {folder.FullName}");
            return null;
        }
    }

    private bool IsFolderUnderInbox(IMailFolder folder)
    {
        var folderPath = NormalizeFolderPath(folder.FullName, folder.DirectorySeparator);
        var inboxPath = NormalizeInboxPath(_client.Inbox.FullName);
        return string.Equals(folderPath, inboxPath, StringComparison.OrdinalIgnoreCase) ||
               folderPath.StartsWith($"{inboxPath}/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool FolderMatches(IMailFolder folder, IReadOnlyCollection<string> targetCandidates)
    {
        return targetCandidates.Contains(NormalizeFolderPath(folder.FullName, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase) ||
               targetCandidates.Contains(NormalizeFolderPath(folder.Name, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase) ||
               targetCandidates.Contains(GetLeafFolderName(folder.FullName, folder.DirectorySeparator), StringComparer.OrdinalIgnoreCase);
    }

    private bool IsInboxFolderName(string folderName)
    {
        var normalized = NormalizeInboxPath(folderName);
        return string.Equals(normalized, NormalizeInboxPath(_client.Inbox.FullName), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalized, NormalizeInboxPath(_client.Inbox.Name), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalized, "INBOX", StringComparison.OrdinalIgnoreCase);
    }

    private string NormalizeInboxChildTargetName(string folderName)
    {
        var normalized = NormalizeInboxPath(folderName);
        foreach (var inboxName in new[]
                 {
                     NormalizeInboxPath(_client.Inbox.FullName),
                     NormalizeInboxPath(_client.Inbox.Name),
                     "INBOX"
                 })
        {
            if (string.Equals(normalized, inboxName, StringComparison.OrdinalIgnoreCase))
            {
                return "INBOX";
            }

            var prefix = $"{inboxName}/";
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return normalized[prefix.Length..];
            }
        }

        return normalized;
    }

    private IEnumerable<string> BuildInboxTargetCandidates(string folderName)
    {
        var childTarget = NormalizeInboxChildTargetName(folderName);
        var leafTarget = GetLeafFolderName(childTarget, _client.Inbox.DirectorySeparator);
        var inboxFullName = NormalizeInboxPath(_client.Inbox.FullName);
        var inboxName = NormalizeInboxPath(_client.Inbox.Name);

        yield return childTarget;
        yield return leafTarget;
        yield return $"{inboxFullName}/{childTarget}";
        yield return $"{inboxName}/{childTarget}";
        yield return $"{inboxFullName}/{leafTarget}";
        yield return $"{inboxName}/{leafTarget}";
    }

    private string NormalizeInboxPath(string folderName)
        => NormalizeFolderPath(folderName, _client.Inbox.DirectorySeparator);

    private static string NormalizeFolderName(string folderName)
    {
        return string.IsNullOrWhiteSpace(folderName)
            ? "INBOX"
            : folderName.Trim().Trim('"', '\'', '`');
    }

    private static string NormalizeFolderPath(string folderName, char directorySeparator)
    {
        var normalized = NormalizeFolderName(folderName)
            .Replace('\\', '/');

        if (directorySeparator != '\0')
        {
            normalized = normalized.Replace(directorySeparator, '/');
        }

        return normalized;
    }

    private static string GetLeafFolderName(string folderName, char directorySeparator)
    {
        var normalized = NormalizeFolderPath(folderName, directorySeparator);
        var slashIndex = normalized.LastIndexOf('/');
        return slashIndex >= 0 && slashIndex < normalized.Length - 1
            ? normalized[(slashIndex + 1)..]
            : normalized;
    }

    private static string SanitizeNewFolderName(string folderName)
    {
        var sanitized = folderName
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
        return string.IsNullOrWhiteSpace(sanitized) ? "INBOX" : sanitized;
    }

    private string ExtractBodySnippet(MimeMessage message, UniqueId uid, CancellationToken cancellationToken)
    {
        try
        {
            var textParts = GetTextParts(message)
                .OrderBy(part => part.IsPlain ? 0 : part.IsHtml ? 1 : 2)
                .ToList();

            foreach (var textPart in textParts)
            {
                var text = DecodeTextPart(textPart, uid, cancellationToken);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return CreateSnippet(text);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract body snippet for message {Uid}", uid);
        }

        return string.Empty;
    }

    private static IEnumerable<TextPart> GetTextParts(MimeMessage message)
    {
        if (message.Body is TextPart rootTextPart)
        {
            yield return rootTextPart;
        }

        foreach (var textPart in message.BodyParts.OfType<TextPart>())
        {
            if (!ReferenceEquals(textPart, message.Body))
            {
                yield return textPart;
            }
        }
    }

    private string DecodeTextPart(TextPart textPart, UniqueId uid, CancellationToken cancellationToken)
    {
        if (textPart.Content is null)
        {
            return string.Empty;
        }

        try
        {
            using var decodedContent = new MemoryStream();
            textPart.Content.DecodeTo(decodedContent, cancellationToken);

            var bytes = decodedContent.ToArray();
            if (bytes.Length == 0)
            {
                return string.Empty;
            }

            var charset = textPart.ContentType.Charset;
            var encoding = GetReplacementEncoding(charset);
            var text = encoding.GetString(bytes);

            if (text.Contains('\uFFFD', StringComparison.Ordinal) &&
                (string.IsNullOrWhiteSpace(charset) || string.Equals(encoding.WebName, Encoding.UTF8.WebName, StringComparison.OrdinalIgnoreCase)))
            {
                return Latin1Encoding.GetString(bytes);
            }

            return text;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to decode MIME text part for message {Uid}", uid);
            return string.Empty;
        }
    }

    private string ReadMimeField(UniqueId uid, string fieldName, Func<string?> read)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read MIME {FieldName} field for message {Uid}", fieldName, uid);
            return string.Empty;
        }
    }

    private static Encoding GetReplacementEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Utf8Encoding;
        }

        return charset.Trim().ToLowerInvariant().Replace('_', '-') switch
        {
            "ascii" or "us-ascii" => AsciiEncoding,
            "utf-8" or "utf8" => Utf8Encoding,
            "utf-16" or "utf-16le" or "unicode" => UnicodeEncoding,
            "utf-16be" => BigEndianUnicodeEncoding,
            "utf-32" or "utf-32le" => Utf32Encoding,
            "iso-8859-1" or "latin1" or "latin-1" or "windows-1252" => Latin1Encoding,
            _ => Latin1Encoding
        };
    }

    private static Encoding CreateReplacementEncoding(Encoding encoding)
    {
        var replacementEncoding = (Encoding)encoding.Clone();
        replacementEncoding.EncoderFallback = EncoderFallback.ReplacementFallback;
        replacementEncoding.DecoderFallback = DecoderFallback.ReplacementFallback;
        return replacementEncoding;
    }

    private static string CreateSnippet(string body)
    {
        var normalizedBody = string.Join(
            ' ',
            body.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

        return normalizedBody.Length <= BodySnippetLength
            ? normalizedBody
            : normalizedBody[..BodySnippetLength];
    }

    private async Task ReconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true, cancellationToken);
                _connectedOptionsKey = string.Empty;
            }

            await EnsureConnectedAsync(cancellationToken);
        }
        catch (Exception reconnectEx)
        {
            _logger.LogWarning(reconnectEx, "Reconnection attempt failed");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true);
                _connectedOptionsKey = string.Empty;
            }
        }
        finally
        {
            _client.Dispose();
            _clientLock.Dispose();
        }
    }
}
