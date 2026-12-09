using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public sealed class OpenConnectUtil : SingboxUtilBase, IServerUtil
{
    public ushort Priority { get; } = 12;
    public string TypeName { get; } = nameof(EConfigType.OpenConnect);
    public string FullName { get; } = "OpenConnect";
    public string ShortName { get; } = "OC";
    public string[] UriScheme { get; } = [];
    public Type ServerType { get; } = typeof(OpenConnectServer);

    public void Edit(Server server)
    {
        using var form = new EndpointServerForm(server, EConfigType.OpenConnect);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new EndpointServerForm(null, EConfigType.OpenConnect);
        form.ShowDialog();
    }
    public string GetShareLink(Server server) => ShareLink.GetNetchLink(server);
    public IServerController GetController() => new SingboxController();
    public IEnumerable<Server> ParseUri(string text) => [];

    public bool CheckServer(Server server) => server is OpenConnectServer vpn &&
        vpn.Address.IsNotEmpty() && vpn.Port is > 0 and <= 65535;
}
