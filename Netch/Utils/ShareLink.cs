using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;

namespace Netch.Utils;

public static class ShareLink
{
    public static string GetShareLink(Server server)
    {
        if (server.Core != ECoreType.Auto || server.SubscriptionDns != null || server.ClashProxy != null ||
            server.ClashDnsProfile is { Count: > 0 } || server.DnsServers is { Count: > 0 } ||
            server.TcpKeepAlive != null || server.TcpKeepAliveIdle != null ||
            server.TcpKeepAliveInterval != null || server.MihomoOptions is { Count: > 0 } ||
            HasCoreOptions(server.XrayOptions) || HasCoreOptions(server.SingboxOptions))
            return GetNetchLink(server);

        return ServerHelper.GetUtilByTypeName(server.ConfigType.ToString()).GetShareLink(server);
    }

    private static bool HasCoreOptions(CoreProfileOptions? options)
    {
        return options != null && JsonSerializer.SerializeToElement(options, Global.NewCustomJsonSerializerOptions()).EnumerateObject().Any();
    }

    public static List<Server> ParseText(string text)
    {
        var servers = ParseText(text, out var summary);
        Log.Information("Parsed {ServerCount} server(s) from share links. Input: {InputKind}, Base64: {Base64Decoded}, non-link lines: {NonLinkCount}, rejected links: {RejectedLinkCount}",
            servers.Count, summary.InputKind, summary.Base64Decoded, summary.NonLinkCount, summary.RejectedLinkCount);
        return servers;
    }

    internal readonly record struct ParseSummary(string InputKind, bool Base64Decoded, int NonLinkCount, int RejectedLinkCount);

    internal static List<Server> ParseText(string text, out ParseSummary summary)
    {
        var base64Decoded = false;
        if (text.Length != 0 && !text.Contains("://", StringComparison.Ordinal))
        {
            try
            {
                text = URLSafeBase64Decode(text);
                base64Decoded = text.Length != 0;
            }
            catch (FormatException)
            {
                // Try the original text as a list of links.
            }
        }

        var list = new List<Server>();
        var nonLinkCount = 0;
        var rejectedLinkCount = 0;
        var inputKind = "Empty";

        foreach (var rawLine in text.GetLines())
        {
            var line = rawLine.Trim().TrimStart('\uFEFF').TrimStart();
            if (line.Length == 0)
                continue;

            if (inputKind == "Empty")
                inputKind = line[0] switch
                {
                    '<' => "Markup-like",
                    '{' or '[' => "JSON-like",
                    _ => "Text"
                };

            if (inputKind == "Text" && (line.StartsWith("proxies:", StringComparison.Ordinal) ||
                                        line.StartsWith("proxy-providers:", StringComparison.Ordinal)))
                inputKind = "Clash YAML-like";

            var separator = line.IndexOf("://", StringComparison.Ordinal);
            var scheme = separator > 0 ? line[..separator] : string.Empty;
            if (!Uri.CheckSchemeName(scheme))
            {
                nonLinkCount++;
                continue;
            }

            try
            {
                var parsed = ParseUri(line, scheme);
                if (parsed.Count == 0)
                    rejectedLinkCount++;
                else
                    list.AddRange(parsed);
            }
            catch (Exception)
            {
                // Parser exception messages can contain parts of the link.
                rejectedLinkCount++;
            }
        }

        summary = new ParseSummary(inputKind, base64Decoded, nonLinkCount, rejectedLinkCount);
        return list;
    }

    private static List<Server> ParseUri(string text, string scheme)
    {
        List<Server> list;
        if (scheme.Equals("Netch", StringComparison.OrdinalIgnoreCase))
        {
            var server = ParseNetchUri(text);
            list = server is null ? [] : [server];
        }
        else
        {
            var util = text.StartsWith("tg://socks?") || text.StartsWith("https://t.me/socks?")
                ? ServerHelper.GetUtilByTypeName("SOCKS")
                : ServerHelper.GetUtilByUriScheme(scheme);
            list = util?.ParseUri(text)?.Where(node => node is not null && HasLegacyConnection(node)).ToList() ?? [];
        }

        foreach (var node in list.Where(node => !node.Remarks.IsNullOrWhiteSpace()))
            node.Remarks = RemoveEmoji(node.Remarks);

        return list;
    }

    public static string GetUriScheme(string text)
    {
        var endIndex = text.IndexOf("://", StringComparison.Ordinal);
        if (endIndex == -1)
            throw new UriFormatException("Text is not a URI");

        return text.Substring(0, endIndex);
    }

    private static bool HasLegacyConnection(Server server)
    {
        return !string.IsNullOrWhiteSpace(server.Address) && server.Port is > 0 and <= ushort.MaxValue;
    }

