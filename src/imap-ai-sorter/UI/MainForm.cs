using System.ComponentModel;
using imap_ai_sorter.Interfaces;
using imap_ai_sorter.Options;
using imap_ai_sorter.Services;

namespace imap_ai_sorter.UI;

public sealed class MainForm : Form
{
    private const string DeveloperUnlockPhrase = "DASISTSPARTA";
    private static readonly Color WindowBackground = Color.FromArgb(248, 249, 251);
    private static readonly Color PanelBackground = Color.White;
    private static readonly Color AccentColor = Color.FromArgb(32, 84, 147);
    private static readonly Color TextMuted = Color.FromArgb(93, 101, 113);

    private readonly LocalSettingsService _settingsService;
    private readonly AppStatusService _statusService;
    private readonly SorterControlService _controlService;
    private readonly IImapService _imapService;
    private readonly BindingList<OverrideRuleRow> _overrideRows = [];
    private string _developerUnlockBuffer = string.Empty;

    private readonly Label _statusValue = new();
    private readonly Label _lastUpdatedValue = new();
    private readonly Label _lastCycleValue = new();
    private readonly Label _lastCompletedValue = new();
    private readonly Label _unreadValue = new();
    private readonly Label _folderValue = new();
    private readonly Label _processedValue = new();
    private readonly Label _targetValue = new();
    private readonly Label _errorValue = new();
    private readonly ProgressBar _cycleProgress = new();
    private readonly Label _progressValue = new();
    private readonly Button _startButton = new();
    private readonly Button _pauseButton = new();
    private readonly Button _stopButton = new();
    private readonly ListView _activityList = new();

    private readonly TextBox _imapHost = new();
    private readonly NumericUpDown _imapPort = new();
    private readonly CheckBox _imapUseSsl = new();
    private readonly TextBox _imapUsername = new();
    private readonly TextBox _imapPassword = new();
    private readonly NumericUpDown _pollInterval = new();
    private readonly TextBox _aiEndpoint = new();
    private readonly TextBox _aiModel = new();
    private readonly TextBox _aiApiKey = new();
    private readonly NumericUpDown _aiBatchSize = new();
    private readonly NumericUpDown _aiParallelBatches = new();
    private readonly NumericUpDown _aiSnippetCharacters = new();
    private readonly Label _localSettingsPath = new();
    private readonly DataGridView _overridesGrid = new();
    private readonly GroupBox _developerGroup = new();
    private readonly Button _markInboxUnreadButton = new();
    private readonly Button _manualResortButton = new();

    public MainForm(
        LocalSettingsService settingsService,
        AppStatusService statusService,
        SorterControlService controlService,
        IImapService imapService)
    {
        _settingsService = settingsService;
        _statusService = statusService;
        _controlService = controlService;
        _imapService = imapService;

        Text = "IMAP AI Sorter";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(840, 620);
        Size = new Size(980, 700);
        KeyPreview = true;
        BackColor = WindowBackground;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIconFactory.Create();

        InitializeComponents();
        LoadSettings();
        RenderControlState(_controlService.State);
        RenderStatus(_statusService.Current);

        KeyDown += OnMainFormKeyDown;
        _statusService.StatusChanged += OnStatusChanged;
        _controlService.StateChanged += OnControlStateChanged;
        FormClosing += OnFormClosing;
        FormClosed += (_, _) =>
        {
            _statusService.StatusChanged -= OnStatusChanged;
            _controlService.StateChanged -= OnControlStateChanged;
        };
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool AllowClose { get; set; }

    public void ShowFromTray()
    {
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Show();
        Activate();
    }

    private void InitializeComponents()
    {
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(12, 6)
        };

        tabs.TabPages.Add(BuildStatusTab());
        tabs.TabPages.Add(BuildSettingsTab());
        tabs.TabPages.Add(BuildOverridesTab());

        Controls.Add(tabs);
    }

