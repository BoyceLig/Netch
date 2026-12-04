using System.ComponentModel;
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
    private readonly TableLayoutPanel _fields = new() { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, Padding = new Padding(8) };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _basicTab = new("节点 / TLS / 传输");
    private readonly ComboBox _coreComboBox = new() { Name = "CoreComboBox", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Label _coreNote = new() { AutoSize = true, MaximumSize = new Size(850, 0) };
    private readonly Label _echNote = new() { AutoSize = true, MaximumSize = new Size(650, 0), ForeColor = Color.DarkOrange };
    private readonly Label _error = new() { AutoSize = true, MaximumSize = new Size(850, 0), ForeColor = Color.Firebrick };
    private readonly ComboBox _tls;
    private readonly ComboBox _fingerprint;
    private readonly ComboBox _alpn;
    private readonly ComboBox _allowInsecure;
    private readonly ComboBox _echForceQuery;
    private ComboBox? _network;
    private readonly TextBox _port;
    private readonly TextBox _sni;
    private readonly TextBox _publicKey;
    private readonly TextBox _shortId;
    private readonly TextBox _spiderX;
    private readonly TextBox _mldsa65Verify;
    private readonly TextBox _echConfigList;
    private CoreOptionsEditor _xrayEditor;
    private CoreOptionsEditor _singboxEditor;
    private TabPage _xrayTab;
    private TabPage _singboxTab;
    private Server _source;
    private Server _server;
    private bool _initialized;
    private bool _updatingTransport;
    private bool _saved;

    protected ServerForm()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 700);
        MinimumSize = new Size(620, 500);
        Font = new Font("微软雅黑", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
        Icon = Icon.FromHandle(Resources.Netch.GetHicon());
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(8);
        Name = "ServerForm";
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var coreLine = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2 };
        coreLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        coreLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        coreLine.Controls.Add(new Label { AutoSize = true, Text = "运行核心", Anchor = AnchorStyles.Left }, 0, 0);
        coreLine.Controls.Add(_coreComboBox, 1, 0);
        layout.Controls.Add(coreLine, 0, 0);
        layout.Controls.Add(_coreNote, 0, 1);
        layout.Controls.Add(_tabs, 0, 2);
        layout.Controls.Add(_error, 0, 3);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var save = new Button { Name = "ControlButton", Text = "保存", AutoSize = true };
        var cancel = new Button { Name = "CancelButton", Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += ControlButton_Click;
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;
        layout.Controls.Add(buttons, 0, 4);
        Controls.Add(layout);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(_fields);
        _basicTab.Controls.Add(scroll);
        _tabs.TabPages.Add(_basicTab);

        (_, RemarkTextBox) = CreateTextBox("Remark", "备注", _ => true, value => Server.Remarks = value, "");
        (_, AddressTextBox) = CreateTextBox("Address", "地址", _ => true, value => Server.Address = value, "");
        (_, _port) = CreateTextBox("Port", "端口（1–65535；原生端点可留空）", _ => true,
            value => Server.Port = string.IsNullOrWhiteSpace(value) ? 0 : ushort.Parse(value), "", 100);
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
        _coreComboBox.SelectedIndexChanged += (_, _) => UpdateCoreNotice();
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

    protected override void OnLoad(EventArgs e)
    {
        InitializeValues();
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
        if (Server.ConfigType == EConfigType.ShadowsocksR)
        {
            _basicTab.Text = "SSR node";
            if (_fields.GetControlFromPosition(0, _fields.GetRow(_port)) is Label portLabel)
                portLabel.Text = "Port";
            foreach (var control in new Control[] { _tls, _sni, _fingerprint, _publicKey, _shortId, _spiderX,
                         _mldsa65Verify, _alpn, _allowInsecure, _echConfigList, _echForceQuery, _echNote })
                HideField(control);
        }
        else
        {
            _xrayEditor = new CoreOptionsEditor(ECoreType.Xray, Server.XrayOptions ?? new CoreProfileOptions()) { Dock = DockStyle.Fill };
            _singboxEditor = new CoreOptionsEditor(ECoreType.Singbox, Server.SingboxOptions ?? new CoreProfileOptions()) { Dock = DockStyle.Fill };
            _xrayTab = new TabPage("Xray 高级") { Name = "XrayOptionsTabPage" };
            _singboxTab = new TabPage("Singbox 高级") { Name = "SingboxOptionsTabPage" };
            _xrayTab.Controls.Add(_xrayEditor);
            _singboxTab.Controls.Add(_singboxEditor);
            _tabs.TabPages.AddRange(new[] { _xrayTab, _singboxTab });
        }
        i18N.TranslateForm(this);
        _fields.Enabled = !Server.IsInGroup();
        if (Server.IsInGroup())
        {
            _coreComboBox.Enabled = false;
            if (_xrayEditor != null) _xrayEditor.Enabled = false;
            if (_singboxEditor != null) _singboxEditor.Enabled = false;
            if (AcceptButton is Control saveButton)
                saveButton.Enabled = false;
        }
        foreach (var control in _saveActions.Keys)
            _initialValues[control] = GetValue(control);
        UpdateCoreNotice();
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
                _coreNote.Text = i18N.TranslateFormat("ShadowsocksR uses Mihomo {0}. TLS, REALITY and Xray/Singbox advanced options do not apply; stored values are preserved.", CoreCapabilities.MihomoVersion);
                _echNote.Text = string.Empty;
                return;
            }
            _coreNote.Text = selected == ECoreType.Auto
                ? $"Auto 当前使用 {resolved}；可显式选择核心。两个核心的高级字段分别保存，切换核心不会丢失草稿。"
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

    private void AddRow(Label label, Control control)
    {
        var row = _fields.RowCount++;
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Margin = new Padding(3, 3, 3, 5);
        _fields.Controls.Add(label, 0, row);
        _fields.Controls.Add(control, 1, row);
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

    private void ControlButton_Click(object sender, EventArgs e)
    {
        if (_saved)
            return;
        InitializeValues();
        _error.Text = string.Empty;
        foreach (var control in _checkActions.Keys)
            control.ForeColor = SystemColors.WindowText;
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
            var xray = Server.XrayOptions?.Clone() ?? new CoreProfileOptions();
            var singbox = Server.SingboxOptions?.Clone() ?? new CoreProfileOptions();
            if (_xrayEditor != null)
            {
                try { xray = _xrayEditor.ReadOptions(); }
                catch (CoreOptionsValidationException) { _tabs.SelectedTab = _xrayTab; throw; }
            }
            if (_singboxEditor != null)
            {
                try { singbox = _singboxEditor.ReadOptions(); }
                catch (CoreOptionsValidationException) { _tabs.SelectedTab = _singboxTab; throw; }
            }

            if (_coreComboBox.SelectedItem is not ECoreType selectedCore)
                throw new MessageException("Core：请选择有效的运行核心。");
            var probe = CloneServer(Server);
            probe.Core = selectedCore;
            probe.Address = AddressTextBox.Text;
            probe.Port = ushort.TryParse(_port.Text, out var currentPort) ? currentPort : 0;
            probe.XrayOptions = xray;
            probe.SingboxOptions = singbox;
            var core = CoreCapabilities.Resolve(probe);
            var optionalEndpoint = CoreCapabilities.AllowsEmptyEndpoint(probe, core);
            var addressValid = optionalEndpoint || !string.IsNullOrWhiteSpace(AddressTextBox.Text);
            var portValid = ushort.TryParse(_port.Text, out var parsedPort) && (parsedPort > 0 || optionalEndpoint) ||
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