    private static Server ParseNetchUri(string text)
    {
        using var document = JsonDocument.Parse(URLSafeBase64Decode(text[8..]));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException();

        var address = GetStringProperty(root, nameof(Server.Address));
        if (string.IsNullOrWhiteSpace(address))
            address = GetStringProperty(root, "Hostname");
        var hasPort = TryGetProperty(root, nameof(Server.Port), out var portValue);
        var port = hasPort ? ParsePort(portValue) : 0;
        var configType = TryGetProperty(root, nameof(Server.ConfigType), out var modernConfigType)
            ? modernConfigType
            : TryGetProperty(root, "Type", out var legacyConfigType) ? legacyConfigType : default;
        if (configType.ValueKind == JsonValueKind.Undefined)
            throw new FormatException();

        var typeName = configType.ValueKind switch
        {
            JsonValueKind.String => configType.GetString(),
            JsonValueKind.Number when configType.TryGetInt32(out var value) => Enum.GetName(typeof(EConfigType), value),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(typeName))
            throw new FormatException();
        if (typeName.Equals("SSR", StringComparison.OrdinalIgnoreCase))
            typeName = nameof(EConfigType.ShadowsocksR);

        var options = Global.NewCustomJsonSerializerOptions();
        if (typeName.Equals(nameof(EConfigType.ShadowsocksR), StringComparison.OrdinalIgnoreCase))
            options.PropertyNameCaseInsensitive = true;
        options.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        options.Converters.Add(new JsonStringEnumConverter());
        var server = root.Deserialize(ServerHelper.GetTypeByTypeName(typeName), options) as Server
            ?? throw new FormatException();
        server.Address = address ?? string.Empty;
        server.Port = port;
        if (!TryGetProperty(root, nameof(Server.Remarks), out _) && GetStringProperty(root, "Remark") is { } legacyRemark)
            server.Remarks = legacyRemark;
        server.ProtoExtra ??= new ProtocolExtraItem();
        server.XrayOptions ??= new CoreProfileOptions();
        server.SingboxOptions ??= new CoreProfileOptions();
        if (server.ConfigType == EConfigType.WireGuard)
        {
            MigrateLegacyWireGuardProperties(root, server);
            WireGuardUtil.MigrateLegacyPublicKey(server);
        }

        if (server is MihomoServer)
            MihomoProxySupport.Validate(MihomoConfigUtils.BuildProxy(server));
        else if (!HasLegacyConnection(server) && !HasNativeConnection(server))
            throw new FormatException();
        return server;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        }

