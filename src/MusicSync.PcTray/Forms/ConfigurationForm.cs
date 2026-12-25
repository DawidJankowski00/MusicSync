using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;
using MusicSync.PcTray.Updates;
using MusicSync.PcTray.ViewModels;

namespace MusicSync.PcTray.Forms;

/// <summary>
/// Simple PC server configuration window: access key, IPv4 addresses and pairing QR code for the phone,
/// server/engine status, tool update button, port, autostart, LAN discovery toggle, and app updates.
/// </summary>
internal sealed class ConfigurationForm : Form
{
    private readonly ConfigurationViewModel _viewModel;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Font _boldFont;
    private readonly Font _monoFont;
    private readonly Font _smallFont;

    private readonly Panel _statusDot;
    private readonly Label _serverStatusLabel;
    private readonly Label _spotDlLabel;
    private readonly Label _spotifyDirectLabel;
    private readonly Button _updateToolsButton;
    private readonly Button _refreshStatusButton;
    private readonly Label _toolUpdateStatusLabel;

    private readonly TextBox _apiKeyTextBox;
    private readonly Button _copyKeyButton;
    private readonly Button _generateKeyButton;
    private readonly Label _keyFeedbackLabel;

    private readonly ListView _addressesListView;
    private readonly Button _copyAddressButton;
    private readonly Button _refreshAddressesButton;
    private readonly Label _addressFeedbackLabel;
    private readonly PictureBox _qrPictureBox;
    private readonly Label _qrCaptionLabel;

    private readonly TextBox _portTextBox;
    private readonly Label _portFeedbackLabel;
    private readonly CheckBox _autostartCheckBox;
    private readonly CheckBox _discoveryCheckBox;
    private readonly Label _globalWarningLabel;

    private readonly UpdateCoordinator? _updates;
    private readonly Label _versionLabel;
    private readonly Label _updateStatusLabel;
    private readonly CheckBox _autoCheckBox;
    private readonly Button _checkUpdatesButton;
    private readonly Button _installUpdateButton;

    private readonly Button _saveButton;
    private readonly Button _cancelButton;

    private bool _syncingFromViewModel;
    private bool _installOffered;
    private bool _disposed;
    private string? _transientKeyNotice;
    private string? _transientAddressNotice;
    private string? _lastQrPayload;

    public ConfigurationForm(ConfigurationViewModel viewModel, UpdateCoordinator? updates = null)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _updates = updates;

        Text = TrayStrings.Get("Form_Title");
        Font = new Font("Segoe UI", 9.5f);
        _boldFont = new Font(Font, FontStyle.Bold);
        _monoFont = new Font("Consolas", 10.5f, FontStyle.Bold);
        _smallFont = new Font("Segoe UI", 8.5f);

        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        BackColor = SystemColors.Window;

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            MinimumSize = new Size(650, 0),
            Margin = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // 1. Server and engines status
        var statusGroup = CreateGroup(TrayStrings.Get("Form_GroupStatus"));
        var statusLayout = CreateInnerTable();

