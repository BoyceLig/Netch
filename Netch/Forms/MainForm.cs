using Microsoft.VisualStudio.Threading;
using Microsoft.Win32;
using Netch.Controllers;
using Netch.Enums;
using Netch.Forms.ModeForms;
using Netch.Interfaces;
using Netch.Servers;
using Netch.Models;
using Netch.Models.Modes;
using Netch.Properties;
using Netch.Services;
using Netch.Utils;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Netch.Forms;

[Fody.ConfigureAwait(true)]
public partial class MainForm : Form
{
    #region Start

    private readonly Dictionary<string, object> _mainFormText = new();
    private readonly ToolTip _actionToolTip;

    private bool _textRecorded;
    private bool _updatingComboItems;
    private Server[] _allServers = [];
    private Mode[] _allModes = [];
    private Server? _selectedServer;
    private Mode? _selectedMode;

    public MainForm()
    {
        InitializeComponent();
        _actionToolTip = new ToolTip(components);
        NotifyIcon.Icon = Icon = Resources.icon;

        AddAddServerToolStripMenuItems();
        InitializeStyle();

        #region i18N Translations

        if (Flags.NoSupport)
            _mainFormText.Add(Name, new[] { "{0} ({1})", "Netch", "No Support" });

        ArgumentException.ThrowIfNullOrEmpty(UninstallServiceToolStripMenuItem.Name);

        _mainFormText.Add(UninstallServiceToolStripMenuItem.Name, new[] { "Uninstall {0}", "NF Service" });

        #endregion

        // 监听电源事件
        SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
        Disposed += (_, _) =>
        {
            SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            CancelConnectionTests();
            foreach (var server in _observedDelayServers)
                server.DelayChanged -= Server_DelayChanged;
            _observedDelayServers.Clear();
        };
    }

    private void AddAddServerToolStripMenuItems()
    {
        foreach (var serversUtil in ServerHelper.ServerUtilDictionary.Values
                     .Where(i => !string.IsNullOrEmpty(i.FullName))
                     .OrderBy(i => i.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var fullName = serversUtil.FullName;
            var control = new ToolStripMenuItem
            {
                Name = $"Add{fullName}ServerToolStripMenuItem",
                Size = new Size(259, 22),
                Text = i18N.TranslateFormat("Add [{0}] Server", fullName),
                Tag = serversUtil
            };

            _mainFormText.Add(control.Name, new[] { "Add [{0}] Server", fullName });
            control.Click += AddServerToolStripMenuItem_Click;
            ServerToolStripMenuItem.DropDownItems.Add(control);
        }
    }

    private void MainForm_Load(object sender, EventArgs e)
    {
        // 计算 ComboBox绘制 目标宽度
        RecordSize();

        LoadServers();
        DelayTestHelper.UpdateTick(true);

        ModeService.Instance.Load();

        // 加载翻译
        TranslateControls();

        // 隐藏 ConnectivityStatusLabel
        ConnectivityStatusVisible(false);

        // 加载快速配置
        LoadProfiles();

        // 检查更新
        if (Global.Settings.CheckUpdateWhenOpened)
            CheckUpdateAsync().Forget();

        // 检查订阅更新
        if (Global.Settings.UpdateServersWhenOpened)
            UpdateServersFromSubscriptionAsync().Forget();

        // 打开软件时启动加速，产生开始按钮点击事件
        if (Global.Settings.StartWhenOpened)
            ControlButton.PerformClick();

        Program.SingleInstance.StartListenServer();
    }

    private int ScaleSize(int value) => (int)Math.Round(value * DeviceDpi / 96F);

    private void InitializeStyle()
    {
        AutoSize = false;
        UiTheme.Apply(this);
        UiTheme.Apply(NotifyMenu);
        UiTheme.PrimaryButton(ControlButton);

        MenuStrip.Padding = new Padding(ScaleSize(12), ScaleSize(6), ScaleSize(12), ScaleSize(6));
        StatusStrip.Padding = new Padding(ScaleSize(12), ScaleSize(5), ScaleSize(12), ScaleSize(5));
        flowLayoutPanel1.WrapContents = false;
        flowLayoutPanel1.MinimumSize = new Size(ScaleSize(768), 0);
        ConfigurationGroupBox.Width = ProfileGroupBox.Width = ButtomControlContainerControl.Width = ScaleSize(762);
        ConfigurationGroupBox.Padding = ProfileGroupBox.Padding = new Padding(ScaleSize(12), ScaleSize(8), ScaleSize(12), ScaleSize(12));
        ConfigurationGroupBox.Margin = new Padding(ScaleSize(3), 0, ScaleSize(3), 0);
        ProfileGroupBox.Margin = new Padding(ScaleSize(3), ScaleSize(12), ScaleSize(3), 0);
        configLayoutPanel.Dock = ProfileTable.Dock = DockStyle.Top;
        configLayoutPanel.ColumnStyles.Clear();
        configLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        configLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        configLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScaleSize(128)));
        foreach (Control control in configLayoutPanel.Controls)
            control.Margin = new Padding(ScaleSize(4));
        foreach (var combo in new[] { ServerComboBox, ModeComboBox })
            combo.ItemHeight = Math.Max(combo.Font.Height + ScaleSize(8), ScaleSize(26));
        foreach (var actions in new[] { tableLayoutPanel2, tableLayoutPanel3 })
        {
            actions.Anchor = AnchorStyles.Left;
            actions.Size = new Size(ScaleSize(120), ScaleSize(30));
        }
        foreach (var action in new[] { EditServerPictureBox, DeleteServerPictureBox, SpeedPictureBox, CopyLinkPictureBox, EditModePictureBox, DeleteModePictureBox })
            action.FlatAppearance.BorderSize = 0;

