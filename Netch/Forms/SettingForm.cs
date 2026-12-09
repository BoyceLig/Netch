using System.Net;
using Netch.Enums;
using Netch.Models;
using Netch.Properties;
using Netch.Utils;

namespace Netch.Forms;

[Fody.ConfigureAwait(true)]
public partial class SettingForm : BindingForm
{
    private readonly Setting _settings;
    private CoreOptionsEditor? _xrayOptions;
    private CoreOptionsEditor? _singboxOptions;
    private readonly Label _saveStatus = new()
    {
        Name = "SaveStatusLabel", AutoSize = true, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, ForeColor = UiTheme.SecondaryText,
        Margin = new Padding(0, 0, 16, 0),
        Text = "Core settings apply to the next connection."
    };
    private readonly Button _cancelButton = new()
    {
        Name = "CancelSettingsButton", Text = "Cancel", DialogResult = DialogResult.Cancel,
        AutoSize = true, MinimumSize = new Size(100, 36)
    };

    public SettingForm(MainForm mainForm)
    {
        _settings = Global.Settings.CreatePreferencesDraft();
        using var construction = UiTheme.BatchLayout(this);
        Font = UiTheme.DefaultFont;
        InitializeComponent();
        Icon = Resources.icon;
        // These designer controls may stay unparented if their lazy core page is never opened.
        foreach (var control in new Control[] { DefFingerprintComboBox, mtuTextBox, ttiTextBox,
                     uplinkCapacityTextBox, downlinkCapacityTextBox, TLSAllowInsecureCheckBox,
                     EnableFragmentBox, SingboxMuxProtocolComboBox })
            components.Add(control);

        #region General

        BindTextBox<ushort>(Socks5PortTextBox, p => true, p => _settings.Socks5LocalPort = p, _settings.Socks5LocalPort);
        BindCheckBox(AllowDevicesCheckBox,
            c => _settings.LocalAddress = c ? "0.0.0.0" : "127.0.0.1",
            _settings.LocalAddress switch { "127.0.0.1" => false, "0.0.0.0" => true, _ => false });
        BindRadioBox(ICMPingRadioBtn, _ => { }, !_settings.ServerTCPing);
        BindRadioBox(TCPingRadioBtn, c => _settings.ServerTCPing = c, _settings.ServerTCPing);
        BindValueChips(OutboundDNSChipInput, list =>
        {
            _settings.OutboundDNSs = list;
            _settings.OutboundDNS = list.Count > 0 ? list[0] : string.Empty;
        }, _settings.OutboundDNSs, s => !s.IsNullOrWhiteSpace());
        BindCheckBox(DnsOverrideCheckBox, c => _settings.DnsOverride = c, _settings.DnsOverride);
        BindValueChips(DnsBootstrapChipInput, list => _settings.DnsBootstrapServers = list,
            _settings.DnsBootstrapServers, s => !s.IsNullOrWhiteSpace());
        BindCheckBox(UseOutboundDNSCheckBox, c => _settings.OutboundDNS_Enabled = c, _settings.OutboundDNS_Enabled);
        BindRadioBox(UseDomainNameRadioButton, c => _settings.OutboundDNS_UseDomainName = c, _settings.OutboundDNS_UseDomainName);
        BindRadioBox(UseResolvedIPRadioButton, _ => { }, !_settings.OutboundDNS_UseDomainName);
        BindCheckBox(KeepAliveEnabledCheckBox, c => _settings.TcpKeepAliveEnabled = c, _settings.TcpKeepAliveEnabled);
        BindTextBox<int>(KeepAliveIdleTextBox, i => i is >= 1 and <= 86400, i => _settings.TcpKeepAliveIdle = i, _settings.TcpKeepAliveIdle);
        BindTextBox<int>(KeepAliveIntervalTextBox, i => i is >= 1 and <= 86400, i => _settings.TcpKeepAliveInterval = i, _settings.TcpKeepAliveInterval);
        BindTextBox<int>(ProfileCountTextBox, i => i > -1, i => _settings.ProfileCount = i, _settings.ProfileCount);
        BindTextBox<int>(DetectionTickTextBox, i => DelayTestHelper.Range.InRange(i), i => _settings.DetectionTick = i, _settings.DetectionTick);
        BindTextBox<int>(StartedPingIntervalTextBox, _ => true, i => _settings.StartedPingInterval = i, _settings.StartedPingInterval);

        object[]? stuns;
        try
        {
            stuns = File.ReadLines(Constants.STUNServersFile).Cast<object>().ToArray();
        }
        catch (Exception e)
        {
            Log.Warning(e, "Load stun.txt failed");
            stuns = null;
        }
        BindComboBox(STUN_ServerComboBox,
            s => TryParseStunEndpoint(s, out _, out _),
            s =>
            {
                if (!TryParseStunEndpoint(s, out var host, out var port))
                    throw new MessageException("STUN：请输入主机名、IPv4 或 [IPv6]:端口。");
                _settings.STUN_Server = host;
                _settings.STUN_Server_Port = port;
            },
            $"{ProxyUri.Host(_settings.STUN_Server)}:{_settings.STUN_Server_Port}", stuns);
        BindListComboBox(LanguageComboBox, o => _settings.Language = o.ToString(), i18N.GetTranslateList(), _settings.Language);

        #endregion

        #region Process Mode

        BindCheckBox(FilterTCPCheckBox, b => _settings.Redirector.FilterTCP = b, _settings.Redirector.FilterTCP);
        BindCheckBox(FilterUDPCheckBox, b => _settings.Redirector.FilterUDP = b, _settings.Redirector.FilterUDP);
        BindCheckBox(FilterICMPCheckBox, b => _settings.Redirector.FilterICMP = b, _settings.Redirector.FilterICMP);
        BindTextBox<int>(ICMPDelayTextBox, _ => true, i => _settings.Redirector.ICMPDelay = i, _settings.Redirector.ICMPDelay);
        BindCheckBox(FilterDNSCheckBox, b => _settings.Redirector.FilterDNS = b, _settings.Redirector.FilterDNS);
        // TODO validate Redirector AioDNS DNS
        BindTextBox(DNSHijackHostTextBox, _ => true, s => _settings.Redirector.DNSHost = s, _settings.Redirector.DNSHost);
        BindCheckBox(ChildProcessHandleCheckBox, b => _settings.Redirector.FilterParent = b, _settings.Redirector.FilterParent);
        BindCheckBox(DNSProxyCheckBox, b => _settings.Redirector.DNSProxy = b, _settings.Redirector.DNSProxy);
        BindCheckBox(HandleProcDNSCheckBox, b => _settings.Redirector.HandleOnlyDNS = b, _settings.Redirector.HandleOnlyDNS);

        #endregion

        #region TUN/TAP

        BindTextBox(TUNTAPAddressTextBox, s => IPAddress.TryParse(s, out _), s => _settings.TUNTAP.Address = s, _settings.TUNTAP.Address);
        BindTextBox(TUNTAPNetmaskTextBox, s => IPAddress.TryParse(s, out _), s => _settings.TUNTAP.Netmask = s, _settings.TUNTAP.Netmask);
        BindTextBox(TUNTAPGatewayTextBox, s => IPAddress.TryParse(s, out _), s => _settings.TUNTAP.Gateway = s, _settings.TUNTAP.Gateway);
        BindCheckBox(EnableIPv6CheckBox, b => _settings.TUNTAP.EnableIPv6 = b, _settings.TUNTAP.EnableIPv6);
        BindTextBox(TUNTAPIPv6AddressTextBox,
            s => !EnableIPv6CheckBox.Checked || IPAddress.TryParse(s, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6,
            s => _settings.TUNTAP.IPv6Address = s, _settings.TUNTAP.IPv6Address);
        BindTextBox(TUNTAPIPv6GatewayTextBox,
            s => !EnableIPv6CheckBox.Checked || IPAddress.TryParse(s, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6,
            s => _settings.TUNTAP.IPv6Gateway = s, _settings.TUNTAP.IPv6Gateway);
        BindTextBox<byte>(TUNTAPIPv6PrefixTextBox,
            prefix => !EnableIPv6CheckBox.Checked || prefix is > 0 and <= 128,
            prefix => _settings.TUNTAP.IPv6PrefixLength = prefix, _settings.TUNTAP.IPv6PrefixLength);
        BindCheckBox(UseCustomDNSCheckBox, b => _settings.TUNTAP.UseCustomDNS = b, _settings.TUNTAP.UseCustomDNS);
        BindTextBox(TUNTAPDNSTextBox,
            s => !UseCustomDNSCheckBox.Checked || IPAddress.TryParse(s, out _),
            s => { if (UseCustomDNSCheckBox.Checked) _settings.TUNTAP.DNS = s; }, _settings.TUNTAP.DNS);
        BindCheckBox(ProxyDNSCheckBox, b => _settings.TUNTAP.ProxyDNS = b, _settings.TUNTAP.ProxyDNS);

        #endregion

        #region Core defaults

        BindCheckBox(EnableFragmentBox, b => _settings.V2RayConfig.CoreBasicItem.EnableFragment = b, _settings.V2RayConfig.CoreBasicItem.EnableFragment);
        BindCheckBox(TLSAllowInsecureCheckBox, b => _settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = b, _settings.V2RayConfig.CoreBasicItem.DefAllowInsecure);
        BindCheckBox(UseMuxCheckBox, b => _settings.V2RayConfig.CoreBasicItem.MuxEnabled = b, _settings.V2RayConfig.CoreBasicItem.MuxEnabled);
        BindListComboBox(DefFingerprintComboBox, o => _settings.V2RayConfig.CoreBasicItem.DefFingerprint = o.ToString(), Constants.Fingerprints, _settings.V2RayConfig.CoreBasicItem.DefFingerprint);
        BindTextBox<int>(mtuTextBox, _ => true, i => _settings.V2RayConfig.KcpItem.Mtu = i, _settings.V2RayConfig.KcpItem.Mtu);
        BindTextBox<int>(ttiTextBox, _ => true, i => _settings.V2RayConfig.KcpItem.Tti = i, _settings.V2RayConfig.KcpItem.Tti);
        BindTextBox<int>(uplinkCapacityTextBox, _ => true, i => _settings.V2RayConfig.KcpItem.UplinkCapacity = i, _settings.V2RayConfig.KcpItem.UplinkCapacity);
        BindTextBox<int>(downlinkCapacityTextBox, _ => true, i => _settings.V2RayConfig.KcpItem.DownlinkCapacity = i, _settings.V2RayConfig.KcpItem.DownlinkCapacity);
        BindTextBox<int>(HysteriaUpMbpsTextBox, _ => true, i => _settings.HysteriaItem.UpMbps = i, _settings.HysteriaItem.UpMbps);
        BindTextBox<int>(HysteriaDownMbpsTextBox, _ => true, i => _settings.HysteriaItem.DownMbps = i, _settings.HysteriaItem.DownMbps);
        BindListComboBox(SingboxMuxProtocolComboBox, o => _settings.SingboxConfig.Mux4SboxItem.Protocol = o.ToString(), Constants.SingboxMuxs, _settings.SingboxConfig.Mux4SboxItem.Protocol);

        #endregion

        #region Application behavior

        BindCheckBox(ExitWhenClosedCheckBox, b => _settings.ExitWhenClosed = b, _settings.ExitWhenClosed);
        BindCheckBox(StopWhenExitedCheckBox, b => _settings.StopWhenExited = b, _settings.StopWhenExited);
        BindCheckBox(StartWhenOpenedCheckBox, b => _settings.StartWhenOpened = b, _settings.StartWhenOpened);
        BindCheckBox(MinimizeWhenStartedCheckBox, b => _settings.MinimizeWhenStarted = b, _settings.MinimizeWhenStarted);
        BindCheckBox(RunAtStartupCheckBox, b => _settings.RunAtStartup = b, _settings.RunAtStartup);
        BindCheckBox(CheckUpdateWhenOpenedCheckBox, b => _settings.CheckUpdateWhenOpened = b, _settings.CheckUpdateWhenOpened);
        BindCheckBox(CheckBetaUpdateCheckBox, b => _settings.CheckBetaUpdate = b, _settings.CheckBetaUpdate);
        BindCheckBox(UpdateServersWhenOpenedCheckBox, b => _settings.UpdateServersWhenOpened = b, _settings.UpdateServersWhenOpened);
        BindCheckBox(NoSupportDialogCheckBox, b => _settings.NoSupportDialog = b, _settings.NoSupportDialog);
        BindTextBox(ChinaDNSTextBox, _ => true, s => _settings.AioDNS.ChinaDNS = s, _settings.AioDNS.ChinaDNS);
        BindTextBox(OtherDNSTextBox, _ => true, s => _settings.AioDNS.OtherDNS = s, _settings.AioDNS.OtherDNS);

        #endregion

        InitializeSettingsLayout();
        Padding = new Padding(20, 16, 20, 16);
        AcceptButton = ControlButton;
        CancelButton = _cancelButton;
        i18N.TranslateForm(this);
        UiTheme.Apply(this);
        UiTheme.PrimaryButton(ControlButton);
    }

    protected override void OnLoad(EventArgs e)
    {
        using var layout = UiTheme.BatchLayout(this);
        base.OnLoad(e);
    }

    private void InitializeSettingsLayout()
    {
        SuspendLayout();
        try
        {
            InitializeGeneralPage();
            InitializeNetworkPage();
            InitializeModesPage();
            InitializeCorePages();
            InitializeFooter();
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private void InitializeGeneralPage()
    {
        var stack = CreateSettingsStack(GeneralTabPage);
        var display = AddSection(stack, "Display & profiles", "DisplaySettingsSection");
        AddRow(display, "Language", LanguageComboBox);
        AddRow(display, "Profile Count", ProfileCountTextBox);

        var startup = AddSection(stack, "Startup & closing", "StartupSettingsSection");
        foreach (var check in new[] { RunAtStartupCheckBox, StartWhenOpenedCheckBox, MinimizeWhenStartedCheckBox,
                     ExitWhenClosedCheckBox, StopWhenExitedCheckBox })
            AddCheck(startup, check);

        var detection = AddSection(stack, "Connection checks", "DetectionSettingsSection", false);
        AddRow(detection, "Ping Protocol", CreateChoices(TCPingRadioBtn, ICMPingRadioBtn));
        AddRow(detection, "Detection interval (seconds; 0 disables)", DetectionTickTextBox);
        AddRow(detection, "Connected test interval (seconds; negative disables)", StartedPingIntervalTextBox);
        AddRow(detection, "STUN Server", STUN_ServerComboBox);

        var updates = AddSection(stack, "Updates & notices", "UpdateSettingsSection", false);
        foreach (var check in new[] { CheckUpdateWhenOpenedCheckBox, CheckBetaUpdateCheckBox,
                     UpdateServersWhenOpenedCheckBox, NoSupportDialogCheckBox })
            AddCheck(updates, check);

        var performance = AddSection(stack, "Performance", "PerformanceSettingsSection", false);
        var boost = new CheckBox
        {
            Name = "GameProcessBoostCheckBox", AutoSize = true,
            Text = "Boost game process priority and disable power throttling while connected"
        };
        AddCheck(performance, boost);
        BindCheckBox(boost, b => _settings.GameProcessBoost = b, _settings.GameProcessBoost);
    }

    private void InitializeNetworkPage()
    {
        var stack = CreateSettingsStack(NetworkTabPage);
        var proxy = AddSection(stack, "Local proxy", "LocalProxySettingsSection");
        AddRow(proxy, "Local proxy port (HTTP / SOCKS5)", Socks5PortTextBox);
        AddCheck(proxy, AllowDevicesCheckBox);
        AddHint(proxy, "LAN access applies to Xray and sing-box. Mihomo / SSR listens on loopback only.");

        var dns = AddSection(stack, "DNS Override", "DnsOverrideSettingsSection");
        AddCheck(dns, DnsOverrideCheckBox);
        AddHint(dns, "Enabled: websites always use the DNS servers below, replacing the DNS provided by subscriptions. Disabled: subscription DNS takes priority; nodes without subscription DNS use the servers below. Applies to Xray, sing-box and Mihomo.");
        AddRow(dns, "DNS servers", OutboundDNSChipInput);
        AddHint(dns, "The first server is also used to pre-resolve node addresses when enabled below.");
        AddRow(dns, "Bootstrap DNS", DnsBootstrapChipInput);
        AddHint(dns, "Resolves the domain of DoH / DoT servers above (default-nameserver).");
        AddCheck(dns, UseOutboundDNSCheckBox);
        AddWideControl(dns, CreateChoices(UseDomainNameRadioButton, UseResolvedIPRadioButton));
        AddHint(dns, "Choose whether the core receives a domain name or an IP address already resolved by Netch.");

        var keepAlive = AddSection(stack, "TCP Keep-Alive", "KeepAliveSettingsSection", false);
        AddCheck(keepAlive, KeepAliveEnabledCheckBox);
        AddRow(keepAlive, "Idle before probe (seconds)", KeepAliveIdleTextBox);
        AddRow(keepAlive, "Probe interval (seconds)", KeepAliveIntervalTextBox);
        AddHint(keepAlive, "Sends periodic TCP probes on idle connections so NAT / firewall entries do not expire. Applies to Xray, sing-box and Mihomo; an individual node can override these defaults.");

        var aio = AddSection(stack, "Smart DNS", "SmartDnsSettingsSection", false);
        AddRow(aio, "China DNS", ChinaDNSTextBox);
        AddRow(aio, "Other DNS", OtherDNSTextBox);
        AddHint(aio, "AioDNS uses these upstreams when TUN custom DNS is disabled.");
    }

    private void InitializeModesPage()
    {
        var stack = CreateSettingsStack(ModesTabPage);
        var process = AddSection(stack, "Process mode / traffic", "ProcessTrafficSettingsSection");
        AddWideControl(process, CreateChoices(FilterTCPCheckBox, FilterUDPCheckBox, FilterICMPCheckBox));
        AddRow(process, "ICMP delay(ms)", ICMPDelayTextBox);
        AddCheck(process, ChildProcessHandleCheckBox);
        AddHint(process, "These are global process-mode defaults. Individual modes can override them.");

        var processDns = AddSection(stack, "Process mode / DNS", "ProcessDnsSettingsSection", false);
        AddCheck(processDns, FilterDNSCheckBox);
        AddRow(processDns, "DNS interception target", DNSHijackHostTextBox);
        AddCheck(processDns, DNSProxyCheckBox);
        AddCheck(processDns, HandleProcDNSCheckBox);

        var ipv4 = AddSection(stack, "TUN / IPv4", "TunIpv4SettingsSection", false);
        AddRow(ipv4, "Address", TUNTAPAddressTextBox);
        AddRow(ipv4, "Netmask", TUNTAPNetmaskTextBox);
        AddRow(ipv4, "Gateway", TUNTAPGatewayTextBox);

        var ipv6 = AddSection(stack, "TUN / IPv6", "TunIpv6SettingsSection", false);
        AddCheck(ipv6, EnableIPv6CheckBox);
        AddRow(ipv6, "IPv6 Address", TUNTAPIPv6AddressTextBox);
        AddRow(ipv6, "IPv6 Gateway", TUNTAPIPv6GatewayTextBox);
        AddRow(ipv6, "IPv6 Prefix", TUNTAPIPv6PrefixTextBox);
        AddHint(ipv6, "IPv6 address settings apply only when IPv6 is enabled.");

        var tunDns = AddSection(stack, "TUN / DNS & bypass", "TunDnsSettingsSection", false);
        AddCheck(tunDns, UseCustomDNSCheckBox);
        AddRow(tunDns, "DNS", TUNTAPDNSTextBox);
        AddCheck(tunDns, ProxyDNSCheckBox);
        AddRow(tunDns, "Bypass routes", GlobalBypassIPsButton);
    }

    private void InitializeDefaultCore(TableLayoutPanel table)
    {
        var coreComboBox = new ComboBox
        {
            Name = "DefaultCoreComboBox", DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true
        };
        coreComboBox.Format += (_, args) =>
        {
            if (args.ListItem is TagItem<ECoreType> item)
                args.Value = item.Value switch
                {
                    ECoreType.Auto => i18N.Translate("Auto (by protocol)"),
                    ECoreType.Singbox => "sing-box",
                    _ => item.Value.ToString()
                };
        };
        BindListComboBox(coreComboBox, core => _settings.DefaultCore = core, Enum.GetValues<ECoreType>(),
            Enum.IsDefined(_settings.DefaultCore) ? _settings.DefaultCore : ECoreType.Auto);
        AddRow(table, "Default core", coreComboBox);
        AddHint(table, "Auto nodes use a compatible default core. Explicit node selections take priority.");
    }

    private void InitializeCorePages()
    {
        var mihomo = AddSection(CreateSettingsStack(MihomoTabPage), "Mihomo settings", "MihomoSettingsSection");
        var logLevels = new[] { "info", "debug" };
        var logLevel = new ComboBox { Name = "MihomoLogLevelComboBox", DropDownStyle = ComboBoxStyle.DropDownList };
        BindListComboBox(logLevel, value => _settings.MihomoLogLevel = value, logLevels,
            logLevels.Contains(_settings.MihomoLogLevel) ? _settings.MihomoLogLevel : "info");
        AddRow(mihomo, "Core log level", logLevel);
        var ipv6 = new CheckBox { Name = "MihomoIpv6CheckBox", Text = "Enable IPv6 in Mihomo", AutoSize = true };
        BindCheckBox(ipv6, value => _settings.MihomoIpv6 = value, _settings.MihomoIpv6);
        AddCheck(mihomo, ipv6);
        AddHint(mihomo, "Mihomo uses Netch's local SOCKS port and traffic mode. Subscription DNS resolves the node address.");

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var selection = CreateFieldsTable();
        selection.Name = "DefaultCoreSettingsPanel";
        InitializeDefaultCore(selection);
        var selectionCard = new SettingsCard { Name = "DefaultCoreSettingsCard", Margin = new Padding(0, 0, 0, 12) };
        selectionCard.Controls.Add(selection);
        layout.Controls.Add(selectionCard, 0, 0);
        var shared = new SettingsSection(i18N.Translate("Shared protocol defaults"), false)
        {
            Name = "SharedCoreSettingsSection", Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 8)
        };
        var defaults = CreateFieldsTable();
        shared.Content.Controls.Add(defaults);
        AddCheck(defaults, UseMuxCheckBox);
        AddRow(defaults, "Hysteria2 upload (Mbps; 0 automatic)", HysteriaUpMbpsTextBox);
        AddRow(defaults, "Hysteria2 download (Mbps; 0 automatic)", HysteriaDownMbpsTextBox);
        AddNumber<int>(defaults, "Hysteria2 port hop interval (seconds; at least 5)", "HysteriaHopIntervalTextBox", n => n >= 5,
            n => _settings.HysteriaItem.HopInterval = n, _settings.HysteriaItem.HopInterval);
        AddHint(defaults, "Shared by Xray and sing-box. Per-core native overrides take priority.");
        shared.Content.AutoSize = false;
        shared.Content.AutoScroll = true;
        var fittingSharedDefaults = false;
        var sharedWidth = -1;
        var sharedHeightLimit = -1;
        void FitSharedDefaults()
        {
            var width = Math.Max(100, shared.Content.ClientSize.Width);
            var headerHeight = shared.Controls.OfType<Button>().Single().Height + shared.Padding.Vertical;
            var coreHeight = Math.Max(160, layout.ClientSize.Height / 3);
            var availableHeight = layout.ClientSize.Height - selectionCard.Height - selectionCard.Margin.Vertical -
                headerHeight - shared.Margin.Vertical - coreHeight;
            var heightLimit = Math.Max(64, Math.Min(layout.ClientSize.Height / 3, availableHeight));
            if (fittingSharedDefaults || sharedWidth == width && sharedHeightLimit == heightLimit)
                return;
            fittingSharedDefaults = true;
            sharedWidth = width;
            sharedHeightLimit = heightLimit;
            try
            {
                var height = Math.Min(defaults.GetPreferredSize(new Size(width, 0)).Height +
                    shared.Content.Padding.Vertical, heightLimit);
                if (shared.Content.Height != height)
                    shared.Content.Height = height;
            }
            finally
            {
                fittingSharedDefaults = false;
            }
        }
        layout.SizeChanged += (_, _) => FitSharedDefaults();
        selectionCard.SizeChanged += (_, _) => FitSharedDefaults();
        defaults.SizeChanged += (_, _) => FitSharedDefaults();
        FitSharedDefaults();
        layout.Controls.Add(shared, 0, 1);
        layout.Controls.Add(CoreTabControl, 0, 2);
        CoreTabPage.Controls.Add(layout);

        TabControl.SelectedIndexChanged += (_, _) => EnsureSelectedCoreOptions();
        CoreTabControl.SelectedIndexChanged += (_, _) => EnsureSelectedCoreOptions();
    }

    private void EnsureSelectedCoreOptions()
    {
        if (TabControl.SelectedTab == CoreTabPage && CoreTabControl.SelectedTab != MihomoTabPage)
            EnsureCoreOptions(CoreTabControl.SelectedTab == SingboxTabPage ? ECoreType.Singbox : ECoreType.Xray);
    }

    private CoreOptionsEditor EnsureCoreOptions(ECoreType core)
    {
        var existing = core == ECoreType.Xray ? _xrayOptions : _singboxOptions;
        if (existing != null)
            return existing;
        var page = core == ECoreType.Xray ? v2rayTabPage : SingboxTabPage;
        using var layout = UiTheme.BatchLayout(page);
        var editor = new CoreOptionsEditor(core,
            core == ECoreType.Xray ? _settings.V2RayConfig.Advanced : _settings.SingboxConfig.Advanced, true)
        {
            Dock = DockStyle.Fill
        };
        using (UiTheme.BatchLayout(editor))
        {
            if (core == ECoreType.Xray)
            {
                _xrayOptions = editor;
                InitializeXrayDefaults();
            }
            else
            {
                _singboxOptions = editor;
                InitializeSingboxDefaults();
            }
            i18N.TranslateForm(editor);
        }
        page.Controls.Add(editor);
        return editor;
    }

    private void InitializeXrayDefaults()
    {
        var tls = _xrayOptions!.GetDefaultsPanel("Tls");
        AddRow(tls, "Default Fingerprint", DefFingerprintComboBox);
        var transport = _xrayOptions.GetDefaultsPanel("Transport");
        AddSubheading(transport, "mKCP defaults");
        AddRow(transport, "MTU", mtuTextBox);
        AddRow(transport, "TTI (milliseconds)", ttiTextBox);
        AddRow(transport, "Uplink capacity (MB/s)", uplinkCapacityTextBox);
        AddRow(transport, "Downlink capacity (MB/s)", downlinkCapacityTextBox);
        AddSubheading(transport, "gRPC defaults");
        AddNumber<int?>(transport, "Idle timeout (seconds)", "XrayGrpcIdleTimeoutTextBox", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.IdleTimeout = n, _settings.V2RayConfig.GrpcItem.IdleTimeout);
        AddNumber<int?>(transport, "Health check timeout (seconds)", "XrayGrpcHealthCheckTimeoutTextBox", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.HealthCheckTimeout = n, _settings.V2RayConfig.GrpcItem.HealthCheckTimeout);
        AddNumber<int?>(transport, "Initial window (bytes)", "XrayGrpcInitialWindowTextBox", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.InitialWindowsSize = n, _settings.V2RayConfig.GrpcItem.InitialWindowsSize);
        var permit = new CheckBox { Name = "XrayGrpcPermitCheckBox", AutoSize = true, Text = "Enabled (indeterminate: unset)" };
        AddRow(transport, "Keepalive without streams", permit);
        BindNullableCheckBox(permit, b => _settings.V2RayConfig.GrpcItem.PermitWithoutStream = b, _settings.V2RayConfig.GrpcItem.PermitWithoutStream);

        var mux = _xrayOptions.GetDefaultsPanel("Multiplex");
        AddNumber<int?>(mux, "Concurrent streams", "XrayMuxConcurrencyTextBox", n => n == null || n >= -1,
            n => _settings.V2RayConfig.Mux4RayItem.Concurrency = n, _settings.V2RayConfig.Mux4RayItem.Concurrency);
        AddNumber<int?>(mux, "XUDP concurrency", "XrayMuxXudpConcurrencyTextBox", n => n == null || n >= -1,
            n => _settings.V2RayConfig.Mux4RayItem.XudpConcurrency = n, _settings.V2RayConfig.Mux4RayItem.XudpConcurrency);
        var udp443 = new ComboBox { Name = "XrayMuxUdp443ComboBox", DropDownStyle = ComboBoxStyle.DropDownList };
        AddRow(mux, "UDP 443 handling", udp443);
        BindListComboBox(udp443, value => _settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 = value,
            new[] { "", "reject", "allow", "skip" }, _settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 ?? "");
        // BindingForm normally selects on Load; this page can be created after that event.
        udp443.SelectedItem = udp443.Items.Cast<TagItem<string>>().Single(item =>
            item.Value == (_settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 ?? ""));
        AddHint(mux, "Blank values keep the protocol-specific fallback behavior.");
    }

    private void InitializeSingboxDefaults()
    {
        var singboxTls = _singboxOptions!.GetDefaultsPanel("Tls");
        AddCheck(singboxTls, TLSAllowInsecureCheckBox);
        AddCheck(singboxTls, EnableFragmentBox);
        AddHint(singboxTls, "Skipping certificate verification reduces security. Xray always verifies certificates.");
        var singboxMux = _singboxOptions.GetDefaultsPanel("Multiplex");
        AddRow(singboxMux, "Mux Protocol", SingboxMuxProtocolComboBox);
        AddNumber<int>(singboxMux, "Maximum connections", "SingboxMuxMaxConnectionsTextBox", n => n >= 0,
            n => _settings.SingboxConfig.Mux4SboxItem.MaxConnections = n, _settings.SingboxConfig.Mux4SboxItem.MaxConnections);
        var padding = new CheckBox { Name = "SingboxMuxPaddingCheckBox", AutoSize = true, Text = "Enabled (indeterminate: unset)" };
        AddRow(singboxMux, "Padding default", padding);
        BindNullableCheckBox(padding, b => _settings.SingboxConfig.Mux4SboxItem.Padding = b, _settings.SingboxConfig.Mux4SboxItem.Padding);
    }

    private void InitializeFooter()
    {
        var footer = new TableLayoutPanel
        {
            Name = "SettingsFooter", Dock = DockStyle.Fill, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(0, 12, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var actions = CreateChoices(_cancelButton, ControlButton);
        _cancelButton.Click += (_, _) => Close();
        actions.WrapContents = false;
        actions.Anchor = AnchorStyles.Right;
        footer.Controls.Add(_saveStatus, 0, 0);
        footer.Controls.Add(actions, 1, 0);
        footer.SizeChanged += (_, _) => _saveStatus.MaximumSize = new Size(
            Math.Max(120, footer.ClientSize.Width - actions.GetPreferredSize(Size.Empty).Width - 20), 0);
        tableLayoutPanel1.Controls.Add(footer, 0, 1);
    }

    private static FlowLayoutPanel CreateSettingsStack(TabPage page)
    {
        page.Padding = Padding.Empty;
        var stack = new FlowLayoutPanel
        {
            Name = page.Name + "Stack", Dock = DockStyle.Fill, AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(0, 12, 0, 12), Margin = Padding.Empty
        };
        page.Controls.Add(stack);
        void FitSections()
        {
            stack.SuspendLayout();
            try
            {
                foreach (Control child in stack.Controls)
                    FitSection(child);
            }
            finally
            {
                stack.ResumeLayout(true);
            }
        }
        void FitSection(Control child)
        {
            var width = Math.Max(280, stack.ClientSize.Width - stack.Padding.Horizontal -
                child.Margin.Horizontal - SystemInformation.VerticalScrollBarWidth);
            if (child.MinimumSize.Width == width && child.Width == width)
                return;
            child.MinimumSize = new Size(width, child.MinimumSize.Height);
            child.Width = width;
        }
        stack.SizeChanged += (_, _) => FitSections();
        stack.ControlAdded += (_, e) =>
        {
            if (e.Control is { } child)
                FitSection(child);
        };
        return stack;
    }

    private static TableLayoutPanel CreateFieldsTable()
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, Margin = Padding.Empty, Font = UiTheme.DefaultFont
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        var fittedWidth = -1;
        table.SizeChanged += (_, _) =>
        {
            if (table.ClientSize.Width == fittedWidth)
                return;
            fittedWidth = table.ClientSize.Width;
            table.SuspendLayout();
            try
            {
                foreach (Control control in table.Controls)
                {
                    var available = Math.Max(80, table.GetColumnSpan(control) == 2
                        ? table.ClientSize.Width - control.Margin.Horizontal
                        : (int)(table.ClientSize.Width * .44) - control.Margin.Horizontal);
                    var maximumSize = new Size(available, 0);
                    if (control is Label or CheckBox && control.MaximumSize != maximumSize)
                        control.MaximumSize = maximumSize;
                }
            }
            finally
            {
                table.ResumeLayout(true);
            }
        };
        return table;
    }

    private static TableLayoutPanel AddSection(FlowLayoutPanel stack, string title, string name, bool expanded = true)
    {
        var section = new SettingsSection(i18N.Translate(title), expanded) { Name = name, Margin = new Padding(0, 0, 0, 12) };
        var table = CreateFieldsTable();
        section.Content.Controls.Add(table);
        stack.Controls.Add(section);
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string title, Control control)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label
        {
            Text = i18N.Translate(title), AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false,
            Margin = new Padding(0, 7, 16, 7), MaximumSize = new Size(280, 0)
        }, 0, row);
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        control.Margin = new Padding(0, 5, 0, 5);
        control.TabIndex = row;
        if (control is TextBoxBase or ComboBox)
        {
            control.MinimumSize = new Size(100, 0);
            control.Margin = new Padding(0, 5, 20, 5);
            control.AccessibleName = i18N.Translate(title);
        }
        table.Controls.Add(SettingsInputFrame.Wrap(control), 1, row);
    }

    private static void AddWideControl(TableLayoutPanel table, Control control)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Margin = new Padding(0, 5, 0, 5);
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        control.TabIndex = row;
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, 2);
    }

