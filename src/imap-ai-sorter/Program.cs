using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;
using imap_ai_sorter.Workers;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

builder.Services
    .AddOptions<ImapOptions>()
    .Bind(builder.Configuration.GetSection("ImapSettings"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<AiOptions>()
    .Bind(builder.Configuration.GetSection("AiSettings"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<FolderMappingOptions>()
    .Bind(builder.Configuration.GetSection("FolderMappings"))
    .Validate(options => options.Count > 0, "At least one folder mapping is required")
    .ValidateOnStart();

builder.Services.AddHttpClient<IAiClassificationService, AiClassificationService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddSingleton<IImapService, ImapService>();
builder.Services.AddHostedService<EmailWorker>();

var host = builder.Build();
host.Run();
