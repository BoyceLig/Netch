using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.Models;
using Netch.Servers;

internal static class Program
{
    private static int _checks;
    private static readonly string[] Groups = ["Tls", "Dial", "Transport", "Multiplex", "Dns", "Quic", "FinalMask", "Outbound", "Endpoint", "Root", "AdditionalOptions"];

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            TestEditor();
            TestDraftIsolation();
            TestNodeSave();
            TestEndpointSave();
            TestCoreAndNativeOverrides();
            if (args.Contains("--render", StringComparer.Ordinal))
                RenderEditors();
            Console.WriteLine($"PASS: {_checks} node editor assertions.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Check(bool value, string message)
    {
        _checks++;
        if (!value) throw new Exception("Assertion failed: " + message);
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).First();
    private static void Load(ServerForm form) => typeof(ServerForm).GetMethod("InitializeValues", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
    private static void Save(ServerForm form) => typeof(ServerForm).GetMethod("ControlButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [form, EventArgs.Empty]);

    private static CoreOptionsValidationException Invalid(CoreOptionsEditor editor, string group)
    {
        try { editor.ReadOptions(); }
        catch (CoreOptionsValidationException ex)
        {
            Check(ex.Errors.Any(error => error.Group.Equals(group, StringComparison.OrdinalIgnoreCase)), group + " reports structured group");
            return ex;
        }
        throw new Exception("Expected validation failure in " + group);
    }

    private static void TestEditor()
    {
        var original = new CoreProfileOptions { Tls = JsonNode.Parse("{\"future_option\":{\"values\":[1,2]}}")!.AsObject() };
        using var editor = new CoreOptionsEditor(ECoreType.Singbox, original);
        original.Tls["future_option"]!["values"]![0] = 9;
        Check(editor.ReadOptions().Tls!["future_option"]!["values"]![0]!.GetValue<int>() == 1, "constructor clones nested JSON");
        var read = editor.ReadOptions();
        read.Tls!["future_option"]!["values"]![0] = 7;
        Check(editor.ReadOptions().Tls!["future_option"]!["values"]![0]!.GetValue<int>() == 1, "ReadOptions result does not alias editor");
        editor.SetOptions(original);
        original.Tls["future_option"]!["values"]![0] = 11;
        Check(editor.ReadOptions().Tls!["future_option"]!["values"]![0]!.GetValue<int>() == 9, "SetOptions clones nested JSON");

        foreach (var group in Groups)
        {
            editor.SetOptions(new CoreProfileOptions());
            var json = Find<TextBox>(editor, group + "JsonTextBox");
            json.Text = "{\n\"token\": ]";
            var error = Invalid(editor, group);
            Check(error.Errors[0].Line == 2 && error.Errors[0].Column > 0, group + " has JSON line and column");
            Check(!error.Message.Contains("token\": ]"), group + " error omits payload");
            Check(json.Text == "{\n\"token\": ]", group + " keeps malformed JSON");
            foreach (var badShape in new[] { "[]", "null", "123", "\"value\"" })
            {
                json.Text = badShape;
                Invalid(editor, group);
                Check(json.Text == badShape, group + " keeps nonobject JSON");
            }
            json.Text = "{\"nested\":{\"key\":1,\"key\":2}}";
            Check(Invalid(editor, group).Errors.Any(e => e.Field == group + ".nested.key"), group + " duplicate field location");
        }

        editor.SetOptions(new CoreProfileOptions { Dial = JsonNode.Parse("{\"unknown\":{\"nested\":42},\"tcp_fast_open\":false}")!.AsObject() });
        Find<ComboBox>(editor, "Dialtcp_fast_openField").Text = "true";
        var modified = editor.ReadOptions();
        Check(modified.Dial!["tcp_fast_open"]!.GetValue<bool>(), "common TCP field writes boolean");
        Check(modified.Dial["unknown"]!["nested"]!.GetValue<int>() == 42, "common TCP field preserves unknown nested JSON");
        Find<ComboBox>(editor, "Dialtcp_fast_openField").Text = "not-bool";
        Check(Invalid(editor, "Dial").Errors[0].Field == "Dial.tcp_fast_open", "common field error path");
        Check(!original.Tls.ContainsKey("tcp_fast_open"), "failed read cannot mutate original");

        editor.SetOptions(new CoreProfileOptions());
        Find<TextBox>(editor, "DialJsonTextBox").Text = "{\"tcp_fast_open\":\"true\"}";
        Check(Invalid(editor, "Dial").Errors[0].Field == "Dial.tcp_fast_open", "raw JSON boolean type is validated");
        editor.SetOptions(new CoreProfileOptions());
        Find<TextBox>(editor, "TlsJsonTextBox").Text = "{\"engine\":123}";
        Check(Invalid(editor, "Tls").Errors[0].Field.Equals("Tls.engine", StringComparison.OrdinalIgnoreCase), "raw JSON TLS string type is validated");
        editor.SetOptions(new CoreProfileOptions());
        foreach (var field in new[] { "outbounds", "INBOUND", "OutBoundDetour", "endpoints", "api" })
        {
            Find<TextBox>(editor, "RootJsonTextBox").Text = JsonSerializer.Serialize(new Dictionary<string, object> { [field] = Array.Empty<object>() });
            Invalid(editor, "Root");
        }
        editor.SetOptions(new CoreProfileOptions { Transport = JsonNode.Parse("{\"type\":\"future_transport\",\"future\":{\"value\":5}}")!.AsObject() });
        Check(Find<ComboBox>(editor, "TransporttypeField").Text == "future_transport", "unknown native transport choice remains visible");
        Check(editor.ReadOptions().Transport!["type"]!.GetValue<string>() == "future_transport", "unknown native transport choice survives an unmodified read");
        editor.SetOptions(new CoreProfileOptions
        {
            AdditionalOptions = new() { ["future_group"] = JsonSerializer.SerializeToElement(new { setting = 123 }) }
        });
        var imported = Find<TextBox>(editor, "AdditionalOptionsJsonTextBox");
        Check(imported.Text.Contains("future_group"), "unknown imported group is visible");
        Invalid(editor, "AdditionalOptions");
        Check(imported.Text.Contains("123"), "unknown imported group is not discarded");
        imported.Text = "";
        Check(editor.ReadOptions().AdditionalOptions == null, "explicit removal of reviewed imported group succeeds");

        using var xray = new CoreOptionsEditor(ECoreType.Xray, new CoreProfileOptions());
        Find<ComboBox>(xray, "DialtcpFastOpenField").Text = "256";
        Check(xray.ReadOptions().Dial!["tcpFastOpen"]!.GetValue<int>() == 256, "Xray TCP Fast Open retains integer type");
        Find<ComboBox>(xray, "DialtcpFastOpenField").Text = "true";
        Check(xray.ReadOptions().Dial!["tcpFastOpen"]!.GetValue<bool>(), "Xray TCP Fast Open supports bool type");
    }

    private static ServerForm Create(Server server)
    {
        var formName = server.ConfigType switch
        {
            EConfigType.HTTP => "HttpForm",
            EConfigType.SOCKS => "SocksForm",
            EConfigType.Naive or EConfigType.MASQUE => "SingboxServerForm",
            EConfigType.OpenVPN or EConfigType.OpenConnect => "EndpointServerForm",
            EConfigType.Anytls => "AnytlsForm",
            _ => server.ConfigType + "Form"
        };
        var type = typeof(ServerForm).Assembly.GetType("Netch.Servers." + formName)!;
        return (ServerForm)Activator.CreateInstance(type,
            server.ConfigType is EConfigType.Naive or EConfigType.MASQUE or EConfigType.OpenVPN or EConfigType.OpenConnect
                ? [server, server.ConfigType] : [server])!;
    }

    private static void TestDraftIsolation()
    {
        Server[] originals = [new HttpServer(), new SocksServer(), new ShadowsocksServer(), new TrojanServer(), new VMessServer(), new VLESSServer(),
            new WireGuardServer(), new Hysteria2Server(), new TUICServer(), new AnytlsServer(), new NaiveServer(), new MASQUEServer(),
            new SnellServer(), new OpenVPNServer(), new OpenConnectServer()];
        Global.Settings.Server.Clear();
        foreach (var original in originals)
        {
            original.Address = "example.com";
            original.Port = 443;
            original.Password = "initial-secret";
            original.Username = "initial-user";
            original.Remarks = "original";
            original.Fingerprint = "future-fingerprint";
            original.Alpn = "future-alpn";
            original.XrayOptions.Tls = JsonNode.Parse("{\"future\":{\"value\":1}}")!.AsObject();
            using var form = Create(original);
            Load(form);
            Check(!ReferenceEquals(form.Server, original), original.ConfigType + " gets private draft");
            form.Server.ProtoExtra.Flow = "draft-only";
            form.Server.XrayOptions.Tls!["future"]!["value"] = 2;
            Find<TextBox>(form, "RemarkTextBox").Text = "cancelled edit";
            Check(original.Remarks == "original" && original.ProtoExtra.Flow != "draft-only", original.ConfigType + " cancel isolates model and ProtoExtra");
            Check(original.XrayOptions.Tls["future"]!["value"]!.GetValue<int>() == 1, original.ConfigType + " cancel isolates nested options");
            Check(Find<ComboBox>(form, "FingerprintComboBox").Text == "future-fingerprint", original.ConfigType + " keeps imported fingerprint");
            Check(Find<ComboBox>(form, "AlpnComboBox").Text == "future-alpn", original.ConfigType + " keeps imported ALPN");
            var protocolField = original.ConfigType switch
            {
                EConfigType.HTTP or EConfigType.SOCKS or EConfigType.OpenVPN or EConfigType.OpenConnect => "UsernameTextBox",
                EConfigType.Snell => "PskTextBox",
                EConfigType.Hysteria2 => "AuthTextBox",
                EConfigType.VMess => "UserIdTextBox",
                EConfigType.VLESS => "UUIDTextBox",
                EConfigType.WireGuard => "PrivateKeyTextBox",
                _ => "PasswordTextBox"
            };
            Find<TextBox>(form, protocolField).Text = "failed-protocol-change";
            var core = Find<ComboBox>(form, "CoreComboBox");
            core.Items.Add((ECoreType)999);
            core.SelectedItem = (ECoreType)999;
            Save(form);
            Check(form.DialogResult != DialogResult.OK && original.Password == "initial-secret" && original.Username == "initial-user",
                original.ConfigType + " callback cannot mutate original on failed validation");
            Check(Global.Settings.Server.Count == 0, original.ConfigType + " failed save cannot add a node");
            Check(form.Server.Password == "initial-secret" && form.Server.Username == "initial-user", original.ConfigType + " failed protocol edits roll the private draft back");
        }
        var wg = new WireGuardServer { PublicKey = "legacy-key", Address = "example.com", Port = 443 };
        using var wgForm = new WireGuardForm(wg);
        Check(wg.ProtoExtra.WgPublicKey == null && wg.PublicKey == "legacy-key", "WireGuard migration does not mutate source on open");
        Check(wgForm.Server.ProtoExtra.WgPublicKey == "legacy-key", "WireGuard migration is applied to draft");
        using var grouped = new HttpForm(new HttpServer { Group = "subscription", Address = "example.com", Port = 443 });
        Load(grouped);
        Check(!Find<Button>(grouped, "ControlButton").Enabled && !Find<ComboBox>(grouped, "CoreComboBox").Enabled,
            "subscription group nodes retain read-only save and core selection");
    }

    private static void TestEndpointSave()
    {
        const string imported = "{ \"server\": \"vpn.example\", \"tls\": {\"certificate_authority\":[\"trusted-ca\"]}, \"future\": {\"tokens\":[1,2]} }";
        foreach (var original in new Server[] { new OpenVPNServer(), new OpenConnectServer() })
        {
            original.Core = ECoreType.Singbox;
            original.Username = "old-user";
            original.Extra = imported;
            Global.Settings.Server.Clear();
            Global.Settings.Server.Add(original);
            using var form = Create(original);
            Load(form);
            var extra = Find<TextBox>(form, "EndpointJsonTextBox");
            Check(extra.Text == imported, original.ConfigType + " retains exact imported endpoint JSON");
            Find<TextBox>(form, "UsernameTextBox").Text = "new-user";
            extra.Text = "{ invalid endpoint";
            Save(form);
            Check(form.DialogResult != DialogResult.OK && original.Username == "old-user" && original.Extra == imported,
                original.ConfigType + " invalid endpoint JSON prevents changes");
            Check(extra.Text == "{ invalid endpoint", original.ConfigType + " invalid endpoint JSON remains visible");
            extra.Text = imported;
            Save(form);
            Check(form.DialogResult == DialogResult.OK, original.ConfigType + " native endpoint allows empty legacy address/port");
            Check(form.Server.Extra == imported && form.Server.Username == "new-user", original.ConfigType + " preserves endpoint JSON on accepted clone");
            Check(original.Username == "old-user" && original.Extra == imported && !ReferenceEquals(original, form.Server),
                original.ConfigType + " successful save never mutates source");
        }
        var wireguard = new WireGuardServer
        {
            Core = ECoreType.Singbox,
            SingboxOptions = new CoreProfileOptions
            {
                Endpoint = JsonNode.Parse("{\"private_key\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\",\"address\":[\"10.0.0.2/32\"],\"peers\":[{\"public_key\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\",\"endpoint\":\"vpn.example:51820\"}]}")!.AsObject()
            }
        };
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(wireguard);
        using var wgForm = new WireGuardForm(wireguard);
        Load(wgForm);
        Save(wgForm);
        Check(wgForm.DialogResult == DialogResult.OK && wgForm.Server.Port == 0, "WireGuard native endpoint allows empty legacy address/port");
        Check(!ReferenceEquals(wgForm.Server.SingboxOptions.Endpoint, wireguard.SingboxOptions.Endpoint), "WireGuard endpoint accepted JSON remains isolated");
    }

    private static void TestCoreAndNativeOverrides()
    {
        foreach (var original in new Server[] { new VMessServer(), new VLESSServer(), new TrojanServer() })
        {
            original.Address = "example.com";
            original.Port = 443;
            original.Core = ECoreType.Xray;
            original.Network = "websocket";
            Global.Settings.Server.Clear();
            Global.Settings.Server.Add(original);
            using var form = Create(original);
            Load(form);
            var network = Find<ComboBox>(form, "NetworkComboBox");
            var core = Find<ComboBox>(form, "CoreComboBox");
            Check(network.Text == "websocket", original.ConfigType + " keeps an imported official alias visible");
            Check(network.Items.Contains("xdrive") == (original.ConfigType == EConfigType.VLESS),
                original.ConfigType + " XDRIVE is offered only for VLESS");
            Check(!network.Items.Contains("h2") && !network.Items.Contains("quic"),
                original.ConfigType + " Xray does not offer removed transports");
            core.SelectedItem = ECoreType.Singbox;
            Check(network.Text == "websocket" && network.Items.Contains("h2") && network.Items.Contains("quic"),
                original.ConfigType + " switching cores refreshes choices without changing the selected alias");
            Check(!network.Items.Contains("xdrive"), original.ConfigType + " sing-box never offers XDRIVE");
            network.SelectedItem = "h2";
            core.SelectedItem = ECoreType.Xray;
            Check(network.Text == "h2" && network.Items.Contains("h2"),
                original.ConfigType + " newly incompatible transport stays visible for correction");
            Save(form);
            Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), original),
                original.ConfigType + " removed transport cannot replace the original node");
            network.SelectedItem = "ws";
            Save(form);
            Check(form.DialogResult == DialogResult.OK && form.Server.Network == "ws",
                original.ConfigType + " corrected transport can be saved after rejection");
            Check(original.Core == ECoreType.Xray && original.Network == "websocket",
                original.ConfigType + " transport and core edits remain isolated from the source node");
        }

        foreach (var outbound in new[]
        {
            "{\"server\":\"192.0.2.11\",\"server_ports\":[\"7443\",\"8000-8002\"]}",
            "{\"realm\":{\"server_url\":\"https://realm.invalid\",\"realm_id\":\"regression\",\"stun_servers\":[\"192.0.2.20:3478\"]}}"
        })
        {
            var original = new Hysteria2Server { Core = ECoreType.Singbox, Address = "", Port = 0 };
            Global.Settings.Server.Clear();
            Global.Settings.Server.Add(original);
            using var form = new Hysteria2Form(original);
            Load(form);
            var editor = Find<TabPage>(form, "SingboxOptionsTabPage");
            Find<TextBox>(editor, "OutboundJsonTextBox").Text = outbound;
            Save(form);
            Check(form.DialogResult == DialogResult.OK && form.Server.Address == "" && form.Server.Port == 0,
                "Hysteria2 validates current native editor values before requiring legacy address/port");
            Check(JsonNode.DeepEquals(form.Server.SingboxOptions.Outbound, JsonNode.Parse(outbound)),
                "Hysteria2 saves all native server-port or realm fields");
            Check(original.SingboxOptions.Outbound == null && !ReferenceEquals(original, form.Server),
                "Hysteria2 native-only save leaves the original node isolated");
        }

        var direct = new Hysteria2Server { Core = ECoreType.Singbox, Address = "", Port = 0 };
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(direct);
        using var incomplete = new Hysteria2Form(direct);
        Load(incomplete);
        Save(incomplete);
        Check(incomplete.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), direct),
            "Hysteria2 still requires a remote when neither native server ports nor realm is configured");
    }

    private static void RenderEditors()
    {
        using var form = new HttpForm(new HttpServer { Address = "example.com", Port = 443, Remarks = "测试节点", Core = ECoreType.Xray });
        Load(form);
        form.Show();
        form.Update();
        form.PerformLayout();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(AppContext.BaseDirectory, "node-basic.png"));
        var tabs = (TabControl)typeof(ServerForm).GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        tabs.SelectedIndex = 1;
        form.PerformLayout();
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(AppContext.BaseDirectory, "node-advanced.png"));
        Check(tabs.SelectedTab!.Controls[0].Width > 400, "advanced shared editor fills available node tab width");
    }

    private static void TestNodeSave()
    {
        var original = new HttpServer { Address = "example.com", Port = 443, Username = "old-user", Remarks = "old", Core = ECoreType.Singbox,
            EchConfigList = "config-data", EchForceQuery = "half", Fingerprint = "imported-fingerprint", Alpn = "future-alpn" };
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(original);
        using (var form = new HttpForm(original))
        {
            Load(form);
            Find<TextBox>(form, "UsernameTextBox").Text = "new-user";
            Find<TextBox>(form, "RemarkTextBox").Text = "new";
            Find<ComboBox>(form, "EchForceQueryComboBox").Text = "full";
            Find<TextBox>(form, "RootJsonTextBox").Text = "{\"outbounds\":[]}";
            Save(form);
            Check(ReferenceEquals(Global.Settings.Server.Single(), original), "validation failure preserves original global list node");
            Check(original.Username == "old-user" && original.Remarks == "old", "validation failure preserves protocol and common values");
            foreach (var root in form.Controls.Find("RootJsonTextBox", true).Cast<TextBox>()) root.Text = "";
            Save(form);
            Check(form.DialogResult == DialogResult.OK, "valid node save returns OK");
            Check(!ReferenceEquals(Global.Settings.Server.Single(), original), "valid save replaces node atomically");
            Check(ReferenceEquals(Global.Settings.Server.Single(), form.Server), "accepted public Server matches saved node");
            Check(form.Server.Username == "new-user" && form.Server.Remarks == "new", "protocol and common changes committed");
            Check(form.Server.EchConfigList == "config-data" && form.Server.EchForceQuery == "full", "ECH force query binds correct independent field");
            Check(original.EchConfigList == "config-data" && original.EchForceQuery == "half", "ECH save leaves original node unchanged");
            Check(form.Server.MuxEnabled == null, "unmodified nullable fields preserved");
            Check(form.Server.Fingerprint == "imported-fingerprint" && form.Server.Alpn == "future-alpn", "imported choices survive valid save");
        }

        var legacy = new HttpServer { Address = "example.com", Port = 443, Username = "original", Core = ECoreType.Xray, EchForceQuery = "full" };
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(legacy);
        using (var form = new HttpForm(legacy))
        {
            Load(form);
            Find<TextBox>(form, "UsernameTextBox").Text = "failed";
            Save(form);
            Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), legacy), "removed Xray ECH rejects atomic commit");
            Check(form.Server.Username == "original" && legacy.Username == "original", "failed capability validation rolls private draft back");
            Find<TextBox>(form, "UsernameTextBox").Text = "original";
            Find<ComboBox>(form, "EchForceQueryComboBox").Text = "";
            Save(form);
            Check(form.DialogResult == DialogResult.OK && form.Server.Username == "original", "retry after failure can revert a field to original value");
            Check(form.Server.EchForceQuery == "" && legacy.EchForceQuery == "full", "clearing removed ECH only changes accepted clone");
        }

        Global.Settings.Server.Clear();
        using var created = new HttpForm();
        Load(created);
        Find<TextBox>(created, "AddressTextBox").Text = "example.com";
        Find<TextBox>(created, "PortTextBox").Text = "8080";
        Save(created);
        Check(created.DialogResult == DialogResult.OK && Global.Settings.Server.Count == 1, "new node added once after valid save");
    }
}