    private static void AddCheck(TableLayoutPanel table, CheckBox control)
    {
        control.Padding = Padding.Empty;
        control.TextAlign = ContentAlignment.MiddleLeft;
        AddWideControl(table, control);
    }

    private static FlowLayoutPanel CreateChoices(params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, Margin = Padding.Empty, Dock = DockStyle.Top
        };
        foreach (var control in controls)
        {
            control.Margin = new Padding(0, 0, 12, 4);
            control.TabIndex = flow.Controls.Count;
            flow.Controls.Add(control);
        }
        return flow;
    }

    private static void AddHint(TableLayoutPanel table, string text)
    {
        AddWideControl(table, new Label
        {
            AutoSize = true, UseMnemonic = false, Text = i18N.Translate(text), ForeColor = UiTheme.SecondaryText,
            MaximumSize = new Size(600, 0)
        });
    }

    private static void AddSubheading(TableLayoutPanel table, string text)
    {
        AddWideControl(table, new Label
        {
            AutoSize = true, UseMnemonic = false, Text = i18N.Translate(text), Font = UiTheme.HeadingFont
        });
    }

    private void AddNumber<T>(TableLayoutPanel table, string title, string name, Func<T, bool> check, Action<T> save, object value)
    {
        var textBox = new TextBox { Name = name };
        AddRow(table, title, textBox);
        BindTextBox(textBox, check, save, value);
    }

    private static bool TryParseStunEndpoint(string text, out string host, out int port)
    {
        host = string.Empty;
        port = 3478;
        text = text.Trim();
        if (!text.Contains('[') && !text.Contains(']') && IPAddress.TryParse(text, out var address))
        {
            host = address.ToString();
            return true;
        }
        if (!Uri.TryCreate("stun://" + text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath is not "" and not "/" || uri.Port == 0)
            return false;
        host = ProxyUri.HostName(uri);
        port = uri.Port > 0 ? uri.Port : 3478;
        return true;
    }

    private void SettingForm_Load(object sender, EventArgs e)
    {
        TUNTAPUseCustomDNSCheckBox_CheckedChanged(null, null);
    }

    protected override void BindTextBox<T>(TextBoxBase control, Func<T, bool> check, Action<T> save, object value)
    {
        base.BindTextBox(control, check, save, value);
        control.TextChanged += (_, _) => SetSettingError(control, Validate(control) ? null : i18N.Translate("Invalid value"));
    }

    protected new void BindComboBox(ComboBox control, Func<string, bool> check, Action<string> save, string value, object[]? values = null)
    {
        base.BindComboBox(control, check, save, value, values);
        control.TextChanged += (_, _) => SetSettingError(control, Validate(control) ? null : i18N.Translate("Invalid value"));
    }

    private void SetSettingError(Control control, string? message)
    {
        errorProvider.SetError(control.Parent is SettingsInputFrame frame ? frame : control, message);
    }

    private void TUNTAPUseCustomDNSCheckBox_CheckedChanged(object? sender, EventArgs? e)
    {
        if (!UseCustomDNSCheckBox.Checked && !TUNTAPDNSTextBox.ReadOnly)
            _settings.TUNTAP.DNS = TUNTAPDNSTextBox.Text;
        TUNTAPDNSTextBox.ReadOnly = !UseCustomDNSCheckBox.Checked;
        TUNTAPDNSTextBox.Text = UseCustomDNSCheckBox.Checked ? _settings.TUNTAP.DNS : "AioDNS";
        UiTheme.Apply(TUNTAPDNSTextBox);
    }

    private void GlobalBypassIPsButton_Click(object sender, EventArgs e)
    {
        Hide();
        using var form = new GlobalBypassIPForm(_settings.TUNTAP.BypassIPs);
        form.ShowDialog();
        Show();
    }

    private CoreProfileOptions ReadCoreOptions(ECoreType core)
    {
        var editor = core == ECoreType.Xray ? _xrayOptions : _singboxOptions;
        if (editor != null)
            return editor.ReadOptions();
        try
        {
            return CoreOptionsEditor.ReadUnopenedOptions(core,
                core == ECoreType.Xray ? _settings.V2RayConfig.Advanced : _settings.SingboxConfig.Advanced);
        }
        catch (CoreOptionsValidationException)
        {
            // Materialize only the failing page so the existing error/focus path can reveal the field.
            return EnsureCoreOptions(core).ReadOptions();
        }
    }

    private void EnsureInvalidCoreDefaults()
    {
        var xray = _settings.V2RayConfig;
        if (_xrayOptions == null && (xray.GrpcItem.IdleTimeout is < 0 || xray.GrpcItem.HealthCheckTimeout is < 0 ||
            xray.GrpcItem.InitialWindowsSize is < 0 || xray.Mux4RayItem.Concurrency is < -1 || xray.Mux4RayItem.XudpConcurrency is < -1))
            EnsureCoreOptions(ECoreType.Xray);
        if (_singboxOptions == null && _settings.SingboxConfig.Mux4SboxItem.MaxConnections < 0)
            EnsureCoreOptions(ECoreType.Singbox);
    }

    private async void ControlButton_Click(object sender, EventArgs e)
    {
        if (!ControlButton.Enabled)
            return;
        _saveStatus.Text = string.Empty;
        _saveStatus.ForeColor = UiTheme.ErrorText;
        EnsureInvalidCoreDefaults();
        var invalid = GetInvalidateValueControls();
        if (invalid.Count > 0)
        {
            foreach (var control in invalid)
                SetSettingError(control, i18N.Translate("Invalid value"));
            _saveStatus.Text = i18N.Translate("Review the highlighted setting before saving.");
            SettingsSection.Reveal(invalid[0]);
            return;
        }

        try
        {
            var xray = ReadCoreOptions(ECoreType.Xray);
            var singbox = ReadCoreOptions(ECoreType.Singbox);
            SaveBinds();
            _settings.V2RayConfig.Advanced = xray;
            _settings.SingboxConfig.Advanced = singbox;
        }
        catch (CoreOptionsValidationException)
        {
            _saveStatus.Text = i18N.Translate("Review the highlighted setting before saving.");
            return;
        }
        catch (MessageException exception)
        {
            _saveStatus.Text = exception.Message;
            return;
        }

        var saveFailureMessage = i18N.Translate("Could not save settings. Your previous settings were kept.");
        ControlButton.Enabled = false;
        _cancelButton.Enabled = false;
        try
        {
            if (!await Configuration.SavePreferencesAsync(_settings))
            {
                _saveStatus.Text = saveFailureMessage;
                return;
            }
            DnsUtils.ClearCache();
            Utils.Utils.RegisterNetchStartupItem();
            MessageBoxX.Show(i18N.Translate("Saved. Core settings take effect the next time you start a connection."));
            DialogResult = DialogResult.OK;
            Close();
        }
        finally
        {
            ControlButton.Enabled = true;
            _cancelButton.Enabled = true;
        }
    }
}
