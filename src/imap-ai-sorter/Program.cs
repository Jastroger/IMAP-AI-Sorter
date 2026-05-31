using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;
using imap_ai_sorter.UI;
using imap_ai_sorter.Workers;
using Microsoft.Extensions.Hosting;

namespace imap_ai_sorter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        using var host = BuildHost(args);
        Application.Run(new TrayApplicationContext(host));
    }

    private static IHost BuildHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

        builder.Logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
        });

        builder.Services
            .AddOptions<ImapOptions>()
            .Bind(builder.Configuration.GetSection("ImapSettings"));

        builder.Services
            .AddOptions<AiOptions>()
            .Bind(builder.Configuration.GetSection("AiSettings"));

        builder.Services
            .AddOptions<ClassificationOverrideOptions>()
            .Bind(builder.Configuration.GetSection("ClassificationOverrides"));

        builder.Services.AddSingleton<AppStatusService>();
        builder.Services.AddSingleton<SorterControlService>();
        builder.Services.AddSingleton<LocalSettingsService>();
        builder.Services.AddSingleton<MainForm>();

        builder.Services.AddHttpClient<IAiClassificationService, AiClassificationService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        builder.Services.AddSingleton<IImapService, ImapService>();
        builder.Services.AddHostedService<EmailWorker>();

        return builder.Build();
    }
}
