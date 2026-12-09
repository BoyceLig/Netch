using System.ComponentModel;

namespace Netch.Forms
{
    partial class SettingForm
    {
        private IContainer components = null;

        protected override void Dispose(bool disposing)
        {
            if (disposing && components != null)
                components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new Container();
            TabControl = new SettingsTabControl { Name = "TabControl", Dock = DockStyle.Fill, Margin = Padding.Empty };
            GeneralTabPage = new TabPage("General") { Name = "GeneralTabPage" };
            NetworkTabPage = new TabPage("Network & DNS") { Name = "NetworkTabPage" };
            ModesTabPage = new TabPage("Modes") { Name = "ModesTabPage" };
            CoreTabPage = new TabPage("Cores") { Name = "CoreTabPage", Padding = new Padding(0, 12, 0, 0) };
            CoreTabControl = new SettingsTabControl { Name = "CoreTabControl", Secondary = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            v2rayTabPage = new TabPage("Xray") { Name = "XrayTabPage", Padding = Padding.Empty };
            SingboxTabPage = new TabPage("sing-box") { Name = "SingboxTabPage", Padding = Padding.Empty };
            MihomoTabPage = new TabPage("Mihomo") { Name = "MihomoTabPage", Padding = Padding.Empty };
            TabControl.TabPages.AddRange([GeneralTabPage, NetworkTabPage, ModesTabPage, CoreTabPage]);
            CoreTabControl.TabPages.AddRange([v2rayTabPage, SingboxTabPage, MihomoTabPage]);

            Socks5PortTextBox = new TextBox { Name = "Socks5PortTextBox" };
            AllowDevicesCheckBox = new CheckBox { Name = "AllowDevicesCheckBox", Text = "Allow other Devices to connect", AutoSize = true };
            TCPingRadioBtn = new RadioButton { Name = "TCPingRadioBtn", Text = "TCPing", AutoSize = true };
            ICMPingRadioBtn = new RadioButton { Name = "ICMPingRadioBtn", Text = "ICMPing", AutoSize = true };
            OutboundDNSChipInput = new ValueChipInput
            {
                Name = "OutboundDNSChipInput",
                PlaceholderText = "Type a DNS server and press Enter"
            };
            DnsBootstrapChipInput = new ValueChipInput
            {
                Name = "DnsBootstrapChipInput",
                PlaceholderText = "Type a bootstrap DNS server and press Enter"
            };
            DnsOverrideCheckBox = new CheckBox { Name = "DnsOverrideCheckBox", Text = "Override DNS with the servers below", AutoSize = true };
            UseOutboundDNSCheckBox = new CheckBox { Name = "UseOutboundDNSCheckBox", Text = "Use the DNS servers above to resolve node addresses", AutoSize = true };
            UseDomainNameRadioButton = new RadioButton { Name = "UseDomainNameRadioButton", Text = "Let the core resolve domain names", AutoSize = true };
            UseResolvedIPRadioButton = new RadioButton { Name = "UseResolvedIPRadioButton", Text = "Resolve IP addresses in Netch first", AutoSize = true };
            KeepAliveEnabledCheckBox = new CheckBox { Name = "KeepAliveEnabledCheckBox", Text = "Enable TCP keep-alive", AutoSize = true };
            KeepAliveIdleTextBox = new TextBox { Name = "KeepAliveIdleTextBox" };
            KeepAliveIntervalTextBox = new TextBox { Name = "KeepAliveIntervalTextBox" };
            ProfileCountTextBox = new TextBox { Name = "ProfileCountTextBox" };
            DetectionTickTextBox = new TextBox { Name = "DetectionTickTextBox" };
            StartedPingIntervalTextBox = new TextBox { Name = "StartedPingIntervalTextBox" };
            STUN_ServerComboBox = new ComboBox { Name = "STUN_ServerComboBox" };
            LanguageComboBox = new ComboBox { Name = "LanguageComboBox", DropDownStyle = ComboBoxStyle.DropDownList };

            FilterTCPCheckBox = new CheckBox { Name = "FilterTCPCheckBox", Text = "Handle TCP", AutoSize = true };
            FilterUDPCheckBox = new CheckBox { Name = "FilterUDPCheckBox", Text = "Handle UDP", AutoSize = true };
            FilterICMPCheckBox = new CheckBox { Name = "FilterICMPCheckBox", Text = "Handle ICMP", AutoSize = true };
            ICMPDelayTextBox = new TextBox { Name = "ICMPDelayTextBox" };
            FilterDNSCheckBox = new CheckBox { Name = "FilterDNSCheckBox", Text = "Handle DNS (DNS hijacking)", AutoSize = true };
            DNSHijackHostTextBox = new TextBox { Name = "DNSHijackHostTextBox" };
            ChildProcessHandleCheckBox = new CheckBox { Name = "ChildProcessHandleCheckBox", Text = "Handle child process", AutoSize = true };
            DNSProxyCheckBox = new CheckBox { Name = "DNSProxyCheckBox", Text = "Handle DNS through proxy", AutoSize = true };
            HandleProcDNSCheckBox = new CheckBox { Name = "HandleProcDNSCheckBox", Text = "Handle only the target process DNS", AutoSize = true };
            TUNTAPAddressTextBox = new TextBox { Name = "TUNTAPAddressTextBox" };
            TUNTAPNetmaskTextBox = new TextBox { Name = "TUNTAPNetmaskTextBox" };
            TUNTAPGatewayTextBox = new TextBox { Name = "TUNTAPGatewayTextBox" };
            EnableIPv6CheckBox = new CheckBox { Name = "EnableIPv6CheckBox", Text = "Enable IPv6", AutoSize = true };
            TUNTAPIPv6AddressTextBox = new TextBox { Name = "TUNTAPIPv6AddressTextBox" };
            TUNTAPIPv6GatewayTextBox = new TextBox { Name = "TUNTAPIPv6GatewayTextBox" };
            TUNTAPIPv6PrefixTextBox = new TextBox { Name = "TUNTAPIPv6PrefixTextBox" };
            UseCustomDNSCheckBox = new CheckBox { Name = "UseCustomDNSCheckBox", Text = "Use custom DNS", AutoSize = true };
            UseCustomDNSCheckBox.CheckedChanged += TUNTAPUseCustomDNSCheckBox_CheckedChanged;
            TUNTAPDNSTextBox = new TextBox { Name = "TUNTAPDNSTextBox" };
            ProxyDNSCheckBox = new CheckBox { Name = "ProxyDNSCheckBox", Text = "Proxy DNS", AutoSize = true };
            GlobalBypassIPsButton = new Button { Name = "GlobalBypassIPsButton", Text = "Global Bypass IPs", AutoSize = true };
            GlobalBypassIPsButton.Click += GlobalBypassIPsButton_Click;

            DefFingerprintComboBox = new ComboBox { Name = "DefFingerprintComboBox", DropDownStyle = ComboBoxStyle.DropDownList };
            EnableFragmentBox = new CheckBox { Name = "EnableFragmentBox", Text = "Enable Fragment", AutoSize = true };
            TLSAllowInsecureCheckBox = new CheckBox { Name = "TLSAllowInsecureCheckBox", Text = "Skip certificate verification (sing-box)", AutoSize = true };
            UseMuxCheckBox = new CheckBox { Name = "UseMuxCheckBox", Text = "Use Mux", AutoSize = true };
            mtuTextBox = new TextBox { Name = "mtuTextBox" };
            ttiTextBox = new TextBox { Name = "ttiTextBox" };
            uplinkCapacityTextBox = new TextBox { Name = "uplinkCapacityTextBox" };
            downlinkCapacityTextBox = new TextBox { Name = "downlinkCapacityTextBox" };
            HysteriaUpMbpsTextBox = new TextBox { Name = "HysteriaUpMbpsTextBox" };
            HysteriaDownMbpsTextBox = new TextBox { Name = "HysteriaDownMbpsTextBox" };
            SingboxMuxProtocolComboBox = new ComboBox { Name = "SingboxMuxProtocolComboBox", DropDownStyle = ComboBoxStyle.DropDownList };

            ExitWhenClosedCheckBox = new CheckBox { Name = "ExitWhenClosedCheckBox", Text = "Exit when closed", AutoSize = true };
            StopWhenExitedCheckBox = new CheckBox { Name = "StopWhenExitedCheckBox", Text = "Stop when exited", AutoSize = true };
            StartWhenOpenedCheckBox = new CheckBox { Name = "StartWhenOpenedCheckBox", Text = "Start when opened", AutoSize = true };
            MinimizeWhenStartedCheckBox = new CheckBox { Name = "MinimizeWhenStartedCheckBox", Text = "Minimize when started", AutoSize = true };
            RunAtStartupCheckBox = new CheckBox { Name = "RunAtStartupCheckBox", Text = "Run at startup", AutoSize = true };
            CheckUpdateWhenOpenedCheckBox = new CheckBox { Name = "CheckUpdateWhenOpenedCheckBox", Text = "Check update when opened", AutoSize = true };
            CheckBetaUpdateCheckBox = new CheckBox { Name = "CheckBetaUpdateCheckBox", Text = "Check Beta update", AutoSize = true };
            UpdateServersWhenOpenedCheckBox = new CheckBox { Name = "UpdateServersWhenOpenedCheckBox", Text = "Update Servers when opened", AutoSize = true };
            NoSupportDialogCheckBox = new CheckBox { Name = "NoSupportDialogCheckBox", Text = "Hide platform compatibility warnings", AutoSize = true };
            ChinaDNSTextBox = new TextBox { Name = "ChinaDNSTextBox" };
            OtherDNSTextBox = new TextBox { Name = "OtherDNSTextBox" };

            ControlButton = new Button { Name = "ControlButton", Text = "Save", AutoSize = true, MinimumSize = new Size(100, 36) };
            ControlButton.Click += ControlButton_Click;
            errorProvider = new ErrorProvider(components) { BlinkStyle = ErrorBlinkStyle.NeverBlink, ContainerControl = this };
            tableLayoutPanel1 = new TableLayoutPanel
            {
                Name = "tableLayoutPanel1", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Margin = Padding.Empty, Padding = Padding.Empty
            };
            tableLayoutPanel1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tableLayoutPanel1.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tableLayoutPanel1.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tableLayoutPanel1.Controls.Add(TabControl, 0, 0);
            Controls.Add(tableLayoutPanel1);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(900, 680);
            MinimumSize = new Size(740, 570);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            Name = "SettingForm";
            StartPosition = FormStartPosition.CenterParent;
            Text = "Settings";
            Load += SettingForm_Load;
        }

        private TabControl TabControl;
        private TabPage GeneralTabPage;
        private TabPage NetworkTabPage;
        private TabPage ModesTabPage;
        private TabPage CoreTabPage;
        private TabControl CoreTabControl;
        private TabPage v2rayTabPage;
        private TabPage MihomoTabPage;
        private TabPage SingboxTabPage;
        private TextBox Socks5PortTextBox;
        private CheckBox AllowDevicesCheckBox;
        private RadioButton TCPingRadioBtn;
        private RadioButton ICMPingRadioBtn;
        private ValueChipInput OutboundDNSChipInput;
        private ValueChipInput DnsBootstrapChipInput;
        private CheckBox DnsOverrideCheckBox;
        private CheckBox UseOutboundDNSCheckBox;
        private RadioButton UseDomainNameRadioButton;
        private RadioButton UseResolvedIPRadioButton;
        private CheckBox KeepAliveEnabledCheckBox;
        private TextBox KeepAliveIdleTextBox;
        private TextBox KeepAliveIntervalTextBox;
        private TextBox ProfileCountTextBox;
        private TextBox DetectionTickTextBox;
        private TextBox StartedPingIntervalTextBox;
        private ComboBox STUN_ServerComboBox;
        private ComboBox LanguageComboBox;
        private CheckBox FilterTCPCheckBox;
        private CheckBox FilterUDPCheckBox;
        private CheckBox FilterICMPCheckBox;
        private TextBox ICMPDelayTextBox;
        private CheckBox FilterDNSCheckBox;
        private TextBox DNSHijackHostTextBox;
        private CheckBox ChildProcessHandleCheckBox;
        private CheckBox DNSProxyCheckBox;
        private CheckBox HandleProcDNSCheckBox;
        private TextBox TUNTAPAddressTextBox;
        private TextBox TUNTAPNetmaskTextBox;
        private TextBox TUNTAPGatewayTextBox;
        private CheckBox EnableIPv6CheckBox;
        private TextBox TUNTAPIPv6AddressTextBox;
        private TextBox TUNTAPIPv6GatewayTextBox;
        private TextBox TUNTAPIPv6PrefixTextBox;
        private CheckBox UseCustomDNSCheckBox;
        private TextBox TUNTAPDNSTextBox;
        private CheckBox ProxyDNSCheckBox;
        private Button GlobalBypassIPsButton;
        private ComboBox DefFingerprintComboBox;
        private CheckBox EnableFragmentBox;
        private CheckBox TLSAllowInsecureCheckBox;
        private CheckBox UseMuxCheckBox;
        private TextBox mtuTextBox;
        private TextBox ttiTextBox;
        private TextBox uplinkCapacityTextBox;
        private TextBox downlinkCapacityTextBox;
        private TextBox HysteriaUpMbpsTextBox;
        private TextBox HysteriaDownMbpsTextBox;
        private ComboBox SingboxMuxProtocolComboBox;
        private CheckBox ExitWhenClosedCheckBox;
        private CheckBox StopWhenExitedCheckBox;
        private CheckBox StartWhenOpenedCheckBox;
        private CheckBox MinimizeWhenStartedCheckBox;
        private CheckBox RunAtStartupCheckBox;
        private CheckBox CheckUpdateWhenOpenedCheckBox;
        private CheckBox CheckBetaUpdateCheckBox;
        private CheckBox UpdateServersWhenOpenedCheckBox;
        private CheckBox NoSupportDialogCheckBox;
        private TextBox ChinaDNSTextBox;
        private TextBox OtherDNSTextBox;
        private Button ControlButton;
        private ErrorProvider errorProvider;
        private TableLayoutPanel tableLayoutPanel1;
    }
}
