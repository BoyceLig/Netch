namespace Netch.Utils;

/// <summary>
///     把 Clash 订阅里的 DNS 服务器字符串转换成各核心可接受的格式。
///     Clash 允许在地址后追加 #h3 / #proxy / #ecs 等参数，Netch 不使用这些参数。
/// </summary>
public static class ClashDnsAddress
{
    /// <summary>去掉 # 之后的参数并修剪；system / 空值等不可作为服务器地址的返回 null。</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var value = text.Trim();
        var fragment = value.IndexOf('#');
        if (fragment >= 0)
            value = value[..fragment].Trim();
        if (value.Length == 0 || value.Equals("system", StringComparison.OrdinalIgnoreCase))
            return null;
        return value;
    }

    /// <summary>Xray dns.servers[].address 支持 IP、https://、tls://、udp:// 形式。</summary>
    public static bool TryXray(string? text, out string address)
    {
        address = Normalize(text) ?? string.Empty;
        if (address.Length == 0)
            return false;
        // Xray 不接受 dhcp:// / quic:// 等 Clash 专有形式。
        return !address.StartsWith("dhcp://", StringComparison.OrdinalIgnoreCase) &&
               !address.StartsWith("quic://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>sing-box dns server.type 由地址前缀决定；返回 (type, address)。</summary>
    public static bool TrySingbox(string? text, out string type, out string address)
    {
        address = Normalize(text) ?? string.Empty;
        type = "udp";
        if (address.Length == 0)
            return false;
        if (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { type = "https"; return true; }
        if (address.StartsWith("tls://", StringComparison.OrdinalIgnoreCase)) { type = "tls"; address = address[6..]; return true; }
        if (address.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) { address = address[6..]; return true; }
        if (address.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)) { type = "tcp"; address = address[6..]; return true; }
        if (address.StartsWith("dhcp://", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("quic://", StringComparison.OrdinalIgnoreCase))
            return false;
        return true; // 裸 IP / host:port 走 udp
    }
}
