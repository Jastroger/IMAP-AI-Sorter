using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Tests.Services;

public sealed class AiClassificationServiceTests
{
    private static readonly string[] AvailableFolders =
    [
        "INBOX",
        "Rechnungen",
        "Newsletter",
        "IT & Entwicklung",
        "Privat/Familie"
    ];

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsExistingFolder_WhenResponseContainsWhitespace()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"  IT & Entwicklung\\n\"}]}]}", Encoding.UTF8, "application/json")
            });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(
            new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body", new DateTimeOffset(2026, 5, 31, 10, 30, 0, TimeSpan.Zero)),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("IT & Entwicklung", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsSanitizedNewFolder_WhenResponseDoesNotMatchExistingFolder()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"NEU: Boot / Liegeplatz\"}]}]}", Encoding.UTF8, "application/json")
            });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(
            new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body", new DateTimeOffset(2026, 5, 31, 10, 30, 0, TimeSpan.Zero)),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("Boot Liegeplatz", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsComparableExistingFolder_WhenResponseUsesDifferentSeparators()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"IT Entwicklung\"}]}]}", Encoding.UTF8, "application/json")
            });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(
            new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body", new DateTimeOffset(2026, 5, 31, 10, 30, 0, TimeSpan.Zero)),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("IT & Entwicklung", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsInbox_WhenApiCallFails()
    {
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(
            new EmailDto(
                new UniqueId(1),
                "sender@test.com",
                "Subject",
                "Body",
                new DateTimeOffset(2026, 5, 31, 10, 30, 0, TimeSpan.Zero)),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("INBOX", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_SendsResponsesPayloadWithAvailableFoldersToConfiguredEndpoint()
    {
        Uri? requestUri = null;
        string? authorizationScheme = null;
        string? authorizationParameter = null;
        string? requestBody = null;

        var handler = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            requestUri = request.RequestUri;
            authorizationScheme = request.Headers.Authorization?.Scheme;
            authorizationParameter = request.Headers.Authorization?.Parameter;
            requestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Newsletter\"}]}]}", Encoding.UTF8, "application/json")
            };
        });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(
            new EmailDto(
                new UniqueId(1),
                "sender@test.com",
                "Subject",
                "Body",
                new DateTimeOffset(2026, 5, 31, 10, 30, 0, TimeSpan.Zero)),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("Newsletter", result);
        Assert.Equal("https://api.test.local/v1/responses", requestUri?.ToString());
        Assert.Equal("Bearer", authorizationScheme);
        Assert.Equal("test-api-key", authorizationParameter);
        Assert.NotNull(requestBody);

        using var document = JsonDocument.Parse(requestBody);
        var root = document.RootElement;
        Assert.Equal("gpt-5.5", root.GetProperty("model").GetString());
        Assert.True(root.TryGetProperty("input", out var input));
        Assert.False(root.TryGetProperty("messages", out _));
        Assert.Equal("system", input[0].GetProperty("role").GetString());

        var prompt = input[0].GetProperty("content").GetString();
        Assert.Contains("- IT & Entwicklung", prompt);
        Assert.Contains("Absender: sender@test.com", prompt);
        Assert.Contains("Empfangen am: 2026-05-31", prompt);
        Assert.Contains("Steuer YYYY", prompt);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsOverrideTargetWithoutCallingApi_WhenSenderDomainMatches()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("The API should not be called for matching overrides.")));

        var service = CreateService(
            handler,
            new ClassificationOverrideOptions
            {
                Rules =
                [
                    new ClassificationOverrideRule
                    {
                        SenderDomain = "example.com",
                        TargetFolder = "Privat/Familie"
                    }
                ]
            });

        var result = await service.ClassifyEmailAsync(
            new EmailDto(new UniqueId(1), "Jane <jane@example.com>", "Klassenfahrt", "Infos"),
            AvailableFolders,
            CancellationToken.None);

        Assert.Equal("Privat/Familie", result);
    }

    [Fact]
    public async Task ClassifyEmailsAsync_SendsSingleBatchRequestForMultipleEmails()
    {
        var requestCount = 0;
        string? requestBody = null;
        var handler = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            requestCount++;
            requestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"{\\\"classifications\\\":[{\\\"id\\\":1,\\\"folder\\\":\\\"Rechnungen\\\"},{\\\"id\\\":2,\\\"folder\\\":\\\"Newsletter\\\"}]}\"}]}]}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var service = CreateService(handler);
        var emails = new[]
        {
            new EmailDto(new UniqueId(1), "billing@example.com", "Rechnung Mai", "Bitte zahlen", new DateTimeOffset(2026, 5, 31, 10, 0, 0, TimeSpan.Zero)),
            new EmailDto(new UniqueId(2), "news@example.com", "Wochenupdate", "Neuigkeiten", new DateTimeOffset(2026, 5, 31, 11, 0, 0, TimeSpan.Zero))
        };

        var results = await service.ClassifyEmailsAsync(emails, AvailableFolders, CancellationToken.None);

        Assert.Equal(1, requestCount);
        Assert.Equal("Rechnungen", results[new UniqueId(1)]);
        Assert.Equal("Newsletter", results[new UniqueId(2)]);
        Assert.NotNull(requestBody);
        using var document = JsonDocument.Parse(requestBody);
        var prompt = document.RootElement.GetProperty("input")[0].GetProperty("content").GetString();
        Assert.Contains("ID: 1", prompt);
        Assert.Contains("ID: 2", prompt);
    }

    private static AiClassificationService CreateService(
        HttpMessageHandler handler,
        ClassificationOverrideOptions? overrides = null)
    {
        var client = new HttpClient(handler);
        var aiOptions = Microsoft.Extensions.Options.Options.Create(new AiOptions
        {
            EndpointUrl = "https://api.test.local/v1/responses",
            ApiKey = "test-api-key",
            Model = "gpt-5.5"
        });

        return new AiClassificationService(
            client,
            new TestOptionsMonitor<AiOptions>(aiOptions.Value),
            new TestOptionsMonitor<ClassificationOverrideOptions>(overrides ?? new ClassificationOverrideOptions()),
            new AppStatusService(),
            NullLogger<AiClassificationService>.Instance);
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send)
            : this((request, cancellationToken) => Task.FromResult(send(request, cancellationToken)))
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
