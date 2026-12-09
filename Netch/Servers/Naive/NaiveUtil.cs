using Netch.Enums;
using Netch.Interfaces;
using Netch.Models;
using Netch.Utils;

namespace Netch.Servers;

public sealed class NaiveUtil : SingboxUtilBase, IServerUtil
{
    public ushort Priority { get; } = 7;
    public string TypeName { get; } = nameof(EConfigType.Naive);
    public string FullName { get; } = "NaiveProxy";
    public string ShortName { get; } = "Naive";
    public string[] UriScheme { get; } = ["naive", "naive+https", "naive+quic"];
    public Type ServerType { get; } = typeof(NaiveServer);

    public void Edit(Server s)
    {
        using var form = new SingboxServerForm(s, EConfigType.Naive);
        form.ShowDialog();
    }

    public void Create()
    {
        using var form = new SingboxServerForm(null, EConfigType.Naive);
        form.ShowDialog();
    }

    public string GetShareLink(Server s)
    {
        var query = TlsQuery(s);
        if (s.ProtoExtra.InsecureConcurrency is > 0)
            query["insecure-concurrency"] = s.ProtoExtra.InsecureConcurrency.Value.ToString();
        if (s.ProtoExtra.CongestionControl.IsNotEmpty())
            query["congestion_control"] = Utils.Utils.UrlEncode(s.ProtoExtra.CongestionControl);
        if (s.ProtoExtra.Uot == true)
            query["uot"] = "1";
        var userInfo = !string.IsNullOrEmpty(s.Username)
            ? EncodeUserInfo(s.Username, s.Password)
            : Utils.Utils.UrlEncode(s.Password ?? string.Empty);
        var scheme = s.ProtoExtra.NaiveQuic == true ? "naive+quic://" : "naive+https://";
        var remark = s.Remarks.IsNullOrEmpty() ? string.Empty : $"#{Utils.Utils.UrlEncode(s.Remarks)}";
        return ToUri(scheme, s.Address, s.Port, userInfo, query, remark);
    }

    public IServerController GetController() => new SingboxController();

    public IEnumerable<Server> ParseUri(string text)
    {
        var url = Utils.Utils.TryUri(text);
        if (url == null) return [];
        var server = new NaiveServer()
        {
            Address = url.IdnHost,
            Port = url.Port > 0 ? url.Port : 443,
            Remarks = url.GetComponents(UriComponents.Fragment, UriFormat.Unescaped),
            StreamSecurity = Constants.StreamSecurity
        };
        if (url.Scheme.Contains("quic", StringComparison.OrdinalIgnoreCase)) server.ProtoExtra.NaiveQuic = true;
        (server.Username, server.Password) = DecodeUserInfo(url.UserInfo, passwordOnly: true);
        var query = Utils.Utils.ParseQueryString(url.Query);
        ResolveTlsQuery(query, server);
        server.ProtoExtra.CongestionControl = GetQueryDecoded(query, "congestion_control");
        server.ProtoExtra.Uot = GetQueryValue(query, "uot") == "1";
        if (int.TryParse(GetQueryValue(query, "insecure-concurrency"), out var concurrency) && concurrency > 0)
            server.ProtoExtra.InsecureConcurrency = concurrency;
        return [server];
    }

    public bool CheckServer(Server s) => s.Address.IsNotEmpty() && s.Port > 0 && s.Password.IsNotEmpty();
}