    private TabPage BuildStatusTab()
    {
        var page = new TabPage("Status")
        {
            BackColor = WindowBackground
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 13,
            Padding = new Padding(16),
            AutoSize = false
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _statusValue.Font = new Font(Font.FontFamily, 11.5F, FontStyle.Bold);
        _statusValue.ForeColor = AccentColor;
        _lastUpdatedValue.ForeColor = TextMuted;

        AddStatusRow(layout, 0, "Status", _statusValue);
        AddControlRow(layout, 1);
        AddProgressRow(layout, 2);
        AddStatusRow(layout, 3, "Letztes Update", _lastUpdatedValue);
        AddStatusRow(layout, 4, "Letzter Start", _lastCycleValue);
        AddStatusRow(layout, 5, "Letzter Abschluss", _lastCompletedValue);
        AddStatusRow(layout, 6, "Ungelesen", _unreadValue);
        AddStatusRow(layout, 7, "Ordner", _folderValue);
        AddStatusRow(layout, 8, "Verarbeitet", _processedValue);
        AddStatusRow(layout, 9, "Letztes Ziel", _targetValue);
        AddStatusRow(layout, 10, "Letzter Fehler", _errorValue);

        var activityLabel = BuildHeaderLabel("Aktivität");
        layout.Controls.Add(activityLabel, 0, 11);
        layout.SetColumnSpan(activityLabel, 2);

        ConfigureActivityList();
        layout.Controls.Add(_activityList, 0, 12);
        layout.SetColumnSpan(_activityList, 2);

        for (var i = 0; i < 11; i++)
        {
            var height = i switch
            {
                1 => 46,
                2 => 44,
                _ => 34
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildSettingsTab()
    {
        var page = new TabPage("Einstellungen")
        {
            AutoScroll = true,
            BackColor = WindowBackground
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 15,
            Padding = new Padding(16),
            AutoSize = true
        };

        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        ConfigureTextBox(_imapHost);
        ConfigureTextBox(_imapUsername);
        ConfigureTextBox(_imapPassword);
        ConfigureTextBox(_aiEndpoint);
        ConfigureTextBox(_aiModel);
        ConfigureTextBox(_aiApiKey);

        _imapPassword.UseSystemPasswordChar = true;
        _aiApiKey.UseSystemPasswordChar = true;

        _imapPort.Minimum = 1;
        _imapPort.Maximum = 65535;
        _imapPort.Width = 120;

        _pollInterval.Minimum = 1;
        _pollInterval.Maximum = int.MaxValue;
        _pollInterval.Width = 120;

        _aiBatchSize.Minimum = 1;
        _aiBatchSize.Maximum = 50;
        _aiBatchSize.Width = 120;

        _aiParallelBatches.Minimum = 1;
        _aiParallelBatches.Maximum = 8;
        _aiParallelBatches.Width = 120;

        _aiSnippetCharacters.Minimum = 0;
        _aiSnippetCharacters.Maximum = 2000;
        _aiSnippetCharacters.Increment = 50;
        _aiSnippetCharacters.Width = 120;

        AddSettingsRow(layout, 0, "IMAP Host", _imapHost);
        AddSettingsRow(layout, 1, "IMAP Port", _imapPort);
        AddSettingsRow(layout, 2, "IMAP SSL", _imapUseSsl);
        AddSettingsRow(layout, 3, "IMAP Benutzer", _imapUsername);
        AddSettingsRow(layout, 4, "IMAP Passwort", _imapPassword);
        AddSettingsRow(layout, 5, "Poll Sekunden", _pollInterval);
        AddSettingsRow(layout, 6, "API Endpoint", _aiEndpoint);
        AddSettingsRow(layout, 7, "API Modell", _aiModel);
        AddSettingsRow(layout, 8, "API Key", _aiApiKey);
        AddSettingsRow(layout, 9, "KI Batchgröße", _aiBatchSize);
        AddSettingsRow(layout, 10, "KI Parallelität", _aiParallelBatches);
        AddSettingsRow(layout, 11, "Textauszug Zeichen", _aiSnippetCharacters);

        var saveButton = new Button
        {
            Text = "Speichern",
            AutoSize = true,
            Padding = new Padding(12, 6, 12, 6)
        };
        saveButton.Click += (_, _) => SaveSettings();
        layout.Controls.Add(saveButton, 1, 12);

        _localSettingsPath.AutoSize = true;
        _localSettingsPath.MaximumSize = new Size(700, 0);
        layout.Controls.Add(BuildHeaderLabel("Lokale Datei"), 0, 13);
        layout.Controls.Add(_localSettingsPath, 1, 13);

        BuildDeveloperGroup();
        layout.Controls.Add(_developerGroup, 0, 14);
        layout.SetColumnSpan(_developerGroup, 2);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));

        page.Controls.Add(layout);
        return page;
    }

    private void BuildDeveloperGroup()
    {
        _developerGroup.Text = "Entwicklertests";
        _developerGroup.Dock = DockStyle.Top;
        _developerGroup.Visible = false;
        _developerGroup.Padding = new Padding(12);

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true
        };

        _markInboxUnreadButton.Text = "INBOX als ungelesen markieren";
        _markInboxUnreadButton.AutoSize = true;
        _markInboxUnreadButton.Padding = new Padding(12, 6, 12, 6);
        _markInboxUnreadButton.Click += async (_, _) => await MarkInboxUnreadAsync();

        layout.Controls.Add(_markInboxUnreadButton);
        _developerGroup.Controls.Add(layout);
    }

    private TabPage BuildOverridesTab()
    {
        var page = new TabPage("Korrekturen")
        {
            BackColor = WindowBackground
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(16)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

        _overridesGrid.AutoGenerateColumns = false;
        _overridesGrid.AllowUserToAddRows = true;
        _overridesGrid.AllowUserToDeleteRows = true;
        _overridesGrid.Dock = DockStyle.Fill;
        _overridesGrid.DataSource = _overrideRows;
        _overridesGrid.Columns.Add(BuildTextColumn("Sender enthält", nameof(OverrideRuleRow.SenderContains)));
        _overridesGrid.Columns.Add(BuildTextColumn("Sender Domain", nameof(OverrideRuleRow.SenderDomain)));
        _overridesGrid.Columns.Add(BuildTextColumn("Betreff enthält", nameof(OverrideRuleRow.SubjectContains)));
        _overridesGrid.Columns.Add(BuildTextColumn("Zielordner", nameof(OverrideRuleRow.TargetFolder)));
        layout.Controls.Add(_overridesGrid, 0, 0);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft
        };

        var saveButton = new Button { Text = "Speichern", AutoSize = true, Padding = new Padding(12, 6, 12, 6) };
        saveButton.Click += (_, _) => SaveSettings();

        var deleteButton = new Button { Text = "Löschen", AutoSize = true, Padding = new Padding(12, 6, 12, 6) };
        deleteButton.Click += (_, _) => DeleteSelectedOverrideRows();

        var addButton = new Button { Text = "Hinzufügen", AutoSize = true, Padding = new Padding(12, 6, 12, 6) };
        addButton.Click += (_, _) => _overrideRows.Add(new OverrideRuleRow());

        _manualResortButton.Text = "INBOX erneut sortieren";
        _manualResortButton.AutoSize = true;
        _manualResortButton.Padding = new Padding(12, 6, 12, 6);
        _manualResortButton.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Im nächsten Lauf auch gelesene E-Mails im Posteingang neu einordnen und verschieben? Dabei können API-Kosten entstehen. Bereits einsortierte Ordner bleiben unverändert.",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;
            MessageBox.Show(this, _controlService.RequestResort()
                ? "Der nächste Lauf berücksichtigt alle Nachrichten im Posteingang."
                : "Bitte die Sortierung starten oder den bereits vorgemerkten Lauf abwarten.", Text);
        };

        buttons.Controls.Add(saveButton);
        buttons.Controls.Add(deleteButton);
        buttons.Controls.Add(addButton);
        buttons.Controls.Add(_manualResortButton);
        layout.Controls.Add(buttons, 0, 1);

        page.Controls.Add(layout);
        return page;
    }

