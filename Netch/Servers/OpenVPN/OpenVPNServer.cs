using Netch.Enums;

namespace Netch.Servers;

public sealed class OpenVPNServer : SingboxServerBase
{
    public override EConfigType ConfigType { get; } = EConfigType.OpenVPN;

    public override string MaskedData() => "Endpoint";
}
