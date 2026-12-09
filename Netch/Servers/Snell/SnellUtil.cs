using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public sealed class SnellUtil : SingboxUtilBase, IServerUtil
{
    public ushort Priority { get; } = 10;
    public string TypeName { get; } = nameof(EConfigType.Snell);
    public string FullName { get; } = "Snell";
    public string ShortName { get; } = "Snell";
    // Snell has no URI scheme in Netch. Share links use the native Netch envelope.
    public string[] UriScheme { get; } = [];
    public Type ServerType { get; } = typeof(SnellServer);

    public void Edit(Server server)
    {
        using var form = new SnellForm((SnellServer)server);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new SnellForm();
        form.ShowDialog();
    }
    public string GetShareLink(Server server) => ShareLink.GetNetchLink(server);
    public IServerController GetController() => new SingboxController();
    public IEnumerable<Server> ParseUri(string text) => [];

    public bool CheckServer(Server server) => server is SnellServer snell &&
        snell.Address.IsNotEmpty() && snell.Port is > 0 and <= 65535 &&
        snell.Password.IsNotEmpty() && snell.Version is 4 or 6;
}