    private void LoadSettings()
    {
        var settings = _settingsService.Load();

        _imapHost.Text = settings.ImapSettings.Host;
        _imapPort.Value = Clamp(settings.ImapSettings.Port, _imapPort.Minimum, _imapPort.Maximum);
        _imapUseSsl.Checked = settings.ImapSettings.UseSsl;
        _imapUsername.Text = settings.ImapSettings.Username;
        _imapPassword.Text = settings.ImapSettings.Password;
        _pollInterval.Value = Clamp(settings.ImapSettings.PollIntervalSeconds, _pollInterval.Minimum, _pollInterval.Maximum);

        _aiEndpoint.Text = settings.AiSettings.EndpointUrl;
        _aiModel.Text = settings.AiSettings.Model;
        _aiApiKey.Text = settings.AiSettings.ApiKey;
        _aiBatchSize.Value = Clamp(settings.AiSettings.ClassificationBatchSize, _aiBatchSize.Minimum, _aiBatchSize.Maximum);
        _aiParallelBatches.Value = Clamp(settings.AiSettings.MaxConcurrentClassificationBatches, _aiParallelBatches.Minimum, _aiParallelBatches.Maximum);
        _aiSnippetCharacters.Value = Clamp(settings.AiSettings.MaxPromptBodySnippetCharacters, _aiSnippetCharacters.Minimum, _aiSnippetCharacters.Maximum);
        _localSettingsPath.Text = _settingsService.LocalSettingsPath;

        _overrideRows.Clear();
        foreach (var rule in settings.ClassificationOverrides.Rules)
        {
            _overrideRows.Add(new OverrideRuleRow
            {
                SenderContains = rule.SenderContains ?? string.Empty,
                SenderDomain = rule.SenderDomain ?? string.Empty,
                SubjectContains = rule.SubjectContains ?? string.Empty,
                TargetFolder = rule.TargetFolder
            });
        }
    }

