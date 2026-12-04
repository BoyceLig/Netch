using System.Text.Json;
using System.Text.Json.Serialization;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

namespace Netch.JsonConverter;

public class ServerConverterWithTypeDiscriminator : JsonConverter<Server>
{
    public override Server Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var jsonElement = JsonSerializer.Deserialize<JsonElement>(ref reader);
        var configType = TryGetProperty(jsonElement, nameof(Server.ConfigType), out var modernConfigType)
            ? modernConfigType
            : TryGetProperty(jsonElement, "Type", out var legacyConfigType) ? legacyConfigType : default;
        if (configType.ValueKind == JsonValueKind.Undefined)
            throw new JsonException("Server ConfigType is missing or invalid.");
        var typeName = configType.ValueKind switch
        {
            JsonValueKind.String => configType.GetString(),
            JsonValueKind.Number when configType.TryGetInt32(out var value) => Enum.GetName(typeof(EConfigType), value),
            _ => null
        };
        if (typeName.IsNullOrWhiteSpace())
            throw new JsonException("Server ConfigType is missing or invalid.");

        if (typeName.Equals("SSR", StringComparison.OrdinalIgnoreCase))
            typeName = nameof(EConfigType.ShadowsocksR);
        var type = ServerHelper.GetTypeByTypeName(typeName);
        if (type == typeof(ShadowsocksRServer))
        {
            var ssrOptions = new JsonSerializerOptions(options)
            {
                PropertyNameCaseInsensitive = true,
                NumberHandling = options.NumberHandling | JsonNumberHandling.AllowReadingFromString
            };
            var server = jsonElement.Deserialize(type, ssrOptions) as ShadowsocksRServer
                ?? throw new JsonException("ShadowsocksR server data is missing or invalid.");
            if (string.IsNullOrWhiteSpace(server.Address) && TryGetProperty(jsonElement, "Hostname", out var hostname) && hostname.ValueKind == JsonValueKind.String)
                server.Address = hostname.GetString();
            if (!TryGetProperty(jsonElement, nameof(Server.Remarks), out _) &&
                TryGetProperty(jsonElement, "Remark", out var remark) && remark.ValueKind == JsonValueKind.String)
                server.Remarks = remark.GetString();
            return server;
        }
        return (Server)jsonElement.Deserialize(type, options)!;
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

    public override void Write(Utf8JsonWriter writer, Server value, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize<object>(writer, value, options);
    }
}
