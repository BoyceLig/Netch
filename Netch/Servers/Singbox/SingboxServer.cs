using Netch.Enums;
using Netch.Models;

namespace Netch.Servers;

public abstract class SingboxServerBase : Server
{
    protected SingboxServerBase()
    {
        StreamSecurity = Constants.StreamSecurity;
    }

    public override string MaskedData()
    {
        return ConfigType == EConfigType.MASQUE ? $"User: {Username}" : "TLS";
    }
}

public sealed class NaiveServer : SingboxServerBase
{
    public override EConfigType ConfigType => EConfigType.Naive;
}

public sealed class MASQUEServer : SingboxServerBase
{
    public override EConfigType ConfigType => EConfigType.MASQUE;
}
