using Netch.Enums;

namespace Netch.Servers;

public sealed class OpenConnectServer : SingboxServerBase
{
    public override EConfigType ConfigType { get; } = EConfigType.OpenConnect;

    public override string MaskedData() => "Endpoint";
}
