using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Netch.Enums;
using Netch.Models;

namespace Netch.Servers;

public sealed class MihomoServer : Server
{
    private JsonObject _proxy = new();

    public override EConfigType ConfigType => EConfigType.Mihomo;

    [JsonPropertyOrder(int.MinValue + 1)]
    public JsonObject Proxy
    {
        get => _proxy;
        set => LoadProxy(value);
    }

    public void LoadProxy(JsonObject? proxy)
    {
        _proxy = proxy?.DeepClone().AsObject() ?? new JsonObject();
        Remarks = MihomoProxySupport.GetString(_proxy, "name") ?? string.Empty;
        Address = MihomoProxySupport.GetString(_proxy, "server") ?? string.Empty;
        Port = MihomoProxySupport.GetPort(_proxy) ??
            (MihomoProxySupport.GetString(_proxy, "type") == "openvpn" ? 1194 : 0);
    }

    internal void CloneProxy() => _proxy = _proxy.DeepClone().AsObject();

    public override string MaskedData()
    {
        var type = MihomoProxySupport.GetString(Proxy, "type");
        return MihomoProxySupport.IsSupported(type) ? $"{ConfigType} {type}" : ConfigType.ToString();
    }
}
