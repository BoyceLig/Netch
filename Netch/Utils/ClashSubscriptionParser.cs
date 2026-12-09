using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Models;
using Netch.Servers;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Netch.Utils;

public static class ClashSubscriptionParser
{
    public const int MaxDocumentCharacters = 2 * 1024 * 1024;
    public const int MaxDepth = 32;
    public const int MaxNodes = 100_000;
    public const int MaxAliases = 32;
    public const int MaxProxies = 10_000;

    private static readonly HashSet<string> StringScalarKeys = new(StringComparer.Ordinal)
    {
        "name", "type", "server", "username", "password", "uuid", "cipher", "psk", "token", "auth", "auth-str",
        "private-key", "public-key", "preshared-key", "pre-shared-key", "short-id", "obfs-password", "obfs-param",
        "protocol-param", "host", "path", "servername", "sni", "client-fingerprint", "fingerprint", "flow",
        "encryption", "plugin", "obfs", "protocol", "grpc-service-name", "certificate", "ip", "ipv6", "ip-version",
        "udp-relay-mode", "congestion-controller", "ports", "port-range", "alpn", "dns", "dns-server",
        "private-key-passphrase", "network-id", "device-id", "network-secret", "secret", "dialer-proxy", "underlying-proxy"
    };

    public readonly record struct ParseSummary(string InputKind, int ProxyCount, int RejectedProxyCount,
        int UnsupportedProxyCount, bool InvalidDocument);

