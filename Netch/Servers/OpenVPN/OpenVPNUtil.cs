using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public sealed class OpenVPNUtil : SingboxUtilBase, IServerUtil
{
    public ushort Priority { get; } = 11;
    public string TypeName { get; } = nameof(EConfigType.OpenVPN);
    public string FullName { get; } = "OpenVPN Client";
    public string ShortName { get; } = "OpenVPN";
    public string[] UriScheme { get; } = [];
    public Type ServerType { get; } = typeof(OpenVPNServer);

    public void Edit(Server server)
    {
        using var form = new EndpointServerForm(server, EConfigType.OpenVPN);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new EndpointServerForm(null, EConfigType.OpenVPN);
        form.ShowDialog();
    }
    public string GetShareLink(Server server) => ShareLink.GetNetchLink(server);
    public IServerController GetController() => new SingboxController();
    public IEnumerable<Server> ParseUri(string text) => [];

    public bool CheckServer(Server server) => server is OpenVPNServer vpn &&
        vpn.Address.IsNotEmpty() && vpn.Port is > 0 and <= 65535;
}
