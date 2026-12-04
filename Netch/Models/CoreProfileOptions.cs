using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Netch.Models;

public sealed class CoreProfileOptions
{
    public JsonObject? Tls { get; set; }
    public JsonObject? Dial { get; set; }
    public JsonObject? Transport { get; set; }
    public JsonObject? Multiplex { get; set; }
    public JsonObject? Dns { get; set; }
    public JsonObject? Quic { get; set; }
    public JsonObject? FinalMask { get; set; }
    public JsonObject? Outbound { get; set; }
    public JsonObject? Endpoint { get; set; }
    public JsonObject? Root { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalOptions { get; set; }

    public CoreProfileOptions Clone()
    {
        return Merge(null, this);
    }

    public static CoreProfileOptions Merge(CoreProfileOptions? defaults, CoreProfileOptions? node)
    {
        JsonObject? Combine(JsonObject? first, JsonObject? second)
        {
            if (first == null && second == null)
                return null;

            var result = first?.DeepClone().AsObject() ?? new JsonObject();
            MergeObject(result, second);
            return result;
        }

        var additional = new Dictionary<string, JsonElement>();
        if (defaults?.AdditionalOptions != null)
            foreach (var pair in defaults.AdditionalOptions)
                additional[pair.Key] = pair.Value.Clone();
        if (node?.AdditionalOptions != null)
            foreach (var pair in node.AdditionalOptions)
                additional[pair.Key] = pair.Value.Clone();

        return new CoreProfileOptions
        {
            Tls = Combine(defaults?.Tls, node?.Tls),
            Dial = Combine(defaults?.Dial, node?.Dial),
            Transport = Combine(defaults?.Transport, node?.Transport),
            Multiplex = Combine(defaults?.Multiplex, node?.Multiplex),
            Dns = Combine(defaults?.Dns, node?.Dns),
            Quic = Combine(defaults?.Quic, node?.Quic),
            FinalMask = Combine(defaults?.FinalMask, node?.FinalMask),
            Outbound = Combine(defaults?.Outbound, node?.Outbound),
            Endpoint = Combine(defaults?.Endpoint, node?.Endpoint),
            Root = Combine(defaults?.Root, node?.Root),
            AdditionalOptions = additional.Count == 0 ? null : additional
        };
    }

    public static void MergeObject(JsonObject target, JsonObject? source)
    {
        if (source == null)
            return;

        foreach (var pair in source)
        {
            if (pair.Value is JsonObject sourceObject && target[pair.Key] is JsonObject targetObject)
                MergeObject(targetObject, sourceObject);
            else
                target[pair.Key] = pair.Value?.DeepClone();
        }
    }

    public static JsonObject ParseObject(string text, string field)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject();

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new MessageException($"{field}: a JSON object is required.");
            CheckKeys(document.RootElement);
            return JsonNode.Parse(text) as JsonObject
                ?? throw new MessageException($"{field}: a JSON object is required.");
        }
        catch (JsonException exception)
        {
            throw new MessageException($"{field}: invalid JSON object (line {exception.LineNumber + 1}, column {exception.BytePositionInLine + 1}).");
        }

        void CheckKeys(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!keys.Add(property.Name))
                        throw new MessageException($"{field}: duplicate JSON object key.");
                    CheckKeys(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    CheckKeys(item);
            }
        }
    }
}
