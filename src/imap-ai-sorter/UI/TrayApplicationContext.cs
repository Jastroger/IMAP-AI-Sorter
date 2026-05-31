using System.Windows.Forms;
using Microsoft.Extensions.Hosting;
using imap_ai_sorter.Services;

namespace imap_ai_sorter.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly IHost _host;
    private readonly Icon _appIcon;
    private readonly NotifyIcon _notifyIcon;
    private MainForm? _mainForm;

    public TrayApplicationContext(IHost host)
    {
        _host = host;
        _appIcon = AppIconFactory.Create();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Öffnen", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, async (_, _) => await ExitAsync());

        _notifyIcon = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "IMAP AI Sorter",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => ShowMainWindow();

        var statusService = _host.Services.GetRequiredService<AppStatusService>();
        statusService.StatusChanged += (_, snapshot) => UpdateTrayText(snapshot.CurrentActivity);

        _ = StartHostAsync();
    }

    private async Task StartHostAsync()
    {
        var statusService = _host.Services.GetRequiredService<AppStatusService>();
        try
        {
            await _host.StartAsync();
        }
        catch (Exception ex)
        {
            statusService.ReportError("Start fehlgeschlagen", ex);
            ShowMainWindow();
        }
    }

    private void ShowMainWindow()
    {
        _mainForm ??= _host.Services.GetRequiredService<MainForm>();
        _mainForm.ShowFromTray();
    }

    private void UpdateTrayText(string activity)
    {
        var text = $"IMAP AI Sorter - {activity}";
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    private async Task ExitAsync()
    {
        _notifyIcon.Visible = false;

        if (_mainForm is not null)
        {
            _mainForm.AllowClose = true;
            _mainForm.Dispose();
        }

        try
        {
            await _host.StopAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            _notifyIcon.Dispose();
            _appIcon.Dispose();
            ExitThread();
        }
    }
}