        ButtomControlContainerControl.Height = ScaleSize(48);
        ButtomControlContainerControl.Margin = new Padding(ScaleSize(3), ScaleSize(8), ScaleSize(3), 0);
        SettingsButton.Size = new Size(ScaleSize(96), ScaleSize(36));
        SettingsButton.Location = new Point(0, ScaleSize(6));
        SettingsButton.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        ControlButton.Size = new Size(ScaleSize(108), ScaleSize(36));
        ControlButton.Location = new Point(ButtomControlContainerControl.Width - ControlButton.Width, ScaleSize(6));
        ControlButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        UpdateMainLayout();
    }

    private void UpdateMainLayout()
    {
        ConfigurationGroupBox.Height = configLayoutPanel.PreferredSize.Height +
            ConfigurationGroupBox.Height - ConfigurationGroupBox.DisplayRectangle.Height;
        ProfileGroupBox.Height = ProfileTable.PreferredSize.Height + ProfileGroupBox.Height - ProfileGroupBox.DisplayRectangle.Height;
        flowLayoutPanel1.Location = new Point(ScaleSize(16), MenuStrip.Bottom + ScaleSize(12));
        flowLayoutPanel1.PerformLayout();
        ClientSize = new Size(flowLayoutPanel1.Right + ScaleSize(16), flowLayoutPanel1.Bottom + ScaleSize(12) + StatusStrip.Height);
    }

    private void RecordSize()
    {
        RecordDelaySize();
        UpdateMainLayout();
    }

    private void TranslateControls()
    {
        #region Record English

        if (!_textRecorded)
        {
            void RecordText(Component component)
            {
                try
                {
                    switch (component)
                    {
                        case TextBoxBase:
                        case ListControl:
                        case SearchableSelector:
                            break;
                        case Control c:
                            if (string.IsNullOrWhiteSpace(c.Name) || _mainFormText.ContainsKey(c.Name) || string.IsNullOrWhiteSpace(c.Text))
                            {
                                //Log.Warning(c.Name + "    " + c.Text + "重复");
                                break;
                            }
                            _mainFormText.Add(c.Name, c.Text);
                            break;
                        case ToolStripItem c:
                            //Log.Verbose(c.Name);
                            if (string.IsNullOrWhiteSpace(c.Name) || _mainFormText.ContainsKey(c.Name) || string.IsNullOrWhiteSpace(c.Text))
                            {
                                //Log.Warning(c.Name + "    " + c.Text + "重复");
                                break;
                            }
                            _mainFormText.Add(c.Name, c.Text);
                            break;
                    }
                }
                catch (ArgumentException)
                {
                    // ignored
                }
            }

            Utils.Utils.ComponentIterator(this, RecordText);
            Utils.Utils.ComponentIterator(NotifyMenu, RecordText);
            _textRecorded = true;
        }

        #endregion

        #region Translate

        void TranslateText(Component component)
        {
            switch (component)
            {
                case TextBoxBase:
                case ListControl:
                case SearchableSelector:
                    break;
                case Control c:
                    if (_mainFormText.ContainsKey(c.Name))
                        c.Text = ControlText(c.Name);

                    break;
                case ToolStripItem c:
                    if (!string.IsNullOrWhiteSpace(c.Name) && _mainFormText.ContainsKey(c.Name))
                        c.Text = ControlText(c.Name);

                    break;
            }

            string ControlText(string name)
            {
                var value = _mainFormText[name];
                if (value.Equals(string.Empty))
                    return string.Empty;

                if (value is object[] values)
                    return i18N.TranslateFormat((string)values.First(), values.Skip(1).ToArray());

                return i18N.Translate(value);
            }
        }

        Utils.Utils.ComponentIterator(this, TranslateText);
        Utils.Utils.ComponentIterator(NotifyMenu, TranslateText);

        #endregion

        UsedBandwidthLabel.Text = $@"{i18N.Translate("Used", ": ")}0 KB";
        State = State;
        VersionLabel.Text = UpdateChecker.Version;
        foreach (var (button, text) in new[]
        {
            (EditServerPictureBox, "Edit server"), (DeleteServerPictureBox, "Delete server"),
            (SpeedPictureBox, "Test server delay"), (CopyLinkPictureBox, "Copy share link"),
            (EditModePictureBox, "Edit mode"), (DeleteModePictureBox, "Delete mode")
        })
        {
            button.AccessibleName = i18N.Translate(text);
            _actionToolTip.SetToolTip(button, button.AccessibleName);
        }
        RecordDelaySize();
        ServerComboBox.RefreshItems();
        UpdateMainLayout();
    }

    #endregion

    #region Controls

    #region MenuStrip

    #region Server

    private async void ImportServersFromClipboardToolStripMenuItem_Click(object sender, EventArgs e)
    {
        var texts = Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(texts))
            return;

        var servers = ShareLink.ParseText(texts);
        foreach (var server in servers)
            server.Group = Constants.DefaultGroup;

        Global.Settings.Server.AddRange(servers);
        NotifyTip(i18N.TranslateFormat("Import {0} server(s) form Clipboard", servers.Count));

        LoadServers();
        await Configuration.SaveAsync();
    }

    private async void AddServerToolStripMenuItem_Click([NotNull] object? sender, EventArgs? e)
    {
        if (sender == null)
            throw new ArgumentNullException(nameof(sender));

        var util = (IServerUtil?)((ToolStripMenuItem)sender).Tag;
        ArgumentNullException.ThrowIfNull(util);
        Enabled = false;
        try
        {
            util.Create();
        }
        finally
        {
            Enabled = true;
            Activate();
        }

        LoadServers();
        await Configuration.SaveAsync();
    }

    #endregion

    #region Mode

    private void CreateProcessModeToolStripButton_Click(object sender, EventArgs e)
    {
        using var form = new ProcessForm();
        form.ShowDialog(this);
    }

    private void createRouteTableModeToolStripMenuItem_Click(object sender, EventArgs e)
    {
        using var form = new RouteForm();
        form.ShowDialog(this);
    }

    private void ReloadModesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Enabled = false;
        try
        {
            ModeService.Instance.Load();
        }
        finally
        {
            Enabled = true;
        }
    }

    #endregion

    #region Subscription

    private void ManageSubscriptionLinksToolStripMenuItem_Click(object sender, EventArgs e)
    {
        using var form = new SubscriptionForm();
        form.ShowDialog(this);
        LoadServers();
    }

    private void SubscriptionToolStripMenuItem_DropDownOpening(object? sender, EventArgs e)
    {
        UpdateCurrentSubscriptionToolStripMenuItem.Enabled = UpdateCurrentSubscriptionUseProxyToolStripMenuItem.Enabled =
            SubscriptionUtil.FindSubscription(ServerComboBox.SelectedItem as Server)?.Enable == true;
    }

    private async void UpdateCurrentSubscriptionUseProxyToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (ServerComboBox.SelectedItem is Server server &&
            SubscriptionUtil.FindSubscription(server) is { Enable: true } subscription)
            await UpdateSubscriptionsThroughProxyAsync(server, subscription);
    }

    private async void UpdateCurrentSubscriptionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        var subscription = SubscriptionUtil.FindSubscription(ServerComboBox.SelectedItem as Server);
        if (subscription?.Enable != true)
            return;

        await UpdateServersFromSubscriptionAsync(subscription: subscription);
    }

    private async void UpdateServersFromSubscriptionLinksToolStripMenuItem_NoProxy_Click(object sender, EventArgs e)
    {
        Enabled = false;
        await UpdateServersFromSubscriptionAsync();
        Enabled = true;
    }

    [SupportedOSPlatform("windows8.1")]
    private async void UpdateServersToolStripMenuItem_UseProxy_Click(object sender, EventArgs e)
    {
        if (ServerComboBox.SelectedItem is not Server server)
        {
            MessageBoxX.Show(i18N.Translate("Please select a server first"));
            return;
        }
        await UpdateSubscriptionsThroughProxyAsync(server);
    }

    private async Task UpdateSubscriptionsThroughProxyAsync(Server server, Subscription? subscription = null)
    {
        Enabled = false;
        var ownsProxy = MainController.Socks5Server == null;
        try
        {
            if (ownsProxy)
                await MainController.StartAsync(server);

            var proxy = MainController.Socks5Server ?? throw new MessageException(i18N.Translate("The local SOCKS proxy did not start"));
            var address = new UriBuilder("socks5", proxy.Address, proxy.Port).Uri.AbsoluteUri;
            await UpdateServersFromSubscriptionAsync(address, subscription);
        }
        catch (Exception exception)
        {
            MessageBoxX.Show(exception.Message, LogLevel.ERROR);
        }
        finally
        {
            try
            {
                if (ownsProxy)
                    await StopCoreAsync();
            }
            finally
            {
                Enabled = true;
            }
        }
    }

    private async Task UpdateServersFromSubscriptionAsync(string? serverProxy = null, Subscription? subscription = null)
    {
        void DisableItems(bool v)
        {
            MenuStrip.Enabled = ConfigurationGroupBox.Enabled = ProfileGroupBox.Enabled = ControlButton.Enabled = v;
        }

        if (Global.Settings.Subscription.Count <= 0)
        {
            MessageBoxX.Show(i18N.Translate("No subscription link"));
            return;
        }

        StatusText(i18N.Translate("Updating servers"));
        DisableItems(false);

        try
        {
            if (subscription == null)
                await SubscriptionUtil.UpdateServersAsync(serverProxy);
            else if (!await SubscriptionUtil.UpdateSubscriptionAsync(subscription, serverProxy))
            {
                StatusText(i18N.Translate("Subscription was not updated"));
                return;
            }

            LoadServersAfterSubscriptionUpdate();
            await Configuration.SaveAsync();
            StatusText(i18N.Translate("Servers updated"));
        }
        catch (Exception e)
        {
            StatusText(i18N.Translate("Failed"));
            NotifyTip(i18N.Translate("Unhandled update servers error") + "\n" + e.Message, info: false);
            Log.Error(e, "Unhandled Update servers error");
        }
        finally
        {
            DisableItems(true);
        }
    }

    #endregion

    #region Options

    private async void CheckForUpdatesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        void OnNewVersionNotFound(object? o, EventArgs? args)
        {
            NotifyTip(i18N.Translate("Already latest version"));
        }

        void OnNewVersionFoundFailed(object? o, EventArgs? args)
        {
            NotifyTip(i18N.Translate("Check for update failed"), info: false);
        }

        try
        {
            UpdateChecker.NewVersionNotFound += OnNewVersionNotFound;
            UpdateChecker.NewVersionFoundFailed += OnNewVersionFoundFailed;
            await CheckUpdateAsync();
        }
        finally
        {
            UpdateChecker.NewVersionNotFound -= OnNewVersionNotFound;
            UpdateChecker.NewVersionFoundFailed -= OnNewVersionFoundFailed;
        }
    }

    private void V2RayCoreToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://github.com/v2fly/v2ray-core");
    }

    private void XRayCireWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://github.com/XTLS/Xray-core");
    }

    private void TUN2SocksWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://github.com/xjasonlyu/tun2socks");
    }

    private void WinTUNWebSiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://www.wintun.net");
    }

    private void pcap2socksWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://github.com/zhxie/pcap2socks");
    }

    private void SingboxWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open("https://github.com/SagerNet/sing-box");
    }

    private void MihomoWebsiteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open("https://wiki.metacubex.one/");
    }

    private void OpenDirectoryToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open(".\\");
    }

    private async void CleanDNSCacheToolStripMenuItem_Click(object sender, EventArgs e)
    {
        try
        {
            await Task.Run(() =>
            {
                NativeMethods.RefreshDNSCache();
                DnsUtils.ClearCache();
            });

            NotifyTip(i18N.Translate("DNS cache cleanup succeeded"));
        }
        catch (Exception)
        {
            // ignored
        }
        finally
        {
            StatusText();
        }
    }

    private async void UninstallServiceToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Enabled = false;
        StatusText(i18N.TranslateFormat("Uninstalling {0}", "NF Service"));
        try
        {
            var task = Task.Run(NFController.UninstallDriver);

            if (await task)
                NotifyTip(i18N.TranslateFormat("{0} has been uninstalled", "NF Service"));
        }
        finally
        {
            StatusText();
            Enabled = true;
        }
    }

    private void RemoveNetchFirewallRulesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Firewall.RemoveNetchFwRules();
    }

    private void ShowHideConsoleToolStripMenuItem_Click(object sender, EventArgs e)
    {
        var windowStyles = (WINDOW_STYLE)PInvoke.GetWindowLong(new HWND((nint)Program.ConsoleHwnd), WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        var visible = windowStyles.HasFlag(WINDOW_STYLE.WS_VISIBLE);
        PInvoke.ShowWindow(Program.ConsoleHwnd, visible ? SHOW_WINDOW_CMD.SW_HIDE : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
    }

    #endregion

    /// <summary>
    ///     菜单栏强制退出
    /// </summary>
    private void ForceExitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Exit(true);
    }

    private void VersionLabel_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open($"https://github.com/{UpdateChecker.Owner}/{UpdateChecker.Repo}/releases");
    }

    private async void NewVersionLabel_Click(object sender, EventArgs e)
    {
        if (ModifierKeys == Keys.Control || !UpdateChecker.LatestRelease.assets.Any())
        {
            Utils.Utils.Open(UpdateChecker.LatestVersionUrl);
            return;
        }

        if (MessageBoxX.Show(i18N.Translate($"Download and install now?\n\n{UpdateChecker.GetLatestReleaseContent()}"), confirm: true) !=
            DialogResult.OK)
            return;

        NotifyTip(i18N.Translate("Start downloading new version"));
        NewVersionLabel.Enabled = false;
        NewVersionLabel.Text = "...";

        try
        {
            var progress = new Progress<int>();
            progress.ProgressChanged += (_, percentage) => { NewVersionLabel.Text = $"{percentage}%"; };

            string downloadDirectory = Path.Combine(Global.NetchDir, "data");

            var (updateFileName, sha256) = UpdateChecker.GetLatestUpdateFileNameAndHash();
            var updateFileUrl = UpdateChecker.LatestRelease.assets[0].browser_download_url;

            var updateFileFullName = Path.Combine(downloadDirectory, updateFileName);
            var updater = new Updater(updateFileFullName, Global.NetchDir);

            var downloaded = false;
            if (File.Exists(updateFileFullName))
            {
                var fileHash = await Utils.Utils.Sha256CheckSumAsync(updateFileFullName);
                if (fileHash == sha256)
                    downloaded = true;
                else
                    File.Delete(updateFileFullName);
            }

            if (!downloaded)
            {
                try
                {
                    await WebUtil.DownloadFileAsync(updateFileUrl, updateFileFullName, progress);
                }
                catch (Exception e1)
                {
                    Log.Warning(e1, "Download Update File Failed");
                    throw new MessageException($"Download Update File Failed: {e1.Message}");
                }

                var fileHash = await Utils.Utils.Sha256CheckSumAsync(updateFileFullName);
                if (fileHash != sha256)
                    throw new MessageException(i18N.Translate("The downloaded file has the wrong hash"));
            }

            await StopAsync();
            await Configuration.SaveAsync();

            // Update
            await Task.Run(updater.ApplyUpdate);

            // release mutex, exit
            Program.SingleInstance.Dispose();
            Process.Start(Global.NetchExecutable);
            Environment.Exit(0);
        }
        catch (MessageException exception)
        {
            NotifyTip(exception.Message, info: false);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Unhandled Update error");
            NotifyTip(exception.Message, info: false);
        }
        finally
        {
            NewVersionLabel.Visible = false;
            NewVersionLabel.Enabled = true;
        }
    }

    private void AboutToolStripButton_Click(object sender, EventArgs e)
    {
        using var form = new AboutForm();
        form.ShowDialog(this);
    }

    private void fAQToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Utils.Utils.Open("https://docs.netch.org");
    }

    #endregion

    #region ControlButton
    [SupportedOSPlatform("windows8.1")]
    private async void ControlButton_Click(object? sender, EventArgs? e)
    {
        if (!IsWaiting())
        {
            await StopCoreAsync();
            return;
        }

        Configuration.SaveAsync().Forget();

        // 服务器、模式 需选择
        if (ServerComboBox.SelectedItem is not Server server)
        {
            MessageBoxX.Show(i18N.Translate("Please select a server first"));
            return;
        }

        if (ModeComboBox.SelectedItem is not Mode mode)
        {
            MessageBoxX.Show(i18N.Translate("Please select a mode first"));
            return;
        }

        var uiGeneration = ++_connectionUiGeneration;
        var connectionGeneration = MainController.ConnectionGeneration + 1;
        State = State.Starting;

        try
        {
            await MainController.StartAsync(server, mode);
        }
        catch (Exception exception)
        {
            if (uiGeneration != _connectionUiGeneration || IsDisposed)
                return;
            State = State.Stopped;
            StatusText(i18N.Translate("Start failed"));
            MessageBoxX.Show(exception.Message, LogLevel.ERROR);
            return;
        }

        var controller = MainController.ServerController;
        if (uiGeneration != _connectionUiGeneration || State != State.Starting ||
            connectionGeneration != MainController.ConnectionGeneration || controller == null || MainController.Socks5Server == null ||
            !ReferenceEquals(MainController.ServerController, controller))
            return;
        State = State.Started;

        Task.Run(Bandwidth.NetTrafficAsync).Forget();
        DiscoveryNatTypeAsync().Forget();
        HttpConnectAsync().Forget();

        if (Global.Settings.MinimizeWhenStarted)
            Minimize();

        // Preserve the existing started-ping interval and its disabled meaning.
        var cts = new CancellationTokenSource();
        _startedPingCts = cts;
        StartedPingAsync().Forget();

        async Task StartedPingAsync()
        {
            try
            {
                while (IsCurrentConnection(uiGeneration, connectionGeneration, controller) && !cts.IsCancellationRequested)
                {
                    if (Global.Settings.StartedPingInterval >= 0)
                    {
                        await server.PingAsync(cts.Token, background: true);
                        await Task.Delay((int)Math.Min(int.MaxValue, Math.Max(1L, Global.Settings.StartedPingInterval) * 1000), cts.Token);
                    }
                    else
                    {
                        await Task.Delay(5000, cts.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // stopped or restarted
            }
            finally
            {
                if (ReferenceEquals(_startedPingCts, cts))
                    _startedPingCts = null;
                cts.Dispose();
            }
        }
    }

    private CancellationTokenSource? _startedPingCts;
    private long _connectionUiGeneration;

    private bool IsCurrentConnection(long uiGeneration, long connectionGeneration, IServerController? controller)
    {
        return !IsDisposed && State == State.Started && uiGeneration == _connectionUiGeneration &&
            connectionGeneration == MainController.ConnectionGeneration && controller != null &&
            ReferenceEquals(MainController.ServerController, controller);
    }

    #endregion

    #region SettingsButton

    private void SettingsButton_Click(object sender, EventArgs e)
    {
        var oldSettings = Global.Settings.ShallowCopy();

        using var form = new SettingForm(this);
        form.ShowDialog(this);

        if (oldSettings.Language != Global.Settings.Language)
        {
            i18N.Load(Global.Settings.Language);
            TranslateControls();
            ModeService.Instance.Sort();
            LoadProfiles();
        }

        if (oldSettings.DetectionTick != Global.Settings.DetectionTick)
            DelayTestHelper.UpdateTick(true);

        if (oldSettings.ProfileCount != Global.Settings.ProfileCount)
            LoadProfiles();
    }

    #endregion

    #region Server

    private readonly HashSet<Server> _observedDelayServers = new();
    private readonly HashSet<Server> _pendingDelayRefresh = new();

    private void SetSelectorItems<T>(SearchableSelector selector, IReadOnlyCollection<T> items, T? selectedItem) where T : class
    {
        _updatingComboItems = true;
        try
        {
            selector.SetItems(items.Cast<object>(), selectedItem);
        }
        finally
        {
            _updatingComboItems = false;
        }
    }

    private void ComboBox_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_updatingComboItems)
            return;

        if (sender == ServerComboBox)
            _selectedServer = ServerComboBox.SelectedItem as Server;
        else if (sender == ModeComboBox)
            _selectedMode = ModeComboBox.SelectedItem as Mode;
    }

    private void LoadServers()
    {
        foreach (var server in _observedDelayServers)
            server.DelayChanged -= Server_DelayChanged;
        _observedDelayServers.Clear();

        var subscriptionOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < Global.Settings.Subscription.Count; index++)
            subscriptionOrder.TryAdd(Global.Settings.Subscription[index].Remark, index);

        _allServers = Global.Settings.Server
            .Select((server, index) => (Server: server, Index: index))
            .OrderBy(item => subscriptionOrder.TryGetValue(item.Server.Group, out var rank) ? rank : int.MaxValue)
            .ThenBy(item => item.Index)
            .Select(item => item.Server)
            .ToArray();

        foreach (var server in _allServers)
            if (_observedDelayServers.Add(server))
                server.DelayChanged += Server_DelayChanged;

        SelectLastServer();
    }

    private void Server_DelayChanged(object? sender, EventArgs e)
    {
        if (sender is not Server server || IsDisposed || !IsHandleCreated)
            return;
        lock (_pendingDelayRefresh)
        {
            if (!_pendingDelayRefresh.Add(server) || _pendingDelayRefresh.Count != 1)
                return;
        }
        try
        {
            BeginInvoke((Action)(() =>
            {
                HashSet<Server> changed;
                lock (_pendingDelayRefresh)
                {
                    changed = new HashSet<Server>(_pendingDelayRefresh);
                    _pendingDelayRefresh.Clear();
                }
                if (!IsDisposed)
                    ServerComboBox.InvalidateItemRegions(item => item is Server node && changed.Contains(node), GetDelayBadgeBounds);
            }));
        }
        catch (InvalidOperationException)
        {
            lock (_pendingDelayRefresh)
                _pendingDelayRefresh.Clear();
        }
    }

    private void LoadServersAfterSubscriptionUpdate()
    {
        var previous = _selectedServer;
        if (previous != null && !Global.Settings.Server.Contains(previous))
        {
            // Subscription updates replace node objects and invalidate their old list indexes.
            _selectedServer = Global.Settings.Server.FirstOrDefault(server => server.Group == previous.Group &&
                    server.ConfigType == previous.ConfigType && server.Address == previous.Address &&
                    server.Port == previous.Port && server.Remarks == previous.Remarks)
                ?? Global.Settings.Server.FirstOrDefault(server => server.Group == previous.Group);
            Global.Settings.ServerComboBoxSelectedIndex = _selectedServer == null ? -1 : Global.Settings.Server.IndexOf(_selectedServer);
        }
        LoadServers();
    }

    private void SelectLastServer()
    {
        var selected = _selectedServer != null && _allServers.Contains(_selectedServer)
            ? _selectedServer
            : Global.Settings.ServerComboBoxSelectedIndex >= 0 && Global.Settings.ServerComboBoxSelectedIndex < Global.Settings.Server.Count
                ? Global.Settings.Server[Global.Settings.ServerComboBoxSelectedIndex]
                : _allServers.FirstOrDefault();

        _selectedServer = selected;
        Global.Settings.ServerComboBoxSelectedIndex = selected == null ? -1 : Global.Settings.Server.IndexOf(selected);
        SetSelectorItems(ServerComboBox, _allServers, selected);
    }

    private void ServerComboBox_SelectionChangeCommitted(object sender, EventArgs o)
    {
        if (ServerComboBox.SelectedItem is not Server server)
            return;

        _selectedServer = server;
        Global.Settings.ServerComboBoxSelectedIndex = Global.Settings.Server.IndexOf(server);
    }

    private void SelectServer(Server server)
    {
        _selectedServer = server;
        Global.Settings.ServerComboBoxSelectedIndex = Global.Settings.Server.IndexOf(server);
        SetSelectorItems(ServerComboBox, _allServers, server);
    }

    private async void EditServerPictureBox_Click(object sender, EventArgs e)
    {
        // 当前ServerComboBox中至少有一项
        if (!(ServerComboBox.SelectedItem is Server server))
        {
            MessageBoxX.Show(i18N.Translate("Please select a server first"));
            return;
        }

        Enabled = false;
        try
        {
            ServerHelper.GetUtilByTypeName(server.ConfigType.ToString()).Edit(server);
        }
        finally
        {
            Enabled = true;
            Activate();
        }
        LoadServers();
        await Configuration.SaveAsync();
    }

    public async void SpeedPictureBox_Click(object sender, EventArgs e)
    {
        var uiGeneration = _connectionUiGeneration;
        void Enable()
        {
            if (IsDisposed)
                return;
            if (uiGeneration == _connectionUiGeneration)
                StatusText();
        }

        StatusText(i18N.Translate("Testing"));

        if (!IsWaiting() || ModifierKeys == Keys.Control)
        {
            if (ServerComboBox.SelectedItem is Server server)
                await server.PingAsync();

            Enable();
        }
        else
        {
            await DelayTestHelper.PerformTestAsync(true);
            Enable();
        }
    }

    private void CopyLinkPictureBox_Click(object sender, EventArgs e)
    {
        // 当前ServerComboBox中至少有一项
        if (!(ServerComboBox.SelectedItem is Server server))
        {
            MessageBoxX.Show(i18N.Translate("Please select a server first"));
            return;
        }

        try
        {
            //听说巨硬BUG经常会炸，所以Catch一下 :D
            string text;
            if (ModifierKeys == Keys.Control)
                text = ShareLink.GetNetchLink(server);
            else
                text = ShareLink.GetShareLink(server);

            Clipboard.SetText(text);
        }
        catch (Exception)
        {
            // ignored
        }
    }

    private void DeleteServerPictureBox_Click(object sender, EventArgs e)
    {
        // 当前 ServerComboBox 中至少有一项
        if (!(ServerComboBox.SelectedItem is Server server))
        {
            MessageBoxX.Show(i18N.Translate("Please select a server first"));
            return;
        }

        Global.Settings.Server.Remove(server);
        LoadServers();
    }

    #endregion

    #region Mode

    public void LoadModes()
    {
        if (InvokeRequired)
        {
            Invoke(LoadModes);
            return;
        }

        _allModes = Global.Modes.ToArray();
        ModeComboBox.Tag = null;
        SelectLastMode();
    }

    private void SelectLastMode()
    {
        var selected = _selectedMode != null && _allModes.Contains(_selectedMode)
            ? _selectedMode
            : Global.Settings.ModeComboBoxSelectedIndex >= 0 && Global.Settings.ModeComboBoxSelectedIndex < _allModes.Length
                ? _allModes[Global.Settings.ModeComboBoxSelectedIndex]
                : _allModes.FirstOrDefault();

        _selectedMode = selected;
        if (selected != null)
            Global.Settings.ModeComboBoxSelectedIndex = Array.IndexOf(_allModes, selected);
        SetSelectorItems(ModeComboBox, _allModes, selected);
    }

    private void ModeComboBox_SelectionChangeCommitted(object sender, EventArgs o)
    {
        if (ModeComboBox.SelectedItem is not Mode mode)
            return;

        _selectedMode = mode;
        Global.Settings.ModeComboBoxSelectedIndex = Array.IndexOf(_allModes, mode);
    }

    private void SelectMode(Mode mode)
    {
        _selectedMode = mode;
        SetSelectorItems(ModeComboBox, _allModes, mode);
    }

    private void EditModePictureBox_Click(object sender, EventArgs e)
    {
        // 当前ModeComboBox中至少有一项
        if (ModeComboBox.SelectedIndex == -1)
        {
            MessageBoxX.Show(i18N.Translate("Please select a mode first"));
            return;
        }

        var mode = (Mode?)ModeComboBox.SelectedItem;
        ArgumentNullException.ThrowIfNull(mode);
        if (ModifierKeys == Keys.Control)
        {
            Utils.Utils.Open(mode.FullName);
            return;
        }

        switch (mode.Type)
        {
            case ModeType.ProcessMode:
                using (var form = new ProcessForm(mode))
                    form.ShowDialog(this);
                break;
            case ModeType.TunMode:
                using (var form = new RouteForm(mode))
                    form.ShowDialog(this);
                break;
            case ModeType.ShareMode:
            // throw new NotImplementedException();
            default:
                Utils.Utils.Open(mode.FullName);
                break;
        }
    }

    private void DeleteModePictureBox_Click(object sender, EventArgs e)
    {
        // 当前ModeComboBox中至少有一项
        if (ModeComboBox.Items.Count <= 0 || ModeComboBox.SelectedIndex == -1)
        {
            MessageBoxX.Show(i18N.Translate("Please select a mode first"));
            return;
        }

        ArgumentNullException.ThrowIfNull(ModeComboBox.SelectedItem as Mode);

        ModeService.Delete((Mode)ModeComboBox.SelectedItem);

        SelectLastMode();
    }

    #endregion

    #region Profile

    private void LoadProfiles()
    {
        flowLayoutPanel1.SuspendLayout();
        ProfileTable.SuspendLayout();
        try
        {
            foreach (var button in ProfileTable.Controls.Cast<Control>().ToArray())
                button.Dispose();
            ProfileTable.Controls.Clear();
            ProfileTable.ColumnStyles.Clear();
            ProfileTable.RowStyles.Clear();

            var profileCount = Global.Settings.ProfileCount;
            var showProfiles = profileCount > 0;
            var profileRow = configLayoutPanel.GetRow(ProfileNameText);
            ProfileLabel.Visible = ProfileNameText.Visible = ProfileGroupBox.Visible = showProfiles;
            configLayoutPanel.RowStyles[profileRow].SizeType = showProfiles ? SizeType.AutoSize : SizeType.Absolute;
            configLayoutPanel.RowStyles[profileRow].Height = 0;
            ProfileTable.RowCount = 0;
            if (showProfiles)
            {
                if (Global.Settings.ProfileTableColumnCount == 0)
                    Global.Settings.ProfileTableColumnCount = 5;
                var columnCount = Global.Settings.ProfileTableColumnCount;
                ProfileTable.ColumnCount = Math.Min(profileCount, columnCount);
                ProfileTable.RowCount = (int)Math.Ceiling(profileCount / (float)columnCount);
                for (var i = 0; i < profileCount; ++i)
                {
                    var profile = Global.Settings.Profiles.SingleOrDefault(p => p.Index == i);
                    var button = new Button
                    {
                        Dock = DockStyle.Fill,
                        AutoEllipsis = true,
                        MinimumSize = new Size(0, ScaleSize(34)),
                        Margin = new Padding(ScaleSize(4)),
                        Text = profile?.ProfileName ?? i18N.Translate("None"),
                        Tag = profile
                    };
                    UiTheme.Apply(button);
                    button.Click += ProfileButton_Click;
                    ProfileTable.Controls.Add(button, i % columnCount, i / columnCount);
                }
                for (var i = 0; i < ProfileTable.RowCount; i++)
                    ProfileTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ScaleSize(42)));
                for (var i = 0; i < ProfileTable.ColumnCount; i++)
                    ProfileTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / ProfileTable.ColumnCount));
            }
        }
        finally
        {
            ProfileTable.ResumeLayout(true);
            flowLayoutPanel1.ResumeLayout(true);
        }
        UpdateMainLayout();
    }

    private async void ProfileButton_Click([NotNull] object? sender, EventArgs? e)
    {
        if (sender == null)
            throw new InvalidOperationException();

        var button = (Button)sender;
        var profile = (Profile?)button.Tag;
        var index = ProfileTable.Controls.IndexOf(button);

        switch (ModifierKeys)
        {
            case Keys.Control:
                // Save Profile
                if (ServerComboBox.SelectedItem is not Server server)
                {
                    MessageBoxX.Show(i18N.Translate("Please select a server first"));
                    return;
                }

                if (ModeComboBox.SelectedItem is not Mode mode)
                {
                    MessageBoxX.Show(i18N.Translate("Please select a mode first"));
                    return;
                }

                var name = ProfileNameText.Text;

                Global.Settings.Profiles.RemoveAll(p => p.Index == index);
                profile = new Profile(server, mode, name, index);
                Global.Settings.Profiles.Add(profile);
                button.Tag = profile;
                button.Text = profile.ProfileName;

                ProfileNameText.Clear();
                return;
            case Keys.Shift:
                // Delete Profile
                if (profile == null)
                    return;

                Global.Settings.Profiles.Remove(profile);
                button.Tag = null;
                button.Text = i18N.Translate("None");
                return;
        }

        // Activate Profile

        if (profile == null)
        {
            MessageBoxX.Show(i18N.Translate("No saved profile here. Save a profile first by Ctrl+Click on the button"));
            return;
        }

        try
        {
            ProfileNameText.Text = profile.ProfileName;

            var server = _allServers.FirstOrDefault(s => s.Remarks.Equals(profile.ServerRemark));
            var mode = _allModes.FirstOrDefault(m => m.Remark.Any(s => s.Value.Equals(profile.ModeRemark)));

            if (server == null)
                throw new MessageException("Server not found.");

            if (mode == null)
                throw new MessageException("Mode not found.");

            // set active server and mode
            SelectServer(server);
            SelectMode(mode);
        }
        catch (MessageException exception)
        {
            MessageBoxX.Show(exception.Message, LogLevel.ERROR);
            return;
        }

        await StopAsync();
        ControlButton.PerformClick();
    }

    #endregion

    #region State

    private State _state = State.Waiting;

    /// <summary>
    ///     当前状态
    /// </summary>
    public State State
    {
        get => _state;
        private set
        {
            void StartDisableItems(bool enabled)
            {
                ServerComboBox.Enabled = ModeComboBox.Enabled = EditModePictureBox.Enabled =
                    EditServerPictureBox.Enabled = DeleteModePictureBox.Enabled = DeleteServerPictureBox.Enabled = enabled;

                // 启动需要禁用的控件
                ServerToolStripMenuItem.Enabled = ModeToolStripMenuItem.Enabled =
                    SubscriptionToolStripMenuItem.Enabled = UninstallServiceToolStripMenuItem.Enabled = enabled;
            }

            _state = value;

            DelayTestHelper.Enabled = IsWaiting(_state);

            StatusText();
            switch (value)
            {
                case State.Waiting:
                    ControlButton.Enabled = true;
                    ControlButton.Text = i18N.Translate("Start");

                    break;
                case State.Starting:
                    ControlButton.Enabled = false;
                    ControlButton.Text = "...";

                    ProfileGroupBox.Enabled = false;
                    StartDisableItems(false);
                    break;
                case State.Started:
                    ControlButton.Enabled = true;
                    ControlButton.Text = i18N.Translate("Stop");

                    ProfileGroupBox.Enabled = true;

                    break;
                case State.Stopping:
                    ControlButton.Enabled = false;
                    ControlButton.Text = "...";

                    ProfileGroupBox.Enabled = false;
                    BandwidthState(false);
                    ConnectivityStatusVisible(false);
                    break;
                case State.Stopped:
                    ControlButton.Enabled = true;
                    ControlButton.Text = i18N.Translate("Start");

                    LastUploadBandwidth = 0;
                    LastDownloadBandwidth = 0;
                    Bandwidth.Stop();

                    ProfileGroupBox.Enabled = true;
                    StartDisableItems(true);
                    break;
            }
        }
    }

    public async Task StopAsync()
    {
        await RunOnUiThreadAsync(() => IsWaiting() ? Task.FromResult(false) : StopCoreAsync());
    }

    public Task<bool> StopAsync(IServerController expectedController)
    {
        return RunOnUiThreadAsync(() => StopCoreAsync(expectedController));
    }

    /// <summary>
    ///     Stop and report an unexpected exit only while this controller still
    ///     belongs to the current connection. Safe to call from a core thread.
    /// </summary>
    public async Task ReportCoreFailureAsync(IServerController expectedController, string message)
    {
        await RunOnUiThreadAsync(async () =>
        {
            if (!ReferenceEquals(MainController.ServerController, expectedController))
                return false;
            var generation = MainController.ConnectionGeneration;
            var stopTask = StopCoreAsync(expectedController);
            var uiGeneration = _connectionUiGeneration;
            // The assembly-level weaver applies ConfigureAwait(false) to this lambda even though the form
            // opts out, which would leave the report on a worker thread. Stay on the UI thread so the
            // status update is applied before this method returns and the tip is not shown off-thread.
            if (!await stopTask.ConfigureAwait(true))
                return false;
            if (IsDisposed || uiGeneration != _connectionUiGeneration || generation != MainController.ConnectionGeneration ||
                MainController.ServerController != null || State != State.Stopped)
                return false;

            var translated = i18N.Translate(message);
            StatusText(translated);
            NotifyTip(translated, info: false);
            return true;
        });
    }

    private async Task<bool> RunOnUiThreadAsync(Func<Task<bool>> action)
    {
        if (IsDisposed || !IsHandleCreated)
            return false;
        if (!InvokeRequired)
            return await action();

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OwnerDisposed(object? sender, EventArgs e) => completion.TrySetResult(false);
        Disposed += OwnerDisposed;
        try
        {
            if (IsDisposed)
                return false;
            BeginInvoke((Action)(() => CompleteAsync().Forget()));
            return await completion.Task;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        finally
        {
            Disposed -= OwnerDisposed;
        }

        async Task CompleteAsync()
        {
            try
            {
                completion.TrySetResult(!IsDisposed && await action());
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }
    }

    private void CancelConnectionTests()
    {
        var ping = _startedPingCts;
        var discovery = _discoveryNatCts;
        var http = _httpConnectCts;
        _startedPingCts = _discoveryNatCts = _httpConnectCts = null;
        ping?.Cancel();
        discovery?.Cancel();
        http?.Cancel();
    }

    private Task<bool>? _stopTask;
    private long _stoppingGeneration;

    private Task<bool> StopCoreAsync(IServerController? expectedController = null)
    {
        if (expectedController != null && !ReferenceEquals(MainController.ServerController, expectedController))
            return Task.FromResult(false);
        var generation = MainController.ConnectionGeneration;
        if (_stopTask is { IsCompleted: false } && _stoppingGeneration == generation)
            return _stopTask;
        _stoppingGeneration = generation;
        return _stopTask = StopCurrentCoreAsync(expectedController);
    }

    private async Task<bool> StopCurrentCoreAsync(IServerController? expectedController)
    {
        var generation = MainController.ConnectionGeneration;
        var uiGeneration = ++_connectionUiGeneration;
        (MainController.ServerController as SingboxController)?.CancelAuthentication();
        State = State.Stopping;
        CancelConnectionTests();

        if (expectedController == null)
            await MainController.StopAsync();
        else if (!await MainController.StopAsync(expectedController))
            return false;
        if (IsDisposed || uiGeneration != _connectionUiGeneration || generation != MainController.ConnectionGeneration ||
            MainController.ServerController != null)
            return false;
        State = State.Stopped;
        return true;
    }

    private bool IsWaiting() => IsWaiting(_state);

    private static bool IsWaiting(State state)
    {
        return state is State.Waiting or State.Stopped;
    }

    /// <summary>
    ///     更新状态栏文本
    /// </summary>
    /// <param name="text"></param>
    public void StatusText(string? text = null)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => StatusText(text));
            return;
        }

        text ??= i18N.Translate(StateExtension.GetStatusString(State));
        if (_state == State.Started)
            text += StatusPortInfoText.Value;

        StatusLabel.Text = i18N.Translate("Status", ": ") + text;
    }

    public void BandwidthState(bool state)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => BandwidthState(state));
            return;
        }

        if (IsWaiting())
            return;

        UsedBandwidthLabel.Visible /*= UploadSpeedLabel.Visible*/ = DownloadSpeedLabel.Visible = state;
    }

    private void UpdateNatTypeStatusLabelText(string? text, string? country = null)
    {
        if (!string.IsNullOrEmpty(text))
        {
            if (country == null)
                NatTypeStatusLabel.Text = $"NAT{i18N.Translate(": ")}{text} ";
            else
                NatTypeStatusLabel.Text = $"NAT{i18N.Translate(": ")}{text} [{country}]";

            UpdateNatTypeLight(int.TryParse(text, out var natType) ? natType : -1);
        }
        else
        {
            NatTypeStatusLabel.Text = $@"NAT{i18N.Translate(": ", "Test failed")}";
        }

        NatTypeStatusLabel.Visible = true;
    }

    private void ConnectivityStatusVisible(bool visible)
    {
        if (!visible)
        {
            HttpStatusLabel.Text = NatTypeStatusLabel.Text = "";
            HttpStatusLabel.Enabled = NatTypeStatusLabel.Enabled = true;
        }

        HttpStatusLabel.Visible = NatTypeStatusLabel.Visible = NatTypeStatusLightLabel.Visible = visible;
    }

    /// <summary>
    ///     更新 NAT指示灯颜色
    /// </summary>
    /// <param name="natType">NAT Type. keep default(-1) to Hide Light</param>
    private void UpdateNatTypeLight(int natType = -1)
    {
        if (natType > 0 && natType < 5)
        {
            NatTypeStatusLightLabel.Visible = Flags.IsWindows10Upper;
            var c = natType switch
            {
                1 => Color.LimeGreen,
                2 => Color.Yellow,
                3 => Color.Red,
                4 => Color.Black,
                _ => throw new ArgumentOutOfRangeException(nameof(natType), natType, null)
            };

            NatTypeStatusLightLabel.ForeColor = c;
        }
        else
        {
            NatTypeStatusLightLabel.Visible = false;
        }
    }

    private async void TcpStatusLabel_Click(object sender, EventArgs e)
    {
        await HttpConnectAsync();
    }

    private async void NatTypeStatusLabel_Click(object sender, EventArgs e)
    {
        await DiscoveryNatTypeAsync();
    }

    private CancellationTokenSource? _discoveryNatCts;

    private async Task DiscoveryNatTypeAsync()
    {
        var uiGeneration = _connectionUiGeneration;
        var generation = MainController.ConnectionGeneration;
        var controller = MainController.ServerController;
        if (!IsCurrentConnection(uiGeneration, generation, controller) || MainController.Socks5Server == null)
            return;

        var previous = _discoveryNatCts;
        var cts = new CancellationTokenSource();
        _discoveryNatCts = cts;
        NatTypeStatusLabel.Enabled = false;
        UpdateNatTypeStatusLabelText(i18N.Translate("Testing NAT Type"));
        UpdateNatTypeLight();

        bool IsCurrentTest() => ReferenceEquals(_discoveryNatCts, cts) && !cts.IsCancellationRequested &&
            IsCurrentConnection(uiGeneration, generation, controller);

        try
        {
            if (previous != null)
                await previous.CancelAsync();
            if (!IsCurrentTest())
                return;
            var res = await MainController.DiscoveryNatTypeAsync(cts.Token);
            if (!IsCurrentTest())
                return;

            if (!string.IsNullOrEmpty(res.PublicEnd))
            {
                var country = await Utils.Utils.GetCityCodeAsync(res.PublicEnd).WaitAsync(cts.Token);
                if (!IsCurrentTest())
                    return;
                UpdateNatTypeStatusLabelText(res.Result, country);
                UpdateNatTypeLight(int.TryParse(res.Result, out var natType) ? natType : -1);
            }
            else
            {
                UpdateNatTypeStatusLabelText(i18N.Translate(res.Result ?? "Error"));
                UpdateNatTypeLight();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // stopped, restarted, or superseded
        }
        catch (Exception e)
        {
            Log.Warning(e, "NAT type test failed");
            if (IsCurrentTest())
            {
                UpdateNatTypeStatusLabelText(i18N.Translate("Error"));
                UpdateNatTypeLight();
            }
        }
        finally
        {
            if (ReferenceEquals(_discoveryNatCts, cts))
            {
                _discoveryNatCts = null;
                if (IsCurrentConnection(uiGeneration, generation, controller))
                    NatTypeStatusLabel.Enabled = true;
            }
            cts.Dispose();
        }
    }

    private CancellationTokenSource? _httpConnectCts;

    private async Task HttpConnectAsync()
    {
        var uiGeneration = _connectionUiGeneration;
        var generation = MainController.ConnectionGeneration;
        var controller = MainController.ServerController;
        if (!IsCurrentConnection(uiGeneration, generation, controller) || MainController.Socks5Server == null)
            return;

        var previous = _httpConnectCts;
        var cts = new CancellationTokenSource();
        _httpConnectCts = cts;
        HttpStatusLabel.Enabled = false;
        UpdateHttpStatusLabelText(i18N.Translate("Testing"));

        bool IsCurrentTest() => ReferenceEquals(_httpConnectCts, cts) && !cts.IsCancellationRequested &&
            IsCurrentConnection(uiGeneration, generation, controller);

        try
        {
            if (previous != null)
                await previous.CancelAsync();
            if (!IsCurrentTest())
                return;
            var delay = await MainController.HttpConnectAsync(cts.Token);
            if (IsCurrentTest())
                UpdateHttpStatusLabelText(delay is >= 0 ? i18N.TranslateFormat("Available ({0} ms)", delay) : i18N.Translate("Failed"));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // stopped, restarted, or superseded
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentTest())
                UpdateHttpStatusLabelText(i18N.Translate("Timeout"));
        }
        catch (TimeoutException)
        {
            if (IsCurrentTest())
                UpdateHttpStatusLabelText(i18N.Translate("Timeout"));
        }
        catch (Exception e)
        {
            Log.Warning(e, "HTTP connectivity test failed");
            if (IsCurrentTest())
                UpdateHttpStatusLabelText(i18N.Translate("Failed"));
        }
        finally
        {
            if (ReferenceEquals(_httpConnectCts, cts))
            {
                _httpConnectCts = null;
                if (IsCurrentConnection(uiGeneration, generation, controller))
                    HttpStatusLabel.Enabled = true;
            }
            cts.Dispose();
        }
    }

    private void UpdateHttpStatusLabelText(string text)
    {
        HttpStatusLabel.Text = $"HTTP{i18N.Translate(": ")}{text}";
        HttpStatusLabel.Visible = true;
    }

    #endregion

    #endregion

    #region Misc

    #region PowerEvent

    private bool _resumeFlag;

    private async void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend: //操作系统即将挂起
                if (!IsWaiting())
                {
                    _resumeFlag = true;
                    Log.Information("OS Suspend, Stop");
                    await StopAsync();
                }

                break;
            case PowerModes.Resume: //操作系统即将从挂起状态继续
                if (_resumeFlag)
                {
                    _resumeFlag = false;
                    Log.Information("OS Resume, Restart");
                    ControlButton.PerformClick();
                }

                break;
        }
    }

    #endregion

    private void Minimize()
    {
        // 使关闭时窗口向右下角缩小的效果
        WindowState = FormWindowState.Minimized;

        if (_isFirstCloseWindow)
        {
            // 显示提示语
            NotifyTip(i18N.Translate("Netch is now minimized to the notification bar, double click this icon to restore."));
            _isFirstCloseWindow = false;
        }

        Hide();
    }

    public async void Exit(bool forceExit = false, bool saveConfiguration = true)
    {
        if (!IsWaiting() && !Global.Settings.StopWhenExited && !forceExit)
        {
            MessageBoxX.Show(i18N.Translate("Please press Stop button first"));

            ShowMainFormToolStripButton.PerformClick();
            return;
        }

        // State = State.Terminating;
        NotifyIcon.Visible = false;
        Hide();

        if (saveConfiguration)
            await Configuration.SaveAsync();

        foreach (var file in new[] { Constants.TempConfig, Constants.TempRouteFile })
            if (File.Exists(file))
                File.Delete(file);

        await StopAsync();

        Dispose();
        Environment.Exit(Environment.ExitCode);
    }

    #region FormClosingButton

    private bool _isFirstCloseWindow = true;

    private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && State != State.Terminating)
        {
            // 取消"关闭窗口"事件
            e.Cancel = true; // 取消关闭窗体 

            // 如果未勾选关闭窗口时退出，隐藏至右下角托盘图标
            if (!Global.Settings.ExitWhenClosed)
                Minimize();
            // 如果勾选了关闭时退出，自动点击退出按钮
            else
                Exit();
        }
    }

    #endregion

    #region Updater

    private async Task CheckUpdateAsync()
    {
        try
        {
            UpdateChecker.NewVersionFound += OnUpdateCheckerOnNewVersionFound;
            await UpdateChecker.CheckAsync(Global.Settings.CheckBetaUpdate);
            if (Flags.AlwaysShowNewVersionFound)
                OnUpdateCheckerOnNewVersionFound(null, null);
        }
        finally
        {
            UpdateChecker.NewVersionFound -= OnUpdateCheckerOnNewVersionFound;
        }

        void OnUpdateCheckerOnNewVersionFound(object? o, EventArgs? eventArgs)
        {
            NotifyTip($"{i18N.Translate(@"New version available", ": ")}{UpdateChecker.LatestVersionNumber}");
            NewVersionLabel.Text = $"{i18N.Translate("New version available")}: {UpdateChecker.LatestVersionNumber}";
            NewVersionLabel.Enabled = true;
            NewVersionLabel.Visible = true;
        }
    }

    #endregion

    #region NetTraffic

    /// <summary>
    ///     上一次下载的流量
    /// </summary>
    public ulong LastDownloadBandwidth;

    /// <summary>
    ///     上一次上传的流量
    /// </summary>
    public ulong LastUploadBandwidth;

    public void OnBandwidthUpdated(ulong download)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => OnBandwidthUpdated(download));
            return;
        }

        try
        {
            UsedBandwidthLabel.Text = $"{i18N.Translate("Used", ": ")}{Bandwidth.Compute(download)}";
            //UploadSpeedLabel.Text = $"↑: {Utils.Bandwidth.Compute(upload - LastUploadBandwidth)}/s";
            DownloadSpeedLabel.Text = $"↑↓: {Bandwidth.Compute(download - LastDownloadBandwidth)}/s";

            //LastUploadBandwidth = upload;
            LastDownloadBandwidth = download;
            // Labels repaint themselves when their text changes; a full,
            // synchronous Refresh() of the window every second is not needed.
        }
        catch
        {
            // ignored
        }
    }

    #endregion

    #region NotifyIcon

    private void ShowMainFormToolStripButton_Click(object sender, EventArgs e)
    {
        Utils.Utils.ActivateVisibleWindows();
    }

    /// <summary>
    ///     通知图标右键菜单退出
    /// </summary>
    private void ExitToolStripButton_Click(object sender, EventArgs e)
    {
        Exit();
    }

    private void NotifyIcon_MouseDoubleClick(object? sender, MouseEventArgs? e)
    {
        ShowMainFormToolStripButton.PerformClick();
    }

    public void NotifyTip(string text, int timeout = 0, bool info = true)
    {
        // 会阻塞线程 timeout 秒(?)
        NotifyIcon.ShowBalloonTip(timeout, UpdateChecker.Name, text, info ? ToolTipIcon.Info : ToolTipIcon.Error);
    }

    #endregion

    #region ComboBox_DrawItem

    private int _numberBoxWidth;

    private void RecordDelaySize()
    {
        _numberBoxWidth = new[] { "Untested", "Testing", "Unreachable", "Error", "999 ms" }
            .Max(text => TextRenderer.MeasureText(i18N.Translate(text), ServerComboBox.Font).Width) + ScaleSize(16);
    }

    private static string GetDelayText(int delay) => delay switch
    {
        -1 => i18N.Translate("Untested"),
        -3 => i18N.Translate("Testing"),
        -2 => i18N.Translate("Unreachable"),
        < 0 => i18N.Translate("Error"),
        _ => i18N.TranslateFormat("{0} ms", delay)
    };

    private Rectangle GetDelayBadgeBounds(Rectangle row)
    {
        var width = Math.Min(_numberBoxWidth, row.Width / 3);
        return new Rectangle(row.Right - width - ScaleSize(4), row.Top + ScaleSize(3),
            width, Math.Max(1, row.Height - ScaleSize(6)));
    }

    private void ComboBox_DrawItem(object sender, DrawItemEventArgs e)
    {
        if (sender is not SearchableSelector comboBox)
            return;

        var disabled = !comboBox.Enabled || (e.State & DrawItemState.Disabled) != 0;
        var selected = !disabled && (e.State & DrawItemState.Selected) != 0;
        var background = selected ? UiTheme.Selection : disabled ? UiTheme.WindowBackground : UiTheme.Surface;
        var foreground = disabled ? SystemColors.GrayText : selected ? UiTheme.SelectionText : UiTheme.Text;
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.Bounds);
        if (e.Index < 0 || e.Index >= comboBox.Items.Count)
            return;

        var item = comboBox.Items[e.Index];
        var textBounds = Rectangle.Inflate(e.Bounds, -ScaleSize(6), 0);
        if (item is Server server)
        {
            var badge = GetDelayBadgeBounds(e.Bounds);
            var delay = server.Delay;
            var badgeBackground = delay switch
            {
                > 200 or -2 or -4 => UiTheme.ErrorBackground,
                > 80 => UiTheme.WarningBackground,
                >= 0 => UiTheme.SuccessBackground,
                _ => UiTheme.WindowBackground
            };
            var badgeForeground = delay switch
            {
                > 200 or -2 or -4 => UiTheme.ErrorText,
                > 80 => UiTheme.WarningText,
                >= 0 => UiTheme.SuccessText,
                _ => UiTheme.SecondaryText
            };
            using var badgeBrush = new SolidBrush(badgeBackground);
            e.Graphics.FillRectangle(badgeBrush, badge);
            TextRenderer.DrawText(e.Graphics, GetDelayText(delay), comboBox.Font, badge,
                disabled ? SystemColors.GrayText : badgeForeground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            textBounds.Width = Math.Max(0, badge.Left - ScaleSize(6) - textBounds.Left);
        }
        TextRenderer.DrawText(e.Graphics, item?.ToString(), comboBox.Font, textBounds, foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        e.DrawFocusRectangle();
    }

    #endregion

    #endregion
}
