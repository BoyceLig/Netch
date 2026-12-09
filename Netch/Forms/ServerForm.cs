using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Properties;
using Netch.Servers;
using Netch.Utils;

namespace Netch.Forms;

[DesignerCategory("Code")]
[Fody.ConfigureAwait(true)]
public abstract class ServerForm : Form
{
    private const int InputBoxWidth = 294;
    private readonly Dictionary<Control, Func<string, bool>> _checkActions = new();
    private readonly Dictionary<Control, Action<object>> _saveActions = new();
    private readonly Dictionary<Control, object> _initialValues = new();
    private readonly HashSet<Control> _inactiveFields = new();
    private readonly TableLayoutPanel _fields = new()
    {
        AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2,
        Padding = new Padding(12), Margin = Padding.Empty
    };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TabPage _basicTab = new("节点 / TLS / 传输");
    private readonly ComboBox _coreComboBox = new()
    {
        Name = "CoreComboBox", DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill, Margin = new Padding(16, 0, 0, 0)
    };
    private readonly Label _coreNote = new()
    {
        AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(850, 0),
        ForeColor = UiTheme.SecondaryText, BackColor = UiTheme.Surface,
        Padding = new Padding(12, 0, 12, 12), Margin = new Padding(0, 0, 0, 12)
    };
    private readonly Label _echNote = new() { AutoSize = true, MaximumSize = new Size(650, 0), ForeColor = Color.DarkOrange };
    private readonly Label _error = new()
    {
        AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(850, 0),
        ForeColor = Color.Firebrick, Margin = new Padding(0, 8, 0, 0)
    };
    private readonly Label _tlsHeading;
    private readonly ComboBox _tls;
    private readonly ComboBox _fingerprint;
    private readonly ComboBox _alpn;
    private readonly ComboBox _allowInsecure;
    private readonly ComboBox _echForceQuery;
    private ComboBox? _network;
    private readonly TextBox _port;
    private readonly TextBox _subscriptionDns;
    private readonly Label _subscriptionDnsLabel;
    private readonly TextBox _sni;
    private readonly TextBox _publicKey;
    private readonly TextBox _shortId;
    private readonly TextBox _spiderX;
    private readonly TextBox _mldsa65Verify;
    private readonly TextBox _echConfigList;
    private readonly ValueChipInput _dnsChips;
    private readonly ValueChipInput _hostsChips;
    private readonly ComboBox _keepAliveCombo;
    private readonly TextBox _keepAliveIdleBox;
    private readonly TextBox _keepAliveIntervalBox;
    private CoreOptionsEditor? _xrayEditor;
    private CoreOptionsEditor? _singboxEditor;
    private TabPage? _xrayTab;
    private TabPage? _mihomoTab;
    private TextBox? _mihomoOptions;
    private TabPage? _singboxTab;
    private Server _source;
    private Server _server;
    private bool _initialized;
    private bool _updatingTransport;
    private bool _saved;