        var serverRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 6)
        };
        _statusDot = new Panel
        {
            Size = new Size(12, 12),
            Margin = new Padding(0, 4, 8, 0),
            BackColor = Color.Gray
        };
        _serverStatusLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(585, 0),
            Font = _boldFont
        };
        serverRow.Controls.Add(_statusDot);
        serverRow.Controls.Add(_serverStatusLabel);
        statusLayout.Controls.Add(serverRow, 0, 0);

        _spotDlLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Margin = new Padding(0, 2, 0, 2)
        };
        _spotifyDirectLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Margin = new Padding(0, 2, 0, 6)
        };
        statusLayout.Controls.Add(_spotDlLabel, 0, 1);
        statusLayout.Controls.Add(_spotifyDirectLabel, 0, 2);

        var toolsActionRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0)
        };
        _updateToolsButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonUpdateTools"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 8, 0)
        };
        _refreshStatusButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonRefreshStatus"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 10, 0)
        };
        _toolUpdateStatusLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(340, 0),
            Margin = new Padding(0, 5, 0, 0),
            ForeColor = SystemColors.ControlDarkDark
        };
        toolsActionRow.Controls.Add(_updateToolsButton);
        toolsActionRow.Controls.Add(_refreshStatusButton);
        toolsActionRow.Controls.Add(_toolUpdateStatusLabel);
        statusLayout.Controls.Add(toolsActionRow, 0, 3);
        statusGroup.Controls.Add(statusLayout);

        // 2. Access key
        var keyGroup = CreateGroup(TrayStrings.Get("Form_GroupKey"));
        var keyLayout = CreateInnerTable();
        keyLayout.Controls.Add(new Label
        {
            Text = TrayStrings.Get("Form_KeyHint"),
            AutoSize = true,
            MaximumSize = new Size(605, 0),
            ForeColor = SystemColors.ControlDarkDark,
            Font = _smallFont,
            Margin = new Padding(0, 0, 0, 6)
        }, 0, 0);

        var keyInputRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Margin = new Padding(0, 0, 0, 4)
        };
        keyInputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        keyInputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyInputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _apiKeyTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Font = _monoFont,
            Margin = new Padding(0, 2, 8, 2)
        };
        _copyKeyButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonCopy"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 6, 0)
        };
        _generateKeyButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonGenerateKey"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0)
        };
        keyInputRow.Controls.Add(_apiKeyTextBox, 0, 0);
        keyInputRow.Controls.Add(_copyKeyButton, 1, 0);
        keyInputRow.Controls.Add(_generateKeyButton, 2, 0);
        keyLayout.Controls.Add(keyInputRow, 0, 1);

        _keyFeedbackLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(605, 0),
            Margin = new Padding(0, 2, 0, 0)
        };
        keyLayout.Controls.Add(_keyFeedbackLabel, 0, 2);
        keyGroup.Controls.Add(keyLayout);

        // 3. Address for your phone and pairing QR code
        var addressGroup = CreateGroup(TrayStrings.Get("Form_GroupAddress"));
        var addressContentGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Margin = new Padding(0)
        };
        addressContentGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        addressContentGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var addressLayout = CreateInnerTable();
        addressLayout.Controls.Add(new Label
        {
            Text = TrayStrings.Get("Form_AddressHint"),
            AutoSize = true,
            MaximumSize = new Size(425, 0),
            ForeColor = SystemColors.ControlDarkDark,
            Font = _smallFont,
            Margin = new Padding(0, 0, 0, 6)
        }, 0, 0);

        _addressesListView = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 128,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, 6)
        };
        _addressesListView.Columns.Add(TrayStrings.Get("Form_ColumnConnection"), 205);
        _addressesListView.Columns.Add(TrayStrings.Get("Form_ColumnAddress"), 230);
        addressLayout.Controls.Add(_addressesListView, 0, 1);

        var addressButtonRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0)
        };
        _copyAddressButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonCopyAddress"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 8, 0)
        };
        _refreshAddressesButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonRefreshAddresses"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 10, 0)
        };
        _addressFeedbackLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(200, 0),
            Margin = new Padding(0, 5, 0, 0),
            ForeColor = SystemColors.ControlDarkDark
        };
        addressButtonRow.Controls.Add(_copyAddressButton);
        addressButtonRow.Controls.Add(_refreshAddressesButton);
        addressButtonRow.Controls.Add(_addressFeedbackLabel);
        addressLayout.Controls.Add(addressButtonRow, 0, 2);

        var qrPanel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = new Padding(14, 0, 0, 0)
        };
        qrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _qrPictureBox = new PictureBox
        {
            Size = new Size(156, 156),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 4)
        };
        _qrCaptionLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(162, 0),
            Font = _smallFont,
            ForeColor = SystemColors.ControlDarkDark,
            Margin = new Padding(0)
        };
        qrPanel.Controls.Add(_qrPictureBox, 0, 0);
        qrPanel.Controls.Add(_qrCaptionLabel, 0, 1);

        addressContentGrid.Controls.Add(addressLayout, 0, 0);
        addressContentGrid.Controls.Add(qrPanel, 1, 0);
        addressGroup.Controls.Add(addressContentGrid);

        // 4. Settings
        var settingsGroup = CreateGroup(TrayStrings.Get("Form_GroupSettings"));
        var settingsLayout = CreateInnerTable();

        var portRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 6)
        };
        portRow.Controls.Add(new Label
        {
            Text = TrayStrings.Get("Form_PortLabel"),
            AutoSize = true,
            Margin = new Padding(0, 5, 8, 0)
        });
        _portTextBox = new TextBox
        {
            Width = 85,
            Margin = new Padding(0, 2, 10, 0)
        };
        _portFeedbackLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(410, 0),
            Margin = new Padding(0, 5, 0, 0)
        };
        portRow.Controls.Add(_portTextBox);
        portRow.Controls.Add(_portFeedbackLabel);
        settingsLayout.Controls.Add(portRow, 0, 0);

        _autostartCheckBox = new CheckBox
        {
            Text = TrayStrings.Get("Form_CheckAutostart"),
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        _discoveryCheckBox = new CheckBox
        {
            Text = TrayStrings.Get("Form_CheckDiscovery"),
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        _globalWarningLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(605, 0),
            ForeColor = Color.FromArgb(0x9A, 0x4A, 0x00),
            Margin = new Padding(0, 4, 0, 0)
        };
        settingsLayout.Controls.Add(_autostartCheckBox, 0, 1);
        settingsLayout.Controls.Add(_discoveryCheckBox, 0, 2);
        settingsLayout.Controls.Add(_globalWarningLabel, 0, 3);
        settingsGroup.Controls.Add(settingsLayout);

        // 5. App updates (hidden when the window is opened without an update coordinator)
        var updatesGroup = CreateGroup(TrayStrings.Get("Update_GroupTitle"));
        var updatesLayout = CreateInnerTable();
        _versionLabel = new Label
        {
            AutoSize = true,
            Font = _boldFont,
            Margin = new Padding(0, 2, 0, 4)
        };
        _updateStatusLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(605, 0),
            Margin = new Padding(0, 0, 0, 6)
        };
        var updateButtonsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        _checkUpdatesButton = new Button
        {
            Text = TrayStrings.Get("Update_CheckButton"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 0, 8, 0)
        };
        _installUpdateButton = new Button
        {
            Text = TrayStrings.Get("Update_InstallButton"),
            AutoSize = true,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0)
        };
        updateButtonsRow.Controls.Add(_checkUpdatesButton);
        updateButtonsRow.Controls.Add(_installUpdateButton);
        _autoCheckBox = new CheckBox
        {
            Text = TrayStrings.Get("Update_AutoCheck"),
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 0)
        };
        updatesLayout.Controls.Add(_versionLabel, 0, 0);
        updatesLayout.Controls.Add(_updateStatusLabel, 0, 1);
        updatesLayout.Controls.Add(updateButtonsRow, 0, 2);
        updatesLayout.Controls.Add(_autoCheckBox, 0, 3);
        updatesGroup.Controls.Add(updatesLayout);
        updatesGroup.Visible = _updates is not null;

        // 6. Footer buttons
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Margin = new Padding(0, 10, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        footer.Controls.Add(new Label
        {
            Text = TrayStrings.Get("Form_FooterNote"),
            AutoSize = true,
            ForeColor = SystemColors.ControlDarkDark,
            Font = _smallFont,
            Margin = new Padding(0, 8, 8, 0)
        }, 0, 0);

        _saveButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonSave"),
            Width = 105,
            Height = 30,
            Margin = new Padding(0, 0, 8, 0)
        };
        _cancelButton = new Button
        {
            Text = TrayStrings.Get("Form_ButtonCancel"),
            Width = 95,
            Height = 30,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(0)
        };
        footer.Controls.Add(_saveButton, 1, 0);
        footer.Controls.Add(_cancelButton, 2, 0);

        root.Controls.Add(statusGroup, 0, 0);
        root.Controls.Add(keyGroup, 0, 1);
        root.Controls.Add(addressGroup, 0, 2);
        root.Controls.Add(settingsGroup, 0, 3);
        root.Controls.Add(updatesGroup, 0, 4);
        root.Controls.Add(footer, 0, 5);
        Controls.Add(root);

        AcceptButton = _saveButton;
        CancelButton = _cancelButton;

        WireEvents();
        _viewModel.Load();
        SyncFromViewModel();
        WireUpdates();
    }

    /// <summary>Settings that need a restart were saved, also when the window was then closed with Cancel.</summary>
    public bool NeedsServerRestart { get; private set; }

    /// <summary>Asks whether to update the firewall rule (a message box; tests answer themselves).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, bool> ConfirmFirewallUpdate { get; set; } = text => MessageBox.Show(
        ActiveForm,
        text,
        TrayStrings.Get("AppName"),
        MessageBoxButtons.YesNo,
        MessageBoxIcon.Question) == DialogResult.Yes;

    internal string GlobalWarningText => _globalWarningLabel.Text;

    internal Task ClickSaveAsync() => HandleSaveClickAsync();

    internal string? CurrentPairingUri => _lastQrPayload;

    internal bool HasQrImage => _qrPictureBox.Image is not null;

    internal string UpdateVersionText => _versionLabel.Text;

    internal string UpdateStatusText => _updateStatusLabel.Text;

    internal bool UpdateAutoCheckChecked => _autoCheckBox.Checked;

    internal bool CanCheckForUpdates => _checkUpdatesButton.Enabled;

    internal bool CanInstallUpdate => _installOffered && _installUpdateButton.Enabled;

    internal string InstallUpdateText => _installUpdateButton.Text;

    internal Task ClickCheckForUpdatesAsync() => CheckForUpdatesAsync();

    internal void SetUpdateAutoCheck(bool enabled) => _autoCheckBox.Checked = enabled;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = RefreshDiagnosticsSafelyAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_disposed)
        {
            _lifetimeCts.Cancel();
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _viewModel.StateChanged -= OnViewModelStateChanged;
            if (_updates is not null)
            {
                _updates.StateChanged -= OnUpdateStateChanged;
                _updates.InstallerStarted -= OnInstallerStarted;
            }

            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
            _boldFont.Dispose();
            _monoFont.Dispose();
            _smallFont.Dispose();
            ReplaceQrImage(null);
        }

        base.Dispose(disposing);
    }

    private void WireEvents()
    {
        _viewModel.StateChanged += OnViewModelStateChanged;

        _apiKeyTextBox.TextChanged += (_, _) =>
        {
            if (_syncingFromViewModel)
            {
                return;
            }

            _transientKeyNotice = null;
            _viewModel.ApiKey = _apiKeyTextBox.Text;
        };
        _portTextBox.TextChanged += (_, _) =>
        {
            if (!_syncingFromViewModel)
            {
                _viewModel.PortText = _portTextBox.Text;
            }
        };
        _autostartCheckBox.CheckedChanged += (_, _) =>
        {
            if (!_syncingFromViewModel)
            {
                _viewModel.AutostartEnabled = _autostartCheckBox.Checked;
            }
        };
        _discoveryCheckBox.CheckedChanged += (_, _) =>
        {
            if (!_syncingFromViewModel)
            {
                _viewModel.DiscoveryEnabled = _discoveryCheckBox.Checked;
            }
        };

        _generateKeyButton.Click += (_, _) =>
        {
            _transientKeyNotice = null;
            _viewModel.GenerateNewKey();
        };
        _copyKeyButton.Click += (_, _) => CopyApiKey();
        _copyAddressButton.Click += (_, _) => CopySelectedAddress();
        _addressesListView.DoubleClick += (_, _) => CopySelectedAddress();
        _addressesListView.SelectedIndexChanged += (_, _) =>
        {
            _copyAddressButton.Enabled = _addressesListView.SelectedItems.Count > 0;
            if (!_syncingFromViewModel)
            {
                SyncPairingQr();
            }
        };
        _refreshAddressesButton.Click += (_, _) =>
        {
            _transientAddressNotice = null;
            _viewModel.RefreshAddresses();
        };
        _refreshStatusButton.Click += (_, _) => _ = RefreshDiagnosticsSafelyAsync();
        _updateToolsButton.Click += (_, _) => _ = UpdateToolsSafelyAsync();
        _saveButton.Click += async (_, _) => await HandleSaveClickAsync();
    }

    private void OnViewModelStateChanged()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(SyncFromViewModel);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
        else
        {
            SyncFromViewModel();
        }
    }

    internal void SyncFromViewModel()
    {
        _syncingFromViewModel = true;
        try
        {
            if (!string.Equals(_apiKeyTextBox.Text, _viewModel.ApiKey, StringComparison.Ordinal))
            {
                _apiKeyTextBox.Text = _viewModel.ApiKey;
            }

            if (!string.Equals(_portTextBox.Text, _viewModel.PortText, StringComparison.Ordinal))
            {
                _portTextBox.Text = _viewModel.PortText;
            }

            _autostartCheckBox.Checked = _viewModel.AutostartEnabled;
            _discoveryCheckBox.Checked = _viewModel.DiscoveryEnabled;

            _statusDot.BackColor = _viewModel.ServerState switch
            {
                ServerHostState.Running => Color.FromArgb(0x2E, 0xC4, 0x5A),
                ServerHostState.MissingApiKey => Color.FromArgb(0xFF, 0xB3, 0x00),
                ServerHostState.Failed => Color.FromArgb(0xE5, 0x39, 0x35),
                _ => Color.FromArgb(0x9E, 0x9E, 0x9E)
            };
            _serverStatusLabel.Text = _viewModel.ServerStatusText;
            _spotDlLabel.Text = TrayStrings.Format("Form_SpotDlPrefix", _viewModel.SpotDlStatusText);
            _spotifyDirectLabel.Text = TrayStrings.Format("Form_SpotifyDirectPrefix", _viewModel.SpotifyDirectStatusText);

            _updateToolsButton.Enabled = _viewModel.CanUpdateTools;
            _refreshStatusButton.Enabled = !_viewModel.IsUpdatingTools;
            _toolUpdateStatusLabel.Text = _viewModel.ToolUpdateStatusText;

            SyncKeyFeedback();
            SyncAddresses();
            SyncPortFeedback();
            SyncGlobalWarning();
            SyncPairingQr();

            _copyKeyButton.Enabled = !string.IsNullOrWhiteSpace(_viewModel.ApiKey);
            _saveButton.Enabled = _viewModel.CanSave;
        }
        finally
        {
            _syncingFromViewModel = false;
        }
    }

    private void SyncKeyFeedback()
    {
        if (_viewModel.ApiKeyError is not null)
        {
            _keyFeedbackLabel.ForeColor = Color.FromArgb(0xC6, 0x28, 0x28);
            _keyFeedbackLabel.Text = _viewModel.ApiKeyError;
        }
        else if (_transientKeyNotice is not null)
        {
            _keyFeedbackLabel.ForeColor = Color.FromArgb(0x1B, 0x5E, 0x20);
            _keyFeedbackLabel.Text = _transientKeyNotice;
        }
        else if (_viewModel.ShowKeyChangedWarning)
        {
            _keyFeedbackLabel.ForeColor = Color.FromArgb(0x9A, 0x4A, 0x00);
            _keyFeedbackLabel.Text = _viewModel.KeyWarningText;
        }
        else
        {
            _keyFeedbackLabel.Text = string.Empty;
        }
    }

    private void SyncAddresses()
    {
        var previousSelected = _addressesListView.SelectedItems.Count > 0
            ? _addressesListView.SelectedItems[0].SubItems[1].Text
            : null;

        _addressesListView.BeginUpdate();
        try
        {
            _addressesListView.Items.Clear();
            foreach (var option in _viewModel.Addresses)
            {
                var item = new ListViewItem(option.Label);
                item.SubItems.Add(option.Url);
                if (string.Equals(option.Url, previousSelected, StringComparison.Ordinal))
                {
                    item.Selected = true;
                }

                _addressesListView.Items.Add(item);
            }

            if (_addressesListView.Items.Count > 0 && _addressesListView.SelectedItems.Count == 0)
            {
                _addressesListView.Items[0].Selected = true;
            }
        }
        finally
        {
            _addressesListView.EndUpdate();
        }

        _copyAddressButton.Enabled = _addressesListView.SelectedItems.Count > 0;
        if (_viewModel.Addresses.Count == 0)
        {
            _addressFeedbackLabel.ForeColor = Color.FromArgb(0x9A, 0x4A, 0x00);
            _addressFeedbackLabel.Text = TrayStrings.Get("Form_NoNetworkAddress");
        }
        else if (_transientAddressNotice is not null)
        {
            _addressFeedbackLabel.ForeColor = Color.FromArgb(0x1B, 0x5E, 0x20);
            _addressFeedbackLabel.Text = _transientAddressNotice;
        }
        else
        {
            _addressFeedbackLabel.ForeColor = SystemColors.ControlDarkDark;
            _addressFeedbackLabel.Text = string.Empty;
        }
    }

    private void SyncPortFeedback()
    {
        if (_viewModel.PortError is not null)
        {
            _portFeedbackLabel.ForeColor = Color.FromArgb(0xC6, 0x28, 0x28);
            _portFeedbackLabel.Text = _viewModel.PortError;
        }
        else
        {
            _portFeedbackLabel.ForeColor = SystemColors.ControlDarkDark;
            _portFeedbackLabel.Text = TrayStrings.Get("Form_PortHint");
        }
    }

    private void SyncGlobalWarning()
    {
        var message = _viewModel.SaveError
            ?? _viewModel.FirewallWarning
            ?? _viewModel.LoadWarning
            ?? _viewModel.LocalOverrideWarning;

        _globalWarningLabel.ForeColor = _viewModel.SaveError is not null
            ? Color.FromArgb(0xC6, 0x28, 0x28)
            : Color.FromArgb(0x9A, 0x4A, 0x00);
        _globalWarningLabel.Text = message ?? string.Empty;
        _globalWarningLabel.Visible = !string.IsNullOrEmpty(message);
    }

    private void SyncPairingQr()
    {
        if (_viewModel.PortError is not null)
        {
            ReplaceQrImage(null);
            _lastQrPayload = null;
            _qrCaptionLabel.ForeColor = Color.FromArgb(0x9A, 0x4A, 0x00);
            _qrCaptionLabel.Text = TrayStrings.Get("Form_QrInvalidPort");
            return;
        }

        var selectedUrl = GetSelectedAddressUrl();

        if (!PairingUriBuilder.TryBuild(selectedUrl, _viewModel.ApiKey, out var pairingUri, out var error))
        {
            ReplaceQrImage(null);
            _lastQrPayload = null;
            _qrCaptionLabel.ForeColor = Color.FromArgb(0x9A, 0x4A, 0x00);
            _qrCaptionLabel.Text = error ?? TrayStrings.Get("Form_QrMissingData");
            return;
        }

        if (!string.Equals(_lastQrPayload, pairingUri, StringComparison.Ordinal) || _qrPictureBox.Image is null)
        {
            var nextImage = PairingQrRenderer.Render(pairingUri);
            ReplaceQrImage(nextImage);
            _lastQrPayload = pairingUri;
        }

        _qrCaptionLabel.ForeColor = SystemColors.ControlDarkDark;
        _qrCaptionLabel.Text = TrayStrings.Get("Form_QrScanCaption");
    }

    private string? GetSelectedAddressUrl()
    {
        if (_addressesListView.SelectedItems.Count > 0)
        {
            return _addressesListView.SelectedItems[0].SubItems[1].Text;
        }

        foreach (ListViewItem item in _addressesListView.Items)
        {
            if (item.Selected && item.SubItems.Count > 1)
            {
                return item.SubItems[1].Text;
            }
        }

        return null;
    }

    private void ReplaceQrImage(Image? nextImage)
    {
        var previous = _qrPictureBox.Image;
        _qrPictureBox.Image = nextImage;
        previous?.Dispose();
    }

    private void CopyApiKey()
    {
        var key = _viewModel.ApiKey.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        Clipboard.SetText(key);
        _transientKeyNotice = TrayStrings.Get("Form_KeyCopied");
        SyncFromViewModel();
    }

    private void CopySelectedAddress()
    {
        if (_addressesListView.SelectedItems.Count == 0)
        {
            return;
        }

        var url = _addressesListView.SelectedItems[0].SubItems[1].Text;
        Clipboard.SetText(url);
        _transientAddressNotice = TrayStrings.Format("Form_AddressCopied", url);
        SyncFromViewModel();
    }

    private async Task HandleSaveClickAsync()
    {
        var portBefore = _viewModel.ReadSavedPort();
        var result = _viewModel.Save();
        if (!result.Saved)
        {
            return;
        }

        // Kept when the window stays open because of the firewall: the settings are saved already.
        NeedsServerRestart |= result.NeedsServerRestart;
        if (_viewModel.GetFirewallPortToOffer(portBefore) is { } port && !await UpdateFirewallAsync(port))
        {
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Offers to update the firewall rule; false keeps the window open with the reason and what to do.</summary>
    private async Task<bool> UpdateFirewallAsync(int port)
    {
        if (!ConfirmFirewallUpdate(TrayStrings.Format("Form_FirewallQuestion", port)))
        {
            _viewModel.DeclineFirewallUpdate(port);
            return false;
        }

        Enabled = false;
        try
        {
            return await _viewModel.UpdateFirewallAsync(port);
        }
        finally
        {
            if (!IsDisposed)
            {
                Enabled = true;
            }
        }
    }

    private void WireUpdates()
    {
        if (_updates is null)
        {
            return;
        }

        _autoCheckBox.Checked = _updates.AutoCheckEnabled;
        _autoCheckBox.CheckedChanged += (_, _) =>
        {
            // Saved at once, apart from Save: the setting lives in Server:Updates, not in the server settings.
            var error = _updates.SetAutoCheck(_autoCheckBox.Checked);
            if (error is not null)
            {
                _updateStatusLabel.Text = TrayStrings.Format("Update_AutoCheckSaveError", error);
                _updateStatusLabel.ForeColor = Color.Firebrick;
            }
        };
        _checkUpdatesButton.Click += async (_, _) => await CheckForUpdatesAsync();
        _installUpdateButton.Click += async (_, _) => await InstallUpdateAsync();
        _updates.StateChanged += OnUpdateStateChanged;
        _updates.InstallerStarted += OnInstallerStarted;
        ApplyUpdateState(_updates.State);
    }

    private void OnUpdateStateChanged(UpdateState state)
    {
        if (_disposed || IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => ApplyUpdateState(state));
            }
            catch (InvalidOperationException)
            {
                // The window is closing.
            }
        }
        else
        {
            ApplyUpdateState(state);
        }
    }

    private void ApplyUpdateState(UpdateState state)
    {
        if (_disposed || IsDisposed)
        {
            return;
        }

        var presentation = UpdatePresenter.Present(state);
        _versionLabel.Text = presentation.VersionText;
        _updateStatusLabel.Text = presentation.StatusText;
        _updateStatusLabel.ForeColor = presentation.IsError ? Color.Firebrick : SystemColors.ControlText;
        _checkUpdatesButton.Enabled = presentation.CanCheck;
        _installOffered = state.AvailableRelease is not null;
        _installUpdateButton.Visible = _installOffered;
        _installUpdateButton.Enabled = presentation.CanInstall;
        _installUpdateButton.Text = presentation.InstallButtonText;
    }

    private void OnInstallerStarted()
    {
        if (_disposed || IsDisposed)
        {
            return;
        }

        // The app closes for the installer; close this window without saving.
        void CloseForInstall()
        {
            if (!IsDisposed)
            {
                NeedsServerRestart = false;
                DialogResult = DialogResult.Cancel;
                Close();
            }
        }

        if (InvokeRequired)
        {
            BeginInvoke(CloseForInstall);
        }
        else
        {
            CloseForInstall();
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updates is null)
        {
            return;
        }

        try
        {
            await _updates.CheckNowAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updates is null)
        {
            return;
        }

        // Not tied to the window: closing it does not stop a download that the user started.
        await _updates.InstallAsync();
    }

    private async Task RefreshDiagnosticsSafelyAsync()
    {
        try
        {
            await _viewModel.RefreshDiagnosticsAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task UpdateToolsSafelyAsync()
    {
        try
        {
            await _viewModel.UpdateToolsAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static GroupBox CreateGroup(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(12, 8, 12, 10),
        Margin = new Padding(0, 0, 0, 10)
    };

    private static TableLayoutPanel CreateInnerTable()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }
}