    // True also means an invalid structured document: never reinterpret its other sections as share links.
    public static bool TryParse(string text, out List<Server> servers, out ParseSummary summary)
    {
        servers = [];
        summary = new ParseSummary("Clash YAML-like", 0, 0, 0, false);
        if (text.Length > MaxDocumentCharacters)
        {
            summary = summary with { InvalidDocument = true };
            return true;
        }
        if (!LooksLikeStructuredDocument(text))
            return false;

        text = text.Trim().TrimStart('\uFEFF').TrimStart();
        try
        {
            JsonNode? root;
            if (text.StartsWith('{') || text.StartsWith('['))
            {
                summary = summary with { InputKind = "JSON-like" };
                try
                {
                    using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaxDepth });
                    var nodes = 0;
                    ValidateJson(document.RootElement, 1, ref nodes);
                    root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth });
                }
                catch (JsonException)
                {
                    // Flow-style YAML can start with a brace without being JSON.
                    root = ReadYaml(text);
                    summary = summary with { InputKind = "Clash YAML-like" };
                }
            }
            else
            {
                root = ReadYaml(text);
            }

            if (root is not JsonObject mapping)
                throw new FormatException("A subscription document must have a mapping root.");
            if (!mapping.TryGetPropertyValue("proxies", out var proxies))
                return true;
            if (proxies is not JsonArray entries || entries.Count > MaxProxies)
                throw new FormatException("The proxies value must be a bounded sequence.");
            var dns = mapping["dns"];
            var clashDnsProfile = ClashDnsProfile.FromRoot(dns, mapping["hosts"]);

            if (summary.InputKind == "JSON-like")
                summary = summary with { InputKind = "Clash JSON" };
            summary = summary with { ProxyCount = entries.Count };
            foreach (var entry in entries)
            {
                if (entry is not JsonObject proxy || !TryGetString(proxy, "type", out var type) ||
                    !TryGetString(proxy, "name", out _))
                {
                    summary = summary with { RejectedProxyCount = summary.RejectedProxyCount + 1 };
                    continue;
                }
                if (!MihomoProxySupport.IsSupported(type))
                {
                    summary = summary with
                    {
                        RejectedProxyCount = summary.RejectedProxyCount + 1,
                        UnsupportedProxyCount = summary.UnsupportedProxyCount + 1
                    };
                    continue;
                }

                try
                {
                    MihomoProxySupport.Validate(proxy);
                    var server = ClashNodeConverter.ToTypedNode(proxy) ?? new MihomoServer { Proxy = proxy };
                    MihomoConfigUtils.BuildProxy(server);
                    server.SubscriptionDns = ClashDns.ResolveServerDns(dns, MihomoProxySupport.GetString(proxy, "server"));
                    server.ClashDnsProfile = clashDnsProfile?.DeepClone().AsObject();
                    servers.Add(server);
                }
                catch (MessageException)
                {
                    // Validation messages and parser exceptions may contain subscription credentials.
                    summary = summary with { RejectedProxyCount = summary.RejectedProxyCount + 1 };
                }
            }
        }
        catch (Exception error) when (error is YamlException or JsonException or FormatException)
        {
            servers.Clear();
            summary = summary with { InvalidDocument = true };
        }
        return true;
    }

    private static bool LooksLikeStructuredDocument(string text)
    {
        foreach (var rawLine in text.GetLines())
        {
            var line = rawLine.Trim().TrimStart('\uFEFF').TrimStart();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line[0] is '{' or '[' || line.StartsWith("---", StringComparison.Ordinal) ||
                line.StartsWith("%YAML", StringComparison.Ordinal) || line.StartsWith("- ", StringComparison.Ordinal))
                return true;
            if (line.StartsWith('<'))
                return false;
            var separator = line.IndexOf("://", StringComparison.Ordinal);
            if (separator > 0 && Uri.CheckSchemeName(line[..separator]))
                return false;
            for (var index = 0; index < line.Length; index++)
                if (line[index] == ':' && (index + 1 == line.Length || char.IsWhiteSpace(line[index + 1])))
                    return true;
            return false;
        }
        return false;
    }

    private static bool TryGetString(JsonObject mapping, string key, out string text)
    {
        text = string.Empty;
        return mapping[key] is JsonValue scalar && scalar.TryGetValue<string>(out text) &&
               !string.IsNullOrWhiteSpace(text);
    }

    private static void ValidateJson(JsonElement value, int depth, ref int nodes)
    {
        if (depth > MaxDepth || ++nodes > MaxNodes)
            throw new FormatException("Subscription structure limit exceeded.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!keys.Add(property.Name) || ++nodes > MaxNodes)
                    throw new FormatException("Duplicate mapping key or subscription structure limit exceeded.");
                ValidateJson(property.Value, depth + 1, ref nodes);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                ValidateJson(item, depth + 1, ref nodes);
        }
    }

    private static JsonNode? ReadYaml(string text)
    {
        using var reader = new StringReader(text);
        return new YamlReader(reader).Read();
    }

    private sealed class YamlReader
    {
        private readonly Parser _parser;
        private readonly Dictionary<string, ParsedValue> _anchors = new(StringComparer.Ordinal);
        private int _nodes;
        private int _aliases;

        private readonly record struct ParsedValue(JsonNode? Node, int Size, int Height, string? ScalarText = null);

        public YamlReader(TextReader reader)
        {
            _parser = new Parser(reader);
            _parser.MoveNext();
        }

        public JsonNode? Read()
        {
            Consume<StreamStart>();
            Consume<DocumentStart>();
            var root = ReadNode(1).Node;
            Consume<DocumentEnd>();
            Consume<StreamEnd>();
            return root;
        }

        private ParsedValue ReadNode(int depth, bool stringValues = false)
        {
            if (depth > MaxDepth)
                throw new FormatException("Subscription nesting limit exceeded.");
            var start = _nodes;
            ReserveNodes(1);
            if (_parser.Current is AnchorAlias alias)
            {
                if (++_aliases > MaxAliases || !_anchors.TryGetValue(alias.Value.ToString(), out var target) ||
                    depth + target.Height - 1 > MaxDepth)
                    throw new FormatException("Invalid or excessive subscription aliases.");
                ReserveNodes(target.Size - 1);
                _parser.MoveNext();
                return target with
                {
                    Node = stringValues && target.ScalarText is not null
                        ? JsonValue.Create(target.ScalarText)
                        : target.Node?.DeepClone()
                };
            }
            if (_parser.Current is not NodeEvent node)
                throw new FormatException("Invalid subscription node.");
            CheckTag(node);

            ParsedValue result;
            switch (node)
            {
                case Scalar scalar:
                    result = new ParsedValue(ReadScalar(scalar, stringValues), 1, 1, scalar.Value);
                    _parser.MoveNext();
                    break;
                case SequenceStart:
                    _parser.MoveNext();
                    var array = new JsonArray();
                    var arrayHeight = 1;
                    while (_parser.Current is not SequenceEnd)
                    {
                        var child = ReadNode(depth + 1, stringValues);
                        array.Add(child.Node);
                        arrayHeight = Math.Max(arrayHeight, child.Height + 1);
                    }
                    Consume<SequenceEnd>();
                    result = new ParsedValue(array, _nodes - start, arrayHeight);
                    break;
                case MappingStart:
                    _parser.MoveNext();
                    var mapping = new JsonObject();
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    var mappingHeight = 1;
                    while (_parser.Current is not MappingEnd)
                    {
                        if (_parser.Current is not Scalar key || depth + 1 > MaxDepth)
                            throw new FormatException("Subscription mapping keys must be scalars.");
                        CheckTag(key);
                        if (!key.Anchor.IsEmpty || !keys.Add(key.Value))
                            throw new FormatException("Duplicate or anchored subscription mapping key.");
                        ReserveNodes(1);
                        var merge = key.Value == "<<" && key.Style == ScalarStyle.Plain;
                        _parser.MoveNext();
                        var child = ReadNode(depth + 1, stringValues || StringScalarKeys.Contains(key.Value) ||
                            key.Value is "headers" or "http-headers");
                        mappingHeight = Math.Max(mappingHeight, child.Height + 1);
                        if (merge)
                            Merge(mapping, child.Node);
                        else
                            mapping[key.Value] = child.Node;
                    }
                    Consume<MappingEnd>();
                    result = new ParsedValue(mapping, _nodes - start, mappingHeight);
                    break;
                default:
                    throw new FormatException("Unsupported subscription node.");
            }

            if (!node.Anchor.IsEmpty && !_anchors.TryAdd(node.Anchor.ToString(), result))
                throw new FormatException("Duplicate subscription anchor.");
            return result;
        }

        private static void Merge(JsonObject target, JsonNode? value)
        {
            if (value is JsonArray sequence)
            {
                foreach (var item in sequence)
                {
                    if (item is not JsonObject source)
                        throw new FormatException("Subscription merge entries must be mappings.");
                    Merge(target, source);
                }
                return;
            }
            if (value is not JsonObject mapping)
                throw new FormatException("Subscription merge values must be mappings.");
            foreach (var property in mapping)
                if (!target.ContainsKey(property.Key))
                    target.Add(property.Key, property.Value?.DeepClone());
        }

        private static JsonNode? ReadScalar(Scalar scalar, bool stringValue)
        {
            var tag = scalar.Tag.IsEmpty ? string.Empty : scalar.Tag.ToString();
            var value = scalar.Value;
            if (stringValue || tag == "tag:yaml.org,2002:str" || scalar.Style != ScalarStyle.Plain)
                return JsonValue.Create(value);
            if (tag == "tag:yaml.org,2002:null" || value.Length == 0 || value == "~" ||
                value.Equals("null", StringComparison.OrdinalIgnoreCase))
                return null;
            if (bool.TryParse(value, out var boolean))
                return JsonValue.Create(boolean);
            if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
                return JsonValue.Create(integer);
            if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var longInteger))
                return JsonValue.Create(longInteger);
            if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                return JsonValue.Create(number);
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatingPoint) && double.IsFinite(floatingPoint))
                return JsonValue.Create(floatingPoint);
            return JsonValue.Create(value);
        }

        private static void CheckTag(NodeEvent node)
        {
            if (node.Tag.IsEmpty)
                return;
            var tag = node.Tag.ToString();
            if (tag is not ("tag:yaml.org,2002:str" or "tag:yaml.org,2002:null" or "tag:yaml.org,2002:bool" or
                "tag:yaml.org,2002:int" or "tag:yaml.org,2002:float" or "tag:yaml.org,2002:map" or "tag:yaml.org,2002:seq" or
                "tag:yaml.org,2002:merge"))
                throw new FormatException("Custom subscription tags are not supported.");
        }

        private void ReserveNodes(int count)
        {
            _nodes += count;
            if (_nodes > MaxNodes)
                throw new FormatException("Subscription node limit exceeded.");
        }

        private void Consume<T>() where T : ParsingEvent
        {
            if (_parser.Current is not T)
                throw new FormatException("Expected a single subscription document.");
            _parser.MoveNext();
        }
    }
}
