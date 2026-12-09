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
        : base(string.Join(Environment.NewLine, errors.Select(error => error.Field + i18N.Translate(": ") + error.Message)))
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
    private readonly Font _jsonFont;
    private readonly ECoreType _core;
    private readonly TabControl? _tabs;
    private readonly Label _error = new()
    {
        AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.Firebrick,
        MaximumSize = new Size(900, 0), Margin = new Padding(0, 8, 0, 0)
    };
    private readonly List<GroupEditor> _groups = new();
    private readonly Dictionary<string, SettingsSection> _categorySections = new(StringComparer.Ordinal);
    private readonly bool _useSections;
    private FlowLayoutPanel? _sectionStack;
    private SettingsSection? _compatibilitySection;
    private bool _loading;
    private bool _fittingSectionWidths;
    private int _sectionViewportWidth = -1;
    private CoreProfileOptions _options = new();

    public CoreOptionsEditor(ECoreType core, CoreProfileOptions options)
        : this(core, options, false)
    {
    }

    public CoreOptionsEditor(ECoreType core, CoreProfileOptions options, bool useSections)
    {
        if (core is not (ECoreType.Xray or ECoreType.Singbox))
            throw new ArgumentOutOfRangeException(nameof(core), "请为编辑器指定 Xray 或 Singbox；Auto 由节点选择实际核心。");

        _jsonFont = new Font(FontFamily.GenericMonospace, 9);
        using var construction = UiTheme.BatchLayout(this);
        _core = core;
        _useSections = useSections;
        _tabs = useSections ? null : new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty };
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = UiTheme.DefaultFont;
        Size = new Size(640, 460);
        MinimumSize = useSections ? new Size(0, 0) : new Size(400, 300);
        Margin = Padding.Empty;

        if (useSections)
            InitializeSectionLayout(core);
        else
            InitializeTabbedLayout(core);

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
        _sectionStack?.ResumeLayout(true);
        if (_sectionStack?.Parent is Panel scroll)
        {
            _sectionViewportWidth = -1;
            FitJsonHeights(scroll);
            FitSectionWidths(scroll);
        }
        UiTheme.Apply(this);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _jsonFont.Dispose();
    }

    private void InitializeTabbedLayout(ECoreType core)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(8), Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label
        {
            AutoSize = true, Dock = DockStyle.Fill, ForeColor = UiTheme.SecondaryText,
            MaximumSize = new Size(900, 0), Margin = new Padding(0, 0, 0, 12),
            Text = $"{core} 原生选项：空白表示不覆盖；节点字段覆盖全局默认值，对象递归合并，数组整体替换。\r\n" +
                   "常用字段只在修改后覆盖同名 JSON 字段；其他导入字段会保留。复杂选项请使用分类 JSON。"
        }, 0, 0);
        layout.Controls.Add(_tabs!, 0, 1);
        layout.Controls.Add(_error, 0, 2);
        Controls.Add(layout);
    }

    private void InitializeSectionLayout(ECoreType core)
    {
        _error.Dock = DockStyle.Top;
        _error.MaximumSize = new Size(900, 0);
        var scroll = new Panel { Name = "CoreOptionsSectionsScrollPanel", Dock = DockStyle.Fill, AutoScroll = true };
        _sectionStack = new FlowLayoutPanel
        {
            Name = "CoreOptionsSectionsPanel", Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty
        };
        _sectionStack.SuspendLayout();
        scroll.Controls.Add(_sectionStack);
        scroll.SizeChanged += (_, _) =>
        {
            FitJsonHeights(scroll);
            FitSectionWidths(scroll);
        };
        Controls.Add(scroll);
        _sectionStack.Controls.Add(new Label
        {
            Name = "CoreOptionsSectionIntro", AutoSize = true, Dock = DockStyle.Top,
            ForeColor = UiTheme.SecondaryText, UseMnemonic = false, MaximumSize = new Size(900, 0),
            Margin = new Padding(0, 0, 0, 10),
            Text = i18N.TranslateFormat("{0} {1} options. Empty native JSON inherits; node values may override global defaults.",
                core == ECoreType.Xray ? "Xray" : "sing-box", core == ECoreType.Xray ? CoreCapabilities.XrayVersion : CoreCapabilities.SingboxVersion)
        });

        AddCategorySection("Tls", "TlsSettingsSection");
        AddCategorySection("ConnectionTransport", "ConnectionTransportSettingsSection");
        AddCategorySection("Multiplex", "MultiplexSettingsSection");
        AddCategorySection("Dns", "DnsSettingsSection");
        AddCategorySection("QuicTraffic", "QuicTrafficMasksSettingsSection");
        AddCategorySection("ProtocolOutbound", "ProtocolOutboundSettingsSection");
        AddCategorySection("ExpertCompatibility", "ExpertCompatibilitySettingsSection");

        _compatibilitySection = new SettingsSection(i18N.Translate("Imported compatibility options"))
        {
            Name = "ImportedCompatibilitySettingsSection", Visible = false,
            HasConfiguredValues = false
        };
        _compatibilitySection.Content.Controls.Add(new Label
        {
            Name = "ImportedCompatibilityNotice", AutoSize = true, Dock = DockStyle.Top,
            ForeColor = UiTheme.SecondaryText, UseMnemonic = false, MaximumSize = new Size(900, 0),
            Margin = new Padding(0, 0, 0, 8),
            Text = i18N.Translate("These unsupported imported options remain available for review and recovery. They are preserved until explicitly removed.")
        });
        _compatibilitySection.Content.Controls.Add(CreateVerticalContent("ImportedCompatibilityOptionsContent"));
        _sectionStack.Controls.Add(_compatibilitySection);
        _sectionStack.Controls.Add(_error);
    }

    private void AddCategorySection(string category, string name)
    {
        var section = new SettingsSection(i18N.Translate(category switch
        {
            "Tls" => "TLS & certificates",
            "ConnectionTransport" => "Connection & transport",
            "Multiplex" => "Multiplexing",
            "Dns" => "DNS",
            "QuicTraffic" => "QUIC & traffic masks",
            "ProtocolOutbound" => "Protocol & outbound",
            _ => "Expert & compatibility"
        }))
        {
            Name = name,
            Expanded = category == "Tls"
        };
        section.Content.Controls.Add(CreateVerticalContent(name + "Content"));
        _categorySections.Add(category, section);
        _sectionStack!.Controls.Add(section);
    }

    private static TableLayoutPanel CreateVerticalContent(string name)
    {
        var content = new TableLayoutPanel
        {
            Name = name, ColumnCount = 1, RowCount = 0, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
            GrowStyle = TableLayoutPanelGrowStyle.AddRows, Margin = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        TrackTableWidth(content);
        return content;
    }

    private static TableLayoutPanel CreateRowsTable(string name)
    {
        var table = new TableLayoutPanel
        {
            Name = name, ColumnCount = 2, RowCount = 0, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
            GrowStyle = TableLayoutPanelGrowStyle.AddRows, Margin = Padding.Empty
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        TrackTableWidth(table);
        return table;
    }

    private static void TrackTableWidth(TableLayoutPanel table)
    {
        var fittedWidth = -1;
        table.SizeChanged += (_, _) =>
        {
            if (table.ClientSize.Width == fittedWidth)
                return;
            fittedWidth = table.ClientSize.Width;
            FitTableLabels(table);
        };
    }

    private void FitJsonHeights(Panel scroll)
    {
        var height = Math.Clamp(scroll.ClientSize.Height - 24, 60, 190);
        if (_sectionStack == null || _groups.All(group => group.Json.Height == height))
            return;
        _sectionStack.SuspendLayout();
        try
        {
            foreach (var group in _groups)
                if (group.Json.Height != height)
                    group.Json.Height = height;
        }
        finally
        {
            _sectionStack.ResumeLayout(true);
        }
    }

    private void FitSectionWidths(Panel scroll)
    {
        // Base the rows on the panel's outer width so a vertical scrollbar
        // appearing or disappearing cannot trigger another width/height cycle.
        var viewportWidth = Math.Max(0, scroll.Width - SystemInformation.VerticalScrollBarWidth);
        if (_sectionStack == null || _fittingSectionWidths || _sectionViewportWidth == viewportWidth)
            return;
        _sectionViewportWidth = viewportWidth;
        var width = Math.Max(0, _sectionViewportWidth - _sectionStack.Padding.Horizontal - 2);
        _fittingSectionWidths = true;
        _sectionStack.SuspendLayout();
        try
        {
            _sectionStack.Width = width + _sectionStack.Padding.Horizontal;
            foreach (Control child in _sectionStack.Controls)
            {
                var minimumSize = new Size(width, child.MinimumSize.Height);
                if (child.MinimumSize != minimumSize)
                    child.MinimumSize = minimumSize;
                if (child.Width != width)
                    child.Width = width;
            }
            var tables = new HashSet<TableLayoutPanel>();
            foreach (var label in FindLabels(_sectionStack))
            {
                if (label.Parent is TableLayoutPanel table)
                {
                    tables.Add(table);
                    continue;
                }
                var available = label.Parent?.ClientSize.Width ?? width;
                if (available > 0)
                {
                    var maximumSize = new Size(Math.Max(1, Math.Min(900, available - label.Margin.Horizontal)), 0);
                    if (label.MaximumSize != maximumSize)
                        label.MaximumSize = maximumSize;
                }
            }
            foreach (var table in tables)
                FitTableLabels(table);
        }
        finally
        {
            _sectionStack.ResumeLayout(true);
            _fittingSectionWidths = false;
        }
    }

    private static IEnumerable<Label> FindLabels(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is Label label)
                yield return label;
            foreach (var nested in FindLabels(child))
                yield return nested;
        }
    }

    internal TableLayoutPanel GetDefaultsPanel(string groupName) =>
        _groups.Single(group => group.Name.Equals(groupName, StringComparison.OrdinalIgnoreCase)).Defaults;

    public void SetOptions(CoreProfileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Clone();
        _loading = true;
        _sectionStack?.SuspendLayout();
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
            foreach (var group in _groups)
                UpdateSectionState(group);
        }
        finally
        {
            _loading = false;
            _sectionStack?.ResumeLayout(true);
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
            group.Set(candidate, value);
        }
        if (errors.Count > 0)
            Fail(errors);
        try
        {
            ValidateCandidate(candidate, _core);
        }
        catch (CoreOptionsValidationException exception)
        {
            Fail(exception.Errors);
        }

        _error.Text = string.Empty;
        return candidate;
    }

    /// <summary>Validate an unopened editor's isolated options using the same rules as an opened editor.</summary>
    public static CoreProfileOptions ReadUnopenedOptions(ECoreType core, CoreProfileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateCandidate(options, core);
        return options.Clone();
    }

    private static void ValidateCandidate(CoreProfileOptions options, ECoreType core)
    {
        var errors = new List<CoreOptionsFieldError>();
        var groups = new (string Name, JsonObject? Value)[]
        {
            ("Tls", options.Tls), ("Dial", options.Dial), ("Transport", options.Transport),
            ("Multiplex", options.Multiplex), ("Dns", options.Dns), ("Quic", options.Quic),
            ("FinalMask", options.FinalMask), ("Outbound", options.Outbound),
            ("Endpoint", options.Endpoint), ("Root", options.Root)
        };
        foreach (var (name, value) in groups)
        {
            if (value == null)
                continue;
            try
            {
                using var document = JsonDocument.Parse(value.ToJsonString(JsonOptions), new JsonDocumentOptions { MaxDepth = 64 });
                CheckDuplicates(document.RootElement, name, name, errors);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
            {
                errors.Add(new CoreOptionsFieldError(name, name, i18N.Translate("Invalid field type. Check strings, booleans, numbers, and arrays in the group's JSON.")));
            }
        }
        if (errors.Count == 0)
            foreach (var field in DefineCommonFields(core))
            {
                var value = groups.First(group => group.Name == field.Group).Value;
                if (value?[field.Key] is { } node && !field.Validate(node))
                    errors.Add(new CoreOptionsFieldError(field.Group, $"{field.Group}.{field.Key}", i18N.Translate(field.TypeError)));
            }
        if (options.AdditionalOptions is { Count: > 0 })
            foreach (var key in options.AdditionalOptions.Keys)
                errors.Add(new CoreOptionsFieldError("AdditionalOptions", "AdditionalOptions." + key,
                    i18N.Translate("Unrecognized imported group. Move its contents to the correct group before saving; the imported data remains in the editor.")));
        if (errors.Count > 0)
            throw new CoreOptionsValidationException(errors);

        try
        {
            CoreCapabilities.ValidateOptions(options, core);
        }
        catch (MessageException ex)
        {
            var group = groups.FirstOrDefault(group => ex.Message.StartsWith(group.Name, StringComparison.OrdinalIgnoreCase)).Name;
            var field = ex.Message.Split(':', '：')[0];
            throw new CoreOptionsValidationException(new[] { new CoreOptionsFieldError(group ?? "Root", field,
                i18N.TranslateFormat("Core option validation failed: {0}", ex.Message)) });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or FormatException or OverflowException)
        {
            throw new CoreOptionsValidationException(new[] { new CoreOptionsFieldError("Root", i18N.Translate("Advanced options"),
                i18N.Translate("Invalid field type. Check strings, booleans, numbers, and arrays in the group's JSON.")) });
        }
    }

    private void AddGroup(string name, string title, string description, Func<CoreProfileOptions, JsonObject?> get, Action<CoreProfileOptions, JsonObject?> set)
    {
        TabPage? tab = null;
        var fields = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2,
            GrowStyle = TableLayoutPanelGrowStyle.AddRows, Margin = Padding.Empty
        };
        if (_useSections)
        {
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            TrackTableWidth(fields);
        }
        else
        {
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        }
        var defaults = CreateRowsTable(name + "DefaultsPanel");
        var json = new TextBox
        {
            Name = name + "JsonTextBox", Multiline = true, AcceptsReturn = true, AcceptsTab = true,
            ScrollBars = ScrollBars.Both, WordWrap = false, Font = _jsonFont, MaxLength = 0,
            Margin = Padding.Empty
        };

        if (!_useSections)
        {
            tab = new TabPage(title) { Name = name + "TabPage", Padding = new Padding(12), AutoScroll = true };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 4, Margin = Padding.Empty
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label
            {
                AutoSize = true, Dock = DockStyle.Fill, ForeColor = UiTheme.SecondaryText,
                Text = $"{name}：{description}\r\nJSON 必须是对象 {{ ... }}，留空表示继承；不会丢弃未知字段。",
                MaximumSize = new Size(900, 0), Margin = new Padding(0, 0, 0, 8)
            }, 0, 0);
            layout.Controls.Add(fields, 0, 1);
            layout.Controls.Add(new Label
            {
                AutoSize = true, Text = "分类 JSON", Margin = new Padding(0, 10, 0, 6),
                Font = UiTheme.HeadingFont
            }, 0, 2);
            json.Dock = DockStyle.Fill;
            json.MinimumSize = new Size(0, 96);
            layout.Controls.Add(json, 0, 3);
            tab.Controls.Add(layout);
            _tabs!.TabPages.Add(tab);
        }

        var group = new GroupEditor(name, tab, json, defaults, fields, get, set);
        _groups.Add(group);
        if (_useSections)
            AddSectionGroup(group);

        json.TextChanged += (_, _) =>
        {
            if (!_loading)
            {
                RefreshCommonFields(group);
                UpdateSectionState(group);
            }
        };
    }

    private void AddSectionGroup(GroupEditor group)
    {
        var recoverable = group.Name == "Endpoint" && _core == ECoreType.Xray ||
            group.Name == "FinalMask" && _core == ECoreType.Singbox;
        var category = recoverable ? null : _categorySections[GetCategory(group.Name)];
        var parentContent = recoverable
            ? (TableLayoutPanel)_compatibilitySection!.Content.Controls.Find("ImportedCompatibilityOptionsContent", true).First()
            : (TableLayoutPanel)category!.Content.Controls.Find(category!.Name + "Content", true).First();
        var groupPanel = CreateVerticalContent(group.Name + "SectionGroup");
        group.SectionPanel = groupPanel;
        group.Category = category;
        group.IsRecoverableCompatibility = recoverable;

        var description = recoverable
            ? group.Name == "Endpoint"
                ? "This imported Xray endpoint group is unsupported but retained here for recovery."
                : "This imported sing-box FinalMask group is unsupported but retained here for recovery."
            : GetSectionGroupDescription(group.Name);
        AddSectionRow(groupPanel, new Label
        {
            AutoSize = true, Dock = DockStyle.Top, ForeColor = UiTheme.SecondaryText, UseMnemonic = false,
            MaximumSize = new Size(900, 0), Margin = new Padding(0, 0, 0, 6),
            Text = i18N.Translate(description)
        });
        AddSectionRow(groupPanel, group.Defaults);

        var nativeSection = new SettingsSection(i18N.TranslateFormat("Native {0} JSON (optional override)", GetFriendlyGroupName(group.Name)), expanded: false)
        {
            Name = group.Name + "NativeOptionsSection", Dock = DockStyle.Top, Compact = true,
            HasConfiguredValues = !string.IsNullOrWhiteSpace(group.Json.Text)
        };
        nativeSection.Content.Controls.Add(group.Common);
        nativeSection.Content.Controls.Add(new Label
        {
            AutoSize = true, Dock = DockStyle.Top, Font = UiTheme.HeadingFont,
            ForeColor = UiTheme.SecondaryText, UseMnemonic = false, Margin = new Padding(0, 8, 0, 4),
            Text = i18N.Translate("Optional native JSON override")
        });
        nativeSection.Content.Controls.Add(new Label
        {
            AutoSize = true, Dock = DockStyle.Top, ForeColor = UiTheme.SecondaryText, UseMnemonic = false,
            MaximumSize = new Size(900, 0), Margin = new Padding(0, 0, 0, 8),
            Text = i18N.Translate("Leave blank to inherit. Unknown JSON fields are preserved.")
        });
        group.Json.Dock = DockStyle.Top;
        group.Json.Height = 190;
        nativeSection.Content.Controls.Add(group.Json);
        group.NativeSection = nativeSection;
        AddSectionRow(groupPanel, nativeSection);
        AddSectionRow(parentContent, groupPanel);
        groupPanel.Visible = !((group.Name == "AdditionalOptions" || recoverable) && string.IsNullOrWhiteSpace(group.Json.Text));
    }

    private static void FitTableLabels(TableLayoutPanel table)
    {
        if (table.ClientSize.Width <= 0)
            return;
        var columnWidths = table.GetColumnWidths();
        if (columnWidths.Sum() <= 0)
            return;
        table.SuspendLayout();
        try
        {
            foreach (var label in table.Controls.OfType<Label>())
            {
                var column = table.GetColumn(label);
                if (column < 0 || column >= columnWidths.Length)
                    continue;
                var span = Math.Min(table.GetColumnSpan(label), columnWidths.Length - column);
                var availableWidth = columnWidths.Skip(column).Take(span).Sum() - label.Margin.Horizontal;
                var maximumSize = new Size(Math.Max(1, availableWidth), 0);
                if (label.MaximumSize != maximumSize)
                    label.MaximumSize = maximumSize;
            }
        }
        finally
        {
            table.ResumeLayout(true);
        }
    }

    private static void AddSectionRow(TableLayoutPanel table, Control control)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(control, 0, row);
    }

    private static string GetCategory(string group) => group switch
    {
        "Tls" => "Tls",
        "Dial" or "Transport" => "ConnectionTransport",
        "Multiplex" => "Multiplex",
        "Dns" => "Dns",
        "Quic" or "FinalMask" => "QuicTraffic",
        "Outbound" or "Endpoint" => "ProtocolOutbound",
        _ => "ExpertCompatibility"
    };

    private string GetSectionGroupDescription(string group) => group switch
    {
        "Tls" => "Native TLS, certificate, fingerprint, and ECH options; the node's TLS/REALITY fields choose the security type.",
        "Dial" => _core == ECoreType.Xray
            ? "Xray dial options such as TCP socket settings, interfaces, and domain resolution strategy."
            : "sing-box dial options such as interface, timeout, TCP, and detour.",
        "Transport" => _core == ECoreType.Xray
            ? "Current transport settings, such as XHTTP mode, xmux, and download settings. Choose the transport type on the node page."
            : "sing-box transport options such as type, path, and service name. Keep the type consistent with the node transport.",
        "Multiplex" => "Native multiplex options. XDRIVE requires mux and non-negative concurrency; XHTTP uses Transport.xmux.",
        "Dns" => "Native DNS object applied to the core configuration generated for this node.",
        "Quic" => _core == ECoreType.Xray
            ? "Xray QUIC parameters such as congestion control, windows, and timeouts."
            : "QUIC fields in protocol outbounds; support depends on the selected protocol.",
        "FinalMask" => "Xray finalmask options for TCP/UDP masks and protocol disguises.",
        "Outbound" => _core == ECoreType.Xray
            ? "Settings for the current Xray outbound protocol."
            : "Protocol fields for the current sing-box outbound.",
        "Endpoint" => "Native sing-box endpoint fields for WireGuard, OpenVPN, OpenConnect, and related protocols.",
        "Root" => "Unmanaged core root options. Netch-managed inbounds, outbounds, endpoints, and routing wiring cannot be overridden.",
        _ => "Preserved unrecognized imported groups. Move confirmed fields to their correct category; content is not discarded automatically."
    };

    private static string GetFriendlyGroupName(string group) => group switch
    {
        "Tls" => "TLS",
        "Dns" => "DNS",
        "Quic" => "QUIC",
        "FinalMask" => "FinalMask",
        "AdditionalOptions" => "imported compatibility",
        _ => group
    };

    private static bool HasConfiguredNativeValues(GroupEditor group) =>
        !string.IsNullOrWhiteSpace(group.Json.Text) || group.Fields.Any(field => !string.IsNullOrWhiteSpace(field.Control.Text));

    private void UpdateSectionState(GroupEditor group)
    {
        if (!_useSections)
            return;
        var hasValue = HasConfiguredNativeValues(group);
        if (group.NativeSection != null)
            group.NativeSection.HasConfiguredValues = hasValue;
        if (group.SectionPanel != null && (group.Name == "AdditionalOptions" || group.IsRecoverableCompatibility))
            group.SectionPanel.Visible = hasValue;
        if (group.Category != null)
            group.Category.HasConfiguredValues = _groups.Any(item => ReferenceEquals(item.Category, group.Category) &&
                HasConfiguredNativeValues(item));
        if (_compatibilitySection != null)
        {
            var compatibilityConfigured = _groups.Any(item => item.IsRecoverableCompatibility && !string.IsNullOrWhiteSpace(item.Json.Text));
            _compatibilitySection.Visible = compatibilityConfigured;
            _compatibilitySection.HasConfiguredValues = compatibilityConfigured;
        }
    }

    private void AddCommonFields()
    {
        foreach (var definition in DefineCommonFields(_core))
            AddField(definition);
    }

    private static IReadOnlyList<CommonFieldDefinition> DefineCommonFields(ECoreType core)
    {
        var fields = new List<CommonFieldDefinition>();
        void AddField(string group, string key, string title, string[]? choices = null,
            Func<string, JsonNode>? parse = null, string typeError = "Enter a string.")
        {
            Func<JsonNode, bool> validate = parse == null
                ? node => node is JsonValue scalar && scalar.TryGetValue<string>(out _)
                : node =>
                {
                    if (node.GetValueKind() == JsonValueKind.String)
                        return false;
                    try { parse(node.ToJsonString()); return true; }
                    catch (FormatException) { return false; }
                };
            fields.Add(new CommonFieldDefinition(group, key, title, choices,
                parse ?? (value => JsonValue.Create(value)), validate, typeError));
        }
        void AddBoolean(string group, string key, string title) => AddField(group, key, title,
            new[] { "", "true", "false" },
            value => bool.TryParse(value, out var boolean) ? JsonValue.Create(boolean) : throw new FormatException(),
            "Enter true or false; leave blank to inherit.");

        if (core == ECoreType.Xray)
        {
            AddField("Tls", "serverName", "SNI override");
            AddField("Tls", "fingerprint", "Fingerprint override", Constants.Fingerprints.ToArray());
            AddField("Tls", "pinnedPeerCertSha256", "Pinned certificate SHA-256");
            AddBoolean("Tls", "enableSessionResumption", "Session resumption");
            AddField("Dial", "tcpFastOpen", "TCP Fast Open", new[] { "", "true", "false" }, ParseBooleanOrInteger, "Enter true, false, or an integer.");
            AddField("Dial", "interface", "Bind interface");
            AddField("Dial", "domainStrategy", "Domain resolution strategy", new[] { "", "AsIs", "UseIP", "UseIPv4", "UseIPv6", "UseIPv4v6", "UseIPv6v4", "ForceIP", "ForceIPv4", "ForceIPv6", "ForceIPv4v6", "ForceIPv6v4" });
            AddField("Transport", "mode", "XHTTP mode", new[] { "", "auto", "packet-up", "stream-up", "stream-one" });
            AddField("Transport", "host", "Host override");
            AddField("Transport", "path", "Path override");
            AddField("Transport", "serviceName", "gRPC service name");
        }
        else
        {
            AddField("Tls", "engine", "TLS engine", new[] { "", "go", "windows" });
            AddField("Tls", "server_name", "SNI override");
            AddBoolean("Tls", "insecure", "Skip certificate verification (risky)");
            AddBoolean("Tls", "disable_sni", "Disable SNI");
            AddBoolean("Dial", "tcp_fast_open", "TCP Fast Open");
            AddBoolean("Dial", "tcp_multi_path", "TCP multipath");
            AddField("Dial", "bind_interface", "Bind interface");
            AddField("Dial", "connect_timeout", "Connection timeout (e.g. 5s)");
            AddField("Dial", "detour", "Outbound detour");
            AddField("Transport", "type", "Transport type override", new[] { "", "http", "ws", "quic", "grpc", "httpupgrade" });
            AddField("Transport", "path", "Path override");
            AddField("Transport", "service_name", "gRPC service name");
        }
        return fields;
    }

    private void AddField(CommonFieldDefinition definition)
    {
        var (groupName, key, title, choices, parse, validate, typeError) = definition;
        var group = _groups.Single(g => g.Name == groupName);
        Control control = choices == null
            ? new TextBox { Dock = DockStyle.Fill }
            : new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
        control.Name = groupName + key + "Field";
        control.Margin = new Padding(0, 4, 0, 6);
        if (control is ComboBox combo && choices != null)
            combo.Items.AddRange(choices);
        var row = group.Common.RowCount++;
        group.Common.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        group.Common.Controls.Add(new Label
        {
            AutoSize = true, Text = i18N.Translate(title), Anchor = AnchorStyles.Left, UseMnemonic = false,
            MaximumSize = new Size(220, 0), Margin = new Padding(0, 6, 16, 6)
        }, 0, row);
        group.Common.Controls.Add(_useSections ? SettingsInputFrame.Wrap(control) : control, 1, row);
        var field = new CommonField(key, control, parse, i18N.Translate(typeError));
        group.Fields.Add(field);
        control.TextChanged += (_, _) =>
        {
            if (!_loading)
            {
                field.Dirty = true;
                UpdateSectionState(group);
            }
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
                errors.Add(new CoreOptionsFieldError(group.Name, group.Name, i18N.Translate("Enter a JSON object { ... }; arrays, strings, and null are not allowed.")));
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
            errors.Add(new CoreOptionsFieldError(group.Name, field, i18N.TranslateFormat("Invalid JSON at line {0}, byte {1}. Check quotes, commas, and brackets.", line, column), line, column));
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
                    errors.Add(new CoreOptionsFieldError(group, field, i18N.Translate("Duplicate field. Keep only one value.")));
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
            if (group.Tab != null && _tabs != null)
                _tabs.SelectedTab = group.Tab;
            var field = group.Fields.FirstOrDefault(f => errors[0].Field.Equals(group.Name + "." + f.Key, StringComparison.OrdinalIgnoreCase));
            SettingsSection.Reveal(field?.Control ?? group.Json);
        }

        throw exception;
    }

    private sealed record GroupEditor(string Name, TabPage? Tab, TextBox Json, TableLayoutPanel Defaults, TableLayoutPanel Common,
        Func<CoreProfileOptions, JsonObject?> Get, Action<CoreProfileOptions, JsonObject?> Set)
    {
        public List<CommonField> Fields { get; } = new();
        public SettingsSection? Category { get; set; }
        public SettingsSection? NativeSection { get; set; }
        public TableLayoutPanel? SectionPanel { get; set; }
        public bool IsRecoverableCompatibility { get; set; }
    }

    private sealed record CommonFieldDefinition(string Group, string Key, string Title, string[]? Choices,
        Func<string, JsonNode> Parse, Func<JsonNode, bool> Validate, string TypeError);

    private sealed record CommonField(string Key, Control Control, Func<string, JsonNode> Parse, string TypeError)
    {
        public bool Dirty { get; set; }
    }
}
