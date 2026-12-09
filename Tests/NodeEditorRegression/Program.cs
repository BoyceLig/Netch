using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.JsonConverter;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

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
            TestLazyCoreEditors();
            TestDraftIsolation();
            TestNodeSave();
            TestEndpointSave();
            TestDefaultCoreSelection();
            TestCoreAndNativeOverrides();
            TestMihomoNodeSave();
            TestClashNodeCoreSelection();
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

    private static CoreOptionsEditor OpenCore(ServerForm form, ECoreType core)
    {
        var page = Find<TabPage>(form, core == ECoreType.Xray ? "XrayOptionsTabPage" : "SingboxOptionsTabPage");
        ((TabControl)page.Parent!).SelectedTab = page;
        // Some tests deliberately load without creating handles; exercise the same idempotent factory.
        return (CoreOptionsEditor)typeof(ServerForm).GetMethod("EnsureCoreOptions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [core])!;
    }

    private static void TestLazyCoreEditors()
    {
        var original = new HttpServer
        {
            Address = "example.invalid", Port = 443,
            XrayOptions = new CoreProfileOptions { Dial = JsonNode.Parse("{\"tcpFastOpen\":false,\"future\":{\"items\":[1,2]}}")!.AsObject() },
            SingboxOptions = new CoreProfileOptions { Tls = new JsonObject { ["server_name"] = "example.invalid" } }
        };
        Global.Settings = new Setting();
        Global.Settings.Server.Add(original);
        using (var form = new HttpForm(original))
        {
            Load(form);
            var xrayTab = Find<TabPage>(form, "XrayOptionsTabPage");
            var singboxTab = Find<TabPage>(form, "SingboxOptionsTabPage");
            Check(xrayTab.Controls.Count == 0 && singboxTab.Controls.Count == 0, "node Load defers both advanced editors");
            Save(form);
            Check(form.DialogResult == DialogResult.OK && xrayTab.Controls.Count == 0 && singboxTab.Controls.Count == 0,
                "valid save validates unopened options without constructing editors");
            Check(JsonNode.DeepEquals(form.Server.XrayOptions.Dial, original.XrayOptions.Dial) &&
                !ReferenceEquals(form.Server.XrayOptions.Dial, original.XrayOptions.Dial),
                "unopened options preserve isolated nested JSON on save");
        }
        using (var form = new HttpForm(original))
        {
            form.Show();
            var xrayTab = Find<TabPage>(form, "XrayOptionsTabPage");
            var singboxTab = Find<TabPage>(form, "SingboxOptionsTabPage");
            var tabs = (TabControl)xrayTab.Parent!;
            tabs.SelectedTab = xrayTab;
            var xray = xrayTab.Controls.OfType<CoreOptionsEditor>().Single();
            Check(singboxTab.Controls.Count == 0, "selecting Xray creates only that editor");
            Find<TextBox>(xray, "DialJsonTextBox").Text = "{\"tcpFastOpen\":true,\"future\":{\"items\":[3,4]}}";
            tabs.SelectedTab = singboxTab;
            Check(singboxTab.Controls.OfType<CoreOptionsEditor>().Count() == 1, "selecting sing-box constructs its editor once");
            tabs.SelectedTab = xrayTab;
            Check(ReferenceEquals(xray, xrayTab.Controls.OfType<CoreOptionsEditor>().Single()) &&
                xray.ReadOptions().Dial!["future"]!["items"]![0]!.GetValue<int>() == 3,
                "revisiting a lazy editor retains its controls and unsaved JSON");
            form.Close();
            Check(original.XrayOptions.Dial!["future"]!["items"]![0]!.GetValue<int>() == 1,
                "cancel after opening lazy pages leaves the original unchanged");
        }

        var invalidCases = new (ECoreType Core, string Group, CoreProfileOptions Options)[]
        {
            (ECoreType.Xray, "Dial", new() { Dial = new JsonObject { ["tcpFastOpen"] = "true" } }),
            (ECoreType.Singbox, "Tls", new() { Tls = new JsonObject { ["engine"] = 123 } }),
            (ECoreType.Singbox, "Dial", new() { Dial = new JsonObject { ["tcp_fast_open"] = "false" } }),
            (ECoreType.Xray, "Root", new() { Root = new JsonObject { ["api"] = new JsonObject() } }),
            (ECoreType.Xray, "Endpoint", new() { Endpoint = new JsonObject { ["future"] = true } }),
            (ECoreType.Singbox, "FinalMask", new() { FinalMask = new JsonObject { ["tcp"] = new JsonArray() } }),
            (ECoreType.Singbox, "AdditionalOptions", new() { AdditionalOptions = new() { ["future"] = JsonSerializer.SerializeToElement(new { nested = 1 }) } })
        };
        foreach (var (core, group, options) in invalidCases)
        {
            var node = new HttpServer { Address = "example.invalid", Port = 443 };
            if (core == ECoreType.Xray) node.XrayOptions = options; else node.SingboxOptions = options;
            Global.Settings.Server.Clear();
            Global.Settings.Server.Add(node);
            using var form = new HttpForm(node);
            Load(form);
            Save(form);
            Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), node),
                $"unopened {core} {group} validation blocks publishing the node");
            var page = Find<TabPage>(form, core == ECoreType.Xray ? "XrayOptionsTabPage" : "SingboxOptionsTabPage");
            Check(ReferenceEquals(((TabControl)page.Parent!).SelectedTab, page) && page.Controls.OfType<CoreOptionsEditor>().Any(),
                $"unopened {core} {group} failure reveals the editor for correction");
            Check(Find<TextBox>(page, group + "JsonTextBox").Text.Length > 0, "invalid imported content remains available");
        }
        using var grouped = new HttpForm(new HttpServer { Address = "example.invalid", Port = 443, Group = "subscription" });
        Load(grouped);
        Check(!OpenCore(grouped, ECoreType.Xray).Enabled && !OpenCore(grouped, ECoreType.Singbox).Enabled,
            "lazy subscription editors remain read-only");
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
            EConfigType.Mihomo => "MihomoServerForm",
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

    private static void TestDefaultCoreSelection()
    {
        var previousSettings = Global.Settings;
        try
        {
            Global.Settings = new Setting();
            foreach (var (preferred, expected) in new[]
            {
                (ECoreType.Auto, ECoreType.Xray),
                (ECoreType.Singbox, ECoreType.Singbox),
                (ECoreType.Mihomo, ECoreType.Mihomo)
            })
            {
                Global.Settings.DefaultCore = preferred;
                var original = new VLESSServer
                {
                    Address = "example.invalid", Port = 443, Network = "ws",
                    Password = "11111111-1111-1111-1111-111111111111"
                };
                Global.Settings.Server.Clear();
                Global.Settings.Server.Add(original);
                using var form = Create(original);
                Load(form);
                var core = Find<ComboBox>(form, "CoreComboBox");
                var network = Find<ComboBox>(form, "NetworkComboBox");
                var note = (Label)typeof(ServerForm).GetField("_coreNote", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                Check(Equals(core.SelectedItem, ECoreType.Auto) && note.Text.Contains(expected.ToString()),
                    preferred + " default is reflected in the Auto preview");
                Check(network.Items.Contains("h2") == (expected is ECoreType.Singbox or ECoreType.Mihomo)
                    && network.Items.Contains("xdrive") == (expected == ECoreType.Xray),
                    preferred + " default controls the Auto transport choices");
                Save(form);
                Check(form.DialogResult == DialogResult.OK && form.Server.Core == ECoreType.Auto && original.Core == ECoreType.Auto,
                    preferred + " default never replaces the saved node's Auto choice");
            }

            Global.Settings.DefaultCore = ECoreType.Singbox;
            var explicitNode = new VLESSServer { Core = ECoreType.Xray, Address = "example.invalid", Port = 443, Network = "ws" };
            using var explicitForm = Create(explicitNode);
            Load(explicitForm);
            Check(Equals(Find<ComboBox>(explicitForm, "CoreComboBox").SelectedItem, ECoreType.Xray)
                && Find<ComboBox>(explicitForm, "NetworkComboBox").Items.Contains("xdrive"),
                "explicit node core controls the editor independently of the global default");
        }
        finally
        {
            Global.Settings = previousSettings;
        }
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
            var editor = OpenCore(form, ECoreType.Singbox);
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

    private static void TestMihomoNodeSave()
    {
        var proxy = JsonNode.Parse("""
            {"name":"raw node","type":"ss","server":"example.invalid","port":443,
             "cipher":"aes-128-gcm","password":"00123","plugin":"v2ray-plugin",
             "plugin-opts":{"mode":"websocket","tls":true,"headers":{"X-Future":"kept"}}}
            """)!.AsObject();
        var original = new MihomoServer { Proxy = proxy };
        proxy["plugin-opts"]!["headers"]!["X-Future"] = "external change";
        Check(original.Proxy["plugin-opts"]!["headers"]!["X-Future"]!.GetValue<string>() == "kept",
            "Mihomo load isolates nested raw proxy fields");
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(original);
        using var form = Create(original);
        Load(form);
        var core = Find<ComboBox>(form, "CoreComboBox");
        Check(core.Items.Contains(ECoreType.Mihomo) && !core.Items.Contains(ECoreType.Xray) && !core.Items.Contains(ECoreType.Singbox),
            "raw Mihomo node offers its compatible core");
        Check(!form.Controls.Find("XrayOptionsTabPage", true).Any() && !form.Controls.Find("SingboxOptionsTabPage", true).Any(),
            "raw Mihomo editor omits unrelated advanced options");
        ((MihomoServer)form.Server).Proxy["plugin-opts"]!["headers"]!["X-Future"] = "draft only";
        Check(original.Proxy["plugin-opts"]!["headers"]!["X-Future"]!.GetValue<string>() == "kept",
            "Mihomo editor draft clones nested proxy fields");
        var editor = Find<TextBox>(form, "MihomoProxyJsonTextBox");
        editor.Text = "{\"proxies\":[]}";
        Save(form);
        Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), original),
            "whole Clash configuration cannot replace an independent node");
        Check(original.Address == "example.invalid" && original.Port == 443,
            "invalid raw edit preserves the original endpoint");
        var changed = original.Proxy.DeepClone().AsObject();
        changed["name"] = "JSON node";
        changed["server"] = "changed.invalid";
        changed["port"] = 8443;
        editor.Text = changed.ToJsonString();
        Find<TextBox>(form, "RemarkTextBox").Text = "editor remark";
        Save(form);
        Check(form.DialogResult == DialogResult.OK && Global.Settings.Server.Single() is MihomoServer,
            "valid single proxy JSON saves as an independent Mihomo node");
        var accepted = (MihomoServer)form.Server;
        Check(accepted.Address == "changed.invalid" && accepted.Port == 8443 && accepted.Remarks == "editor remark" &&
            accepted.Proxy["name"]!.GetValue<string>() == "editor remark",
            "raw JSON updates endpoint while the explicit remark becomes the saved proxy name");
        Check(accepted.Proxy["password"]!.GetValue<string>() == "00123" &&
            accepted.Proxy["plugin-opts"]!["headers"]!["X-Future"]!.GetValue<string>() == "kept",
            "raw save preserves credentials and nested protocol options");
        accepted.Proxy["plugin-opts"]!["headers"]!["X-Future"] = "accepted only";
        Check(original.Proxy["plugin-opts"]!["headers"]!["X-Future"]!.GetValue<string>() == "kept",
            "accepted proxy never aliases the source node");
        var options = Global.NewCustomJsonSerializerOptions();
        options.Converters.Add(new ServerConverterWithTypeDiscriminator());
        options.Converters.Add(new JsonStringEnumConverter());
        var roundTrip = JsonSerializer.Deserialize<Server>(JsonSerializer.Serialize<Server>(accepted, options), options)!;
        Check(roundTrip is MihomoServer restored && restored.Proxy["name"]!.GetValue<string>() == "editor remark" &&
            roundTrip.Remarks == "editor remark" && roundTrip.Address == "changed.invalid",
            "persisted raw proxy restores matching JSON name and edited common fields");

        using var created = Create(new MihomoServer());
        Load(created);
        Find<TextBox>(created, "MihomoProxyJsonTextBox").Text = """
            {"name":"created","type":"socks5","server":"new.invalid","port":1080}
            """;
        Save(created);
        Check(created.DialogResult == DialogResult.OK && created.Server.Address == "new.invalid" && created.Server.Port == 1080,
            "new raw proxy endpoint is read before hidden base endpoint validation");
        Check(created.Server.SubscriptionDns == null, "a manually created raw node has no subscription DNS");

        var imported = new MihomoServer
        {
            Proxy = JsonNode.Parse("""{"name":"imported","type":"ss","server":"imported.invalid","port":443,"cipher":"aes-128-gcm","password":"00123"}""")!.AsObject(),
            SubscriptionDns = "https://doh.pub/dns-query"
        };
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(imported);
        using var recorded = Create(imported);
        Load(recorded);
        Check(Find<TextBox>(recorded, "SubscriptionDnsTextBox") is { ReadOnly: true, Text: "https://doh.pub/dns-query" },
            "Mihomo editor shows the recorded subscription DNS as a read-only value");
        Find<TextBox>(recorded, "RemarkTextBox").Text = "renamed";
        Save(recorded);
        Check(recorded.DialogResult == DialogResult.OK && ((MihomoServer)recorded.Server).SubscriptionDns == "https://doh.pub/dns-query",
            "saving a raw node keeps its recorded subscription DNS");
        using var groupedImport = Create(new MihomoServer
        {
            Proxy = JsonNode.Parse("""{"name":"grouped","type":"ss","server":"grouped.invalid","port":443,"cipher":"aes-128-gcm","password":"00123"}""")!.AsObject(),
            SubscriptionDns = "223.5.5.5", Group = "subscription"
        });
        Load(groupedImport);
        Check(Find<TextBox>(groupedImport, "SubscriptionDnsTextBox") is { Enabled: true, ReadOnly: true } &&
              Find<TextBox>(groupedImport, "SubscriptionDnsTextBox").Text == "223.5.5.5",
            "subscription nodes keep the recorded DNS display read-only");
        using var typed = Create(new SocksServer { Address = "example.invalid", Port = 1080 });
        Load(typed);
        Check(Find<TextBox>(typed, "SubscriptionDnsTextBox").Text.Contains("未提供"),
            "nodes without subscription DNS show the global resolver fallback");
    }

    private static void TestClashNodeCoreSelection()
    {
        const string yaml = """
            dns: {proxy-server-nameserver: [223.5.5.5]}
            proxies:
              - {name: imported, type: trojan, server: node.invalid, port: 443, password: fixture}
            """;
        Check(ClashSubscriptionParser.TryParse(yaml, out var nodes, out _) && nodes is [TrojanServer],
            "an imported Trojan uses its protocol editor");
        var imported = (TrojanServer)nodes.Single();
        imported.Group = "subscription";
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(imported);
        using var form = new TrojanForm(imported);
        Load(form);
        Find<TextBox>(form, "MihomoOptionsTextBox").Text = """{"udp":false,"ip-version":"ipv4-prefer"}""";
        var core = Find<ComboBox>(form, "CoreComboBox");
        Check(core.Enabled && Find<TextBox>(form, "SubscriptionDnsTextBox") is { ReadOnly: true, Text: "223.5.5.5" },
            "the subscription node can change core and displays its DNS");
        core.SelectedItem = ECoreType.Singbox;
        Save(form);
        Check(form.DialogResult == DialogResult.OK &&
              Global.Settings.Server.Single() is TrojanServer { Core: ECoreType.Singbox, SubscriptionDns: "223.5.5.5", Password: "fixture" },
            "saving the new core preserves the protocol, credentials and DNS");
        var proxy = MihomoConfigUtils.BuildProxy(Global.Settings.Server.Single());
        Check(proxy["udp"]!.GetValue<bool>() == false && proxy["ip-version"]!.GetValue<string>() == "ipv4-prefer",
            "Mihomo overrides persist independently from the selected core and replace imported values");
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

        using var mihomo = Create(new MihomoServer
        {
            Proxy = JsonNode.Parse("""
                {"name":"Clash 导入节点","type":"socks5","server":"example.invalid","port":1080}
                """)!.AsObject()
        });
        Load(mihomo);
        mihomo.Show();
        var rawTabs = (TabControl)typeof(ServerForm).GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(mihomo)!;
        rawTabs.SelectedIndex = 1;
        mihomo.PerformLayout();
        mihomo.Update();
        var rawEditor = Find<TextBox>(mihomo, "MihomoProxyJsonTextBox");
        Check(rawEditor.Width > 400 && rawEditor.Height > 250, "Mihomo single proxy editor fills the available tab");
        using var rawBitmap = new Bitmap(mihomo.Width, mihomo.Height);
        mihomo.DrawToBitmap(rawBitmap, new Rectangle(Point.Empty, mihomo.Size));
        rawBitmap.Save(Path.Combine(AppContext.BaseDirectory, "node-mihomo.png"));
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
            OpenCore(form, ECoreType.Singbox);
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
