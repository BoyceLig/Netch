using Netch.Enums;

namespace Netch.Servers;

public sealed class SnellServer : SingboxServerBase
{
    public override EConfigType ConfigType { get; } = EConfigType.Snell;

    public int Version { get; set; } = 4;
    public string UserKey { get; set; } = string.Empty;
    public string ObfsMode { get; set; } = string.Empty;
    public string ObfsHost { get; set; } = string.Empty;
    public bool Reuse { get; set; }
    public string Mode { get; set; } = string.Empty;

    public override string MaskedData() => $"v{Version}";
}
