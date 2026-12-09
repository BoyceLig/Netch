using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;

namespace Netch.Servers;

[Fody.ConfigureAwait(true)]
internal sealed class MihomoServerForm : ServerForm
{
    private readonly TextBox _proxyJson;
    private readonly TabPage _proxyTab;

    public MihomoServerForm(MihomoServer? server = null)
    {
        server ??= new MihomoServer
        {
            Proxy = new JsonObject
            {
                ["name"] = "Mihomo", ["type"] = "ss", ["server"] = "", ["port"] = 443,
                ["cipher"] = "aes-128-gcm", ["password"] = ""
            }
        };
        server = EditServer(server);
        var proxy = server.Proxy.DeepClone().AsObject();
        proxy["name"] = server.Remarks;
        if (!string.IsNullOrWhiteSpace(server.Address))
            proxy["server"] = server.Address;
        if (server.Port > 0)
            proxy["port"] = server.Port;
        _proxyJson = new TextBox
        {
            Name = "MihomoProxyJsonTextBox", Multiline = true, AcceptsReturn = true,
            AcceptsTab = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 10),
            Text = proxy.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(650, 0),
            Text = "填写一个 Mihomo proxy JSON 对象，包含 type 及该协议的节点字段。地址和端口在此处编辑；订阅导入的协议选项会完整保留。",
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 0);
        layout.Controls.Add(_proxyJson, 0, 1);
        _proxyTab = AddProtocolTab("Mihomo 单节点", layout);
    }

    protected override EConfigType TypeName => EConfigType.Mihomo;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _proxyJson.ReadOnly = Server.IsInGroup();
    }

    protected override void ReadProtocolOptions()
    {
        try
        {
            if (_proxyJson.Text.Length > 2 * 1024 * 1024)
                throw new MessageException("Mihomo：节点 JSON 过大。");
            var proxy = JsonNode.Parse(_proxyJson.Text, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) as JsonObject
                ?? throw new MessageException("Mihomo：请输入一个 proxy JSON 对象。");
            MihomoProxySupport.Validate(proxy);
            ((MihomoServer)Server).LoadProxy(proxy);
        }
        catch (Exception error) when (error is JsonException or MessageException or ArgumentException)
        {
            if (_proxyTab.Parent is TabControl tabs)
                tabs.SelectedTab = _proxyTab;
            _proxyJson.Focus();
            throw error is MessageException ? error : new MessageException("Mihomo：单节点 JSON 格式无效，请检查字段类型、重复键和嵌套深度。");
        }
    }
}
