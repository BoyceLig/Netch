using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public sealed class MihomoUtil : IServerUtil
{
    public ushort Priority { get; } = 16;
    public string TypeName { get; } = nameof(EConfigType.Mihomo);
    public string FullName { get; } = "Mihomo";
    public string ShortName { get; } = "Mihomo";
    public string[] UriScheme { get; } = [];
    public Type ServerType { get; } = typeof(MihomoServer);

    public void Edit(Server server)
    {
        using var form = new MihomoServerForm((MihomoServer)server);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new MihomoServerForm();
        form.ShowDialog();
    }
    public string GetShareLink(Server server) => ShareLink.GetNetchLink(server);
    public IServerController GetController() => new MihomoController();
    public IEnumerable<Server> ParseUri(string text) => [];

    public bool CheckServer(Server server)
    {
        if (server is not MihomoServer mihomo)
            return false;
        try
        {
            MihomoProxySupport.Validate(MihomoConfigUtils.BuildProxy(mihomo));
            return true;
        }
        catch (MessageException)
        {
            return false;
        }
    }
}
