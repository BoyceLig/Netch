using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Utils;

namespace Netch.Forms;

public sealed record CoreOptionsFieldError(string Group, string Field, string Message, long? Line = null, long? Column = null);

public sealed class CoreOptionsValidationException : MessageException
{
    public CoreOptionsValidationException(IReadOnlyList<CoreOptionsFieldError> errors)
        : base(string.Join(Environment.NewLine, errors.Select(error => $"{error.Field}：{error.Message}")))
    {
        Errors = errors;
    }

    public IReadOnlyList<CoreOptionsFieldError> Errors { get; }
}

/// <summary>Edits an isolated copy of one core's native option groups. Reading never changes the supplied profile.</summary>
[DesignerCategory("Code")]
public sealed class CoreOptionsEditor : UserControl
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly ECoreType _core;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(900, 0) };
    private readonly List<GroupEditor> _groups = new();
    private bool _loading;
    private CoreProfileOptions _options = new();

    public CoreOptionsEditor(ECoreType core, CoreProfileOptions options)
    {
        if (core is not (ECoreType.Xray or ECoreType.Singbox))
            throw new ArgumentOutOfRangeException(nameof(core), "请为编辑器指定 Xray 或 Singbox；Auto 由节点选择实际核心。");

        _core = core;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(640, 460);
        MinimumSize = new Size(400, 300);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(4) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(900, 0),
            Text = $"{core} 原生选项：空白表示不覆盖；节点字段覆盖全局默认值，对象递归合并，数组整体替换。\r\n" +
                   "常用字段只在修改后覆盖同名 JSON 字段；其他导入字段会保留。复杂选项请使用分类 JSON。"
        }, 0, 0);
        layout.Controls.Add(_tabs, 0, 1);
        layout.Controls.Add(_error, 0, 2);
        Controls.Add(layout);

        AddGroup("Tls", "TLS / 证书", "TLS、证书、指纹、ECH 等原生选项。节点基础页中的 TLS/REALITY 决定安全类型。", o => o.Tls, (o, v) => o.Tls = v);
        AddGroup("Dial", "连接 / TCP", core == ECoreType.Xray ? "Xray streamSettings.sockopt：TCP、接口、域名解析策略等。" : "sing-box 拨号字段：接口、超时、TCP、detour 等。", o => o.Dial, (o, v) => o.Dial = v);
        AddGroup("Transport", "传输", core == ECoreType.Xray ? "当前传输的 settings 对象，例如 XHTTP 的 mode、xmux、downloadSettings。传输类型在节点基础页选择。" : "sing-box transport 对象，例如 type、path、service_name。请与节点传输类型保持一致。", o => o.Transport, (o, v) => o.Transport = v);
        AddGroup("Multiplex", "多路复用", "原生多路复用字段。XDRIVE 要求启用 mux、非负 concurrency/xudpConcurrency，且 UDP443 不能 skip；XHTTP 使用 Transport.xmux。", o => o.Multiplex, (o, v) => o.Multiplex = v);
        AddGroup("Dns", "DNS", "原生 dns 对象。节点覆盖值将应用于此节点生成的核心配置。", o => o.Dns, (o, v) => o.Dns = v);
        AddGroup("Quic", "QUIC", core == ECoreType.Xray ? "Xray finalmask.quicParams：拥塞控制、窗口、超时等。" : "sing-box 协议出站中的 QUIC 字段；支持范围取决于协议。", o => o.Quic, (o, v) => o.Quic = v);
        AddGroup("FinalMask", "FinalMask", "Xray finalmask 对象：tcp/udp 掩码数组和协议伪装；sing-box 不支持此分类。", o => o.FinalMask, (o, v) => o.FinalMask = v);
        AddGroup("Outbound", "出站协议", core == ECoreType.Xray ? "当前 Xray 出站的 settings 对象。" : "当前 sing-box 出站对象中的协议字段。", o => o.Outbound, (o, v) => o.Outbound = v);
        AddGroup("Endpoint", "Endpoint", "sing-box WireGuard/OpenVPN/OpenConnect 等 endpoint 原生字段；Xray 请使用出站协议分类。", o => o.Endpoint, (o, v) => o.Endpoint = v);
        AddGroup("Root", "根配置", "核心根配置的非托管字段。禁止覆盖 Netch 管理的 inbounds、outbounds、endpoints 及路由接线。", o => o.Root, (o, v) => o.Root = v);
        AddGroup("AdditionalOptions", "未识别导入", "保留导入的未识别分类，值可以是任意 JSON。请将已确认字段移到正确分类；不会自动删除或忽略这些内容。", _ => null, (_, _) => { });
        AddCommonFields();
        SetOptions(options);
    }

    public void SetOptions(CoreProfileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Clone();
        _loading = true;
        try
        {
            foreach (var group in _groups)
            {
                group.Json.Text = group.Name == "AdditionalOptions"
                    ? _options.AdditionalOptions is { Count: > 0 } ? JsonSerializer.Serialize(_options.AdditionalOptions, JsonOptions) : string.Empty
                    : group.Get(_options)?.ToJsonString(JsonOptions) ?? string.Empty;
                foreach (var field in group.Fields)
                    field.Dirty = false;
                RefreshCommonFields(group);
            }
            _error.Text = string.Empty;
        }
        finally
        {
            _loading = false;
        }
    }

    public CoreProfileOptions ReadOptions()
    {
        var candidate = _options.Clone();
        var errors = new List<CoreOptionsFieldError>();
        foreach (var group in _groups)
        {
            var value = ParseGroup(group, errors);
            if (group.Name == "AdditionalOptions")
            {
                candidate.AdditionalOptions = value?.ToDictionary(pair => pair.Key,
                    pair => JsonSerializer.SerializeToElement(pair.Value));
                continue;
            }

            foreach (var field in group.Fields.Where(field => field.Dirty))
            {
                if (string.IsNullOrWhiteSpace(field.Control.Text))
                {
                    value?.Remove(field.Key);
                    continue;
                }
                try
                {
                    var parsed = field.Parse(field.Control.Text);
                    value ??= new JsonObject();
                    value[field.Key] = parsed;
                }
                catch (FormatException)
                {
                    errors.Add(new CoreOptionsFieldError(group.Name, $"{group.Name}.{field.Key}", field.TypeError));
                }
            }
            foreach (var field in group.Fields)
                if (value?[field.Key] is { } node && !field.Validate(node))
                    errors.Add(new CoreOptionsFieldError(group.Name, $"{group.Name}.{field.Key}", field.TypeError));
            group.Set(candidate, value);
        }
        if (candidate.Root != null)
            foreach (var field in candidate.Root.Select(pair => pair.Key))
                if (new[] { "inbounds", "outbounds", "endpoints", "inbound", "outbound", "inboundDetour", "outboundDetour" }.Contains(field, StringComparer.OrdinalIgnoreCase))
                    errors.Add(new CoreOptionsFieldError("Root", "Root." + field,
                        "此接线分类由 Netch 管理，请使用对应的协议、传输或 Endpoint 分类。"));
        if (candidate.AdditionalOptions is { Count: > 0 })
            foreach (var key in candidate.AdditionalOptions.Keys)
                errors.Add(new CoreOptionsFieldError("AdditionalOptions", "AdditionalOptions." + key,
                    "未识别的导入分类。请核对核心配置，将内容移到正确分类后再保存；导入内容仍保留在编辑器中。"));
        if (errors.Count > 0)
            Fail(errors);

        try
        {
            CoreCapabilities.ValidateOptions(candidate, _core);
        }
        catch (MessageException ex)
        {
            var group = _groups.FirstOrDefault(g => ex.Message.StartsWith(g.Name, StringComparison.OrdinalIgnoreCase));
            var field = ex.Message.Split(':', '：')[0];
            Fail(new[] { new CoreOptionsFieldError(group?.Name ?? "Root", field, "核心字段校验失败：" + ex.Message) });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or FormatException or OverflowException)
        {
            Fail(new[] { new CoreOptionsFieldError("Root", "高级选项", "字段类型无效，请检查分类 JSON 中字符串、布尔、数字和数组的类型。") });
        }

        _error.Text = string.Empty;
        return candidate.Clone();
    }

    private void AddGroup(string name, string title, string description, Func<CoreProfileOptions, JsonObject?> get, Action<CoreProfileOptions, JsonObject?> set)
    {
        var tab = new TabPage(title) { Name = name + "TabPage", Padding = new Padding(6) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { AutoSize = true, Text = $"{name}：{description}\r\nJSON 必须是对象 {{ ... }}，留空表示继承；不会丢弃未知字段。", MaximumSize = new Size(900, 0) }, 0, 0);
        var fields = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(fields, 0, 1);
        var json = new TextBox
        {
            Name = name + "JsonTextBox", Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, AcceptsTab = true,
            ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 9), MaxLength = 0
        };
        layout.Controls.Add(json, 0, 2);
        tab.Controls.Add(layout);
        _tabs.TabPages.Add(tab);
        var group = new GroupEditor(name, tab, json, fields, get, set);
        _groups.Add(group);
        json.TextChanged += (_, _) =>
        {
            if (!_loading)
                RefreshCommonFields(group);
        };
    }

    private void AddCommonFields()
    {
        if (_core == ECoreType.Xray)
        {
            AddField("Tls", "serverName", "SNI 覆盖");
            AddField("Tls", "fingerprint", "指纹覆盖", Constants.Fingerprints.ToArray());
            AddField("Tls", "pinnedPeerCertSha256", "证书 SHA-256 固定值");
            AddBoolean("Tls", "enableSessionResumption", "会话恢复");
            AddField("Dial", "tcpFastOpen", "TCP Fast Open", new[] { "", "true", "false" }, ParseBooleanOrInteger, "应为 true、false 或整数。");
            AddField("Dial", "interface", "绑定接口");
            AddField("Dial", "domainStrategy", "连接解析策略", new[] { "", "AsIs", "UseIP", "UseIPv4", "UseIPv6", "UseIPv4v6", "UseIPv6v4", "ForceIP", "ForceIPv4", "ForceIPv6", "ForceIPv4v6", "ForceIPv6v4" });
            AddField("Transport", "mode", "XHTTP 模式", new[] { "", "auto", "packet-up", "stream-up", "stream-one" });
            AddField("Transport", "host", "Host 覆盖");
            AddField("Transport", "path", "路径覆盖");
            AddField("Transport", "serviceName", "gRPC 服务名");
        }
        else
        {
            AddField("Tls", "engine", "TLS 引擎", new[] { "", "go", "windows" });
            AddField("Tls", "server_name", "SNI 覆盖");
            AddBoolean("Tls", "insecure", "跳过证书验证（有风险）");
            AddBoolean("Tls", "disable_sni", "禁用 SNI");
            AddBoolean("Dial", "tcp_fast_open", "TCP Fast Open");
            AddBoolean("Dial", "tcp_multi_path", "TCP Multi Path");
            AddField("Dial", "bind_interface", "绑定接口");
            AddField("Dial", "connect_timeout", "连接超时（如 5s）");
            AddField("Dial", "detour", "连接出站 detour");
            AddField("Transport", "type", "传输类型覆盖", new[] { "", "http", "ws", "quic", "grpc", "httpupgrade" });
            AddField("Transport", "path", "路径覆盖");
            AddField("Transport", "service_name", "gRPC 服务名");
        }
    }

    private void AddBoolean(string group, string key, string title)
    {
        AddField(group, key, title, new[] { "", "true", "false" }, value => bool.TryParse(value, out var boolean) ? JsonValue.Create(boolean) : throw new FormatException(), "应为 true 或 false；留空表示继承。");
    }

    private void AddField(string groupName, string key, string title, string[]? choices = null, Func<string, JsonNode>? parse = null, string typeError = "应为字符串。")
    {
        var group = _groups.Single(g => g.Name == groupName);
        Control control = choices == null
            ? new TextBox { Dock = DockStyle.Fill }
            : new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
        control.Name = groupName + key + "Field";
        if (control is ComboBox combo && choices != null)
            combo.Items.AddRange(choices);
        var row = group.Common.RowCount++;
        group.Common.Controls.Add(new Label { AutoSize = true, Text = title, Anchor = AnchorStyles.Left }, 0, row);
        group.Common.Controls.Add(control, 1, row);
        Func<JsonNode, bool> validate = parse == null
            ? node => node is JsonValue scalar && scalar.TryGetValue<string>(out _)
            : node =>
            {
                if (node.GetValueKind() == JsonValueKind.String)
                    return false;
                try { parse(node.ToJsonString()); return true; }
                catch (FormatException) { return false; }
            };
        var field = new CommonField(key, control, parse ?? (value => JsonValue.Create(value)), validate, typeError);
        group.Fields.Add(field);
        control.TextChanged += (_, _) =>
        {
            if (!_loading)
                field.Dirty = true;
        };
    }

    private void RefreshCommonFields(GroupEditor group)
    {
        JsonObject? value;
        try
        {
            value = string.IsNullOrWhiteSpace(group.Json.Text) ? null : JsonNode.Parse(group.Json.Text) as JsonObject;
        }
        catch (JsonException)
        {
            return;
        }
        var loading = _loading;
        _loading = true;
        try
        {
            foreach (var field in group.Fields.Where(field => !field.Dirty))
            {
                var node = value?[field.Key];
                field.Control.Text = node is JsonValue scalar && scalar.TryGetValue<string>(out var text)
                    ? text : node?.ToJsonString() ?? string.Empty;
            }
        }
        catch (ArgumentException)
        {
            // Duplicate JSON keys are reported by ReadOptions, without replacing the user's text.
        }
        finally
        {
            _loading = loading;
        }
    }

    private static JsonObject? ParseGroup(GroupEditor group, List<CoreOptionsFieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(group.Json.Text))
            return null;
        try
        {
            using var document = JsonDocument.Parse(group.Json.Text, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new CoreOptionsFieldError(group.Name, group.Name, "必须是 JSON 对象 { ... }，不能使用数组、字符串或 null。"));
                return null;
            }
            var previousErrorCount = errors.Count;
            CheckDuplicates(document.RootElement, group.Name, group.Name, errors);
            return errors.Count == previousErrorCount ? JsonNode.Parse(group.Json.Text)?.AsObject() : null;
        }
        catch (JsonException ex)
        {
            var line = (ex.LineNumber ?? 0) + 1;
            var column = (ex.BytePositionInLine ?? 0) + 1;
            var field = string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? group.Name : group.Name + ex.Path.TrimStart('$');
            errors.Add(new CoreOptionsFieldError(group.Name, field, $"JSON 格式错误（第 {line} 行，第 {column} 字节），请检查引号、逗号和括号。", line, column));
            return null;
        }
    }

    private static void CheckDuplicates(JsonElement node, string group, string path, List<CoreOptionsFieldError> errors)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in node.EnumerateObject())
            {
                var field = path + "." + pair.Name;
                if (!keys.Add(pair.Name))
                    errors.Add(new CoreOptionsFieldError(group, field, "字段重复，请仅保留一个值。"));
                CheckDuplicates(pair.Value, group, field, errors);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in node.EnumerateArray())
                CheckDuplicates(item, group, $"{path}[{index++}]", errors);
        }
    }

    private static JsonNode ParseBooleanOrInteger(string value)
    {
        if (bool.TryParse(value, out var boolean))
            return JsonValue.Create(boolean);
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            return JsonValue.Create(integer);
        throw new FormatException();
    }

    private void Fail(IReadOnlyList<CoreOptionsFieldError> errors)
    {
        var exception = new CoreOptionsValidationException(errors);
        _error.Text = exception.Message;
        var group = _groups.FirstOrDefault(g => g.Name.Equals(errors[0].Group, StringComparison.OrdinalIgnoreCase));
        if (group != null)
        {
            _tabs.SelectedTab = group.Tab;
            var field = group.Fields.FirstOrDefault(f => errors[0].Field.Equals(group.Name + "." + f.Key, StringComparison.OrdinalIgnoreCase));
            (field?.Control ?? group.Json).Focus();
        }
        throw exception;
    }

    private sealed record GroupEditor(string Name, TabPage Tab, TextBox Json, TableLayoutPanel Common,
        Func<CoreProfileOptions, JsonObject?> Get, Action<CoreProfileOptions, JsonObject?> Set)
    {
        public List<CommonField> Fields { get; } = new();
    }

    private sealed record CommonField(string Key, Control Control, Func<string, JsonNode> Parse, Func<JsonNode, bool> Validate, string TypeError)
    {
        public bool Dirty { get; set; }
    }
}
