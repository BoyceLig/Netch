using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

/// <summary>
/// Applies the scoped sing-box advanced profile without deserializing it into lossy DTOs.
/// Arrays are intentionally replaced by CoreProfileOptions.MergeObject.
/// </summary>
internal static class SingboxAdvancedConfig
{
    private static readonly string[] ManagedRootKeys = ["inbounds", "outbounds", "endpoints"];

    internal static CoreProfileOptions Effective(Server server)
    {
        var options = CoreCapabilities.EffectiveOptions(server, ECoreType.Singbox);
        CoreCapabilities.Validate(server, ECoreType.Singbox);
        if (options.FinalMask is { Count: > 0 })
            throw Error("FinalMask is an Xray-only scope; configure sing-box QUIC and protocol options in Outbound.");
        ValidateRoot(options.Root, server.ConfigType is EConfigType.OpenVPN or EConfigType.OpenConnect);
        return options;
    }

    internal static void ApplyRoot(JsonObject root, CoreProfileOptions options, bool managedAuthentication)
    {
        ValidateRoot(options.Root, managedAuthentication);
        CoreProfileOptions.MergeObject(root, options.Root);
        if (options.Dns is { Count: > 0 })
        {
            var dns = root["dns"] as JsonObject ?? new JsonObject();
            root["dns"] = dns;
            CoreProfileOptions.MergeObject(dns, options.Dns);
        }
    }

    internal static void ApplyOutbound(JsonObject outbound, CoreProfileOptions options, EConfigType type)
    {
        CoreProfileOptions.MergeObject(outbound, options.Outbound);
        MergeChild(outbound, "tls", options.Tls);
        MergeChild(outbound, "transport", options.Transport);
        MergeChild(outbound, "multiplex", options.Multiplex);
        // Dialer options live alongside protocol options in sing-box 1.14.7.
        CoreProfileOptions.MergeObject(outbound, options.Dial);
        // QUIC options are embedded in protocol outbounds in sing-box 1.14.7.
        CoreProfileOptions.MergeObject(outbound, options.Quic);
        ValidateNaiveTls(outbound, type);
        ValidateWindowsTls(outbound, type);
    }

    internal static void ApplyEndpoint(JsonObject endpoint, CoreProfileOptions options, EConfigType type)
    {
        if (type == EConfigType.WireGuard && options.Tls is { Count: > 0 })
            throw Error("TLS options are not supported on WireGuard endpoints.");
        if (options.Transport is { Count: > 0 } || options.Multiplex is { Count: > 0 })
            throw Error("Transport and Multiplex options are not supported on sing-box endpoints.");
        CoreProfileOptions.MergeObject(endpoint, options.Endpoint);
        if (type is EConfigType.OpenVPN or EConfigType.OpenConnect)
        {
            if (options.Tls is { Count: > 0 })
                MergeChild(endpoint, "tls", options.Tls);
            if (endpoint["tls"] is JsonObject tls && (tls.ContainsKey("enabled") || tls.ContainsKey("engine")))
                throw Error("Endpoint TLS options must use the native OpenVPN/OpenConnect TLS fields, not outbound TLS enabled/engine.");
        }
        CoreProfileOptions.MergeObject(endpoint, options.Dial);
        CoreProfileOptions.MergeObject(endpoint, options.Quic);
    }

    internal static void ValidateEndpoint(JsonObject endpoint, EConfigType type)
    {
        if (type == EConfigType.OpenVPN)
            ValidateOpenVpn(endpoint);
        else if (type == EConfigType.OpenConnect)
            ValidateOpenConnect(endpoint);
        else if (type == EConfigType.WireGuard)
            ValidateWireGuard(endpoint);
    }

    internal static void ProtectOutbound(JsonObject outbound, string tag, string type)
    {
        outbound["tag"] = tag;
        outbound["type"] = type;
    }

    internal static void ProtectEndpoint(JsonObject endpoint, string tag, string type)
    {
        endpoint["tag"] = tag;
        endpoint["type"] = type;
        endpoint["system"] = false;
    }

    private static void MergeChild(JsonObject parent, string key, JsonObject? source)
    {
        if (source == null)
            return;
        var child = parent[key] as JsonObject ?? new JsonObject();
        parent[key] = child;
        CoreProfileOptions.MergeObject(child, source);
    }

