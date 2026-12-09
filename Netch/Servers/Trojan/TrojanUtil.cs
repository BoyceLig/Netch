using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Services;
using Netch.Utils;

namespace Netch.Servers;

public class TrojanUtil : ServerUtilBase, IServerUtil
{
    public ushort Priority { get; } = 4;

    public string TypeName { get; } = EConfigType.Trojan.ToString();

    public string FullName { get; } = EConfigType.Trojan.ToString();

    public string ShortName { get; } = "TR";

    public string[] UriScheme { get; } = { Constants.ProtocolTypes[EConfigType.Trojan] };

    public Type ServerType { get; } = typeof(TrojanServer);

    public void Edit(Server s)
    {
        using var form = new TrojanForm((TrojanServer)s);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new TrojanForm();
        form.ShowDialog();
    }

    public string GetShareLink(Server s)
    {
        var item = (TrojanServer)s;
        if (item == null)
        {
            return null;
        }
        var remark = string.Empty;
        if (item.Remarks.IsNotEmpty())
        {
            remark = "#" + Utils.Utils.UrlEncode(item.Remarks);
        }
        var dicQuery = new Dictionary<string, string>();
        if (!item.ProtoExtra.Flow.IsNullOrWhiteSpace())
        {
            dicQuery.Add("flow", item.ProtoExtra.Flow);
        }
        ToUriQuery(item, null, ref dicQuery);

        return ToUri(EConfigType.Trojan, item.Address, item.Port, item.Password, dicQuery, remark);
    }

    public IServerController GetController()
    {
        return new V2rayController();
    }

    public IEnumerable<Server> ParseUri(string str)
    {
        TrojanServer item = new();

        var url = Utils.Utils.TryUri(str);
        if (url == null)
        {
            return null;
        }

        item.Address = url.IdnHost;
        item.Port = url.Port;
        item.Remarks = url.GetComponents(UriComponents.Fragment, UriFormat.Unescaped);
        item.Password = Utils.Utils.UrlDecode(url.UserInfo);

        var query = Utils.Utils.ParseQueryString(url.Query);
        item.ProtoExtra.Flow = GetQueryValue(query, "flow");
        ResolveUriQuery(query, ref item);
        if (item.StreamSecurity.IsNullOrEmpty())
        {
            item.StreamSecurity = Constants.StreamSecurity;
        }
        return new[] { item };
    }

    public bool CheckServer(Server s)
    {
        return true;
    }
}