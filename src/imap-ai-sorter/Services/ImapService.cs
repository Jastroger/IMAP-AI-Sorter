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
    private readonly ImapClient _client = new();
    private readonly SemaphoreSlim _clientLock = new(1, 1);
    private readonly ImapOptions _imapOptions;
    private readonly ILogger<ImapService> _logger;

    public ImapService(IOptions<ImapOptions> imapOptions, ILogger<ImapService> logger)
    {
        _imapOptions = imapOptions.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<EmailDto>> FetchUnreadEmailsAsync(CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
            var uids = await inbox.SearchAsync(SearchQuery.NotSeen, cancellationToken);

            var emails = new List<EmailDto>(uids.Count);
            foreach (var uid in uids)
            {
                MimeMessage message;
                try
                {
                    message = await inbox.GetMessageAsync(uid, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to fetch message {Uid}", uid);
                    continue;
                }

                var body = message.TextBody ?? string.Empty;
                var snippet = body.Length <= 500 ? body : body[..500];

                emails.Add(new EmailDto(
                    uid,
                    message.From.ToString(),
                    message.Subject ?? string.Empty,
                    snippet));
            }

            return emails;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch unread emails");
            await ReconnectAsync(cancellationToken);
            return [];
        }
        finally
        {
            _clientLock.Release();
        }
    }

    public async Task MoveEmailToFolderAsync(UniqueId uid, string targetFolderName, CancellationToken cancellationToken)
    {
        await _clientLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedAsync(cancellationToken);

            var inbox = _client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

            var destination = await GetOrCreateFolderAsync(targetFolderName, cancellationToken);
            await inbox.AddFlagsAsync(uid, MessageFlags.Seen, true, cancellationToken);
            await inbox.MoveToAsync(uid, destination, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move email {Uid} to folder {TargetFolder}", uid, targetFolderName);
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
        if (_client.IsConnected && _client.IsAuthenticated)
        {
            return;
        }

        if (_client.IsConnected)
        {
            await _client.DisconnectAsync(true, cancellationToken);
        }

        await _client.ConnectAsync(_imapOptions.Host, _imapOptions.Port, _imapOptions.UseSsl, cancellationToken);
        await _client.AuthenticateAsync(_imapOptions.Username, _imapOptions.Password, cancellationToken);

        _logger.LogInformation("Connected to IMAP server {Host}:{Port} as {Username}", _imapOptions.Host, _imapOptions.Port, _imapOptions.Username);
    }

    private async Task<IMailFolder> GetOrCreateFolderAsync(string folderName, CancellationToken cancellationToken)
    {
        var personalRoot = _client.PersonalNamespaces.FirstOrDefault() is { } personalNamespace
            ? _client.GetFolder(personalNamespace)
            : _client.Inbox.ParentFolder ?? _client.Inbox;

        try
        {
            return await personalRoot.GetSubfolderAsync(folderName, cancellationToken);
        }
        catch (FolderNotFoundException)
        {
            _logger.LogInformation("Creating missing IMAP folder {FolderName}", folderName);
            return await personalRoot.CreateAsync(folderName, true, cancellationToken)
                ?? throw new InvalidOperationException($"Failed to create IMAP folder '{folderName}'.");
        }
    }

    private async Task ReconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true, cancellationToken);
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
            }
        }
        finally
        {
            _client.Dispose();
            _clientLock.Dispose();
        }
    }
}
