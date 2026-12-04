using Netch.Enums;
using Netch.Models;

namespace Netch.Servers;

public sealed class ShadowsocksRServer : Server
{
    public override EConfigType ConfigType => EConfigType.ShadowsocksR;

    public string EncryptMethod { get; set; } = "aes-128-cfb";
    public string Protocol { get; set; } = "origin";
    public string ProtocolParam { get; set; } = string.Empty;
    public string OBFS { get; set; } = "plain";
    public string OBFSParam { get; set; } = string.Empty;
    public bool UdpEnabled { get; set; } = true;

    public override string MaskedData() => $"{EncryptMethod} + {Protocol} + {OBFS}";
}
