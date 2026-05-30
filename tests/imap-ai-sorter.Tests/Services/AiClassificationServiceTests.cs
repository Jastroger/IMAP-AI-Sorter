using System.Net;
using System.Net.Http;
using System.Text;
using imap_ai_sorter.Models;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace imap_ai_sorter.Tests.Services;

public sealed class AiClassificationServiceTests
{
    [Fact]
    public async Task ClassifyEmailAsync_ReturnsNormalizedCategory_WhenResponseContainsWhitespace()
    {
        var handler = new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"  IT_DEV\\n\"}}]}", Encoding.UTF8, "application/json")
            });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body"), CancellationToken.None);

        Assert.Equal("IT_DEV", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsSonstiges_WhenResponseCategoryIsInvalid()
    {
        var handler = new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"UNKNOWN\"}}]}", Encoding.UTF8, "application/json")
            });

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body"), CancellationToken.None);

        Assert.Equal("SONSTIGES", result);
    }

    [Fact]
    public async Task ClassifyEmailAsync_ReturnsSonstiges_WhenApiCallFails()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var service = CreateService(handler);

        var result = await service.ClassifyEmailAsync(new EmailDto(new UniqueId(1), "sender@test.com", "Subject", "Body"), CancellationToken.None);

        Assert.Equal("SONSTIGES", result);
    }

    private static AiClassificationService CreateService(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler);
        var aiOptions = Microsoft.Extensions.Options.Options.Create(new AiOptions
        {
            EndpointUrl = "https://api.test.local/v1/chat/completions",
            ApiKey = "test-api-key",
            Model = "gpt-4o-mini"
        });

        var mappings = new FolderMappingOptions
        {
            ["RECHNUNGEN"] = "Rechnungen",
            ["NEWSLETTER"] = "Newsletter",
            ["BOOT"] = "Boot",
            ["AUTO"] = "Auto",
            ["HAUS_GARTEN"] = "Haus & Garten",
            ["IT_DEV"] = "IT & Entwicklung",
            ["FAMILIE_PRIVAT"] = "Familie & Privat",
            ["SONSTIGES"] = "INBOX"
        };

        return new AiClassificationService(client, aiOptions, Microsoft.Extensions.Options.Options.Create(mappings), NullLogger<AiClassificationService>.Instance);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(send(request));
    }
}
