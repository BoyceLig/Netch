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
    private CoreOptionsEditor _xrayOptions;
    private CoreOptionsEditor _singboxOptions;
    private TabPage _xrayAdvancedPage;
    private TabPage _singboxAdvancedPage;
    private readonly Label _saveStatus = new()
    {
        Name = "SaveStatusLabel", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Text = "核心设置保存后下次启动生效。高级默认值可在节点页继承或覆盖。"
    };

    public SettingForm(MainForm mainForm)
    {
        _settings = Global.Settings.DeepCopy();
        InitializeComponent();
        Icon = Resources.icon;
        i18N.TranslateForm(this);

        #region General

        BindTextBox<ushort>(Socks5PortTextBox, p => true, p => _settings.Socks5LocalPort = p, _settings.Socks5LocalPort);

        BindCheckBox(AllowDevicesCheckBox,
            c => _settings.LocalAddress = AllowDevicesCheckBox.Checked ? "0.0.0.0" : "127.0.0.1",
            _settings.LocalAddress switch { "127.0.0.1" => false, "0.0.0.0" => true, _ => false });

        BindRadioBox(ICMPingRadioBtn, _ => { }, !_settings.ServerTCPing);

        BindRadioBox(TCPingRadioBtn, c => _settings.ServerTCPing = c, _settings.ServerTCPing);

        BindComboBox(OutboundDNSComboBox, s => true, s =>
        {
            if (!s.IsNullOrWhiteSpace() && !_settings.OutboundDNSs.Contains(s))
            {
                _settings.OutboundDNSs.Add(s);
            }
            _settings.OutboundDNS = s;
        }, _settings.OutboundDNS, _settings.OutboundDNSs.ToArray());

        BindCheckBox(UseOutboundDNSCheckBox, c => _settings.OutboundDNS_Enabled = c,
            _settings.OutboundDNS_Enabled);
        BindRadioBox(UseDomainNameRadioButton, c => _settings.OutboundDNS_UseDomainName = c, _settings.OutboundDNS_UseDomainName);
        BindRadioBox(UseResolvedIPRadioButton, _ => { }, !_settings.OutboundDNS_UseDomainName);

        BindTextBox<int>(ProfileCountTextBox, i => i > -1, i => _settings.ProfileCount = i, _settings.ProfileCount);
        BindTextBox<int>(DetectionTickTextBox,
            i => DelayTestHelper.Range.InRange(i),
            i => _settings.DetectionTick = i,
            _settings.DetectionTick);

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
            $"{ProxyUri.Host(_settings.STUN_Server)}:{_settings.STUN_Server_Port}",
            stuns);

        BindListComboBox(LanguageComboBox, o => _settings.Language = o.ToString(), i18N.GetTranslateList(), _settings.Language);

        #endregion

        #region Process Mode

        BindCheckBox(FilterTCPCheckBox, b => _settings.Redirector.FilterTCP = b, _settings.Redirector.FilterTCP);

        BindCheckBox(FilterUDPCheckBox, b => _settings.Redirector.FilterUDP = b, _settings.Redirector.FilterUDP);

        BindCheckBox(FilterICMPCheckBox, b => _settings.Redirector.FilterICMP = b, _settings.Redirector.FilterICMP);

        BindTextBox<int>(ICMPDelayTextBox, s => true, s => _settings.Redirector.ICMPDelay = s, _settings.Redirector.ICMPDelay);

        BindCheckBox(FilterDNSCheckBox, b => _settings.Redirector.FilterDNS = b, _settings.Redirector.FilterDNS);

        // TODO validate Redirector AioDNS DNS
        BindTextBox(DNSHijackHostTextBox, s => true, s => _settings.Redirector.DNSHost = s, _settings.Redirector.DNSHost);

        BindCheckBox(ChildProcessHandleCheckBox, s => _settings.Redirector.FilterParent = s, _settings.Redirector.FilterParent);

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
            s => _settings.TUNTAP.IPv6Address = s,
            _settings.TUNTAP.IPv6Address);

        BindTextBox(TUNTAPIPv6GatewayTextBox,
            s => !EnableIPv6CheckBox.Checked || IPAddress.TryParse(s, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6,
            s => _settings.TUNTAP.IPv6Gateway = s,
            _settings.TUNTAP.IPv6Gateway);

        BindTextBox<byte>(TUNTAPIPv6PrefixTextBox,
            prefix => !EnableIPv6CheckBox.Checked || prefix is > 0 and <= 128,
            prefix => _settings.TUNTAP.IPv6PrefixLength = prefix,
            _settings.TUNTAP.IPv6PrefixLength);

        BindCheckBox(UseCustomDNSCheckBox, b => { _settings.TUNTAP.UseCustomDNS = b; }, _settings.TUNTAP.UseCustomDNS);

        BindTextBox(TUNTAPDNSTextBox,
            s => UseCustomDNSCheckBox.Checked ? IPAddress.TryParse(s, out _) : true,
            s =>
            {
                if (UseCustomDNSCheckBox.Checked)
                    _settings.TUNTAP.DNS = s;
            },
            _settings.TUNTAP.DNS);

        BindCheckBox(ProxyDNSCheckBox, b => _settings.TUNTAP.ProxyDNS = b, _settings.TUNTAP.ProxyDNS);

        #endregion

        #region V2Ray

        BindCheckBox(EnableFragmentBox, b => _settings.V2RayConfig.CoreBasicItem.EnableFragment = b, _settings.V2RayConfig.CoreBasicItem.EnableFragment);
        BindCheckBox(TLSAllowInsecureCheckBox, b => _settings.V2RayConfig.CoreBasicItem.DefAllowInsecure = b, _settings.V2RayConfig.CoreBasicItem.DefAllowInsecure);
        BindCheckBox(UseMuxCheckBox, b => _settings.V2RayConfig.CoreBasicItem.MuxEnabled = b, _settings.V2RayConfig.CoreBasicItem.MuxEnabled);

        BindListComboBox(DefFingerprintComboBox, o => _settings.V2RayConfig.CoreBasicItem.DefFingerprint = o.ToString(), Constants.Fingerprints, _settings.V2RayConfig.CoreBasicItem.DefFingerprint);

        BindTextBox<int>(mtuTextBox, i => true, i => _settings.V2RayConfig.KcpItem.Mtu = i, _settings.V2RayConfig.KcpItem.Mtu);
        BindTextBox<int>(ttiTextBox, i => true, i => _settings.V2RayConfig.KcpItem.Tti = i, _settings.V2RayConfig.KcpItem.Tti);
        BindTextBox<int>(uplinkCapacityTextBox,
            i => true,
            i => _settings.V2RayConfig.KcpItem.UplinkCapacity = i,
            _settings.V2RayConfig.KcpItem.UplinkCapacity);

        BindTextBox<int>(downlinkCapacityTextBox,
            i => true,
            i => _settings.V2RayConfig.KcpItem.DownlinkCapacity = i,
            _settings.V2RayConfig.KcpItem.DownlinkCapacity);

        BindTextBox<int>(readBufferSizeTextBox,
            i => true,
            i => _settings.V2RayConfig.KcpItem.ReadBufferSize = i,
            _settings.V2RayConfig.KcpItem.ReadBufferSize);

        BindTextBox<int>(writeBufferSizeTextBox,
            i => true,
            i => _settings.V2RayConfig.KcpItem.WriteBufferSize = i,
            _settings.V2RayConfig.KcpItem.WriteBufferSize);

        BindCheckBox(congestionCheckBox, b => _settings.V2RayConfig.KcpItem.Congestion = b, _settings.V2RayConfig.KcpItem.Congestion);

        #endregion

        #region Hysteria
        BindTextBox<int>(HysteriaUpMbpsTextBox, i => true, i => _settings.HysteriaItem.UpMbps = i, _settings.HysteriaItem.UpMbps);
        BindTextBox<int>(HysteriaDownMbpsTextBox, i => true, i => _settings.HysteriaItem.DownMbps = i, _settings.HysteriaItem.DownMbps);
        #endregion

        #region Singbox
        BindListComboBox(SingboxMuxProtocolComboBox, o => _settings.SingboxConfig.Mux4SboxItem.Protocol = o.ToString(), Constants.SingboxMuxs, _settings.SingboxConfig.Mux4SboxItem.Protocol);

        #endregion

        #region Others

        BindCheckBox(ExitWhenClosedCheckBox, b => _settings.ExitWhenClosed = b, _settings.ExitWhenClosed);

        BindCheckBox(StopWhenExitedCheckBox, b => _settings.StopWhenExited = b, _settings.StopWhenExited);

        BindCheckBox(StartWhenOpenedCheckBox, b => _settings.StartWhenOpened = b, _settings.StartWhenOpened);

        BindCheckBox(MinimizeWhenStartedCheckBox, b => _settings.MinimizeWhenStarted = b, _settings.MinimizeWhenStarted);

        BindCheckBox(RunAtStartupCheckBox, b => _settings.RunAtStartup = b, _settings.RunAtStartup);

        BindCheckBox(CheckUpdateWhenOpenedCheckBox, b => _settings.CheckUpdateWhenOpened = b, _settings.CheckUpdateWhenOpened);

        BindCheckBox(CheckBetaUpdateCheckBox, b => _settings.CheckBetaUpdate = b, _settings.CheckBetaUpdate);

        BindCheckBox(UpdateServersWhenOpenedCheckBox, b => _settings.UpdateServersWhenOpened = b, _settings.UpdateServersWhenOpened);

        BindCheckBox(NoSupportDialogCheckBox, b => _settings.NoSupportDialog = b, _settings.NoSupportDialog);

        #endregion

        #region AioDNS

        BindTextBox(ChinaDNSTextBox, _ => true, s => _settings.AioDNS.ChinaDNS = s, _settings.AioDNS.ChinaDNS);

        BindTextBox(OtherDNSTextBox, _ => true, s => _settings.AioDNS.OtherDNS = s, _settings.AioDNS.OtherDNS);

        #endregion

        InitializeCorePages();
    }

    private void InitializeCorePages()
    {
        var xrayStack = CreateSettingsStack(v2rayTabPage);
        v2rayTabPage.Text = "Xray";
        var basic = AddSection(xrayStack, "通用默认值");
        AddRow(basic, "默认指纹", DefFingerprintComboBox);
        AddRow(basic, "多路复用（支持的协议）", UseMuxCheckBox);
        AddRow(basic, "TLS 分片", EnableFragmentBox);
        xrayStack.Controls.Add(KCPGroupBox);
        var mux = AddSection(xrayStack, "Xray Mux / XUDP（留空使用核心默认）");
        AddNumber<int?>(mux, "并发连接数", n => n == null || n >= -1,
            n => _settings.V2RayConfig.Mux4RayItem.Concurrency = n, _settings.V2RayConfig.Mux4RayItem.Concurrency);
        AddNumber<int?>(mux, "XUDP 并发数", n => n == null || n >= -1,
            n => _settings.V2RayConfig.Mux4RayItem.XudpConcurrency = n, _settings.V2RayConfig.Mux4RayItem.XudpConcurrency);
        var udp443 = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        AddRow(mux, "UDP 443 处理", udp443);
        BindListComboBox(udp443, value => _settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 = value,
            new[] { "", "reject", "allow", "skip" }, _settings.V2RayConfig.Mux4RayItem.XudpProxyUDP443 ?? "");
        var grpc = AddSection(xrayStack, "gRPC 默认值");
        AddNumber<int?>(grpc, "空闲超时（秒）", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.IdleTimeout = n, _settings.V2RayConfig.GrpcItem.IdleTimeout);
        AddNumber<int?>(grpc, "健康检查超时（秒）", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.HealthCheckTimeout = n, _settings.V2RayConfig.GrpcItem.HealthCheckTimeout);
        AddNumber<int?>(grpc, "初始窗口（字节，仅 Xray）", n => n == null || n >= 0,
            n => _settings.V2RayConfig.GrpcItem.InitialWindowsSize = n, _settings.V2RayConfig.GrpcItem.InitialWindowsSize);
        var permit = new CheckBox { AutoSize = true, Text = "允许（中间状态使用核心默认）" };
        AddRow(grpc, "无流时发送保活", permit);
        BindNullableCheckBox(permit, b => _settings.V2RayConfig.GrpcItem.PermitWithoutStream = b,
            _settings.V2RayConfig.GrpcItem.PermitWithoutStream);

        var singboxStack = CreateSettingsStack(SingboxTabPage);
        SingboxTabPage.Text = "sing-box";
        var singboxBasic = AddSection(singboxStack, "sing-box 默认值");
        TLSAllowInsecureCheckBox.Text = "仅 sing-box；Xray 始终验证证书";
        AddRow(singboxBasic, "跳过证书验证", TLSAllowInsecureCheckBox);
        AddRow(singboxBasic, "多路复用协议", SingboxMuxProtocolComboBox);
        AddNumber<int>(singboxBasic, "多路复用最大连接数", n => n >= 0,
            n => _settings.SingboxConfig.Mux4SboxItem.MaxConnections = n, _settings.SingboxConfig.Mux4SboxItem.MaxConnections);
        var padding = new CheckBox { AutoSize = true, Text = "启用（中间状态使用核心默认）" };
        AddRow(singboxBasic, "多路复用 Padding", padding);
        BindNullableCheckBox(padding, b => _settings.SingboxConfig.Mux4SboxItem.Padding = b,
            _settings.SingboxConfig.Mux4SboxItem.Padding);

        var hysteriaStack = CreateSettingsStack(HysteriaTabPage);
        HysteriaTabPage.Text = "Hysteria2 / QUIC";
        var bandwidth = AddSection(hysteriaStack, "Hysteria2 默认值");
        AddRow(bandwidth, "上传带宽（Mbps；0 自动）", HysteriaUpMbpsTextBox);
        AddRow(bandwidth, "下载带宽（Mbps；0 自动）", HysteriaDownMbpsTextBox);
        AddNumber<int>(bandwidth, "跳端口间隔（秒，至少 5 秒）", n => n >= 5,
            n => _settings.HysteriaItem.HopInterval = n, _settings.HysteriaItem.HopInterval);
        AddRow(bandwidth, "新版 QUIC、BBR、Gecko 和 realm", new Label
        {
            AutoSize = true, MaximumSize = new Size(330, 0),
            Text = "请在对应核心高级页的 QUIC、FinalMask、Outbound 分组设置；节点可以单独覆盖。"
        });

        var boost = new CheckBox { AutoSize = true, Text = "加速期间提高进程优先级并关闭电源节流" };
        tableLayoutPanel3.Dock = DockStyle.Top;
        tableLayoutPanel3.AutoSize = true;
        tableLayoutPanel3.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        boost.Location = new Point(12, tableLayoutPanel3.Bottom + 12);
        OtherTabPage.Controls.Add(boost);
        BindCheckBox(boost, b => _settings.GameProcessBoost = b, _settings.GameProcessBoost);
        OtherTabPage.AutoScroll = true;

        _xrayOptions = new CoreOptionsEditor(ECoreType.Xray, _settings.V2RayConfig.Advanced) { Dock = DockStyle.Fill };
        _singboxOptions = new CoreOptionsEditor(ECoreType.Singbox, _settings.SingboxConfig.Advanced) { Dock = DockStyle.Fill };
        _xrayAdvancedPage = new TabPage($"Xray {CoreCapabilities.XrayVersion} 高级") { Padding = new Padding(4) };
        _singboxAdvancedPage = new TabPage($"sing-box {CoreCapabilities.SingboxVersion} 高级") { Padding = new Padding(4) };
        _xrayAdvancedPage.Controls.Add(_xrayOptions);
        _singboxAdvancedPage.Controls.Add(_singboxOptions);
        TabControl.TabPages.Add(_xrayAdvancedPage);
        TabControl.TabPages.Add(_singboxAdvancedPage);
        TabControl.Multiline = true;

        tableLayoutPanel1.Controls.Remove(ControlButton);
        var footer = new Panel { Dock = DockStyle.Fill };
        footer.Controls.Add(_saveStatus);
        ControlButton.Dock = DockStyle.Right;
        footer.Controls.Add(ControlButton);
        tableLayoutPanel1.Controls.Add(footer, 0, 1);
    }

    private static FlowLayoutPanel CreateSettingsStack(TabPage page)
    {
        var controls = page.Controls.Cast<Control>().ToArray();
        page.Controls.Clear();
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(8)
        };
        page.Controls.Add(stack);
        stack.SizeChanged += (_, _) =>
        {
            foreach (Control child in stack.Controls)
                child.Width = Math.Max(320, stack.ClientSize.Width - 40);
        };
        // Existing bound controls are reparented into the new sections below.
        foreach (var control in controls)
            control.Visible = true;
        return stack;
    }

    private static TableLayoutPanel AddSection(FlowLayoutPanel stack, string title)
    {
        var group = new GroupBox
        {
            Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(600, 0), Width = Math.Max(600, stack.ClientSize.Width - 40),
            Padding = new Padding(10, 22, 10, 10)
        };
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, MinimumSize = new Size(560, 0) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        group.Controls.Add(table);
        stack.Controls.Add(group);
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string title, Control control)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label
        {
            Text = title, AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 8, 3, 8), MaximumSize = new Size(400, 0)
        }, 0, row);
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        control.Margin = new Padding(3, 5, 3, 5);
        table.Controls.Add(control, 1, row);
    }

    private void AddNumber<T>(TableLayoutPanel table, string title, Func<T, bool> check, Action<T> save, object value)
    {
        var textBox = new TextBox { Width = 180 };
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
        control.TextChanged += (_, _) =>
        {
            if (Validate(control))
            {
                errorProvider.SetError(control, null);
            }
            else
            {
                errorProvider.SetError(control, i18N.Translate("Invalid value"));
            }
        };
    }

    protected new void BindComboBox(ComboBox control, Func<string, bool> check, Action<string> save, string value, object[]? values = null)
    {
        base.BindComboBox(control, check, save, value, values);

        control.TextChanged += (_, _) =>
        {
            if (Validate(control))
            {
                errorProvider.SetError(control, null);
            }
            else
            {
                errorProvider.SetError(control, i18N.Translate("Invalid value"));
            }
        };
    }

    private void TUNTAPUseCustomDNSCheckBox_CheckedChanged(object? sender, EventArgs? e)
    {
        if (UseCustomDNSCheckBox.Checked)
            TUNTAPDNSTextBox.Text = _settings.TUNTAP.DNS;
        else
            TUNTAPDNSTextBox.Text = "AioDNS";
    }

    private void GlobalBypassIPsButton_Click(object sender, EventArgs e)
    {
        Hide();
        using var form = new GlobalBypassIPForm(_settings.TUNTAP.BypassIPs);
        form.ShowDialog();
        Show();
    }

    private async void ControlButton_Click(object sender, EventArgs e)
    {
        if (!ControlButton.Enabled)
            return;
        _saveStatus.Text = string.Empty;
        Utils.Utils.ComponentIterator(this, component => Utils.Utils.ChangeControlForeColor(component, Color.Black));
        _saveStatus.ForeColor = Color.Firebrick;

        #region Check

        var checkNotPassControl = GetInvalidateValueControls();

        if (checkNotPassControl.Any())
        {
            var failControl = checkNotPassControl.First();

            // switch to fail control's tab page
            var p = failControl.Parent;
            while (p != null)
            {
                if (p is TabPage tabPage)
                {
                    TabControl.SelectedTab = tabPage;
                    break;
                }

                p = p.Parent;
            }

            return;
        }

        #endregion

        var optionsPage = _xrayAdvancedPage;
        try
        {
            var xray = _xrayOptions.ReadOptions();
            optionsPage = _singboxAdvancedPage;
            var singbox = _singboxOptions.ReadOptions();
            SaveBinds();
            _settings.V2RayConfig.Advanced = xray;
            _settings.SingboxConfig.Advanced = singbox;
        }
        catch (CoreOptionsValidationException)
        {
            TabControl.SelectedTab = optionsPage;
            return;
        }
        catch (MessageException exception)
        {
            _saveStatus.Text = exception.Message;
            return;
        }

        var saveFailureMessage = i18N.Translate("Could not save settings. Your previous settings were kept.");
        ControlButton.Enabled = false;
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
        }
    }

    private void OutboundDNSDeleteCurrentPictureBox_Click(object sender, EventArgs e)
    {
        var index = _settings.OutboundDNSs.IndexOf(OutboundDNSComboBox.Text);
        if (index < 0)
            return;
        _settings.OutboundDNSs.RemoveAt(index);
        _settings.OutboundDNS = _settings.OutboundDNSs.Count == 0
            ? string.Empty : _settings.OutboundDNSs[Math.Min(index, _settings.OutboundDNSs.Count - 1)];
        OutboundDNSComboBox.Items.Clear();
        OutboundDNSComboBox.Items.AddRange(_settings.OutboundDNSs.ToArray());
        OutboundDNSComboBox.Text = _settings.OutboundDNS;
    }

    private void OutboundDNSAddCurrentPictureBox_Click(object sender, EventArgs e)
    {
        if (!OutboundDNSComboBox.Text.IsNullOrWhiteSpace() && !_settings.OutboundDNSs.Contains(OutboundDNSComboBox.Text.TrimEx()))
        {
            _settings.OutboundDNS = OutboundDNSComboBox.Text;
            _settings.OutboundDNSs.Add(_settings.OutboundDNS);
            OutboundDNSComboBox.Items.Clear();
            OutboundDNSComboBox.Items.AddRange(_settings.OutboundDNSs.ToArray());
        }
    }
}
