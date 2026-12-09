using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Services;
using Netch.Utils;

namespace Netch.Servers;

public class HttpUtil : ServerUtilBase, IServerUtil
{
    public ushort Priority { get; } = 1;

    public string TypeName { get; } = EConfigType.HTTP.ToString();

    public string FullName { get; } = EConfigType.HTTP.ToString();

    public string ShortName { get; } = "HT";

    public string[] UriScheme { get; } = { Constants.ProtocolTypes[EConfigType.HTTP], "https" };

    public Type ServerType { get; } = typeof(HttpServer);

    public void Edit(Server s)
    {
        using var form = new HttpForm((HttpServer)s);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new HttpForm();
        form.ShowDialog();
    }

    public string GetShareLink(Server s)
    {
        var tls = string.Equals(s.StreamSecurity, Constants.StreamSecurity, StringComparison.OrdinalIgnoreCase);
        var query = new Dictionary<string, string>();
        if (tls)
            ToUriQueryLite(s, ref query);
        if (s.ProtoExtra.HttpHeaders.IsNotEmpty())
            query["headers"] = Utils.Utils.UrlEncode(s.ProtoExtra.HttpHeaders);

        var userInfo = !string.IsNullOrEmpty(s.Username) || !string.IsNullOrEmpty(s.Password)
            ? EncodeUserInfo(s.Username, s.Password)
            : string.Empty;
        var remark = s.Remarks.IsNullOrEmpty() ? string.Empty : $"#{Utils.Utils.UrlEncode(s.Remarks)}";
        return ToUri(tls ? "https://" : "http://", s.Address, s.Port, userInfo, query, remark);
    }

    public IServerController GetController()
    {
        return new SocksController();
    }

    public IEnumerable<Server> ParseUri(string text)
    {
        var url = Utils.Utils.TryUri(text);
        if (url == null || url.Port <= 0 || string.IsNullOrEmpty(url.IdnHost))
            return [];

        var server = new HttpServer(url.IdnHost, (ushort)url.Port)
        {
            Remarks = url.GetComponents(UriComponents.Fragment, UriFormat.Unescaped)
        };
        (server.Username, server.Password) = DecodeUserInfo(url.UserInfo);
        var query = Utils.Utils.ParseQueryString(url.Query);
        if (url.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            query["security"] = Constants.StreamSecurity;
        ResolveUriQuery(query, ref server);
        server.ProtoExtra.HttpHeaders = GetQueryDecoded(query, "headers");
        return [server];
    }

    public bool CheckServer(Server s)
    {
        return true;
    }
}
