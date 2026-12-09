using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Forms;
using Netch;
using Netch.Enums;
using Netch.Forms;
using Netch.JsonConverter;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class NodeChecks
{
    private const string Password = "fixture-only:@/#?&=+%2F密碼";

    public static void Run()
    {
        var previous = Global.Settings;
        Global.Settings = new();
        try
        {
            RegistrationAndModel();
            MihomoProxyMappings();
            ProtocolLinks();
            LegacyAndNativeLinks();
            Validation();
            EditorIsolationAndSave();
            EditorCoreCorrection();
        }
        finally
        {
            Global.Settings = previous;
        }
    }

    private static ShadowsocksRServer Sample() => new()
    {
        Address = "ssr.example.invalid",
        Port = 8388,
        Password = Password,
        Remarks = "Synthetic 雪 %2F=+",
        Protocol = "auth_sha1_v4",
        ProtocolParam = "fixture-user:123 %2F=+ 雪",
        OBFS = "tls1.2_ticket_auth",
        OBFSParam = "obfs.example.invalid %2F=+ 雪"
    };

    private static void RegistrationAndModel()
    {
        var oldValues = new[] { EConfigType.VMess, EConfigType.Shadowsocks, EConfigType.SOCKS, EConfigType.VLESS,
            EConfigType.Trojan, EConfigType.Hysteria2, EConfigType.WireGuard, EConfigType.HTTP, EConfigType.Anytls,
            EConfigType.TUIC, EConfigType.Naive, EConfigType.MASQUE, EConfigType.Snell, EConfigType.OpenVPN, EConfigType.OpenConnect };
        Check(oldValues.Select(value => (int)value).SequenceEqual(Enumerable.Range(0, 15)), "Existing protocol enum values must remain stable.");
        Check((int)EConfigType.ShadowsocksR == 15, "SSR must be appended after the existing enum values.");
        var util = ServerHelper.GetUtilByTypeName(nameof(EConfigType.ShadowsocksR));
        Check(util is ShadowsocksRUtil && ReferenceEquals(util, ServerHelper.GetUtilByUriScheme("SSR")), "SSR reflection registration or case-insensitive scheme dispatch failed.");
        Check(util.ServerType == typeof(ShadowsocksRServer) && util.FullName == "ShadowsocksR" && util.ShortName == "SSR", "SSR model or menu metadata is incorrect.");
        var server = new ShadowsocksRServer();
        Check(server.ConfigType == EConfigType.ShadowsocksR && server.UdpEnabled && server.Protocol == "origin" && server.OBFS == "plain", "SSR defaults are incorrect.");
        Check(ShadowsocksRUtil.EncryptMethods.Contains(server.EncryptMethod), "The default SSR cipher must be supported.");
        Check(typeof(ShadowsocksRServer).GetProperty(nameof(Server.Password))!.DeclaringType == typeof(Server), "SSR must use the inherited password field.");
        server.Password = Password;
        Check(!server.MaskedData().Contains(Password, StringComparison.Ordinal), "Masked node data must omit credentials.");
        Check(CoreCapabilities.AvailableCores(EConfigType.ShadowsocksR).SequenceEqual(new[] { ECoreType.Auto, ECoreType.Mihomo }), "SSR core choices must come from the shared capability table.");
        Check((int)EConfigType.Mihomo == 16 && CoreCapabilities.AvailableCores(EConfigType.Mihomo).SequenceEqual(new[] { ECoreType.Auto, ECoreType.Mihomo }),
            "The generic native Mihomo node must append its enum value and select only Mihomo.");
    }

    private static void MihomoProxyMappings()
    {
        var previousDefault = Global.Settings.DefaultCore;
        Global.Settings.DefaultCore = ECoreType.Mihomo;
        try
        {
            var nodes = new (Server Server, string Type)[]
            {
                (new ShadowsocksServer(), "ss"),
                (new ShadowsocksRServer(), "ssr"),
                (new SocksServer(), "socks5"),
                (new HttpServer(), "http"),
                (new VMessServer(), "vmess"),
                (new VLESSServer(), "vless"),
                (new SnellServer(), "snell"),
                (new TrojanServer(), "trojan"),
                (new Hysteria2Server(), "hysteria2"),
                (new WireGuardServer(), "wireguard"),
                (new TUICServer(), "tuic"),
                (new AnytlsServer(), "anytls")
            };
            foreach (var (server, expectedType) in nodes)
            {
                server.Address = "node.example.invalid";
                server.Port = 443;
                server.Core = ECoreType.Auto;
                switch (server)
                {
                    case ShadowsocksServer shadowsocks:
                        shadowsocks.Password = Password;
                        shadowsocks.ProtoExtra.SsMethod = "aes-128-gcm";
                        break;
                    case ShadowsocksRServer ssr:
                        ssr.Password = Password;
                        break;
                    case TUICServer tuic:
                        tuic.Username = "11111111-1111-1111-1111-111111111111";
                        tuic.Password = Password;
                        tuic.HeaderType = Constants.TuicCongestionControls[0];
                        break;
                    case AnytlsServer anytls:
                        anytls.Password = Password;
                        break;
                    case VLESSServer vless:
                        vless.Password = "11111111-1111-1111-1111-111111111111";
                        vless.ProtoExtra.VlessEncryption = "none";
                        break;
                    case VMessServer vmess:
                        vmess.Password = "11111111-1111-1111-1111-111111111111";
                        vmess.ProtoExtra.VmessSecurity = "auto";
                        break;
                    case TrojanServer trojan:
                        trojan.Password = Password;
                        break;
                    case Hysteria2Server hysteria2:
                        hysteria2.Password = Password;
                        break;
                    case WireGuardServer wireGuard:
                        wireGuard.Password = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
                        wireGuard.ProtoExtra.WgPublicKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
                        wireGuard.ProtoExtra.WgInterfaceAddress = "10.0.0.2/32";
                        break;
                    case SnellServer snell:
                        snell.Password = Password;
                        break;
                }

                Check(CoreCapabilities.Supports(server.ConfigType, ECoreType.Mihomo), server.ConfigType + " is missing its Mihomo capability.");
                Check(CoreCapabilities.Resolve(server) == ECoreType.Mihomo, server.ConfigType + " did not resolve to the selected default Mihomo core.");
                var proxy = MihomoConfigUtils.BuildProxy(server);
                Check(MihomoProxySupport.GetString(proxy, "type") == expectedType, server.ConfigType + " mapped to the wrong Mihomo proxy type.");
                Check(MihomoProxySupport.GetString(proxy, "server") == "node.example.invalid" && MihomoProxySupport.GetPort(proxy) == 443,
                    server.ConfigType + " lost its endpoint during Mihomo mapping.");
                MihomoProxySupport.Validate(proxy);
            }

            Check(!CoreCapabilities.Supports(EConfigType.Naive, ECoreType.Mihomo) &&
                  !CoreCapabilities.Supports(EConfigType.OpenConnect, ECoreType.Mihomo) &&
                  !CoreCapabilities.Supports(EConfigType.OpenVPN, ECoreType.Mihomo) &&
                  CoreCapabilities.AvailableCores(EConfigType.OpenVPN).SequenceEqual(new[] { ECoreType.Auto, ECoreType.Singbox }),
                "Naive, OpenConnect and typed OpenVPN must not offer Mihomo without supported typed mappings.");
            Check(!CoreCapabilities.Supports(EConfigType.MASQUE, ECoreType.Mihomo) &&
                  CoreCapabilities.AvailableCores(EConfigType.MASQUE).SequenceEqual(new[] { ECoreType.Auto, ECoreType.Xray }) &&
                  CoreCapabilities.Resolve(new MASQUEServer()) == ECoreType.Xray && MihomoProxySupport.IsSupported("masque"),
                "Typed MASQUE must retain its Xray fallback while native key-based Mihomo MASQUE remains available.");
            var typedMasque = new MASQUEServer { Core = ECoreType.Mihomo, Address = "masque.example.invalid", Port = 443 };
            var rejectedMasque = false;
            try { CoreCapabilities.Validate(typedMasque, ECoreType.Mihomo); }
            catch (MessageException) { rejectedMasque = true; }
            Check(rejectedMasque, "The user/password MASQUE editor must reject an explicit Mihomo selection.");
            rejectedMasque = false;
            try { MihomoConfigUtils.BuildProxy(typedMasque); }
            catch (MessageException) { rejectedMasque = true; }
            Check(rejectedMasque, "Direct Mihomo config generation must not map incompatible typed MASQUE credentials.");
            Check(CoreCapabilities.AvailableTransports(EConfigType.VLESS, ECoreType.Mihomo).Contains("h2"),
                "Mihomo VLESS must expose the supported H2 transport.");
            var vlessH2 = new VLESSServer
            {
                Core = ECoreType.Mihomo,
                Address = "h2.example.invalid",
                Port = 443,
                Password = "11111111-1111-1111-1111-111111111111",
                Network = "h2",
                Path = "/fixture",
                RequestHost = "host.example.invalid"
            };
            var h2Proxy = MihomoConfigUtils.BuildProxy(vlessH2);
            Check(MihomoProxySupport.GetString(h2Proxy, "network") == "h2" &&
                  h2Proxy["h2-opts"]!["path"]!.GetValue<string>() == "/fixture" &&
                  h2Proxy["h2-opts"]!["host"]![0]!.GetValue<string>() == "host.example.invalid",
                "VLESS H2 transport must map its scalar path and host list into Mihomo h2-opts.");
            vlessH2.Network = "httpupgrade";
            var upgradeProxy = MihomoConfigUtils.BuildProxy(vlessH2);
            Check(upgradeProxy["network"]!.GetValue<string>() == "ws" &&
                  upgradeProxy["ws-opts"]!["v2ray-http-upgrade"]!.GetValue<bool>() &&
                  upgradeProxy["ws-opts"]!["path"]!.GetValue<string>() == "/fixture" &&
                  upgradeProxy["http-upgrade-opts"] == null,
                "HTTP upgrade must activate Mihomo's WebSocket upgrade flag instead of an ignored network value.");
            Check(CoreCapabilities.AvailableTransports(EConfigType.Trojan, ECoreType.Mihomo)
                    .SequenceEqual(new[] { "tcp", "ws", "grpc", "httpupgrade" }),
                "Mihomo Trojan must not offer HTTP/H2 networks that silently fall back to TCP.");
            var trojanHttp = new TrojanServer
            {
                Core = ECoreType.Mihomo, Address = "trojan.example.invalid", Port = 443,
                Password = Password, Network = "tcp", HeaderType = Constants.TcpHeaderHttp
            };
            var rejectedTrojanHttp = false;
            try { MihomoConfigUtils.BuildProxy(trojanHttp); }
            catch (MessageException) { rejectedTrojanHttp = true; }
            Check(rejectedTrojanHttp, "Trojan TCP HTTP camouflage must not bypass the Mihomo transport capability check.");
            Check(MihomoProxySupport.SupportedTypes.Count == 24 &&
                  MihomoProxySupport.IsSupported("easytier") && !MihomoProxySupport.IsSupported("openconnect"),
                "The native Mihomo editor must expose the complete pinned proxy type set and reject unknown types.");

            foreach (var port in new[] { JsonValue.Create((ushort)8443), JsonValue.Create(8443U), JsonValue.Create(8443L), JsonValue.Create(8443), JsonValue.Create("8443") })
            {
                var numericPort = new MihomoServer
                {
                    Proxy = new JsonObject { ["type"] = "socks5", ["server"] = "raw.example.invalid", ["port"] = port }
                };
                Check(numericPort.Port == 8443 && MihomoProxySupport.GetPort(MihomoConfigUtils.BuildProxy(numericPort)) == 8443,
                    "Native Mihomo endpoint ports must support integral JSON values regardless of their CLR integer type.");
            }
            foreach (var port in new[] { JsonValue.Create(65536U), JsonValue.Create(-1L), JsonValue.Create(443.5), JsonValue.Create(true) })
            {
                var invalidPort = new JsonObject { ["type"] = "socks5", ["server"] = "raw.example.invalid", ["port"] = port };
                var rejectedPort = false;
                try { MihomoProxySupport.Validate(invalidPort); }
                catch (MessageException) { rejectedPort = true; }
                Check(rejectedPort, "Native Mihomo endpoint ports must reject out-of-range, fractional and boolean values.");
            }

            var source = JsonNode.Parse("{\"name\":\"original\",\"type\":\"vmess\",\"server\":\"raw.example.invalid\",\"port\":8443,\"future\":{\"values\":[1]}}")!.AsObject();
            var raw = new MihomoServer { Core = ECoreType.Mihomo };
            raw.LoadProxy(source);
            source["future"]!["values"]![0] = 9;
            Check(raw.Proxy["future"]!["values"]![0]!.GetValue<int>() == 1,
                "Loading a Mihomo raw proxy must deep-clone the caller's JSON.");
            var clonedRaw = (MihomoServer)raw.Clone();
            clonedRaw.Proxy["future"]!["values"]![0] = 3;
            Check(raw.Proxy["future"]!["values"]![0]!.GetValue<int>() == 1,
                "Cloning a Mihomo node must deep-clone its proxy JSON.");
            raw.Remarks = "edited raw name";
            raw.Address = "edited.example.invalid";
            raw.Port = 9443;
            var rawBuilt = MihomoConfigUtils.BuildProxy(raw);
            Check(rawBuilt["name"]!.GetValue<string>() == "edited raw name" &&
                  rawBuilt["server"]!.GetValue<string>() == "edited.example.invalid" &&
                  rawBuilt["port"]!.GetValue<int>() == 9443,
                "Raw Mihomo builds must synchronize editable name and host endpoint fields.");
            var rawTarget = CoreConnectionTargets.GetTargets(raw).Single();
            Check(rawTarget.Host == "edited.example.invalid" && rawTarget.Port == 9443,
                "Raw Mihomo bootstrap targets must use the same effective endpoint as the generated proxy.");
            rawBuilt["future"]!["values"]![0] = 2;
            Check(raw.Proxy["future"]!["values"]![0]!.GetValue<int>() == 1,
                "The generated Mihomo proxy must not alias the stored raw node.");

            foreach (var name in new[] { "DIRECT", "REJECT", "REJECT-DROP", "COMPATIBLE", "PASS", "PASS-RULE", "GLOBAL", "\tDIRECT\t" })
            {
                raw.Remarks = name;
                var namedProxy = MihomoConfigUtils.BuildProxy(raw);
                Check(namedProxy["name"]!.GetValue<string>() != name.Trim() && raw.Remarks == name &&
                      raw.Proxy["name"]!.GetValue<string>() == "original",
                    "A reserved runtime proxy name must be disambiguated without rewriting the stored node.");
            }

            var peerNode = new MihomoServer { Core = ECoreType.Mihomo };
            peerNode.LoadProxy(JsonNode.Parse("{\"type\":\"wireguard\",\"peers\":[{\"server\":\"peer.example.invalid\",\"port\":51820}]}")!.AsObject());
            peerNode.Address = "legacy.example.invalid";
            peerNode.Port = 443;
            var peerProxy = MihomoConfigUtils.BuildProxy(peerNode);
            Check(peerProxy["server"] == null && peerProxy["peers"]![0]!["server"]!.GetValue<string>() == "peer.example.invalid",
                "Raw composite WireGuard peers must not be overwritten by the shared endpoint fields.");
            var peerTarget = CoreConnectionTargets.GetTargets(peerNode).Single();
            Check(peerTarget.Host == "peer.example.invalid" && peerTarget.Port == 51820,
                "Composite Mihomo bootstrap targets must retain peer endpoints instead of legacy scalar fields.");

            var openVpn = new MihomoServer { Core = ECoreType.Mihomo };
            openVpn.LoadProxy(JsonNode.Parse("{\"type\":\"openvpn\",\"server\":\"vpn.example.invalid\",\"ca\":\"inline-ca\"}")!.AsObject());
            Check(openVpn.Port == 1194 && MihomoProxySupport.GetPort(MihomoConfigUtils.BuildProxy(openVpn)) == 1194,
                "Raw Mihomo OpenVPN must honor its default port when a required CA is present.");
            var openVpnProxy = MihomoConfigUtils.BuildProxy(openVpn);
            Check(openVpnProxy["ca"]!.GetValue<string>() == "inline-ca",
                "Raw Mihomo OpenVPN fields must retain the CA required by Mihomo.");
            var missingOpenVpnCa = new MihomoServer { Core = ECoreType.Mihomo };
            missingOpenVpnCa.LoadProxy(JsonNode.Parse("{\"type\":\"openvpn\",\"server\":\"vpn.example.invalid\"}")!.AsObject());
            var rejected = false;
            try { MihomoConfigUtils.BuildProxy(missingOpenVpnCa); }
            catch (MessageException error) { rejected = error.Message.Contains("requires a CA certificate", StringComparison.Ordinal); }
            Check(rejected, "Raw Mihomo OpenVPN without the required CA must fail before core startup.");

            var mieru = new MihomoServer { Core = ECoreType.Mihomo };
            mieru.LoadProxy(JsonNode.Parse("{\"type\":\"mieru\",\"server\":\"mieru.example.invalid\",\"port-range\":\"2000-2010\"}")!.AsObject());
            Check(mieru.Port == 0 && CoreCapabilities.AllowsEmptyEndpoint(mieru, ECoreType.Mihomo),
                "A Mihomo port-range node may omit the scalar port without bypassing its native fields.");
            MihomoProxySupport.Validate(MihomoConfigUtils.BuildProxy(mieru));

            var empty = new MihomoServer { Core = ECoreType.Mihomo };
            rejected = false;
            try { MihomoConfigUtils.BuildProxy(empty); }
            catch (MessageException) { rejected = true; }
            Check(rejected, "A generic Mihomo ConfigType without a valid proxy type must not pass endpoint checks.");
            var emptyMesh = new MihomoServer { Core = ECoreType.Mihomo };
            emptyMesh.LoadProxy(JsonNode.Parse("{\"type\":\"tailscale\"}")!.AsObject());
            Check(CoreCapabilities.AllowsEmptyEndpoint(emptyMesh, ECoreType.Mihomo) &&
                  MihomoProxySupport.GetString(MihomoConfigUtils.BuildProxy(emptyMesh), "type") == "tailscale",
                "A supported Mihomo mesh type may use its type-specific endpoint-free configuration.");

            var typedOpenVpn = new OpenVPNServer
            {
                Core = ECoreType.Mihomo,
                Address = "vpn.example.invalid",
                Port = 1194
            };
            rejected = false;
            try { CoreCapabilities.Validate(typedOpenVpn, ECoreType.Mihomo); }
            catch (MessageException error) { rejected = error.Message.Contains("does not support", StringComparison.Ordinal); }
            Check(rejected, "Typed OpenVPN must remain sing-box-only until its editor can provide Mihomo's mandatory CA; imported native proxy JSON remains available.");

            var incompatible = new VLESSServer
            {
                Core = ECoreType.Mihomo,
                Address = "node.example.invalid",
                Port = 443,
                Password = "11111111-1111-1111-1111-111111111111",
                Network = "kcp"
            };
            rejected = false;
            try { MihomoConfigUtils.BuildProxy(incompatible); }
            catch (MessageException) { rejected = true; }
            Check(rejected, "An incompatible Mihomo transport must be rejected explicitly.");
        }
        finally
        {
            Global.Settings.DefaultCore = previousDefault;
        }
    }

    private static void ProtocolLinks()
    {
        foreach (var address in new[] { "ssr.example.invalid", "192.0.2.11", "2001:db8::8", "[2001:db8::8]" })
        {
            var original = Sample();
            original.Address = address;
            original.Group = "测试组 %2F=+";
            var link = ShareLink.GetShareLink(original);
            Check(link.StartsWith("ssr://", StringComparison.Ordinal) && !link[6..].Any(c => c is '+' or '/' or '='), "SSR export must use unpadded URL-safe Base64.");
            var imported = Import(link);
            CheckSame(original, imported, address.Trim('[', ']'));
            var padded = link + new string('=', (4 - link[6..].Length % 4) % 4);
            CheckSame(original, Import(padded), address.Trim('[', ']'));
        }

        var plain = Sample();
        plain.Protocol = "origin";
        plain.OBFS = "plain";
        plain.ProtocolParam = "";
        plain.OBFSParam = "";
        Check(Import(ShareLink.GetShareLink(plain)).ConfigType == EConfigType.ShadowsocksR, "origin/plain SSR must never be downgraded to Shadowsocks.");

        // Padded inner values exercise first-'=' query splitting. Decoded percent text remains literal.
        var raw = $"2001:db8::9:8388::aes-128-cfb::{Padded("YQ==%2F")}/?" +
                  $"protoparam={Padded("a")}&obfsparam=&remarks={Padded("雪%2F")}&group=";
        var empty = Import(Envelope(raw, "sSr://"));
        Check(empty.Address == "2001:db8::9" && empty.Port == 8388 && empty.Protocol == "origin" && empty.OBFS == "plain", "Unbracketed IPv6 or empty SSR components were parsed incorrectly.");
        Check(empty.Password == "YQ==%2F" && empty.ProtocolParam == "a" && empty.OBFSParam == "" && empty.Remarks == "雪%2F" && empty.Group == "", "SSR values must retain padding, UTF-8, explicit empties and exactly one decoding pass.");
        var missing = Import(Envelope($"ssr.example.invalid:8388:origin:aes-128-cfb:plain:{ShareLink.URLSafeBase64Encode(Password)}", "ssr://"));
        Check(missing.Group == Constants.DefaultGroup && missing.ProtocolParam == "" && missing.OBFSParam == "", "Missing optional SSR parameters must use local-node defaults.");
        var compatible = Import(Envelope($"[2001:db8::10]:8388:auth_sha1_v4_compatible:aes-128-cfb:tls1.2_ticket_auth_compatible:{Padded(Password)}/?", "ssr://"));
        Check(compatible.Protocol == "auth_sha1_v4" && compatible.OBFS == "tls1.2_ticket_auth", "Historical _compatible suffixes must normalize once.");

        var invalid = new[]
        {
            "ssr://%%%",
            Envelope("missing-fields", "ssr://"),
            Envelope("host:0:origin:aes-128-cfb:plain:cGFzcw", "ssr://"),
            Envelope("host:65536:origin:aes-128-cfb:plain:cGFzcw", "ssr://"),
            Envelope("host:not-a-port:origin:aes-128-cfb:plain:cGFzcw", "ssr://"),
            Envelope(":8388:origin:aes-128-cfb:plain:cGFzcw", "ssr://"),
            Envelope("[2001:db8::1:8388:origin:aes-128-cfb:plain:cGFzcw", "ssr://"),
            Envelope("host:8388:origin::plain:cGFzcw", "ssr://"),
            Envelope("host:8388:origin:aes-128-cfb:plain:%%%", "ssr://")
        };
        var body = string.Join(Environment.NewLine, invalid.Append(ShareLink.GetShareLink(plain)));
        Check(ShareLink.ParseText(body).Count == 1, "Malformed SSR lines must be rejected without dropping a later valid node.");
        var subscription = ShareLink.URLSafeBase64Encode(ShareLink.GetShareLink(plain));
        CheckSame(plain, Import(subscription));
    }

    private static void LegacyAndNativeLinks()
    {
        const string legacy = """
            {"Type":"SSR","Hostname":"legacy.example.invalid","Port":"8388","Remark":"Legacy 雪%2F",
             "Password":"fixture-pass","Group":"legacy-group","EncryptMethod":"aes-128-cfb","Protocol":"origin",
             "ProtocolParam":"literal%2F","OBFS":"plain","OBFSParam":"fixture-host"}
            """;
        var old = Import(Envelope(legacy));
        Check(old.Address == "legacy.example.invalid" && old.Port == 8388 && old.Remarks == "Legacy 雪%2F" &&
              old.Password == "fixture-pass" && old.Group == "legacy-group" && old.ProtocolParam == "literal%2F", "Legacy SSR native-link migration lost fields.");
        var options = Global.NewCustomJsonSerializerOptions();
        options.Converters.Add(new ServerConverterWithTypeDiscriminator());
        options.Converters.Add(new JsonStringEnumConverter());
        var restored = JsonSerializer.Deserialize<Server>(legacy, options) as ShadowsocksRServer;
        Check(restored != null && restored.Address == old.Address && restored.Port == old.Port && restored.Remarks == old.Remarks && restored.ProtocolParam == old.ProtocolParam,
            "The polymorphic settings converter must migrate legacy SSR connection fields.");
        var modern = Import(Envelope("""
            {"ConfigType":"ShadowsocksR","Type":"SOCKS","Address":"modern.example.invalid","Hostname":"stale.example.invalid",
             "Port":8389,"Remarks":"Modern","Remark":"Stale","Password":"fixture-pass","UdpEnabled":false}
            """));
        Check(modern.Address == "modern.example.invalid" && modern.Remarks == "Modern" && !modern.UdpEnabled, "Modern SSR fields must take precedence over legacy aliases.");

        foreach (var kind in new[] { "explicit-core", "disabled-udp", "stored-options" })
        {
            var original = Sample();
            if (kind == "explicit-core") original.Core = ECoreType.Mihomo;
            if (kind == "disabled-udp") original.UdpEnabled = false;
            if (kind == "stored-options") original.XrayOptions.Root = JsonNode.Parse("{\"future_option\":{\"items\":[1,2]}}")!.AsObject();
            var link = ShareLink.GetShareLink(original);
            Check(link.StartsWith("Netch://", StringComparison.Ordinal), "SSR " + kind + " requires a lossless native envelope.");
            var imported = Import(link);
            CheckSame(original, imported);
            Check(imported.Core == original.Core && imported.UdpEnabled == original.UdpEnabled &&
                  JsonNode.DeepEquals(imported.XrayOptions.Root, original.XrayOptions.Root), "Native SSR options were lost.");
            using var document = JsonDocument.Parse(ShareLink.URLSafeBase64Decode(link[8..]));
            var root = document.RootElement;
            Check(root.GetProperty("ConfigType").GetInt32() == 15 && root.GetProperty("EncryptMethod").GetString() == original.EncryptMethod &&
                  root.GetProperty("ProtocolParam").GetString() == original.ProtocolParam && root.GetProperty("OBFSParam").GetString() == original.OBFSParam,
                "Native SSR links must serialize the concrete model fields.");
        }
        var persisted = Sample();
        var json = JsonSerializer.Serialize<Server>(persisted, options);
        var roundTrip = JsonSerializer.Deserialize<Server>(json, options) as ShadowsocksRServer;
        Check(roundTrip != null && roundTrip.ProtocolParam == persisted.ProtocolParam && roundTrip.OBFSParam == persisted.OBFSParam,
            "Polymorphic settings serialization lost SSR-specific fields.");
    }

    private static void Validation()
    {
        ShadowsocksRUtil.Validate(Sample());
        foreach (var address in new[] { "192.0.2.11", "2001:db8::8", "[2001:db8::8]" })
        {
            var server = Sample();
            server.Address = address;
            ShadowsocksRUtil.Validate(server);
        }
        foreach (var cipher in ShadowsocksRUtil.EncryptMethods)
        {
            var server = Sample();
            server.EncryptMethod = cipher;
            ShadowsocksRUtil.Validate(server);
        }
        foreach (var protocol in ShadowsocksRUtil.Protocols)
        {
            var server = Sample();
            server.Protocol = protocol;
            ShadowsocksRUtil.Validate(server);
        }
        foreach (var obfs in ShadowsocksRUtil.ObfsTypes)
        {
            var server = Sample();
            server.OBFS = obfs;
            ShadowsocksRUtil.Validate(server);
        }
        Action<ShadowsocksRServer>[] invalid =
        [
            server => server.Address = " ", server => server.Address = "https://invalid.example/path", server => server.Address = "host with spaces",
            server => server.Port = 0, server => server.Port = 65536,
            server => server.Password = "", server => server.EncryptMethod = "aes-256-gcm",
            server => server.EncryptMethod = "2022-blake3-aes-128-gcm", server => server.Protocol = "future-protocol",
            server => server.OBFS = "tls_simple"
        ];
        foreach (var change in invalid)
        {
            var server = Sample();
            change(server);
            var rejected = false;
            try { ShadowsocksRUtil.Validate(server); }
            catch (MessageException ex)
            {
                rejected = true;
                Check(!ex.Message.Contains(Password, StringComparison.Ordinal), "SSR validation errors must not contain credentials.");
            }
            Check(rejected && !new ShadowsocksRUtil().CheckServer(server), "Invalid SSR connection or capability field passed validation.");
        }
    }

    private static void EditorIsolationAndSave()
    {
        var original = Sample();
        original.StreamSecurity = "reality";
        original.PublicKey = "preserved-reality-key";
        original.EchForceQuery = "half";
        original.XrayOptions = new CoreProfileOptions
        {
            Root = JsonNode.Parse("{\"outbounds\":[{\"future\":1}]}")!.AsObject(),
            AdditionalOptions = new() { ["future-group"] = JsonSerializer.SerializeToElement(new { value = 1 }) }
        };
        original.SingboxOptions.Tls = JsonNode.Parse("{\"engine\":123,\"future\":{\"values\":[1]}}")!.AsObject();
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(original);
        using (var cancelled = new ShadowsocksRForm(original))
        {
            Load(cancelled);
            Check(!ReferenceEquals(cancelled.Server, original), "SSR editor must create an isolated draft.");
            Find<TextBox>(cancelled, "PasswordTextBox").Text = "cancelled-password";
            cancelled.Server.XrayOptions.Root!["outbounds"]![0]!["future"] = 2;
            Check(original.Password == Password && original.XrayOptions.Root!["outbounds"]![0]!["future"]!.GetValue<int>() == 1,
                "Cancelled SSR edits mutated the source node or its nested options.");
        }
        original.EncryptMethod = "aes-256-gcm";
        using var form = new ShadowsocksRForm(original);
        Load(form);
        form.Show();
        Check(form.Controls.Find("XrayOptionsTabPage", true).Length == 0 && form.Controls.Find("SingboxOptionsTabPage", true).Length == 0,
            "Mihomo SSR nodes must hide Xray and Singbox advanced editors.");
        foreach (var field in new[] { "TLSSecureComboBox", "SniTextBox", "FingerprintComboBox", "PublicKeyTextBox", "ShortIdTextBox", "AlpnComboBox", "EchForceQueryComboBox" })
            Check(!Find<Control>(form, field).Visible, "Irrelevant SSR TLS/REALITY field remained visible: " + field);
        var cipher = Find<ComboBox>(form, "EncryptMethodComboBox");
        Check(cipher.Text == original.EncryptMethod, "An imported unsupported SSR cipher must remain visible for correction.");
        var core = Find<ComboBox>(form, "CoreComboBox");
        Check(core.Items.Cast<ECoreType>().SequenceEqual(new[] { ECoreType.Auto, ECoreType.Mihomo }), "SSR editor offered an unsupported core.");
        Find<TextBox>(form, "PasswordTextBox").Text = "accepted-fixture-password";
        Find<TextBox>(form, "PublicKeyTextBox").Text = "ignored-hidden-field";
        Find<CheckBox>(form, "UdpEnabledCheckBox").Checked = false;
        Save(form);
        Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), original) && original.Password == Password,
            "An invalid SSR save must preserve the original node.");
        Check(form.Server.Password == Password && ((ShadowsocksRServer)form.Server).UdpEnabled, "A rejected SSR save must roll back the private draft.");
        cipher.SelectedItem = "aes-128-cfb";
        Save(form);
        var accepted = (ShadowsocksRServer)form.Server;
        Check(form.DialogResult == DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), accepted) && !ReferenceEquals(accepted, original),
            "A corrected SSR save must publish a fresh node atomically.");
        Check(accepted.Password == "accepted-fixture-password" && !accepted.UdpEnabled && original.Password == Password && original.UdpEnabled,
            "SSR protocol callbacks must target the private draft.");
        Check(accepted.StreamSecurity == "reality" && accepted.PublicKey == original.PublicKey && accepted.EchForceQuery == "half" &&
              JsonNode.DeepEquals(accepted.XrayOptions.Root, original.XrayOptions.Root) &&
              JsonNode.DeepEquals(accepted.SingboxOptions.Tls, original.SingboxOptions.Tls) && accepted.XrayOptions.AdditionalOptions!.ContainsKey("future-group"),
            "Saving SSR must preserve inactive TLS and unsupported-core options without validating them.");
    }

    private static void EditorCoreCorrection()
    {
        var original = Sample();
        original.Core = ECoreType.Xray;
        Global.Settings.Server.Clear();
        Global.Settings.Server.Add(original);
        using var form = new ShadowsocksRForm(original);
        Load(form);
        var core = Find<ComboBox>(form, "CoreComboBox");
        Check(!core.Items.Contains(ECoreType.Xray) && !core.Items.Contains(ECoreType.Singbox) && original.Core == ECoreType.Xray,
            "Imported unsupported SSR core must not become an available core or mutate on open.");
        Save(form);
        Check(form.DialogResult != DialogResult.OK && ReferenceEquals(Global.Settings.Server.Single(), original), "SSR must require correction of an unsupported imported core.");
        core.SelectedItem = ECoreType.Auto;
        Save(form);
        Check(form.DialogResult == DialogResult.OK && form.Server.Core == ECoreType.Auto && original.Core == ECoreType.Xray,
            "SSR core correction must apply only to the accepted clone.");
    }

    private static void CheckSame(ShadowsocksRServer expected, ShadowsocksRServer actual, string? address = null)
    {
        Check(actual.Address == (address ?? expected.Address) && actual.Port == expected.Port && actual.Password == expected.Password &&
              actual.Protocol == expected.Protocol && actual.ProtocolParam == expected.ProtocolParam && actual.EncryptMethod == expected.EncryptMethod &&
              actual.OBFS == expected.OBFS && actual.OBFSParam == expected.OBFSParam && actual.Remarks == expected.Remarks && actual.Group == expected.Group,
            "SSR share round-trip lost connection, protocol, parameter, remark or group fields.");
    }

    private static ShadowsocksRServer Import(string text)
    {
        var nodes = ShareLink.ParseText(text);
        Check(nodes.Count == 1 && nodes[0] is ShadowsocksRServer, "Expected exactly one SSR node from the synthetic link.");
        return (ShadowsocksRServer)nodes[0];
    }

    private static string Padded(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Replace('+', '-').Replace('/', '_');
    private static string Envelope(string text, string scheme = "Netch://") => scheme + ShareLink.URLSafeBase64Encode(text);
    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).First();
    private static void Load(ServerForm form) => typeof(ServerForm).GetMethod("InitializeValues", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
    private static void Save(ServerForm form) => typeof(ServerForm).GetMethod("ControlButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [form, EventArgs.Empty]);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