    private void SaveSettings()
    {
        EndGridEdit();

        var settings = new LocalApplicationSettings
        {
            ImapSettings = new ImapOptions
            {
                Host = _imapHost.Text.Trim(),
                Port = (int)_imapPort.Value,
                UseSsl = _imapUseSsl.Checked,
                Username = _imapUsername.Text.Trim(),
                Password = _imapPassword.Text,
                PollIntervalSeconds = (int)_pollInterval.Value
            },
            AiSettings = new AiOptions
            {
                EndpointUrl = _aiEndpoint.Text.Trim(),
                ApiKey = _aiApiKey.Text,
                Model = _aiModel.Text.Trim(),
                ClassificationBatchSize = (int)_aiBatchSize.Value,
                MaxConcurrentClassificationBatches = (int)_aiParallelBatches.Value,
                MaxPromptBodySnippetCharacters = (int)_aiSnippetCharacters.Value
            },
            ClassificationOverrides = new ClassificationOverrideOptions
            {
                Rules = _overrideRows
                    .Where(row => !string.IsNullOrWhiteSpace(row.TargetFolder) && HasAnyMatcher(row))
                    .Select(row => new ClassificationOverrideRule
                    {
                        SenderContains = NullIfWhiteSpace(row.SenderContains),
                        SenderDomain = NullIfWhiteSpace(row.SenderDomain),
                        SubjectContains = NullIfWhiteSpace(row.SubjectContains),
                        TargetFolder = row.TargetFolder.Trim()
                    })
                    .ToList()
            }
        };

        _settingsService.Save(settings);
        _controlService.WakeWorker();
        _statusService.ReportProgress("Einstellungen gespeichert und live übernommen");
        MessageBox.Show(this, "Gespeichert und übernommen.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void RenderStatus(AppStatusSnapshot snapshot)
    {
        _statusValue.Text = snapshot.CurrentActivity;
        _lastUpdatedValue.Text = snapshot.LastUpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        _lastCycleValue.Text = FormatDate(snapshot.LastCycleStartedAt);
        _lastCompletedValue.Text = FormatDate(snapshot.LastCycleCompletedAt);
        _unreadValue.Text = snapshot.UnreadCount.ToString();
        _folderValue.Text = snapshot.FolderCount.ToString();
        _processedValue.Text = $"{snapshot.ProcessedThisCycle} / {snapshot.TotalProcessed}";
        _targetValue.Text = snapshot.LastTargetFolder;
        _errorValue.Text = snapshot.LastError;
        RenderProgress(snapshot);

        _activityList.BeginUpdate();
        try
        {
            _activityList.Items.Clear();
            foreach (var item in snapshot.Activity)
            {
                var row = new ListViewItem(item.Timestamp.ToLocalTime().ToString("HH:mm:ss"))
                {
                    ForeColor = GetActivityColor(item.Message)
                };
                row.SubItems.Add(item.Message);
                _activityList.Items.Add(row);
            }
        }
        finally
        {
            _activityList.EndUpdate();
        }
    }

    private void RenderProgress(AppStatusSnapshot snapshot)
    {
        var total = Math.Max(0, snapshot.ProgressTotal);
        var maximum = total == 0 ? 1 : total;
        var current = total == 0 ? 0 : Math.Clamp(snapshot.ProgressCurrent, 0, maximum);

        if (_cycleProgress.Maximum != maximum)
        {
            if (_cycleProgress.Value > maximum)
            {
                _cycleProgress.Value = maximum;
            }

            _cycleProgress.Maximum = maximum;
        }

        _cycleProgress.Value = Math.Min(current, _cycleProgress.Maximum);
        _progressValue.Text = string.IsNullOrWhiteSpace(snapshot.ProgressText)
            ? total == 0 ? "Kein aktiver Lauf" : $"{current} / {total}"
            : snapshot.ProgressText;
    }

    private void RenderControlState(SorterRunState state)
    {
        _startButton.Enabled = state != SorterRunState.Running;
        _pauseButton.Enabled = state == SorterRunState.Running;
        _stopButton.Enabled = state != SorterRunState.Stopped;

        ApplyButtonEnabledStyle(_startButton, AccentColor, Color.White);
        ApplyButtonEnabledStyle(_pauseButton, Color.FromArgb(230, 164, 43), Color.White);
        ApplyButtonEnabledStyle(_stopButton, Color.FromArgb(174, 44, 42), Color.White);
    }

    private void OnStatusChanged(object? sender, AppStatusSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => RenderStatus(snapshot)));
            return;
        }