    protected ServerForm()
    {
        using var construction = UiTheme.BatchLayout(this);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 700);
        MinimumSize = new Size(620, 500);
        Font = UiTheme.DefaultFont;
        Icon = Resources.icon;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(12);
        Name = "ServerForm";
        // Reduce flicker while the dialog builds its many controls.
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        SuspendLayout();
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var coreLine = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, BackColor = UiTheme.Surface,
            Padding = new Padding(12, 12, 12, 8), Margin = Padding.Empty
        };
        coreLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        coreLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        coreLine.Controls.Add(new Label
        {
            AutoSize = true, Text = "运行核心", Anchor = AnchorStyles.Left,
            Font = UiTheme.HeadingFont, Margin = Padding.Empty
        }, 0, 0);
        coreLine.Controls.Add(_coreComboBox, 1, 0);
        layout.Controls.Add(coreLine, 0, 0);
        layout.Controls.Add(_coreNote, 0, 1);
        var dnsLine = new TableLayoutPanel
        {
            Name = "SubscriptionDnsPanel", AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2,
            BackColor = UiTheme.Surface, Padding = new Padding(12, 0, 12, 8), Margin = new Padding(0, 0, 0, 8)
        };
        dnsLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        dnsLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _subscriptionDnsLabel = new Label
        {
            Name = "SubscriptionDnsLabel", AutoSize = true, Text = "节点解析 DNS",
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 12, 0)
        };
        _subscriptionDns = new TextBox
        {
            Name = "SubscriptionDnsTextBox", ReadOnly = true, AccessibleName = "节点解析 DNS",
            AccessibleDescription = "各兼容核心共用，按显示顺序尝试，仅用于解析代理节点的连接地址。",
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty
        };
        dnsLine.Controls.Add(_subscriptionDnsLabel, 0, 0);
        dnsLine.Controls.Add(_subscriptionDns, 1, 0);
        layout.Controls.Add(dnsLine, 0, 2);
        layout.Controls.Add(_tabs, 0, 3);
        layout.Controls.Add(_error, 0, 4);
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            Padding = new Padding(0, 8, 0, 0), Margin = Padding.Empty
        };
        var save = new Button
        {
            Name = "ControlButton", Text = "保存", AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 32),
            Margin = new Padding(8, 0, 0, 0)
        };
        var cancel = new Button
        {
            Name = "CancelButton", Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 32), Margin = Padding.Empty
        };
        save.Click += ControlButton_Click;
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;
        layout.Controls.Add(buttons, 0, 5);
        Controls.Add(layout);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(_fields);
        _basicTab.Controls.Add(scroll);
        _tabs.TabPages.Add(_basicTab);

        AddSection("节点信息");
        (_, RemarkTextBox) = CreateTextBox("Remark", "备注", _ => true, value => Server.Remarks = value, "");
        (_, AddressTextBox) = CreateTextBox("Address", "地址", _ => true, value => Server.Address = value, "");
        (_, _port) = CreateTextBox("Port", "端口（1–65535；原生端点可留空）", _ => true,
            value => Server.Port = string.IsNullOrWhiteSpace(value) ? 0 : ushort.Parse(value), "", 100);
        _tlsHeading = AddSection("TLS / REALITY / ECH");
        _tls = AddComboBox("TLSSecure", "TLS 安全类型", Constants.TLSSecure, value => Server.StreamSecurity = value, "");
        (_, _sni) = CreateTextBox("Sni", "服务器名称 SNI", _ => true, value => Server.Sni = value, "");
        _fingerprint = AddComboBox("Fingerprint", "客户端指纹", Constants.Fingerprints, value => Server.Fingerprint = value, "", editable: true);
        (_, _publicKey) = CreateTextBox("PublicKey", "REALITY 公钥", _ => true, value => Server.PublicKey = value, "");
        (_, _shortId) = CreateTextBox("ShortId", "REALITY Short ID", _ => true, value => Server.ShortId = value, "");
        (_, _spiderX) = CreateTextBox("SpiderX", "REALITY SpiderX", _ => true, value => Server.SpiderX = value, "");
        (_, _mldsa65Verify) = CreateTextBox("Mldsa65Verify", "ML-DSA-65 验证值", _ => true, value => Server.Mldsa65Verify = value, "");
        _alpn = AddComboBox("Alpn", "ALPN", Constants.Alpn, value => Server.Alpn = value, "", editable: true);
        _allowInsecure = AddComboBox("allowInsecure", "跳过证书验证（旧字段）", Constants.AllowInsecure,
            value => Server.AllowInsecure = value switch { "true" => true, "false" => false, _ => null }, "");
        (_, _echConfigList) = CreateTextBox("EchConfigList", "ECH 配置列表", _ => true, value => Server.EchConfigList = value, "");
        _echForceQuery = AddComboBox("EchForceQuery", "ECH 强制查询（旧字段）", Constants.EchForceQuerys, value => Server.EchForceQuery = value, "", editable: true);
        AddRow(new Label(), _echNote);

        AddSection("DNS / 保活覆盖");
        _keepAliveCombo = AddComboBox("TcpKeepAlive", "TCP 保活", ["跟随全局设置", "强制开启", "强制关闭"],
            value => Server.TcpKeepAlive = value switch { "强制开启" => true, "强制关闭" => false, _ => null }, "跟随全局设置");
        (_, _keepAliveIdleBox) = CreateTextBox("TcpKeepAliveIdle", "空闲时长（秒，留空跟随全局）", IsOptionalSeconds,
            value => Server.TcpKeepAliveIdle = ParseOptionalSeconds(value), "", 100);
        (_, _keepAliveIntervalBox) = CreateTextBox("TcpKeepAliveInterval", "探测间隔（秒，留空跟随全局）", IsOptionalSeconds,
            value => Server.TcpKeepAliveInterval = ParseOptionalSeconds(value), "", 100);

        _dnsChips = new ValueChipInput { Name = "NodeDnsChips", PlaceholderText = "输入 DNS 后回车添加" };
        AddRow(new Label { AutoSize = true, Text = "节点 DNS（留空走全局）", Anchor = AnchorStyles.Left }, _dnsChips);
        _saveActions.Add(_dnsChips, raw => SaveNodeDns(((ValueChipInput)raw).Values));

        _hostsChips = new ValueChipInput { Name = "NodeHostsChips", PlaceholderText = "订阅 hosts（走系统）" };
        AddRow(new Label { AutoSize = true, Text = "订阅 hosts", Anchor = AnchorStyles.Left }, _hostsChips);
        _hostsChips.Enabled = false; // hosts 走系统，仅展示订阅快照

        AddSection("协议 / 传输选项");
        _coreComboBox.SelectedIndexChanged += (_, _) => UpdateCoreNotice();
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_initialized && _xrayTab != null && _tabs.SelectedTab == _xrayTab)
                EnsureCoreOptions(ECoreType.Xray);
            else if (_initialized && _singboxTab != null && _tabs.SelectedTab == _singboxTab)
                EnsureCoreOptions(ECoreType.Singbox);
        };
        ResumeLayout(false);
    }

    protected abstract EConfigType TypeName { get; }

    /// <summary>The isolated draft; callers may read the accepted node after ShowDialog returns OK.</summary>
    public Server Server
    {
        get => _server;
        protected set
        {
            ArgumentNullException.ThrowIfNull(value);
            _source = value;
            _server = CloneServer(value);
        }
    }

    /// <summary>Protocol save callbacks must capture this draft, never the constructor's input node.</summary>
    protected T EditServer<T>(T source) where T : Server
    {
        Server = source;
        return (T)Server;
    }

    private static Server CloneServer(Server source)
    {
        var clone = (Server)source.Clone();
        if (clone is SocksServer socks)
            socks.RemoteHosts = socks.RemoteHosts?.ToArray();
        return clone;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        // Apply the initial styles and values before WinForms creates the child
        // windows. Switching native ComboBox styles in Load recreates their handles.
        if (!_initialized && _server != null)
        {
            using var layout = UiTheme.BatchLayout(this);
            InitializeValues();
        }
        base.OnHandleCreated(e);
    }

    protected override void OnLoad(EventArgs e)
    {
        if (!_initialized)
        {
            using var layout = UiTheme.BatchLayout(this);
            InitializeValues();
        }
        base.OnLoad(e);
    }

    private void InitializeValues()
    {
        if (_initialized)
            return;
        _initialized = true;
        Text = TypeName + " 节点配置";
        RemarkTextBox.Text = Server.Remarks;
        AddressTextBox.Text = Server.Address;
        _port.Text = Server.Port.ToString();
        SetComboValue(_tls, Server.StreamSecurity);
        _sni.Text = Server.Sni;
        SetComboValue(_fingerprint, Server.Fingerprint);
        _publicKey.Text = Server.PublicKey;
        _shortId.Text = Server.ShortId;
        _spiderX.Text = Server.SpiderX;
        _mldsa65Verify.Text = Server.Mldsa65Verify;
        SetComboValue(_alpn, Server.Alpn);
        SetComboValue(_allowInsecure, Server.AllowInsecure?.ToString().ToLowerInvariant());
        _echConfigList.Text = Server.EchConfigList;
        SetComboValue(_echForceQuery, Server.EchForceQuery);
        var cores = CoreCapabilities.AvailableCores(Server.ConfigType).ToList();
        if (!cores.Contains(Server.Core) && Server.ConfigType != EConfigType.ShadowsocksR)
            cores.Add(Server.Core);
        _coreComboBox.Items.AddRange(cores.Cast<object>().ToArray());
        _coreComboBox.SelectedItem = Server.Core;
        if (Server.ConfigType is EConfigType.ShadowsocksR or EConfigType.Mihomo)
        {
            _basicTab.Text = Server.ConfigType == EConfigType.Mihomo ? "节点信息" : "SSR node";
            if (Server.ConfigType == EConfigType.Mihomo)
            {
                HideField(AddressTextBox);
                HideField(_port);
            }
            if (_fields.GetControlFromPosition(0, _fields.GetRow(_port)) is Label portLabel)
                portLabel.Text = "Port";
            foreach (var control in new Control[] { _tlsHeading, _tls, _sni, _fingerprint, _publicKey, _shortId, _spiderX,
                         _mldsa65Verify, _alpn, _allowInsecure, _echConfigList, _echForceQuery, _echNote })
                HideField(control);
        }
        else
        {
            _xrayTab = new TabPage("Xray 高级") { Name = "XrayOptionsTabPage", Padding = new Padding(4) };
            _singboxTab = new TabPage("Singbox 高级") { Name = "SingboxOptionsTabPage", Padding = new Padding(4) };
            _tabs.TabPages.AddRange(new[] { _xrayTab, _singboxTab });
        }
        if (Server is not MihomoServer && CoreCapabilities.Supports(Server.ConfigType, ECoreType.Mihomo))
            InitializeMihomoOptions();
        var hasSubscriptionDns = !string.IsNullOrWhiteSpace(Server.SubscriptionDns);
        _subscriptionDns.Text = hasSubscriptionDns ? Server.SubscriptionDns : "未提供（沿用全局解析设置）";
        if (hasSubscriptionDns && Global.Settings.DnsOverride)
            _subscriptionDnsLabel.Text = "节点解析 DNS（已覆写）";
        InitializeKeepAliveValues();
        InitializeDnsPreview();
        i18N.TranslateForm(this);
        _fields.Enabled = !Server.IsInGroup();
        if (Server.IsInGroup())
        {
            if (_mihomoOptions != null)
                _mihomoOptions.ReadOnly = Server.ClashProxy == null;
            _coreComboBox.Enabled = Server.ClashProxy != null &&
                CoreCapabilities.AvailableCores(Server.ConfigType).Count(core => core != ECoreType.Auto) > 1;
            if (_xrayEditor != null) _xrayEditor.Enabled = false;
            if (_singboxEditor != null) _singboxEditor.Enabled = false;
            if (AcceptButton is Control saveButton)
                saveButton.Enabled = _coreComboBox.Enabled || _mihomoOptions is { ReadOnly: false };
        }
        foreach (var control in _saveActions.Keys)
            _initialValues[control] = GetValue(control);
        UpdateCoreNotice();
        UiTheme.Apply(this);
        if (AcceptButton is Button button)
            UiTheme.PrimaryButton(button);
    }

    private void InitializeKeepAliveValues()
    {
        SetComboValue(_keepAliveCombo, Server.TcpKeepAlive switch
        {
            true => "强制开启",
            false => "强制关闭",
            _ => "跟随全局设置"
        });
        _keepAliveIdleBox.Text = Server.TcpKeepAliveIdle?.ToString() ?? string.Empty;
        _keepAliveIntervalBox.Text = Server.TcpKeepAliveInterval?.ToString() ?? string.Empty;
    }

    private void InitializeDnsPreview()
    {
        var profile = Server.ClashDnsProfile;
        // 节点级覆盖优先展示；为空时展示订阅快照带来的 DNS 作为预填值。
        var dnsValues = new List<string>(Server.DnsServers ?? []);
        var hostValues = new List<string>();

        if (dnsValues.Count == 0 && profile?["dns"] is JsonObject dns)
        {
            // 展示所有主 DNS 来源：nameserver / default-nameserver / fallback / nameserver-policy。
            foreach (var key in new[] { "nameserver", "default-nameserver", "fallback", "direct-nameserver", "nameserver-policy" })
                if (dns[key] is JsonNode node)
                    dnsValues.AddRange(FlattenDns(node));
        }
        if (profile?["hosts"] is JsonObject hosts)
            foreach (var (domain, address) in hosts)
                hostValues.Add($"{domain} → {FlattenDns(address).FirstOrDefault() ?? ""}");

        _dnsChips.SetValues(dnsValues.Distinct(StringComparer.OrdinalIgnoreCase));
        _hostsChips.SetValues(hostValues);
    }

    /// <summary>把订阅里的 DNS 值（字符串 / 数组 / policy 映射）摊平成服务器字符串列表。</summary>
    private static IEnumerable<string> FlattenDns(JsonNode? node)
    {
        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            if (!string.IsNullOrWhiteSpace(text))
                yield return text;
        }
        else if (node is JsonArray array)
        {
            foreach (var entry in array)
                if (entry is JsonValue item && item.TryGetValue<string>(out var value) && !string.IsNullOrWhiteSpace(value))
                    yield return value;
        }
        else if (node is JsonObject map)
        {
            foreach (var (_, servers) in map)
                foreach (var value in FlattenDns(servers))
                    yield return value;
        }
    }

    /// <summary>把用户在 chip 框里编辑后的 DNS 写入节点级覆盖列表（优先于订阅快照与全局）。</summary>
    private void SaveNodeDns(IReadOnlyList<string> values)
    {
        Server.DnsServers = values.Count > 0 ? new List<string>(values) : null;
    }

    private void InitializeMihomoOptions()
    {
        _mihomoOptions = new TextBox
        {
            Name = "MihomoOptionsTextBox", Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true,
            ScrollBars = ScrollBars.Both, WordWrap = false,
            Text = Server.MihomoOptions?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? ""
        };
        var container = new Panel { Dock = DockStyle.Fill };
        container.Controls.Add(_mihomoOptions);
        container.Controls.Add(new Label
        {
            Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(620, 0),
            Text = "仅用于 Mihomo。留空沿用节点原有设置。可填 JSON，例如 { \"udp\": true, \"ip-version\": \"ipv4-prefer\" }。也支持布尔值 tfo 和 mptcp。"
        });
        _mihomoTab = AddProtocolTab("Mihomo 高级", container);
        _mihomoTab.Name = "MihomoOptionsTabPage";
    }

    private JsonObject? ReadMihomoOptions()
    {
        var editor = _mihomoOptions;
        if (editor == null)
            return Server.MihomoOptions;
        if (string.IsNullOrWhiteSpace(editor.Text))
            return null;
        try
        {
            var options = CoreProfileOptions.ParseObject(editor.Text, "Mihomo");
            MihomoConfigUtils.ValidateNodeOptions(options);
            return options.Count == 0 ? null : options;
        }
        catch (MessageException)
        {
            _tabs.SelectedTab = _mihomoTab;
            editor.Focus();
            throw;
        }
    }

    private CoreOptionsEditor EnsureCoreOptions(ECoreType core)
    {
        var existing = core == ECoreType.Xray ? _xrayEditor : _singboxEditor;
        if (existing != null)
            return existing;
        var page = (core == ECoreType.Xray ? _xrayTab : _singboxTab)
            ?? throw new InvalidOperationException("This node has no native core options page.");
        using var layout = UiTheme.BatchLayout(page);
        page.AutoScroll = true;
        var editor = new CoreOptionsEditor(core,
            (core == ECoreType.Xray ? Server.XrayOptions : Server.SingboxOptions) ?? new CoreProfileOptions())
        {
            Dock = DockStyle.Top, Enabled = !Server.IsInGroup()
        };
        void FitEditorHeight() => editor.Height = Math.Max(editor.MinimumSize.Height, page.ClientSize.Height - page.Padding.Vertical);
        page.ClientSizeChanged += (_, _) => FitEditorHeight();
        FitEditorHeight();
        if (core == ECoreType.Xray)
            _xrayEditor = editor;
        else
            _singboxEditor = editor;
        page.Controls.Add(editor);
        i18N.TranslateForm(editor);
        return editor;
    }

    private CoreProfileOptions ReadCoreOptions(ECoreType core)
    {
        var editor = core == ECoreType.Xray ? _xrayEditor : _singboxEditor;
        if (editor != null)
            return editor.ReadOptions();
        try
        {
            return CoreOptionsEditor.ReadUnopenedOptions(core,
                (core == ECoreType.Xray ? Server.XrayOptions : Server.SingboxOptions) ?? new CoreProfileOptions());
        }
        catch (CoreOptionsValidationException)
        {
            return EnsureCoreOptions(core).ReadOptions();
        }
    }

    private void UpdateTransportChoices(ECoreType core)
    {
        if (_network == null)
            return;
        var current = _network.Text;
        _updatingTransport = true;
        _network.BeginUpdate();
        try
        {
            _network.Items.Clear();
            _network.Items.AddRange(CoreCapabilities.AvailableTransports(Server.ConfigType, core).Cast<object>().ToArray());
            // Keep an imported or now-incompatible selection visible until the user explicitly corrects it.
            SetComboValue(_network, current);
        }
        finally
        {
            _network.EndUpdate();
            _updatingTransport = false;
        }
        if (!CoreCapabilities.AvailableTransports(Server.ConfigType, core).Contains(CoreCapabilities.NormalizeTransport(current, core)))
            _coreNote.Text += "\r\n当前导入的传输不受此核心/协议支持；旧值仍显示，请选择兼容的传输后保存。";
    }

    private void UpdateCoreNotice()
    {
        if (_server == null)
            return;
        if (_coreComboBox.SelectedItem is not ECoreType selected)
        {
            _coreNote.Text = i18N.Translate("Select a supported core to save this node. The imported core selection is preserved until then.");
            return;
        }
        try
        {
            var probe = CloneServer(Server);
            probe.Core = selected;
            var resolved = CoreCapabilities.Resolve(probe);
            if (resolved == ECoreType.Mihomo)
            {
                _coreNote.Text = Server.ConfigType == EConfigType.ShadowsocksR
                    ? i18N.TranslateFormat("ShadowsocksR uses Mihomo {0}. TLS, REALITY and Xray/Singbox advanced options do not apply; stored values are preserved.", CoreCapabilities.MihomoVersion)
                    : Server is MihomoServer
                        ? $"Mihomo {CoreCapabilities.MihomoVersion} 原生单节点。仅编辑一个 proxy JSON 对象；保存后使用 Netch 的流量处理模式。"
                        : $"当前使用 Mihomo {CoreCapabilities.MihomoVersion}。节点、TLS 和传输字段按 Mihomo 生成；Xray / Singbox 高级选项单独保留。";
                if (Server is not MihomoServer && Server.ConfigType != EConfigType.ShadowsocksR)
                    UpdateTransportChoices(resolved);
                _echNote.Text = string.Empty;
                return;
            }
            _coreNote.Text = selected == ECoreType.Auto
                ? $"Auto 当前使用 {resolved}；优先采用设置中的默认核心，不支持时按协议回退。两个核心的高级字段分别保存，切换核心不会丢失草稿。"
                : $"当前使用 {resolved}；两个核心的高级字段分别保存。导入的未知选项保留，保存时会显示需要处理的字段。";
            UpdateTransportChoices(resolved);
            if (CoreCapabilities.IsEndpoint(probe, resolved))
                _coreNote.Text += "\r\nEndpoint 的实际服务器地址在 Singbox 高级 → Endpoint 或协议 JSON 中配置；基础地址和端口可以留空。";
            if (resolved == ECoreType.Singbox && Server.ConfigType == EConfigType.Hysteria2)
                _coreNote.Text += "\r\n原生 Outbound.server/server_ports 或 realm 可替代基础地址/端口；realm 需 server_url、realm_id 和 stun_servers。请在 Singbox 高级 → 出站协议中配置。";
            _echNote.Text = resolved == ECoreType.Xray
                ? $"Xray {CoreCapabilities.XrayVersion} 已移除 echForceQuery 和 allowInsecure。旧值会显示并保留；请清空 ECH 强制查询，证书验证请使用 TLS 分类中的可信证书或证书固定值。"
                : "ECH 强制查询是旧版 Xray 字段；导入值会保留。sing-box 的 ECH 请在 TLS 分类中配置 ech 对象。";
        }
        catch (MessageException)
        {
            _coreNote.Text = "导入的核心选择不支持当前协议。请选择支持的核心后保存；原始选择尚未修改。";
        }
    }

    protected TextBox AddressTextBox;
    protected TextBox RemarkTextBox;

    protected TabPage AddProtocolTab(string title, Control editor)
    {
        var tab = new TabPage(title) { Padding = new Padding(12) };
        tab.Controls.Add(editor);
        _tabs.TabPages.Add(tab);
        return tab;
    }

    protected virtual void ReadProtocolOptions() { }

    protected (Label, TextBox) CreateTextBox(string name, string remark, Func<string, bool> check, Action<string> save,
        string value, int width = InputBoxWidth)
    {
        var control = new TextBox { Name = name + "TextBox", Text = value ?? string.Empty, Width = width, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        if (width != InputBoxWidth)
            control.Anchor = AnchorStyles.Left;
        _checkActions.Add(control, check);
        _saveActions.Add(control, raw => save((string)raw));
        var label = new Label { Name = name + "Label", AutoSize = true, Text = remark, Anchor = AnchorStyles.Left };
        AddRow(label, control);
        return (label, control);
    }

    protected void CreateComboBox(string name, string remark, List<string> values, Action<string> save, string value, int width = InputBoxWidth)
    {
        AddComboBox(name, remark, values, save, value, width);
    }

    protected void CreateTransportComboBox(Action<string> save, string value)
    {
        _network = AddComboBox("Network", "Network", new List<string>(), save, value);
        _network.SelectedIndexChanged += (_, _) => { if (!_updatingTransport) UpdateCoreNotice(); };
    }

    private ComboBox AddComboBox(string name, string remark, List<string> values, Action<string> save, string value,
        int width = InputBoxWidth, bool editable = false)
    {
        var control = new ComboBox
        {
            Name = name + "ComboBox", Width = width, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList
        };
        control.Items.AddRange(values.ToArray());
        SetComboValue(control, value);
        _saveActions.Add(control, raw => save((string)raw));
        AddRow(new Label { Name = name + "Label", AutoSize = true, Text = remark, Anchor = AnchorStyles.Left }, control);
        return control;
    }

    private static void SetComboValue(ComboBox control, string? value)
    {
        value ??= string.Empty;
        if (!control.Items.Contains(value))
            control.Items.Add(value);
        control.SelectedItem = value;
    }

    protected void CreateCheckBox(string name, string remark, Action<bool> save, bool value)
    {
        var control = new CheckBox { Name = name + "CheckBox", AutoSize = true, Checked = value, Text = remark };
        _saveActions.Add(control, raw => save((bool)raw));
        AddRow(new Label(), control);
    }

    private Label AddSection(string title)
    {
        var row = _fields.RowCount++;
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = new Label
        {
            Text = title, AutoSize = true, Anchor = AnchorStyles.Left,
            Font = UiTheme.HeadingFont,
            Margin = new Padding(0, row == 0 ? 0 : 12, 0, 8)
        };
        _fields.Controls.Add(heading, 0, row);
        _fields.SetColumnSpan(heading, 2);
        return heading;
    }

    private void AddRow(Label label, Control control)
    {
        _fields.SuspendLayout();
        try
        {
            var row = _fields.RowCount++;
            _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            label.Margin = new Padding(0, 6, 16, 6);
            label.MaximumSize = new Size(154, 0);
            control.Margin = new Padding(0, 4, 0, 6);
            _fields.Controls.Add(label, 0, row);
            _fields.Controls.Add(control, 1, row);
        }
        finally
        {
            _fields.ResumeLayout(true);
        }
    }

    private void HideField(Control control)
    {
        _inactiveFields.Add(control);
        var row = _fields.GetRow(control);
        for (var column = 0; column < _fields.ColumnCount; column++)
            if (_fields.GetControlFromPosition(column, row) is { } field)
                field.Visible = false;
        _fields.RowStyles[row].SizeType = SizeType.Absolute;
        _fields.RowStyles[row].Height = 0;
    }

    private static object GetValue(Control control) => control is CheckBox checkBox ? checkBox.Checked : control.Text;

    private static bool IsOptionalSeconds(string text) => string.IsNullOrWhiteSpace(text) ||
        int.TryParse(text, out var value) && value is >= 1 and <= 86400;

    private static int? ParseOptionalSeconds(string text) =>
        int.TryParse(text, out var value) && value is >= 1 and <= 86400 ? value : null;

    private void ControlButton_Click(object sender, EventArgs e)
    {
        if (_saved)
            return;
        InitializeValues();
        _error.Text = string.Empty;
        if (Server.IsInGroup())
        {
            if ((!_coreComboBox.Enabled && _mihomoOptions is not { ReadOnly: false }) ||
                _coreComboBox.SelectedItem is not ECoreType subscriptionCore)
                return;
            var index = Global.Settings.Server.IndexOf(_source);
            if (index < 0)
            {
                _error.Text = i18N.Translate("This subscription node was refreshed. Reopen it to change the core.");
                return;
            }
            var accepted = CloneServer(_source);
            accepted.Core = subscriptionCore;
            try
            {
                accepted.MihomoOptions = ReadMihomoOptions();
                CoreCapabilities.Validate(accepted, CoreCapabilities.Resolve(accepted));
            }
            catch (MessageException ex)
            {
                _error.Text = ex.Message;
                return;
            }
            Global.Settings.Server[index] = accepted;
            _server = accepted;
            _saved = true;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        foreach (var control in _checkActions.Keys)
            control.ForeColor = UiTheme.Text;
        var invalid = _checkActions.Where(pair => !_inactiveFields.Contains(pair.Key) && !pair.Value(pair.Key.Text)).Select(pair => pair.Key).ToArray();
        if (invalid.Length > 0)
        {
            foreach (var control in invalid)
                control.ForeColor = Color.Firebrick;
            _tabs.SelectedTab = _basicTab;
            invalid[0].Focus();
            _error.Text = "请修正标红的节点字段；地址不能为空，端口应为 1–65535，数字字段应使用有效数字。";
            return;
        }

        var draftBeforeSave = CloneServer(Server);
        try
        {
            Server.MihomoOptions = ReadMihomoOptions();
            var xray = Server.XrayOptions?.Clone() ?? new CoreProfileOptions();
            var singbox = Server.SingboxOptions?.Clone() ?? new CoreProfileOptions();
            if (_xrayTab != null)
            {
                try { xray = ReadCoreOptions(ECoreType.Xray); }
                catch (CoreOptionsValidationException) { _tabs.SelectedTab = _xrayTab; throw; }
            }
            if (_singboxTab != null)
            {
                try { singbox = ReadCoreOptions(ECoreType.Singbox); }
                catch (CoreOptionsValidationException) { _tabs.SelectedTab = _singboxTab; throw; }
            }

            if (_coreComboBox.SelectedItem is not ECoreType selectedCore)
                throw new MessageException("Core：请选择有效的运行核心。");
            ReadProtocolOptions();
            var probe = CloneServer(Server);
            probe.Core = selectedCore;
            if (Server is not MihomoServer)
            {
                probe.Address = AddressTextBox.Text;
                probe.Port = ushort.TryParse(_port.Text, out var currentPort) ? currentPort : 0;
            }
            probe.XrayOptions = xray;
            probe.SingboxOptions = singbox;
            var core = CoreCapabilities.Resolve(probe);
            var optionalEndpoint = CoreCapabilities.AllowsEmptyEndpoint(probe, core);
            var addressValid = optionalEndpoint || !string.IsNullOrWhiteSpace(probe.Address);
            var portValid = Server is MihomoServer
                ? optionalEndpoint || probe.Port is >= 1 and <= 65535
                : ushort.TryParse(_port.Text, out var parsedPort) && (parsedPort > 0 || optionalEndpoint) ||
                    optionalEndpoint && string.IsNullOrWhiteSpace(_port.Text);
            if (!addressValid || !portValid)
            {
                if (!addressValid) AddressTextBox.ForeColor = Color.Firebrick;
                if (!portValid) _port.ForeColor = Color.Firebrick;
                _tabs.SelectedTab = _basicTab;
                (!addressValid ? AddressTextBox : _port).Focus();
                throw new MessageException("Server：地址不能为空，端口应为 1–65535；原生端点或 realm 可省略基础地址和端口。");
            }

            // Every callback targets the private draft. Only publish a fresh clone after all checks succeed.
            foreach (var pair in _saveActions)
            {
                if (_inactiveFields.Contains(pair.Key))
                    continue;
                var value = GetValue(pair.Key);
                if (!_initialValues.TryGetValue(pair.Key, out var initial) || !Equals(value, initial))
                    pair.Value(value);
            }
            if (Server is MihomoServer mihomo)
                mihomo.Proxy["name"] = Server.Remarks;
            Server.Core = selectedCore;
            Server.XrayOptions = xray;
            Server.SingboxOptions = singbox;
            if (core == ECoreType.Xray && !string.IsNullOrWhiteSpace(Server.EchForceQuery))
            {
                _tabs.SelectedTab = _basicTab;
                _echForceQuery.Focus();
                throw new MessageException("EchForceQuery：当前 Xray 已移除 echForceQuery，请清空旧值，改用 EchConfigList 或 TLS.echSockopt。");
            }
            CoreCapabilities.Validate(Server, core);
            var accepted = CloneServer(Server);
            var index = Global.Settings.Server.IndexOf(_source);
            if (index >= 0)
                Global.Settings.Server[index] = accepted;
            else
                Global.Settings.Server.Add(accepted);
            _server = accepted;
            _saved = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (MessageException ex)
        {
            _error.Text = "未保存：" + ex.Message;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidOperationException or ArgumentException)
        {
            _error.Text = "未保存：字段类型或数值无效，请检查节点及高级设置。原节点未修改。";
        }
        finally
        {
            if (!_saved)
            {
                // Keep callback closures on the same draft instance, but roll back any failed save attempt.
                foreach (var property in Server.GetType().GetProperties().Where(property => property.SetMethod?.IsPublic == true))
                    property.SetValue(Server, property.GetValue(draftBeforeSave));
            }
        }
    }
}