    private static void ValidateRoot(JsonObject? root, bool managedAuthentication)
    {
        if (root == null)
            return;
        foreach (var key in ManagedRootKeys)
            if (root.ContainsKey(key))
                throw Error($"Root.{key}: this section is managed by Netch; use the matching option group.");
        if (root.ContainsKey("api") || managedAuthentication && root["services"] is JsonArray services && services.OfType<JsonObject>().Any(service =>
                string.Equals(Text(service, "type"), "api", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Text(service, "tag"), "netch-endpoint-auth", StringComparison.OrdinalIgnoreCase)))
            throw Error("Root API services are managed by Netch endpoint authentication.");
    }

    private static void ValidateNaiveTls(JsonObject outbound, EConfigType type)
    {
        if (type != EConfigType.Naive)
            return;
        if (outbound["tls"] is not JsonObject tls || tls["enabled"]?.ToJsonString() != "true")
            throw Error("Naive requires TLS.enabled = true.");

        // Cronet has its own TLS implementation. Some options shared with other
        // outbounds pass sing-box check but are not forwarded to Cronet at all.
        foreach (var key in new[] { "engine", "disable_sni", "insecure", "alpn", "min_version", "max_version", "cipher_suites",
                     "curve_preferences", "certificate_public_key_sha256", "client_certificate", "client_certificate_path", "client_key",
                     "client_key_path", "fragment", "fragment_fallback_delay", "record_fragment", "kernel_tx", "kernel_rx", "utls",
                     "reality", "handshake_timeout", "spoof", "spoof_method" })
        {
            if (!tls.TryGetPropertyValue(key, out var value))
                continue;
            var disabledObject = key is "utls" or "reality" && value is JsonObject child &&
                (child["enabled"] == null || child["enabled"]?.ToJsonString() == "false");
            if (!disabledObject && value != null && value.ToJsonString() is not "false" and not "\"\"" and not "[]")
                throw Error($"Naive TLS.{key} is unsupported by Cronet in sing-box 1.14.7; remove it or clear the inherited value.");
            tls.Remove(key);
        }
    }

    private static void ValidateWindowsTls(JsonObject outbound, EConfigType type)
    {
        if (outbound["tls"] is not JsonObject tls || Text(tls, "engine") != "windows")
            return;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            throw Error("TLS.engine=windows requires Windows build 17763 or later.");
        foreach (var key in new[] { "utls", "reality", "ech", "fragment", "fragment_fallback_delay", "record_fragment", "cipher_suites", "curve_preferences", "client_certificate", "client_certificate_path", "client_key", "client_key_path" })
            if (tls.ContainsKey(key))
                throw Error($"TLS.engine=windows is incompatible with TLS.{key}.");
        if (type == EConfigType.Naive)
            throw Error("Naive does not support TLS.engine=windows.");
    }

    private static void ValidateOpenVpn(JsonObject endpoint)
    {
        var hasServer = HasValue(endpoint, "server");
        var hasServers = endpoint["servers"] is JsonArray { Count: > 0 };
        if (!hasServer && !hasServers)
            throw Error("OpenVPN endpoint requires server or servers.");
        if (hasServer && hasServers)
            throw Error("OpenVPN endpoint server and servers cannot be combined.");
        if (Text(endpoint, "mode") == "static_key")
            return; // Native static-key validation belongs to the fixed core.
        if (endpoint["tls"] is not JsonObject tls)
            throw Error("OpenVPN endpoint requires a TLS trust configuration.");
        if (!HasValue(tls, "certificate") && !HasValue(tls, "certificate_path") && !HasValue(tls, "peer_fingerprint"))
            throw Error("OpenVPN endpoint TLS requires certificate, certificate_path, or peer_fingerprint.");
    }

    private static void ValidateOpenConnect(JsonObject endpoint)
    {
        if (!HasValue(endpoint, "server"))
            throw Error("OpenConnect endpoint requires server.");
    }

    private static void ValidateWireGuard(JsonObject endpoint)
    {
        if (!HasValue(endpoint, "private_key"))
            throw Error("WireGuard endpoint requires private_key.");
        if (!HasValue(endpoint, "address"))
            throw Error("WireGuard endpoint requires address.");
        if (endpoint["peers"] is not JsonArray peers || peers.Count == 0)
            throw Error("WireGuard endpoint requires at least one peer.");
    }

    private static bool HasValue(JsonObject obj, string key)
    {
        var value = obj[key];
        return value switch
        {
            JsonValue scalar => scalar.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text),
            JsonArray array => array.Count > 0,
            _ => value is JsonObject child && child.Count > 0
        };
    }

    private static string Text(JsonObject obj, string key)
    {
        return obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;
    }

    private static MessageException Error(string message) => new("Sing-box: " + message);
}
