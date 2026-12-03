using Netch.Models;
using System.Net;

namespace Netch.Utils;

public static class SubscriptionUtil
{
    private static readonly object ServerLock = new();

    public static Task UpdateServersAsync(string? proxyServer = default)
    {
        return Task.WhenAll(Global.Settings.Subscription.Select((item, index) => UpdateServerAsync(item, index + 1, proxyServer)));
    }

    private static async Task UpdateServerAsync(Subscription item, int subscriptionIndex, string? proxyServer)
    {
        if (!item.Enable)
            return;

        try
        {
            var count = await UpdateServerCoreAsync(item, subscriptionIndex, proxyServer);
            Global.MainForm.NotifyTip(i18N.TranslateFormat("Update {1} server(s) from {0}", item.Remark, count));
        }
        catch (Exception e)
        {
            Log.Warning("Subscription update failed. Index: {SubscriptionIndex}, error: {ErrorType}, HTTP error: {HttpError}",
                subscriptionIndex, e.GetType().Name, (e as HttpRequestException)?.HttpRequestError);
            var message = e is MessageException ? e.Message : i18N.Translate("Could not update subscription. See the application log for details.");
            Global.MainForm.NotifyTip($"{i18N.TranslateFormat("Update servers failed from {0}", item.Remark)}\n{message}", info: false);
        }
    }

    private static async Task<int> UpdateServerCoreAsync(Subscription item, int subscriptionIndex, string? proxyServer)
    {
        var (code, result, mediaType) = await WebUtil.DownloadStringWithMediaTypeAsync(item.Link, item.UserAgent, proxyServer);
        Log.Information("Subscription response. Index: {SubscriptionIndex}, HTTP: {StatusCode}, Content-Type: {MediaType}, length: {ContentLength}, custom UA: {CustomUserAgent}, proxy: {UseProxy}",
            subscriptionIndex, (int)code, mediaType, result.Length, !string.IsNullOrWhiteSpace(item.UserAgent), !string.IsNullOrWhiteSpace(proxyServer));
        if (code != HttpStatusCode.OK)
            throw new MessageException(i18N.TranslateFormat("Subscription returned HTTP {0}. Existing servers were kept.", (int)code));

        var servers = ShareLink.ParseText(result, out var summary);
        Log.Information("Subscription parse result. Index: {SubscriptionIndex}, servers: {ServerCount}, input: {InputKind}, Base64: {Base64Decoded}, non-link lines: {NonLinkCount}, rejected links: {RejectedLinkCount}",
            subscriptionIndex, servers.Count, summary.InputKind, summary.Base64Decoded, summary.NonLinkCount, summary.RejectedLinkCount);
        if (servers.Count == 0)
            throw new MessageException(i18N.Translate("Subscription returned no recognizable server links. Existing servers were kept."));

        foreach (var server in servers)
            server.Group = item.Remark;

        lock (ServerLock)
        {
            Global.Settings.Server.RemoveAll(server => server.Group == item.Remark);
            Global.Settings.Server.AddRange(servers);
        }

        return servers.Count;
    }
}