        RenderStatus(snapshot);
    }

    private void OnControlStateChanged(object? sender, SorterRunState state)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => RenderControlState(state)));
            return;
        }

        RenderControlState(state);
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void OnMainFormKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Shift || e.KeyCode < Keys.A || e.KeyCode > Keys.Z)
        {
            _developerUnlockBuffer = string.Empty;
            return;
        }

        _developerUnlockBuffer += (char)e.KeyCode;
        if (_developerUnlockBuffer.Length > DeveloperUnlockPhrase.Length)
        {
            _developerUnlockBuffer = _developerUnlockBuffer[^DeveloperUnlockPhrase.Length..];
        }

        if (string.Equals(_developerUnlockBuffer, DeveloperUnlockPhrase, StringComparison.Ordinal))
        {
            _developerGroup.Visible = true;
            _developerUnlockBuffer = string.Empty;
        }
    }

    private async Task MarkInboxUnreadAsync()
    {
        var confirmation = MessageBox.Show(
            this,
            "Alle E-Mails im Posteingang werden als ungelesen markiert und können danach erneut verarbeitet werden.",
            Text,
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirmation != DialogResult.OK)
        {
            return;
        }

        _markInboxUnreadButton.Enabled = false;
        _manualResortButton.Enabled = false;
        _statusService.DeveloperActionStarted("INBOX als ungelesen markieren");

        try
        {
            var count = await _imapService.MarkInboxEmailsUnreadAsync(CancellationToken.None);
            _statusService.UnreadFetched(count);
            _statusService.DeveloperActionCompleted($"{count} INBOX-E-Mails als ungelesen markiert");
            _controlService.WakeWorker();
            MessageBox.Show(this, $"{count} E-Mails wurden als ungelesen markiert.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _statusService.ReportError("Entwicklertest fehlgeschlagen", ex);
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _markInboxUnreadButton.Enabled = true;
            _manualResortButton.Enabled = true;
        }
    }

    private void DeleteSelectedOverrideRows()
    {
        foreach (DataGridViewRow row in _overridesGrid.SelectedRows)
        {
            if (!row.IsNewRow && row.DataBoundItem is OverrideRuleRow item)
            {
                _overrideRows.Remove(item);
            }
        }
    }

    private void EndGridEdit()
    {
        _overridesGrid.EndEdit();
        if (BindingContext?[_overrideRows] is { } bindingManager)
        {
            bindingManager.EndCurrentEdit();
        }
    }

    private static void AddStatusRow(TableLayoutPanel layout, int row, string label, Label value)
    {
        layout.Controls.Add(BuildHeaderLabel(label), 0, row);
        value.Dock = DockStyle.Fill;
        value.AutoEllipsis = true;
        value.TextAlign = ContentAlignment.MiddleLeft;
        value.Padding = new Padding(0, 0, 8, 0);
        layout.Controls.Add(value, 1, row);
    }

    private void AddControlRow(TableLayoutPanel layout, int row)
    {
        layout.Controls.Add(BuildHeaderLabel("Steuerung"), 0, row);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0, 4, 0, 0)
        };

        ConfigureCommandButton(_startButton, "Start", AccentColor, Color.White);
        ConfigureCommandButton(_pauseButton, "Pause", Color.FromArgb(230, 164, 43), Color.White);
        ConfigureCommandButton(_stopButton, "Stopp", Color.FromArgb(174, 44, 42), Color.White);

        _startButton.Click += (_, _) => _controlService.Start();
        _pauseButton.Click += (_, _) => _controlService.Pause();
        _stopButton.Click += (_, _) => _controlService.Stop();

        buttons.Controls.Add(_startButton);
        buttons.Controls.Add(_pauseButton);
        buttons.Controls.Add(_stopButton);
        layout.Controls.Add(buttons, 1, row);
    }

    private void AddProgressRow(TableLayoutPanel layout, int row)
    {
        layout.Controls.Add(BuildHeaderLabel("Fortschritt"), 0, row);

        var progressLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0, 8, 0, 0)
        };
        progressLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        progressLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));

        _cycleProgress.Dock = DockStyle.Fill;
        _cycleProgress.Minimum = 0;
        _cycleProgress.Maximum = 1;
        _cycleProgress.Value = 0;
        _cycleProgress.Style = ProgressBarStyle.Continuous;

        _progressValue.Dock = DockStyle.Fill;
        _progressValue.TextAlign = ContentAlignment.MiddleRight;
        _progressValue.ForeColor = TextMuted;
        _progressValue.AutoEllipsis = true;

        progressLayout.Controls.Add(_cycleProgress, 0, 0);
        progressLayout.Controls.Add(_progressValue, 1, 0);
        layout.Controls.Add(progressLayout, 1, row);
    }

    private static void AddSettingsRow(TableLayoutPanel layout, int row, string label, Control value)
    {
        layout.Controls.Add(BuildHeaderLabel(label), 0, row);
        value.Dock = DockStyle.Top;
        layout.Controls.Add(value, 1, row);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
    }

    private static Label BuildHeaderLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = TextMuted,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold)
        };
    }

    private void ConfigureActivityList()
    {
        _activityList.Dock = DockStyle.Fill;
        _activityList.View = View.Details;
        _activityList.FullRowSelect = true;
        _activityList.GridLines = false;
        _activityList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _activityList.HideSelection = false;
        _activityList.BackColor = PanelBackground;
        _activityList.BorderStyle = BorderStyle.FixedSingle;
        _activityList.SizeChanged += (_, _) => ResizeActivityColumns();
        _activityList.Columns.Clear();
        _activityList.Columns.Add("Zeit", 82, HorizontalAlignment.Left);
        _activityList.Columns.Add("Aktion", 780, HorizontalAlignment.Left);
        ResizeActivityColumns();
    }

    private void ResizeActivityColumns()
    {
        if (_activityList.Columns.Count < 2)
        {
            return;
        }

        _activityList.Columns[1].Width = Math.Max(320, _activityList.ClientSize.Width - _activityList.Columns[0].Width - 8);
    }

    private static Color GetActivityColor(string message)
    {
        if (message.Contains("fehlgeschlagen", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Fehler", StringComparison.OrdinalIgnoreCase))
        {
            return Color.FromArgb(174, 44, 42);
        }

        if (message.Contains("Verschoben", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Zielordner", StringComparison.OrdinalIgnoreCase))
        {
            return Color.FromArgb(28, 112, 75);
        }

        return Color.FromArgb(31, 41, 55);
    }

    private static DataGridViewTextBoxColumn BuildTextColumn(string header, string property)
    {
        return new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            DataPropertyName = property,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            MinimumWidth = 120
        };
    }

    private static void ConfigureTextBox(TextBox textBox)
    {
        textBox.Dock = DockStyle.Top;
    }

    private static void ConfigureCommandButton(Button button, string text, Color backColor, Color foreColor)
    {
        button.Text = text;
        button.Width = 92;
        button.Height = 30;
        button.Margin = new Padding(0, 0, 8, 0);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.UseVisualStyleBackColor = false;
        ApplyButtonEnabledStyle(button, backColor, foreColor);
    }

    private static void ApplyButtonEnabledStyle(Button button, Color backColor, Color foreColor)
    {
        button.BackColor = button.Enabled ? backColor : Color.FromArgb(225, 229, 235);
        button.ForeColor = button.Enabled ? foreColor : Color.FromArgb(107, 114, 128);
    }

    private static decimal Clamp(int value, decimal min, decimal max)
    {
        return Math.Min(Math.Max(value, min), max);
    }

    private static bool HasAnyMatcher(OverrideRuleRow row)
    {
        return !string.IsNullOrWhiteSpace(row.SenderContains) ||
               !string.IsNullOrWhiteSpace(row.SenderDomain) ||
               !string.IsNullOrWhiteSpace(row.SubjectContains);
    }

    private static string? NullIfWhiteSpace(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string FormatDate(DateTimeOffset? value)
    {
        return value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty;
    }

    private sealed class OverrideRuleRow
    {
        public string SenderContains { get; set; } = string.Empty;

        public string SenderDomain { get; set; } = string.Empty;

        public string SubjectContains { get; set; } = string.Empty;

        public string TargetFolder { get; set; } = string.Empty;
    }
}