        value = default;
        return false;
    }

    private static string? GetStringProperty(JsonElement element, string name)
    {
        return TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string? GetStringProperty(JsonObject? element, string name)
    {
        if (element == null)
            return null;

        foreach (var property in element)
            if (property.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        return null;
    }

    private static int ParsePort(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var numericPort) && numericPort is > 0 and <= ushort.MaxValue => numericPort,
            JsonValueKind.String when ushort.TryParse(value.GetString(), out var legacyPort) && legacyPort > 0 => legacyPort,
            _ => 0
        };
    }

    private static void MigrateLegacyWireGuardProperties(JsonElement root, Server server)
    {
        var extra = server.ProtoExtra;
        if (string.IsNullOrWhiteSpace(server.Password))
            server.Password = GetStringProperty(root, "PrivateKey") ?? server.Password;
        if (string.IsNullOrWhiteSpace(extra.WgPublicKey))
            extra.WgPublicKey = GetStringProperty(root, "PublicKey") ?? GetStringProperty(root, "PeerPublicKey") ?? extra.WgPublicKey;
        if (string.IsNullOrWhiteSpace(extra.WgPresharedKey))
            extra.WgPresharedKey = GetStringProperty(root, "PreSharedKey") ?? extra.WgPresharedKey;
        if (string.IsNullOrWhiteSpace(extra.WgInterfaceAddress))
            extra.WgInterfaceAddress = GetStringProperty(root, "LocalAddresses") ?? extra.WgInterfaceAddress;
        if (extra.WgMtu is null && TryGetProperty(root, "MTU", out var mtuValue))
        {
            if (mtuValue.ValueKind == JsonValueKind.Number && mtuValue.TryGetInt32(out var mtu))
                extra.WgMtu = mtu;
            else if (mtuValue.ValueKind == JsonValueKind.String && int.TryParse(mtuValue.GetString(), out mtu))
                extra.WgMtu = mtu;
        }
    }

    private static bool HasNativeConnection(Server server)
    {
        var core = CoreCapabilities.Resolve(server);
        if (CoreCapabilities.IsEndpoint(server, core))
        {
            var endpoint = SingboxConfigUtils.BuildEndpoint(server, server.SingboxOptions);
            SingboxAdvancedConfig.ValidateEndpoint(endpoint, server.ConfigType);
            return server.ConfigType switch
            {
                EConfigType.OpenConnect => CoreConnectionTargets.GetHost(GetStringProperty(endpoint, "server")) is not null,
                EConfigType.OpenVPN => HasOpenVpnEndpointServer(endpoint),
                EConfigType.WireGuard => HasWireGuardEndpointPeer(endpoint),
                _ => false
            };
        }

        return server.ConfigType == EConfigType.WireGuard && core == ECoreType.Xray && HasXrayWireGuardPeer(server);
    }

    private static bool HasOpenVpnEndpointServer(JsonObject endpoint)
    {
        if (CoreConnectionTargets.GetHost(GetStringProperty(endpoint, "server")) is not null)
            return true;
        if (endpoint["servers"] is not JsonArray servers)
            return false;

        return servers.Any(server => server switch
        {
            JsonObject serverObject => CoreConnectionTargets.GetHost(GetStringProperty(serverObject, "server")) is not null &&
                                       (!serverObject.ContainsKey("server_port") || TryGetPort(serverObject["server_port"], out _)),
            JsonValue value when value.TryGetValue<string>(out var address) => CoreConnectionTargets.GetHost(address) is not null,
            _ => false
        });
    }

    private static bool HasWireGuardEndpointPeer(JsonObject endpoint)
    {
        if (endpoint["peers"] is not JsonArray peers)
            return false;

        foreach (var peer in peers.OfType<JsonObject>())
        {
            if (CoreConnectionTargets.GetHost(GetStringProperty(peer, "address")) is not null &&
                TryGetPort(peer["port"], out _))
                return true;
        }
        return false;
    }

    private static bool HasXrayWireGuardPeer(Server server)
    {
        var settings = server.XrayOptions.Outbound?["settings"] as JsonObject;
        if (string.IsNullOrWhiteSpace(GetStringProperty(settings, "secretKey")) ||
            settings?["address"] is not JsonArray { Count: > 0 } addresses ||
            !addresses.Any(address => address is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)) ||
            settings["peers"] is not JsonArray peers)
            return false;

        return peers.OfType<JsonObject>().Any(peer =>
            !string.IsNullOrWhiteSpace(GetStringProperty(peer, "publicKey")) &&
            IsValidEndpoint(GetStringProperty(peer, "endpoint")));
    }

    private static bool IsValidEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate($"tcp://{value}", UriKind.Absolute, out var uri))
            return false;

        return !string.IsNullOrWhiteSpace(uri.Host) && uri.Port is > 0 and <= ushort.MaxValue;
    }

    private static bool TryGetPort(JsonNode? value, out int port)
    {
        if (value is JsonValue scalar &&
            (scalar.TryGetValue<int>(out port) || scalar.TryGetValue<string>(out var text) && int.TryParse(text, out port)) &&
            port is > 0 and <= ushort.MaxValue)
            return true;

        port = 0;
        return false;
    }

    public static string GetNetchLink(Server s)
    {
        var jsonSerializerOptions = Global.NewCustomJsonSerializerOptions();
        jsonSerializerOptions.WriteIndented = false;
        return "Netch://" + URLSafeBase64Encode(JsonSerializer.Serialize(s, s.GetType(), jsonSerializerOptions));
    }

    #region Utils

    /// <summary>
    ///     URL 传输安全的 Base64 解码
    /// </summary>
    /// <param name="text">需要解码的字符串</param>
    /// <returns>解码后的字符串</returns>
    public static string URLSafeBase64Decode(string text)
    {
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '\uFEFF'))
            .Replace("-", "+").Replace("_", "/");
        text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(text));
    }

    /// <summary>
    ///     URL 传输安全的 Base64 加密
    /// </summary>
    /// <param name="text">需要加密的字符串</param>
    /// <returns>加密后的字符串</returns>
    public static string URLSafeBase64Encode(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Replace("+", "-").Replace("/", "_").Replace("=", "");
    }

    private static string RemoveEmoji(string text)
    {
        byte[] emojiBytes = { 240, 159 };
        var remark = Encoding.UTF8.GetBytes(text);
        var startIndex = 0;
        while (remark.Length > startIndex + 1 && remark[startIndex] == emojiBytes[0] && remark[startIndex + 1] == emojiBytes[1])
            startIndex += 4;

        return Encoding.UTF8.GetString(remark.Skip(startIndex).ToArray()).Trim();
    }

    public static string UnBase64String(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var bytes = Convert.FromBase64String(value);
        return Encoding.UTF8.GetString(bytes);
    }

    public static string ToBase64String(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var bytes = Encoding.UTF8.GetBytes(value);
        return Convert.ToBase64String(bytes);
    }

    public static Dictionary<string, string> ParseParam(string paramStr)
    {
        var paramsDict = new Dictionary<string, string>();
        var obfsParams = paramStr.Split('&');
        foreach (var p in obfsParams)
            if (p.IndexOf('=') > 0)
            {
                var index = p.IndexOf('=');
                var key = p.Substring(0, index);
                var val = p.Substring(index + 1);
                paramsDict[key] = val;
            }

        return paramsDict;
    }

    public static IEnumerable<string> GetLines(this string str, bool removeEmptyLines = true)
    {
        using var sr = new StringReader(str);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (removeEmptyLines && string.IsNullOrWhiteSpace(line))
                continue;

            yield return line;
        }
    }

    #endregion
}
