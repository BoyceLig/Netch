using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;

namespace Netch.Servers;

/// <summary>Native client scopes for Xray v26.11.9.</summary>
internal static class XrayAdvancedConfig
{
    private static readonly string[] RootFields =
    [
        "transport", "env", "log", "routing", "dns", "policy", "metrics", "stats", "reverse",
        "fakeDns", "observatory", "burstObservatory", "version", "geodata"
    ];

    private static readonly string[] StreamFields =
    [
        "address", "port", "method", "network", "security", "finalmask", "tlsSettings", "realitySettings",
        "rawSettings", "tcpSettings", "xhttpSettings", "splithttpSettings", "kcpSettings", "grpcSettings",
        "wsSettings", "httpupgradeSettings", "hysteriaSettings", "masqueSettings", "xdriveSettings", "sockopt"
    ];

    internal static string GetNetwork(Server server)
    {
        if (server.ConfigType == EConfigType.Hysteria2)
            return "hysteria";
        if (server.ConfigType == EConfigType.MASQUE)
            return "masque";

        return Netch.Utils.CoreCapabilities.NormalizeTransport(server.Network, ECoreType.Xray) switch
        {
            "" or "tcp" or "raw" => "tcp",
            "xhttp" or "splithttp" => "xhttp",
            "kcp" or "mkcp" => "kcp",
            "ws" or "websocket" => "ws",
            "grpc" => "grpc",
            "httpupgrade" => "httpupgrade",
            "xdrive" => "xdrive",
            "h2" or "h3" or "http" => throw Error("HTTP/H2 transport was removed. Select XHTTP with mode stream-one and TLS ALPN h2 or h3."),
            "quic" => throw Error("QUIC transport was removed. Select XHTTP with mode stream-one and TLS ALPN h3; use the Quic group for finalmask.quicParams."),
            _ => throw Error("Unsupported transport. Select RAW/TCP, mKCP, WebSocket, HTTPUpgrade, gRPC, XHTTP or XDRIVE.")
        };
    }

    internal static JsonObject ApplyAndValidate(Server server, JsonObject config)
    {
        try
        {
            // EffectiveOptions is already a deep merge, so all validation and generation below
            // observes exactly the same inherited node values without mutating settings or server.
            var options = Netch.Utils.CoreCapabilities.EffectiveOptions(server, ECoreType.Xray);
            var network = GetNetwork(server);
            NormalizeTransportLegacy(options.Transport, network);
            ValidateScope(options);

            if (config["outbounds"] is not JsonArray { Count: > 0 } outbounds || outbounds[0] is not JsonObject outbound)
                throw Error("Generated outbound wiring is missing or has an invalid type.");
            if (network == "xdrive" && !Text(outbound, "protocol").Equals("vless", StringComparison.OrdinalIgnoreCase))
                throw Error("XDRIVE transport is supported only by a VLESS outbound in Xray v26.11.9.");

            var stream = Object(outbound, "streamSettings");
            var transportKey = network switch
            {
                "tcp" => "tcpSettings",
                "kcp" => "kcpSettings",
                "ws" => "wsSettings",
                "httpupgrade" => "httpupgradeSettings",
                "grpc" => "grpcSettings",
                "xhttp" => "xhttpSettings",
                "xdrive" => "xdriveSettings",
                "hysteria" => "hysteriaSettings",
                "masque" => "masqueSettings",
                _ => throw Error("Unsupported transport scope.")
            };

            if (network == "xhttp")
                FlattenExtra(Object(stream, transportKey));
            Merge(stream, transportKey, options.Transport);
            var security = Text(stream, "security");
            if (options.Tls is { Count: > 0 })
            {
                if (security is "tls" or "reality")
                    Merge(stream, security == "tls" ? "tlsSettings" : "realitySettings", options.Tls);
                else if (server.XrayOptions?.Tls is { Count: > 0 })
                    throw Error("The node's TLS group requires TLS or REALITY stream security.");
            }
            Merge(stream, "sockopt", options.Dial);
            Merge(stream, "finalmask", options.FinalMask);
            if (options.Quic != null)
                Merge(Object(stream, "finalmask"), "quicParams", options.Quic);
            if (server.ConfigType == EConfigType.VLESS && options.Outbound?.ContainsKey("vnext") == true)
            {
                var generated = Object(outbound, "settings");
                foreach (var field in new[] { "address", "port", "id", "flow", "encryption" })
                    generated.Remove(field);
            }
            Merge(outbound, "settings", options.Outbound);
            Merge(outbound, "mux", options.Multiplex);
            CoreProfileOptions.MergeObject(config, options.Root);
            Merge(config, "dns", options.Dns);

            RejectInsecure(config);
            ValidateRoot(config);
            ValidateOutbound(outbound);
            ValidateStream(stream);
            ValidateMux(Object(outbound, "mux"), network);
            if (network == "xdrive") ValidateXdriveOutbound(outbound);
            ValidateDns(config["dns"]);
            if (server.ConfigType == EConfigType.WireGuard)
                ValidateWireGuard(Object(outbound, "settings"));
            return config;
        }
        catch (MessageException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            // Never expose exception text or serialized payloads: either can contain credentials.
            throw Error("Invalid advanced configuration field type or value. Check the selected scope against the Xray v26.11.9 schema.");
        }
    }

    private static void ValidateScope(CoreProfileOptions options)
    {
        if (options.Endpoint is { Count: > 0 })
            throw Error("Endpoint options are for sing-box. Use Outbound for Xray protocol settings.");
        if (options.Root != null)
            ValidateRootFields(options.Root);
        if (options.Tls != null)
            RejectInsecure(options.Tls);
        foreach (var group in new[] { options.Dial, options.Transport, options.Multiplex, options.Dns, options.Quic, options.FinalMask, options.Outbound })
            if (group != null) RejectInsecure(group);
        if (options.AdditionalOptions is { Count: > 0 })
            throw Error("Advanced settings contain an unrecognized option group. Review imported fields for the selected core.");
    }

    private static void NormalizeTransportLegacy(JsonObject? transport, string network)
    {
        if (transport == null) return;
        if (network == "xhttp")
            FlattenExtra(transport);
        if (network == "xdrive" && transport["template"] is JsonValue template && template.TryGetValue<string>(out var templateText))
            transport["template"] = Netch.Models.CoreProfileOptions.ParseObject(templateText, "XDRIVE template");
    }

    private static void RejectInsecure(JsonNode? value)
    {
        if (value is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                if (pair.Key.Equals("allowInsecure", StringComparison.OrdinalIgnoreCase))
                    throw Error("allowInsecure is unsupported. Remove it and use normal certificate verification, a trusted certificate or pinnedPeerCertSha256.");
                RejectInsecure(pair.Value);
            }
        }
        else if (value is JsonArray array)
        {
            foreach (var item in array) RejectInsecure(item);
        }
    }

    private static void FlattenExtra(JsonObject transport)
    {
        if (!transport.TryGetPropertyValue("extra", out var extra)) return;
        if (extra is not JsonObject extraObject)
            throw Error("XHTTP Extra must be a JSON object, not a string, array or null.");
        if (extraObject.ContainsKey("extra"))
            throw Error("Nested XHTTP Extra is unsupported; put options in one object.");
        var direct = (JsonObject)transport.DeepClone();
        direct.Remove("extra");
        transport.Clear();
        CoreProfileOptions.MergeObject(transport, extraObject);
        CoreProfileOptions.MergeObject(transport, direct);
    }

    private static void ValidateRoot(JsonObject config)
    {
        foreach (var key in new[] { "log", "routing", "policy", "metrics", "stats", "reverse", "observatory", "burstObservatory", "version", "geodata", "env" })
            if (config[key] != null && config[key] is not JsonObject)
                throw Error($"Root.{key} must be a JSON object.");
        if (config["reverse"] != null) throw Error("Root.reverse was removed; configure a supported VLESS reverse account instead.");
        if (config["env"] is JsonObject env)
            foreach (var pair in env)
                if (pair.Value is not JsonValue scalar || !scalar.TryGetValue<string>(out _)) throw Error("Root.env values must be strings.");
        if (config["fakeDns"] is { } fakeDns && fakeDns is not (JsonObject or JsonArray))
            throw Error("Root.fakeDns must be an object or an array of pool objects.");
    }

    private static void ValidateRootFields(JsonObject root)
    {
        foreach (var pair in root)
        {
            if (new[] { "inbounds", "outbounds", "endpoint", "endpoints", "inbound", "outbound", "inboundDetour", "outboundDetour", "api", "transport" }
                .Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                throw Error("Root cannot override Netch inbound/outbound/endpoint wiring or API ownership. Use the dedicated advanced groups.");
            if (!RootFields.Contains(pair.Key, StringComparer.Ordinal))
                throw Error("Root contains an unsupported field for Xray v26.11.9.");
        }
        RejectInsecure(root);
    }

    private static void ValidateStream(JsonObject stream)
    {
        EnsureKeys(stream, "Stream", StreamFields);
        var network = Netch.Utils.CoreCapabilities.NormalizeTransport(Text(stream, "method") is { Length: > 0 } method ? method : Text(stream, "network"), ECoreType.Xray);
        stream["network"] = network;
        stream.Remove("method");
        if (stream["rawSettings"] is { } raw)
        {
            stream["tcpSettings"] = raw.DeepClone();
            stream.Remove("rawSettings");
        }
        if (stream["splithttpSettings"] is { } split)
        {
            if (stream["xhttpSettings"] == null) stream["xhttpSettings"] = split.DeepClone();
            stream.Remove("splithttpSettings");
        }
        if (network is "h2" or "h3" or "http" or "quic")
            throw Error("HTTP/H2/H3 and QUIC transports were removed. Select XHTTP with mode stream-one and the appropriate TLS ALPN.");
        if (network is not ("tcp" or "kcp" or "ws" or "httpupgrade" or "grpc" or "xhttp" or "xdrive" or "hysteria" or "masque"))
            throw Error("Unsupported transport in stream settings.");
        var security = Text(stream, "security").ToLowerInvariant();
        if (security is not ("" or "none" or "tls" or "reality"))
            throw Error("Stream security must be none, tls or reality; legacy XTLS was removed.");

        if (security == "reality")
        {
            if (network is not ("tcp" or "xhttp" or "grpc"))
                throw Error("REALITY supports only RAW/TCP, XHTTP and gRPC. Select one of those transports.");
            ValidateReality(Object(stream, "realitySettings"));
        }
        else if (security == "tls")
            ValidateTls(Object(stream, "tlsSettings"));

        if (stream["sockopt"] is JsonObject dial) ValidateDial(dial);
        else if (stream.ContainsKey("sockopt")) throw Error("Stream.sockopt must be an object.");
        if (stream["finalmask"] is JsonObject masks) ValidateMasks(masks);
        else if (stream.ContainsKey("finalmask")) throw Error("Stream.finalmask must be an object.");

        switch (network)
        {
            case "xhttp": ValidateXhttp(Object(stream, "xhttpSettings")); break;
            case "xdrive": ValidateXdrive(stream); break;
            case "hysteria":
                if (security != "tls") throw Error("Hysteria 2 requires TLS stream security.");
                var hy = Object(stream, "hysteriaSettings");
                EnsureKeys(hy, "Hysteria", "version", "auth");
                if (hy.ContainsKey("up") || hy.ContainsKey("down") || hy.ContainsKey("udphop"))
                    throw Error("Hysteria up/down/udphop were removed. Use Quic.brutalUp/brutalDown and FinalMask.udp type udphop instead.");
                Number(hy, "version", 2, 2, false);
                TextIfPresent(hy, "auth");
                break;
            case "kcp":
                var kcp = Object(stream, "kcpSettings");
                EnsureKeys(kcp, "mKCP", "mtu", "tti", "uplinkCapacity", "downlinkCapacity", "cwndMultiplier", "maxSendingWindow");
                foreach (var key in new[] { "congestion", "readBufferSize", "writeBufferSize", "header", "seed" })
                    if (kcp.ContainsKey(key)) throw Error("Legacy mKCP congestion/buffer/header/seed options are no longer applied. Use cwndMultiplier/maxSendingWindow and FinalMask.udp mkcp-legacy instead.");
                foreach (var key in new[] { "mtu", "tti", "uplinkCapacity", "downlinkCapacity", "cwndMultiplier", "maxSendingWindow" }) Number(kcp, key, 0, uint.MaxValue);
                if (kcp.ContainsKey("mtu")) Number(kcp, "mtu", 21, uint.MaxValue, false);
                if (kcp.ContainsKey("tti")) Number(kcp, "tti", 10, 1000, false);
                break;
            case "tcp": ValidateRaw(Object(stream, "tcpSettings")); break;
            case "ws": ValidateObjectSettings(stream, "wsSettings", "path", "host", "headers", "acceptProxyProtocol", "heartbeatPeriod"); break;
            case "httpupgrade":
                ValidateObjectSettings(stream, "httpupgradeSettings", "path", "host", "headers", "acceptProxyProtocol");
                RejectHostHeader(Object(stream, "httpupgradeSettings"), "HTTPUpgrade");
                break;
            case "grpc": ValidateObjectSettings(stream, "grpcSettings", "authority", "serviceName", "multiMode", "idle_timeout", "health_check_timeout", "permit_without_stream", "initial_windows_size", "user_agent"); break;
            case "masque": ValidateObjectSettings(stream, "masqueSettings", "path", "headers"); break;
        }
    }

    private static void ValidateRaw(JsonObject raw)
    {
        EnsureKeys(raw, "RAW", "header", "acceptProxyProtocol");
        Boolean(raw, "acceptProxyProtocol");
        if (!raw.ContainsKey("header")) return;
        var header = Object(raw, "header");
        EnsureKeys(header, "RAW.header", "type", "request", "response");
        Choice(header, "type", "", "none", "http");
        foreach (var direction in new[] { "request", "response" })
        {
            if (!header.ContainsKey(direction)) continue;
            var message = Object(header, direction);
            EnsureKeys(message, "RAW.header." + direction, direction == "request" ? ["version", "method", "path", "headers"] : ["version", "status", "reason", "headers"]);
            foreach (var key in new[] { "version", "method", "status", "reason" }) TextIfPresent(message, key);
            Strings(message, "path");
            if (message["headers"] is JsonObject headers)
                foreach (var pair in headers)
                    if (pair.Value is JsonArray values && values.All(value => value is JsonValue scalar && scalar.TryGetValue<string>(out _)) ||
                        pair.Value is JsonValue text && text.TryGetValue<string>(out _)) { }
                    else throw Error("RAW HTTP header values must be strings or string arrays.");
            else if (message.ContainsKey("headers")) throw Error("RAW HTTP headers must be an object.");
        }
    }

    private static void ValidateObjectSettings(JsonObject parent, string key, params string[] fields)
    {
        if (parent[key] is not JsonObject value) throw Error($"Stream.{key} must be an object.");
        EnsureKeys(value, $"Stream.{key}", fields);
        foreach (var field in fields)
        {
            if (!value.ContainsKey(field)) continue;
            if (field == "headers")
            {
                ValidateHeaders(value, "Stream." + key);
                continue;
            }
            if (field is "acceptProxyProtocol" or "multiMode" or "permit_without_stream") Boolean(value, field);
            else if (field == "heartbeatPeriod") Number(value, field, 0, uint.MaxValue);
            else if (field is "idle_timeout" or "health_check_timeout" or "initial_windows_size") Number(value, field, 0, int.MaxValue);
            else TextIfPresent(value, field);
        }
    }

    private static void ValidateTls(JsonObject tls)
    {
        EnsureKeys(tls, "TLS", "certificates", "serverName", "alpn", "enableSessionResumption", "disableSystemRoot", "minVersion", "maxVersion", "cipherSuites", "fingerprint", "rejectUnknownSni", "curvePreferences", "masterKeyLog", "pinnedPeerCertSha256", "verifyPeerCertByName", "echServerKeys", "echConfigList", "echSockopt", "useSystemCA", "allowInsecure", "echForceQuery", "pinnedPeerCertificateChainSha256", "pinnedPeerCertificatePublicKeySha256");
        if (tls.ContainsKey("allowInsecure")) throw Error("TLS.allowInsecure is no longer supported by Xray. Configure certificate verification or a trusted certificate pin.");
        if (tls.ContainsKey("echForceQuery")) throw Error("Tls.echForceQuery was removed. Use echConfigList or echSockopt.");
        if (tls.ContainsKey("pinnedPeerCertificateChainSha256") || tls.ContainsKey("pinnedPeerCertificatePublicKeySha256"))
            throw Error("Legacy TLS pin fields were removed. Use pinnedPeerCertSha256 containing comma-separated SHA-256 certificate hashes.");
        foreach (var key in new[] { "serverName", "minVersion", "maxVersion", "cipherSuites", "fingerprint", "masterKeyLog", "pinnedPeerCertSha256", "verifyPeerCertByName", "echServerKeys", "echConfigList" }) TextIfPresent(tls, key);
        Choice(tls, "minVersion", "", "1.0", "1.1", "1.2", "1.3");
        Choice(tls, "maxVersion", "", "1.0", "1.1", "1.2", "1.3");
        if (Text(tls, "minVersion").Length > 0 && Text(tls, "maxVersion").Length > 0 &&
            string.CompareOrdinal(Text(tls, "minVersion"), Text(tls, "maxVersion")) > 0)
            throw Error("TLS minVersion must not exceed maxVersion.");
        Strings(tls, "alpn");
        var curves = Strings(tls, "curvePreferences");
        if (curves.Any(curve => !new[] { "curvep256", "curvep384", "curvep521", "x25519", "x25519mlkem768", "secp256r1mlkem768", "secp384r1mlkem1024" }.Contains(curve.ToLowerInvariant())))
            throw Error("TLS.curvePreferences contains a curve that Xray would ignore. Use CurveP256/384/521, X25519 or the supported ML-KEM curve names.");
        foreach (var key in new[] { "enableSessionResumption", "disableSystemRoot", "rejectUnknownSni", "useSystemCA" }) Boolean(tls, key);
        ValidatePins(Text(tls, "pinnedPeerCertSha256"));
        if (tls["echSockopt"] is JsonObject sockopt) ValidateDial(sockopt);
        else if (tls.ContainsKey("echSockopt")) throw Error("TLS.echSockopt must be an object.");
        ValidateCertificates(tls["certificates"]);
    }

    private static void ValidateReality(JsonObject reality)
    {
        EnsureKeys(reality, "REALITY", "masterKeyLog", "show", "fingerprint", "serverName", "password", "publicKey", "shortId", "mldsa65Verify", "spiderX");
        TextIfPresent(reality, "masterKeyLog");
        TextIfPresent(reality, "fingerprint");
        TextIfPresent(reality, "serverName");
        TextIfPresent(reality, "password");
        TextIfPresent(reality, "publicKey");
        TextIfPresent(reality, "shortId");
        TextIfPresent(reality, "mldsa65Verify");
        TextIfPresent(reality, "spiderX");
        Boolean(reality, "show");
        if (string.IsNullOrWhiteSpace(Text(reality, "fingerprint"))) throw Error("REALITY requires a client fingerprint.");
        var key = Text(reality, "password");
        if (key.Length == 0) key = Text(reality, "publicKey");
        if (!TryBase64Url(key, 32)) throw Error("REALITY password/publicKey must be a 32-byte unpadded base64url key.");
        var shortId = Text(reality, "shortId");
        if (shortId.Length > 16 || shortId.Length % 2 != 0 || !shortId.All(Uri.IsHexDigit))
            throw Error("REALITY shortId must contain an even number of hexadecimal characters, at most 16.");
        var spiderX = Text(reality, "spiderX");
        if (spiderX.Length > 0 && !spiderX.StartsWith('/')) throw Error("REALITY spiderX must be an absolute path beginning with '/'.");
        var mldsa = Text(reality, "mldsa65Verify");
        if (mldsa.Length > 0 && !TryBase64Url(mldsa, 1952)) throw Error("REALITY mldsa65Verify must be a 1952-byte unpadded base64url value.");
    }

    private static void ValidateCertificates(JsonNode? certificates)
    {
        if (certificates == null) return;
        if (certificates is not JsonArray array) throw Error("TLS.certificates must be an array.");
        foreach (var item in array)
        {
            if (item is not JsonObject cert) throw Error("TLS certificate entries must be objects.");
            EnsureKeys(cert, "TLS certificate", "certificateFile", "certificate", "keyFile", "key", "usage", "ocspStapling", "oneTimeLoading", "buildChain");
            TextIfPresent(cert, "certificateFile"); TextIfPresent(cert, "keyFile"); TextIfPresent(cert, "usage");
            Strings(cert, "certificate"); Strings(cert, "key");
            Choice(cert, "usage", "", "encipherment", "verify", "issue");
            Number(cert, "ocspStapling", 0, long.MaxValue);
            Boolean(cert, "oneTimeLoading"); Boolean(cert, "buildChain");
        }
    }

    private static void ValidatePins(string value)
    {
        foreach (var pin in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var hex = pin.Replace(":", "", StringComparison.Ordinal);
            if (hex.Length != 64 || !hex.All(Uri.IsHexDigit))
                throw Error("TLS.pinnedPeerCertSha256 must contain SHA-256 certificate hashes (64 hexadecimal digits; colons are allowed).");
        }
    }

    private static void ValidateDial(JsonObject dial)
    {
        EnsureKeys(dial, "Dial", "mark", "tcpFastOpen", "tproxy", "acceptProxyProtocol", "domainStrategy", "dialerProxy", "tcpKeepAliveInterval", "tcpKeepAliveIdle", "tcpCongestion", "tcpWindowClamp", "tcpMaxSeg", "penetrate", "tcpUserTimeout", "v6only", "interface", "tcpMptcp", "customSockopt", "addressPortStrategy", "happyEyeballs", "trustedXForwardedFor");
        Number(dial, "mark", int.MinValue, int.MaxValue);
        if (dial["tcpFastOpen"] is { } tfo && !(tfo is JsonValue v && (v.TryGetValue<bool>(out _) || v.TryGetValue<int>(out _)))) throw Error("Dial.tcpFastOpen must be a boolean or integer.");
        foreach (var key in new[] { "tproxy", "domainStrategy", "dialerProxy", "tcpCongestion", "interface" }) TextIfPresent(dial, key);
        Choice(dial, "tproxy", "", "off", "redirect", "tproxy");
        Choice(dial, "domainStrategy", "", "AsIs", "UseIP", "UseIPv4", "UseIPv6", "UseIPv4v6", "UseIPv6v4", "ForceIP", "ForceIPv4", "ForceIPv6", "ForceIPv4v6", "ForceIPv6v4");
        Choice(dial, "addressPortStrategy", "", "none", "srvportonly", "srvaddressonly", "srvportandaddress", "txtportonly", "txtaddressonly", "txtportandaddress");
        foreach (var key in new[] { "acceptProxyProtocol", "penetrate", "v6only", "tcpMptcp" }) Boolean(dial, key);
        foreach (var key in new[] { "tcpKeepAliveInterval", "tcpKeepAliveIdle", "tcpWindowClamp", "tcpMaxSeg", "tcpUserTimeout" }) Number(dial, key, int.MinValue, int.MaxValue);
        if (dial.ContainsKey("tcpKeepAliveInterval") && dial.ContainsKey("tcpKeepAliveIdle") &&
            Integer(dial, "tcpKeepAliveInterval") * Integer(dial, "tcpKeepAliveIdle") < 0)
            throw Error("Dial TCP keepalive idle/interval cannot have opposite signs.");
        if (OperatingSystem.IsWindows())
        {
            foreach (var key in new[] { "mark", "tcpWindowClamp", "tcpMaxSeg", "tcpUserTimeout" })
                if (dial.ContainsKey(key) && Integer(dial, key) != 0) throw Error($"Dial.{key} is not applied by Xray on Windows.");
            if (Text(dial, "tcpCongestion").Length > 0 || Text(dial, "tproxy") is not ("" or "off") || Bool(dial, "penetrate"))
                throw Error("Dial tcpCongestion/tproxy/penetrate are not applied by Xray on Windows.");
        }
        Strings(dial, "trustedXForwardedFor");
        if (dial["customSockopt"] is JsonArray custom)
            foreach (var item in custom)
            {
                if (item is not JsonObject option) throw Error("Dial.customSockopt entries must be objects.");
                EnsureKeys(option, "Dial.customSockopt", "system", "network", "level", "opt", "value", "type");
                foreach (var key in new[] { "system", "network", "level", "opt", "value", "type" }) TextIfPresent(option, key);
                if (OperatingSystem.IsWindows() && Text(option, "system") is "" or "windows" && Text(option, "type") != "int")
                    throw Error("Dial.customSockopt on Windows requires type int; string socket options are unsupported.");
            }
        else if (dial.ContainsKey("customSockopt")) throw Error("Dial.customSockopt must be an array.");
        if (dial["happyEyeballs"] is JsonObject happy)
        {
            EnsureKeys(happy, "Dial.happyEyeballs", "prioritizeIPv6", "tryDelayMs", "interleave", "maxConcurrentTry");
            Boolean(happy, "prioritizeIPv6");
            foreach (var key in new[] { "tryDelayMs", "interleave", "maxConcurrentTry" }) Number(happy, key, 0, uint.MaxValue);
        }
        else if (dial.ContainsKey("happyEyeballs")) throw Error("Dial.happyEyeballs must be an object.");
    }

    private static void ValidateMux(JsonObject mux, string network)
    {
        EnsureKeys(mux, "Multiplex", "enabled", "concurrency", "xudpConcurrency", "xudpProxyUDP443");
        Boolean(mux, "enabled"); Number(mux, "concurrency", short.MinValue, short.MaxValue); Number(mux, "xudpConcurrency", short.MinValue, short.MaxValue);
        Choice(mux, "xudpProxyUDP443", "", "reject", "allow", "skip");
        if (Bool(mux, "enabled") && network is "xhttp" or "hysteria" or "masque")
            throw Error("This transport uses its own multiplexing. Disable Multiplex.enabled and use Transport.xmux where supported.");
    }

    private static void ValidateXdriveOutbound(JsonObject outbound)
    {
        if (Text(outbound, "protocol") != "vless")
            throw Error("XDRIVE requires VLESS.");
        var settings = Object(outbound, "settings");
        var account = settings;
        if (!settings.ContainsKey("address"))
        {
            if (settings["vnext"] is not JsonArray { Count: 1 } vnext || vnext[0] is not JsonObject peer ||
                peer["users"] is not JsonArray { Count: 1 } users || users[0] is not JsonObject user)
                throw Error("XDRIVE requires exactly one VLESS peer and account.");
            account = user;
        }
        var encryption = Text(account, "encryption");
        if (string.IsNullOrWhiteSpace(encryption) || encryption == "none")
            throw Error("XDRIVE requires non-none VLESS encryption. Generate a matching value with xray vlessenc.");
        if (Text(account, "flow").Length != 0)
            throw Error("XDRIVE does not support VLESS flow. Clear the Flow field.");
        Number(account, "testpre", 0, 0, false);
        var mux = Object(outbound, "mux");
        if (!Bool(mux, "enabled") || mux.ContainsKey("concurrency") && Integer(mux, "concurrency") < 0 ||
            mux.ContainsKey("xudpConcurrency") && Integer(mux, "xudpConcurrency") < 0 || Text(mux, "xudpProxyUDP443") == "skip")
            throw Error("XDRIVE requires Multiplex.enabled=true, nonnegative concurrency/xudpConcurrency and xudpProxyUDP443 reject or allow.");
    }

    private static void ValidateXhttp(JsonObject http)
    {
        FlattenExtra(http);
        EnsureKeys(http, "XHTTP", "host", "path", "mode", "headers", "xPaddingBytes", "noGRPCHeader", "noSSEHeader", "scMaxEachPostBytes", "scMinPostsIntervalMs", "scMaxBufferedPosts", "scStreamUpServerSecs", "xmux", "downloadSettings", "xPaddingObfsMode", "xPaddingKey", "xPaddingHeader", "xPaddingPlacement", "xPaddingMethod", "uplinkHTTPMethod", "sessionIDPlacement", "sessionIDKey", "seqPlacement", "seqKey", "uplinkDataPlacement", "uplinkDataKey", "uplinkChunkSize", "serverMaxHeaderBytes", "sessionIDTable", "sessionIDLength", "h2Params");
        foreach (var key in new[] { "host", "path", "mode", "xPaddingKey", "xPaddingHeader", "xPaddingPlacement", "xPaddingMethod", "uplinkHTTPMethod", "sessionIDPlacement", "sessionIDKey", "seqPlacement", "seqKey", "uplinkDataPlacement", "uplinkDataKey", "sessionIDTable" }) TextIfPresent(http, key);
        if (http.ContainsKey("h2Params"))
            throw Error("XHTTP.h2Params is applied only by the Xray server listener, not a client outbound; remove it from this profile.");
        Choice(http, "mode", "", "auto", "packet-up", "stream-up", "stream-one");
        ValidateHeaders(http, "XHTTP");
        RejectHostHeader(http, "XHTTP");
        Choice(http, "xPaddingPlacement", "", "cookie", "header", "query", "queryInHeader");
        Choice(http, "xPaddingMethod", "", "repeat-x", "tokenish");
        Choice(http, "sessionIDPlacement", "", "path", "cookie", "header", "query");
        Choice(http, "seqPlacement", "", "path", "cookie", "header", "query");
        Choice(http, "uplinkDataPlacement", "", "auto", "body", "header", "cookie");
        foreach (var key in new[] { "noGRPCHeader", "noSSEHeader", "xPaddingObfsMode" }) Boolean(http, key);
        foreach (var key in new[] { "xPaddingBytes", "scMaxEachPostBytes", "scMinPostsIntervalMs", "scStreamUpServerSecs", "uplinkChunkSize", "sessionIDLength" }) if (http.ContainsKey(key)) Range(http[key]!, $"XHTTP.{key}");
        if (http["xPaddingBytes"] is { } padding && Range(padding, "XHTTP.xPaddingBytes") is var paddingRange &&
            paddingRange != (0, 0) && paddingRange.Min <= 0)
            throw Error("XHTTP.xPaddingBytes must be zero (core default) or a positive range; padding cannot be disabled.");
        Number(http, "scMaxBufferedPosts", 0, long.MaxValue); Number(http, "serverMaxHeaderBytes", 0, int.MaxValue);
        var mode = Text(http, "mode");
        if (mode != "packet-up" && (Text(http, "uplinkDataPlacement") is "cookie" or "header" || Text(http, "uplinkHTTPMethod").Equals("GET", StringComparison.OrdinalIgnoreCase)))
            throw Error("XHTTP header/cookie uplink data and GET uplink requests require mode packet-up.");
        if (mode == "stream-one" && http.ContainsKey("downloadSettings")) throw Error("XHTTP stream-one cannot use downloadSettings. Select another mode or remove downloadSettings.");
        if (http["downloadSettings"] is JsonObject download) ValidateStream(download);
        else if (http.ContainsKey("downloadSettings")) throw Error("XHTTP.downloadSettings must be a stream object.");
        ValidateXmux(http);
    }

    private static void ValidateXmux(JsonObject transport)
    {
        if (transport["xmux"] is not JsonObject xmux)
        {
            if (transport.ContainsKey("xmux")) throw Error("Transport.xmux must be an object.");
            return;
        }
        EnsureKeys(xmux, "Transport.xmux", "maxConcurrency", "maxConnections", "cMaxReuseTimes", "hMaxRequestTimes", "hMaxReusableSecs", "hKeepAlivePeriod");
        foreach (var key in new[] { "maxConcurrency", "maxConnections", "cMaxReuseTimes", "hMaxRequestTimes", "hMaxReusableSecs" }) if (xmux.ContainsKey(key)) Range(xmux[key]!, $"Transport.xmux.{key}");
        Number(xmux, "hKeepAlivePeriod", 0, long.MaxValue);
        if (xmux["maxConcurrency"] != null && xmux["maxConnections"] != null && Range(xmux["maxConcurrency"]!, "xmux.maxConcurrency").Max > 0 && Range(xmux["maxConnections"]!, "xmux.maxConnections").Max > 0)
            throw Error("Transport.xmux cannot set positive maxConcurrency and maxConnections together.");
    }

    private static void ValidateHeaders(JsonObject transport, string label)
    {
        if (transport["headers"] is not JsonObject headers)
        {
            if (transport.ContainsKey("headers")) throw Error($"{label} headers must be an object.");
            return;
        }
        foreach (var entry in headers)
            if (entry.Value is not JsonValue value || !value.TryGetValue<string>(out _)) throw Error($"{label} header values must be strings.");
    }

    private static void RejectHostHeader(JsonObject transport, string label)
    {
        if (transport["headers"] is JsonObject headers && headers.Any(pair => pair.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)))
            throw Error($"{label}.headers cannot contain Host; use the independent host field.");
    }

    private static void ValidateXdrive(JsonObject stream)
    {
        var drive = Object(stream, "xdriveSettings");
        EnsureKeys(drive, "XDRIVE", "remoteFolder", "service", "secrets", "segmentBytes", "flushIntervalMs", "pollIntervalMs", "maxPollIntervalMs", "sessionTtlSeconds", "concurrency", "eagerWindowMs", "holeTimeoutMs", "template", "xmux", "s3");
        var service = Text(drive, "service");
        if (service.Equals("Google Drive", StringComparison.OrdinalIgnoreCase)) drive["service"] = service = "google-drive";
        if (service is not ("local" or "google-drive" or "template" or "s3")) throw Error("XDRIVE Transport.service must be local, google-drive, template or s3.");
        var folder = Text(drive, "remoteFolder");
        if (service is "local" or "google-drive" && string.IsNullOrWhiteSpace(folder)) throw Error($"XDRIVE {service} requires a nonempty remoteFolder.");
        var secrets = Strings(drive, "secrets");
        if (service == "google-drive" && (secrets.Count != 3 || secrets.Any(string.IsNullOrWhiteSpace))) throw Error("XDRIVE google-drive requires exactly three secrets: ClientID, ClientSecret, RefreshToken.");
        if (service == "template") ValidateTemplate(drive);
        if (service == "s3") ValidateS3(drive, secrets);
        foreach (var key in new[] { "segmentBytes", "flushIntervalMs", "pollIntervalMs", "maxPollIntervalMs", "sessionTtlSeconds", "concurrency", "eagerWindowMs", "holeTimeoutMs" }) Number(drive, key, 0, uint.MaxValue);
        ValidateXmux(drive);
        var security = Text(stream, "security");
        var alpn = stream["tlsSettings"] is JsonObject tls ? Strings(tls, "alpn") : [];
        if (alpn.Contains("h3", StringComparer.OrdinalIgnoreCase))
        {
            if (security != "tls" || alpn.Count != 1) throw Error("XDRIVE HTTP/3 requires TLS with ALPN exactly [\"h3\"].");
            if (stream["finalmask"] is JsonObject masks && masks["quicParams"] is JsonObject quic && Text(quic, "congestion").ToLowerInvariant() is "brutal" or "force-brutal")
                throw Error("XDRIVE HTTP/3 supports bbr or reno congestion; brutal is for Hysteria servers.");
            if (service == "google-drive" && stream["finalmask"] is JsonObject finalmask && finalmask["udp"] is JsonArray udp && udp.OfType<JsonObject>().Any(m => !Text(m, "type").Equals("noise", StringComparison.OrdinalIgnoreCase)))
                throw Error("XDRIVE google-drive over HTTP/3 supports only the noise UDP mask.");
        }
    }

    private static void ValidateTemplate(JsonObject drive)
    {
        if (drive["template"] is not JsonObject template)
            throw Error("XDRIVE template service requires a template object. A legacy JSON string can be migrated only if it contains an object.");
        EnsureKeys(template, "XDRIVE template", "flatten", "concurrency", "auth", "put", "get", "delete", "list", "retry");
        Boolean(template, "flatten"); Number(template, "concurrency", 0, int.MaxValue);
        if (template["auth"] is JsonObject auth) { EnsureKeys(auth, "XDRIVE template.auth", "type", "header", "username", "password", "tokenUrl", "form", "tokenPath", "expiryPath"); TextIfPresent(auth, "type"); TextIfPresent(auth, "username"); TextIfPresent(auth, "password"); TextIfPresent(auth, "tokenUrl"); TextIfPresent(auth, "tokenPath"); TextIfPresent(auth, "expiryPath"); StringMap(auth, "header"); StringMap(auth, "form"); }
        else if (template.ContainsKey("auth")) throw Error("XDRIVE template.auth must be an object.");
        foreach (var op in new[] { "put", "get", "list", "delete" })
        {
            if (template[op] is not JsonObject operation) throw Error("XDRIVE template requires put/get/list/delete operation objects.");
            EnsureKeys(operation, $"XDRIVE template.{op}", "method", "url", "headers", "body", "namesRegex", "hrefPath", "hrefMethod");
            TextIfPresent(operation, "method"); TextIfPresent(operation, "url"); TextIfPresent(operation, "body"); TextIfPresent(operation, "namesRegex"); TextIfPresent(operation, "hrefPath"); TextIfPresent(operation, "hrefMethod"); StringMap(operation, "headers");
            if (string.IsNullOrWhiteSpace(Text(operation, "url"))) throw Error($"XDRIVE template.{op}.url is required.");
        }
        if (string.IsNullOrWhiteSpace(Text((JsonObject)template["list"]!, "namesRegex"))) throw Error("XDRIVE template.list requires namesRegex with a capture group.");
        if (template["retry"] is JsonObject retry) { EnsureKeys(retry, "XDRIVE template.retry", "status", "rateReason"); IntArray(retry, "status"); TextIfPresent(retry, "rateReason"); }
        else if (template.ContainsKey("retry")) throw Error("XDRIVE template.retry must be an object.");
    }

    private static void ValidateS3(JsonObject drive, List<string> secrets)
    {
        if (drive["s3"] is not JsonObject s3) throw Error("XDRIVE s3 requires an s3 object.");
        EnsureKeys(s3, "XDRIVE.s3", "endpoint", "region", "bucket", "pathStyle");
        var endpoint = Text(s3, "endpoint");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Host.Length == 0 || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 || url.IsFile)
            throw Error("XDRIVE S3 endpoint must be an HTTP(S) URL without credentials, query or fragment.");
        var bucket = Text(s3, "bucket");
        if (!ValidS3Name(bucket) || bucket.Contains('/')) throw Error("XDRIVE S3 requires a bucket name without path separators.");
        if (!ValidS3Name(Text(drive, "remoteFolder").TrimEnd('/'))) throw Error("XDRIVE S3 remoteFolder must be a nonempty relative prefix without empty, dot or parent components.");
        if (secrets.Count is < 2 or > 3 || secrets.Take(2).Any(string.IsNullOrWhiteSpace)) throw Error("XDRIVE S3 requires AccessKeyID, SecretAccessKey and optionally SessionToken in secrets.");
        if (secrets.Any(s => s.Any(char.IsControl)) || secrets[0].IndexOfAny(['/', ' ', ',', '\t']) >= 0) throw Error("XDRIVE S3 secrets contain invalid characters.");
        TextIfPresent(s3, "region");
        if (Text(s3, "region").Any(c => char.IsControl(c) || "/, \t".Contains(c))) throw Error("XDRIVE S3 signing region contains invalid characters.");
        Boolean(s3, "pathStyle");
        if (s3.ContainsKey("pathStyle") && !Bool(s3, "pathStyle") && (IPAddress.TryParse(url.Host, out _) || bucket.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.'))))
            throw Error("XDRIVE S3 virtual-hosted addressing requires a DNS endpoint and a DNS-compatible bucket name.");
    }

    private static bool ValidS3Name(string name) => name.Length > 0 && !name.Any(char.IsControl) && !name.Contains('\\') && name.Split('/').All(p => p.Length > 0 && p is not ("." or ".."));

    private static void ValidateMasks(JsonObject finalmask)
    {
        EnsureKeys(finalmask, "FinalMask", "tcp", "udp", "quicParams");
        foreach (var kind in new[] { "tcp", "udp" })
        {
            if (finalmask[kind] == null) continue;
            if (finalmask[kind] is not JsonArray masks) throw Error($"FinalMask.{kind} must be an array of mask objects.");
            foreach (var item in masks)
            {
                if (item is not JsonObject mask) throw Error("Each FinalMask entry must be an object with a type and optional settings object.");
                EnsureKeys(mask, "FinalMask entry", "type", "settings");
                var type = Text(mask, "type").ToLowerInvariant();
                var allowed = kind == "tcp" ? new[] { "filter", "header-custom", "fragment", "sudoku", "xmc" } : new[] { "filter", "header-custom", "mkcp-legacy", "noise", "salamander", "sudoku", "xdns", "xicmp", "realm", "udphop" };
                if (!allowed.Contains(type)) throw Error("Unsupported FinalMask type for the selected tcp/udp array. Use Xray v26.11.9 mask names.");
                ValidateMaskSettings(type, Object(mask, "settings"), kind);
            }
        }
        if (finalmask["quicParams"] is JsonObject quic) ValidateQuic(quic);
        else if (finalmask.ContainsKey("quicParams")) throw Error("FinalMask.quicParams must be an object.");
    }

    private static void ValidateMaskSettings(string type, JsonObject settings, string kind)
    {
        switch (type)
        {
            case "filter": EnsureKeys(settings, "FinalMask.filter", "blockedSourceIPs", "allowedSourceIPs"); Strings(settings, "blockedSourceIPs"); Strings(settings, "allowedSourceIPs"); break;
            case "fragment": EnsureKeys(settings, "FinalMask.fragment", "packets", "length", "delay", "lengths", "delays", "maxSplit"); TextIfPresent(settings, "packets"); foreach (var key in new[] { "length", "delay", "maxSplit" }) if (settings.ContainsKey(key)) Range(settings[key]!, $"FinalMask.fragment.{key}"); ValidateRanges(settings, "lengths"); ValidateRanges(settings, "delays"); break;
            case "salamander": EnsureKeys(settings, "FinalMask.salamander", "password", "packetSize"); TextIfPresent(settings, "password"); if (settings.ContainsKey("packetSize")) { var range = Range(settings["packetSize"]!, "salamander packetSize"); if (range.Min <= 0 || range.Max > 2048) throw Error("Gecko salamander.packetSize must be a positive range at most 2048."); } break;
            case "mkcp-legacy": EnsureKeys(settings, "FinalMask.mkcp-legacy", "header", "value"); Choice(settings, "header", "", "dns", "dtls", "srtp", "utp", "wechat", "wireguard"); TextIfPresent(settings, "value"); break;
            case "realm": ValidateRealm(settings); break;
            case "udphop": EnsureKeys(settings, "FinalMask.udphop", "mode", "interval", "remoteIPs", "remotePorts"); TextIfPresent(settings, "mode"); if (Text(settings, "mode").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(m => m.ToLowerInvariant() is not ("intervallocal" or "intervalremote" or "perconnremote"))) throw Error("udphop.mode must contain intervalLocal, intervalRemote and/or perConnRemote."); if (settings.ContainsKey("interval") && Range(settings["interval"]!, "udphop interval").Min < 5) throw Error("udphop interval must be at least five seconds."); Strings(settings, "remoteIPs"); if (settings.ContainsKey("remotePorts")) PortList(settings["remotePorts"]!); break;
            case "sudoku": EnsureKeys(settings, "FinalMask.sudoku", "password", "ascii", "customTable", "custom_table", "customTables", "custom_tables", "paddingMin", "padding_min", "paddingMax", "padding_max"); foreach (var key in new[] { "password", "ascii", "customTable", "custom_table" }) TextIfPresent(settings, key); Strings(settings, "customTables"); Strings(settings, "custom_tables"); foreach (var key in new[] { "paddingMin", "padding_min", "paddingMax", "padding_max" }) Number(settings, key, 0, uint.MaxValue); break;
            case "xicmp": EnsureKeys(settings, "FinalMask.xicmp", "dgram", "ips"); Boolean(settings, "dgram"); Strings(settings, "ips"); break;
            case "xdns": EnsureKeys(settings, "FinalMask.xdns", "domains", "resolvers", "extraPoll"); Number(settings, "extraPoll", 0, 3, false); ValidateXdnsArrays(settings); break;
            case "noise": EnsureKeys(settings, "FinalMask.noise", "reset", "noise", "script"); if (settings.ContainsKey("reset")) Range(settings["reset"]!, "noise.reset"); TextIfPresent(settings, "script"); if (settings["noise"] is JsonArray noise) foreach (var item in noise) { if (item is not JsonObject n) throw Error("noise entries must be objects."); EnsureKeys(n, "noise entry", "rand", "randRange", "type", "packet", "delay"); if (n.ContainsKey("rand")) Range(n["rand"]!, "noise.rand"); if (n.ContainsKey("randRange")) Range(n["randRange"]!, "noise.randRange"); TextIfPresent(n, "type"); if (n.ContainsKey("delay")) Range(n["delay"]!, "noise.delay"); } else if (settings.ContainsKey("noise")) throw Error("noise.noise must be an array."); break;
            case "header-custom": ValidateHeaderCustom(settings, kind); break;
            case "xmc": EnsureKeys(settings, "FinalMask.xmc", "hostname", "profiles", "password"); TextIfPresent(settings, "hostname"); TextIfPresent(settings, "password"); if (settings["profiles"] is not JsonArray profiles) throw Error("XMC profiles must be an array."); foreach (var item in profiles) { if (item is not JsonObject p) throw Error("XMC profiles must be objects."); EnsureKeys(p, "XMC profile", "username", "uuid", "texturesValue", "texturesSignature"); foreach (var key in new[] { "username", "uuid", "texturesValue", "texturesSignature" }) TextIfPresent(p, key); } break;
        }
    }

    private static void ValidateRealm(JsonObject settings)
    {
        EnsureKeys(settings, "FinalMask.realm", "url", "stunServers", "tlsConfig", "ipMode", "portMapping");
        var url = Text(settings, "url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var realm) || realm.Scheme is not ("realm" or "realm+http") || realm.Host.Length == 0 || realm.UserInfo.Length == 0 || realm.AbsolutePath.Trim('/').Length == 0) throw Error("Realm requires a realm://token@host/id or realm+http://token@host/id URL.");
        var stun = Strings(settings, "stunServers");
        if (stun.Count == 0 || stun.Any(s => !Uri.TryCreate("udp://" + s, UriKind.Absolute, out _))) throw Error("Realm requires settings.stunServers host:port values.");
        TextIfPresent(settings, "ipMode");
        if (settings["tlsConfig"] is JsonObject tls) ValidateTls(tls);
        else if (settings.ContainsKey("tlsConfig")) throw Error("Realm tlsConfig must be an object.");
        if (settings["portMapping"] is not null && settings["portMapping"] is not JsonObject) throw Error("Realm portMapping must be an object.");
    }

    private static void ValidateHeaderCustom(JsonObject settings, string kind)
    {
        if (kind == "tcp") EnsureKeys(settings, "FinalMask.header-custom", "clients", "servers", "errors");
        else EnsureKeys(settings, "FinalMask.header-custom", "mode", "client", "server");
        if (settings.ContainsKey("mode")) Choice(settings, "mode", "", "prefix", "standalone");
        foreach (var key in kind == "tcp" ? new[] { "clients", "servers", "errors" } : new[] { "client", "server" })
            if (settings[key] is not JsonArray) throw Error($"FinalMask.header-custom.{key} must be an array.");
    }

    private static void ValidateXdnsArrays(JsonObject settings)
    {
        if (settings["domains"] is not JsonArray domains || settings["resolvers"] is not JsonArray resolvers) throw Error("XDNS domains and resolvers must be arrays.");
        foreach (var d in domains) { if (d is not JsonObject o) throw Error("XDNS domain entries must be objects."); EnsureKeys(o, "XDNS domain", "names", "lenLimit", "labelLimit", "types", "edns0"); Strings(o, "names"); foreach (var key in new[] { "lenLimit", "labelLimit", "edns0" }) Number(o, key, 0, int.MaxValue); IntArray(o, "types"); }
        foreach (var r in resolvers) { if (r is not JsonObject o) throw Error("XDNS resolver entries must be objects."); EnsureKeys(o, "XDNS resolver", "addrs", "worker", "tlsConfig", "quicConfig"); Strings(o, "addrs"); Number(o, "worker", 0, int.MaxValue); if (o["tlsConfig"] is JsonObject tls) ValidateTls(tls); if (o["quicConfig"] is JsonObject quic) ValidateQuic(quic); }
    }

    private static void ValidateQuic(JsonObject quic)
    {
        EnsureKeys(quic, "Quic", "congestion", "debug", "bbrProfile", "brutalUp", "brutalDown", "brutalDisableLossCompensation", "initStreamReceiveWindow", "maxStreamReceiveWindow", "initConnectionReceiveWindow", "maxConnectionReceiveWindow", "maxIdleTimeout", "keepAlivePeriod", "disablePathMTUDiscovery", "disableChromeParrot", "disableGSO", "maxIncomingStreams", "disableStatelessReset");
        Choice(quic, "congestion", "", "brutal", "force-brutal", "bbr", "reno"); Choice(quic, "bbrProfile", "", "conservative", "standard", "aggressive");
        foreach (var key in new[] { "initStreamReceiveWindow", "maxStreamReceiveWindow", "initConnectionReceiveWindow", "maxConnectionReceiveWindow" }) Number(quic, key, 16384, long.MaxValue);
        Number(quic, "maxIdleTimeout", 4, 120); Number(quic, "keepAlivePeriod", 2, 60); Number(quic, "maxIncomingStreams", 8, long.MaxValue);
        foreach (var key in new[] { "debug", "brutalDisableLossCompensation", "disablePathMTUDiscovery", "disableChromeParrot", "disableGSO", "disableStatelessReset" }) Boolean(quic, key);
        foreach (var key in new[] { "brutalUp", "brutalDown" }) ValidateBandwidth(quic, key);
        if (Text(quic, "congestion").Equals("force-brutal", StringComparison.OrdinalIgnoreCase) && (Text(quic, "brutalUp") is "" or "0")) throw Error("Quic force-brutal requires a positive brutalUp bandwidth.");
    }

    private static void ValidateBandwidth(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return;
        var bandwidth = Text(obj, key).Trim().ToLowerInvariant();
        if (bandwidth == "0") return;
        var digits = new string(bandwidth.TakeWhile(c => char.IsAsciiDigit(c) || c == '.').ToArray());
        if (!double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) || !double.IsFinite(amount) || amount < 0) throw Error("Quic brutal bandwidth must be a nonnegative bandwidth string, for example 10mbps or 0.");
        var unit = bandwidth[digits.Length..].Trim();
        var factor = unit switch { "" or "b" or "bps" => 1d, "k" or "kb" or "kbps" => 1024d, "m" or "mb" or "mbps" => 1048576d, "g" or "gb" or "gbps" => 1073741824d, "t" or "tb" or "tbps" => 1099511627776d, _ => -1 };
        if (factor < 0 || amount * factor is > 0 and < 524288) throw Error("Quic brutal bandwidth must be zero or at least 524288 bits per second, with a supported bps/kbps/mbps/gbps unit.");
    }

    private static void ValidateWireGuard(JsonObject settings)
    {
        EnsureKeys(settings, "WireGuard", "noKernelTun", "secretKey", "address", "peers", "mtu", "reserved", "remoteDNS");
        ValidateKey(Text(settings, "secretKey"), "WireGuard private key"); Strings(settings, "address"); Number(settings, "mtu", 576, int.MaxValue); Strings(settings, "remoteDNS");
        if (settings["peers"] is not JsonArray peers || peers.Count == 0) throw Error("WireGuard requires at least one peer.");
        foreach (var item in peers) { if (item is not JsonObject peer) throw Error("WireGuard peers must be objects."); EnsureKeys(peer, "WireGuard peer", "publicKey", "preSharedKey", "endpoint", "keepAlive", "allowedIPs", "level", "email"); ValidateKey(Text(peer, "publicKey"), "WireGuard peer public key"); TextIfPresent(peer, "preSharedKey"); TextIfPresent(peer, "endpoint"); Strings(peer, "allowedIPs"); Number(peer, "keepAlive", 0, uint.MaxValue); Number(peer, "level", 0, uint.MaxValue); TextIfPresent(peer, "email"); }
        if (settings["reserved"] is JsonArray reserved && reserved.Count != 0 && (reserved.Count != 3 || reserved.Any(v => v is not JsonValue j || !j.TryGetValue<int>(out var i) || i < 0 || i > 255))) throw Error("WireGuard reserved must contain exactly three bytes (0..255), or be empty.");
    }

    private static void ValidateOutbound(JsonObject outbound)
    {
        var settings = Object(outbound, "settings");
        var protocol = Text(outbound, "protocol").ToLowerInvariant();
        var fields = protocol switch
        {
            "vless" => new[] { "address", "port", "level", "email", "id", "flow", "seed", "encryption", "reverse", "testpre", "testseed", "vnext" },
            "vmess" => new[] { "address", "port", "level", "email", "id", "security", "experiments", "vnext" },
            "trojan" => new[] { "address", "port", "level", "email", "password", "flow", "servers" },
            "shadowsocks" => new[] { "address", "port", "level", "email", "method", "password", "servers", "network" },
            "socks" => new[] { "address", "port", "level", "email", "user", "pass", "servers" },
            "http" => new[] { "address", "port", "level", "email", "user", "pass", "headers", "servers" },
            "wireguard" => new[] { "noKernelTun", "secretKey", "address", "peers", "mtu", "reserved", "remoteDNS" },
            "hysteria" => new[] { "version", "address", "port", "users" },
            "masque" => new[] { "address", "port", "remoteDNS" },
            _ => null
        };
        if (fields != null) EnsureKeys(settings, $"Outbound.{protocol}", fields);
    }

    private static void ValidateDns(JsonNode? dns)
    {
        if (dns == null) return;
        if (dns is not JsonObject obj) throw Error("DNS must be an object.");
        EnsureKeys(obj, "DNS", "servers", "script", "hosts", "clientIp", "tag", "queryStrategy", "disableCache", "serveStale", "serveExpiredTTL", "disableFallback", "disableFallbackIfMatch", "enableParallelQuery", "useSystemHosts");
        TextIfPresent(obj, "script"); TextIfPresent(obj, "clientIp"); TextIfPresent(obj, "tag"); ValidateDnsStrategy(obj);
        foreach (var key in new[] { "disableCache", "serveStale", "disableFallback", "disableFallbackIfMatch", "enableParallelQuery", "useSystemHosts" }) Boolean(obj, key);
        Number(obj, "serveExpiredTTL", 0, uint.MaxValue);
        if (obj["hosts"] is JsonObject hosts)
        {
            foreach (var pair in hosts)
                if (pair.Value is JsonValue scalar && scalar.TryGetValue<string>(out _) ||
                    pair.Value is JsonArray array && array.All(value => value is JsonValue entry && entry.TryGetValue<string>(out _))) { }
                else throw Error("DNS.hosts values must be strings or string arrays.");
        }
        else if (obj.ContainsKey("hosts")) throw Error("DNS.hosts must be an object.");
        var scripted = Text(obj, "script").Length > 0;
        if (scripted && (Bool(obj, "disableFallback") || Bool(obj, "disableFallbackIfMatch") || Bool(obj, "enableParallelQuery")))
            throw Error("DNS.script cannot be combined with disableFallback, disableFallbackIfMatch or enableParallelQuery.");
        if (obj["servers"] is not JsonArray servers) { if (obj.ContainsKey("servers")) throw Error("DNS.servers must be an array."); return; }
        foreach (var item in servers)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out _)) continue;
            if (item is not JsonObject server) throw Error("DNS server entries must be strings or objects.");
            EnsureKeys(server, "DNS server", "id", "address", "clientIp", "port", "skipFallback", "domains", "expectedIPs", "expectIPs", "queryStrategy", "tag", "timeoutMs", "disableCache", "serveStale", "serveExpiredTTL", "finalQuery", "unexpectedIPs");
            TextIfPresent(server, "id"); TextIfPresent(server, "address"); TextIfPresent(server, "clientIp"); TextIfPresent(server, "queryStrategy"); TextIfPresent(server, "tag"); Strings(server, "domains"); Strings(server, "expectedIPs"); Strings(server, "expectIPs"); Strings(server, "unexpectedIPs"); Number(server, "port", 0, ushort.MaxValue); Number(server, "timeoutMs", 0, long.MaxValue); Number(server, "serveExpiredTTL", 0, uint.MaxValue); foreach (var key in new[] { "skipFallback", "disableCache", "serveStale", "finalQuery" }) Boolean(server, key);
            ValidateDnsStrategy(server);
            if (string.IsNullOrWhiteSpace(Text(server, "address"))) throw Error("DNS server address is required.");
            if (scripted && (Strings(server, "domains").Count > 0 || Bool(server, "skipFallback") || Bool(server, "finalQuery")))
                throw Error("DNS.script cannot be combined with server domains, skipFallback or finalQuery.");
        }
    }

    private static void ValidateDnsStrategy(JsonObject obj)
    {
        if (!obj.ContainsKey("queryStrategy")) return;
        var strategy = Text(obj, "queryStrategy").Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (strategy is not ("" or "useip" or "useip4" or "useipv4" or "useip6" or "useipv6" or "usesys" or "usesystem"))
            throw Error("DNS.queryStrategy must select UseIP, UseIPv4, UseIPv6 or UseSystem; other values would silently fall back to UseIP.");
    }

    private static void ValidateRanges(JsonObject obj, string key)
    {
        if (obj[key] is not JsonArray array) { if (obj.ContainsKey(key)) throw Error($"{key} must be an array."); return; }
        foreach (var item in array) if (item != null) Range(item, key);
    }

    private static void ValidateKey(string key, string field)
    {
        if (key.Length == 64 && key.All(Uri.IsHexDigit)) return;
        if (TryBase64(key, 32)) return;
        throw Error($"{field} must be a 32-byte base64/base64url or hexadecimal key.");
    }

    private static bool TryBase64Url(string value, int bytes) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && TryBase64(value, bytes);

    private static bool TryBase64(string value, int bytes)
    {
        try
        {
            var normalized = value.TrimEnd('=').Replace('-', '+').Replace('_', '/');
            normalized += new string('=', (4 - normalized.Length % 4) % 4);
            return Convert.FromBase64String(normalized).Length == bytes;
        }
        catch (FormatException) { return false; }
    }

    internal static List<int>? ParseWireGuardReserved(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var result = new List<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries)) if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) throw Error("WireGuard reserved must be three comma-separated bytes (0..255)."); else result.Add(number);
        if (result.Count != 3) throw Error("WireGuard reserved must contain exactly three comma-separated bytes.");
        return result;
    }

    internal static string? GeckoPacketSize(ProtocolExtraItem extra)
    {
        if (string.IsNullOrWhiteSpace(extra.GeckoMinPacketSize) && string.IsNullOrWhiteSpace(extra.GeckoMaxPacketSize)) { if (extra.Obfs == "gecko") throw Error("Gecko requires minimum and maximum packet sizes (1..2048)."); return null; }
        if (!int.TryParse(extra.GeckoMinPacketSize, out var min) || !int.TryParse(extra.GeckoMaxPacketSize, out var max) || min < 1 || max < min || max > 2048) throw Error("Gecko requires a minimum/maximum packet size range within 1..2048.");
        return $"{min}-{max}";
    }

    internal static string HopInterval(string value)
    {
        var seconds = value.Trim(); if (seconds.EndsWith('s')) seconds = seconds[..^1];
        if (Range(JsonValue.Create(seconds)!, "Hysteria hop interval").Min < 5) throw Error("Hysteria hop interval must be at least five seconds.");
        return seconds;
    }

    private static void EnsureKeys(JsonObject obj, string scope, params string[] allowed)
    {
        foreach (var key in obj.Select(p => p.Key)) if (!allowed.Contains(key, StringComparer.Ordinal)) throw Error($"{scope}.{key} is not supported by Xray v26.11.9.");
    }

    private static JsonObject Object(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject obj) return obj;
        if (parent.ContainsKey(key)) throw Error("Advanced object has an invalid type. Check the selected native JSON scope.");
        var created = new JsonObject(); parent[key] = created; return created;
    }

    private static void Merge(JsonObject parent, string key, JsonObject? value) { if (value != null) CoreProfileOptions.MergeObject(Object(parent, key), value); }

    private static string Text(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return "";
        if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        throw Error("Advanced string field has an invalid type. Check the selected native JSON scope.");
    }

    private static void TextIfPresent(JsonObject obj, string key) { if (obj.ContainsKey(key)) _ = Text(obj, key); }

    private static List<string> Strings(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return [];
        if (obj[key] is not JsonArray array) throw Error("Advanced string-list field must be a JSON array.");
        var result = new List<string>(); foreach (var item in array) if (item is JsonValue value && value.TryGetValue<string>(out var text)) result.Add(text); else throw Error("Advanced string-list entries must be strings."); return result;
    }

    private static void StringMap(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return;
        if (obj[key] is not JsonObject map) throw Error($"Advanced {key} must be an object.");
        foreach (var pair in map) if (pair.Value is not JsonValue value || !value.TryGetValue<string>(out _)) throw Error($"Advanced {key} values must be strings.");
    }

    private static void IntArray(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return;
        if (obj[key] is not JsonArray array) throw Error($"Advanced {key} must be an array.");
        foreach (var item in array) if (item is not JsonValue value || !value.TryGetValue<int>(out _)) throw Error($"Advanced {key} entries must be integers.");
    }

    private static void PortList(JsonNode value)
    {
        if (value is JsonValue scalar && scalar.TryGetValue<int>(out var port) && port is >= 1 and <= 65535) return;
        if (value is JsonValue text && text.TryGetValue<string>(out var list) && list.Length > 0)
        {
            foreach (var item in list.Split(',', StringSplitOptions.TrimEntries))
            {
                var parts = item.Split('-');
                if (parts.Length is < 1 or > 2 || !ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from) ||
                    !ushort.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var to) || from < 1 || to < from)
                    throw Error("FinalMask.udphop.remotePorts must contain ports/ranges within 1–65535.");
            }
            return;
        }
        throw Error("FinalMask.udphop.remotePorts must be a port or comma-separated port-range string.");
    }

    private static (long Min, long Max) Range(JsonNode value, string field)
    {
        if (value is JsonValue number && number.TryGetValue<int>(out var single)) return (single, single);
        if (value is JsonValue text && text.TryGetValue<string>(out var str))
        {
            if (str.Length == 0) return (0, 0);
            var match = System.Text.RegularExpressions.Regex.Match(str, @"^(-?\d+)(?:-(-?\d+))?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var left) &&
                int.TryParse(match.Groups[2].Success ? match.Groups[2].Value : match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var right))
                return (Math.Min(left, right), Math.Max(left, right));
        }
        throw Error($"{field} must be a 32-bit integer or an integer-range string; range objects are not supported by Xray.");
    }

    private static long Integer(JsonObject obj, string key)
    {
        if (obj[key] is JsonValue value)
        {
            if (value.TryGetValue<long>(out var number)) return number;
            if (value.TryGetValue<int>(out var integer)) return integer;
        }
        throw Error("Advanced integer field has an invalid type.");
    }

    private static void Number(JsonObject obj, string key, long min, long max, bool allowZero = true)
    {
        if (!obj.ContainsKey(key)) return;
        var value = Integer(obj, key); if (allowZero && value == 0) return; if (value < min || value > max) throw Error("Advanced numeric field is outside the Xray v26.11.9 schema range.");
    }

    private static bool Bool(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return false;
        if (obj[key] is JsonValue value && value.TryGetValue<bool>(out var boolean)) return boolean;
        throw Error("Advanced boolean field must be true or false.");
    }

    private static void Boolean(JsonObject obj, string key) { if (obj.ContainsKey(key)) _ = Bool(obj, key); }

    private static void Choice(JsonObject obj, string key, params string[] choices) { if (!choices.Contains(Text(obj, key), StringComparer.OrdinalIgnoreCase)) throw Error("Advanced enum field has an unsupported value. Check the Xray v26.11.9 schema for this scope."); }

    private static MessageException Error(string message) => new("Xray: " + message);
}
