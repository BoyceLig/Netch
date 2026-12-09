using Netch.Models;
using System.Net;

namespace Netch.Utils;

public static class SubscriptionUtil
{
    private static readonly object ServerLock = new();

    // Keep UI notification separate so non-UI callers can exercise the same update path.
    internal static Action<string, bool> NotifyUpdate { get; set; } =
        (message, info) => Global.MainForm.NotifyTip(message, info: info);

    public static Subscription? FindSubscription(Server? server)
    {
        return FindSubscriptionByGroup(server?.Group);
    }

    private static Subscription? FindSubscriptionByGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group) || group == Constants.DefaultGroup)
            return null;

        Subscription? match = null;
        foreach (var subscription in Global.Settings.Subscription)
        {
            if (subscription.Remark != group)
                continue;

            if (match != null)
                return null;

            match = subscription;
        }

        return match;
    }

    public static Task UpdateServersAsync(string? proxyServer = default)
    {
        return Task.WhenAll(Global.Settings.Subscription.ToArray()
            .Select((item, index) => UpdateServerAsync(item, index + 1, proxyServer)));
    }

    public static Task<bool> UpdateSubscriptionAsync(Subscription subscription, string? proxyServer = null)
    {
        var index = Global.Settings.Subscription.FindIndex(item => ReferenceEquals(item, subscription));
        return index < 0 ? Task.FromResult(false) : UpdateServerAsync(subscription, index + 1, proxyServer);
    }

    private static async Task<bool> UpdateServerAsync(Subscription item, int subscriptionIndex, string? proxyServer)
    {
        if (!item.Enable || !ReferenceEquals(FindSubscriptionByGroup(item.Remark), item))
            return false;

        try
        {
            var count = await UpdateServerCoreAsync(item, subscriptionIndex, proxyServer);
            if (count == 0)
                return false;

            NotifyUpdate(i18N.TranslateFormat("Update {1} server(s) from {0}", item.Remark, count), true);
            return true;
        }
        catch (Exception e)
        {
            Log.Warning("Subscription update failed. Index: {SubscriptionIndex}, error: {ErrorType}, HTTP error: {HttpError}",
                subscriptionIndex, e.GetType().Name, (e as HttpRequestException)?.HttpRequestError);
            var message = e is MessageException ? e.Message : i18N.Translate("Could not update subscription. See the application log for details.");
            NotifyUpdate($"{i18N.TranslateFormat("Update servers failed from {0}", item.Remark)}\n{message}", false);
            return false;
        }
    }

    private static async Task<int> UpdateServerCoreAsync(Subscription item, int subscriptionIndex, string? proxyServer)
    {
        var settings = Global.Settings;
        var remark = item.Remark;
        var link = item.Link;
        var userAgent = item.UserAgent;
        var (code, result, mediaType) = await WebUtil.DownloadStringWithMediaTypeAsync(link, userAgent, proxyServer);
        Log.Information("Subscription response. Index: {SubscriptionIndex}, HTTP: {StatusCode}, Content-Type: {MediaType}, length: {ContentLength}, custom UA: {CustomUserAgent}, proxy: {UseProxy}",
            subscriptionIndex, (int)code, mediaType, result.Length, !string.IsNullOrWhiteSpace(userAgent), !string.IsNullOrWhiteSpace(proxyServer));
        if (code != HttpStatusCode.OK)
            throw new MessageException(i18N.TranslateFormat("Subscription returned HTTP {0}. Existing servers were kept.", (int)code));

        var structuredText = result;
        if (result.Length <= ClashSubscriptionParser.MaxDocumentCharacters &&
            !result.Contains("://", StringComparison.Ordinal))
        {
            try { structuredText = ShareLink.URLSafeBase64Decode(result); }
            catch (FormatException) { }
        }
        if (ClashSubscriptionParser.TryParse(structuredText, out var servers, out var clashSummary))
        {
            Log.Information("Subscription parse result. Index: {SubscriptionIndex}, servers: {ServerCount}, input: {InputKind}, proxies: {ProxyCount}, rejected proxies: {RejectedProxyCount}, unsupported proxies: {UnsupportedProxyCount}, invalid document: {InvalidDocument}, nodes with subscription DNS: {DnsCount}",
                subscriptionIndex, servers.Count, clashSummary.InputKind, clashSummary.ProxyCount,
                clashSummary.RejectedProxyCount, clashSummary.UnsupportedProxyCount, clashSummary.InvalidDocument,
                servers.Count(server => server.SubscriptionDns.IsNotEmpty()));
        }
        else
        {
            servers = ShareLink.ParseText(result, out var summary);
            Log.Information("Subscription parse result. Index: {SubscriptionIndex}, servers: {ServerCount}, input: {InputKind}, Base64: {Base64Decoded}, non-link lines: {NonLinkCount}, rejected links: {RejectedLinkCount}",
                subscriptionIndex, servers.Count, summary.InputKind, summary.Base64Decoded, summary.NonLinkCount, summary.RejectedLinkCount);
        }
        if (servers.Count == 0)
            throw new MessageException(i18N.Translate("Subscription returned no recognizable server links. Existing servers were kept."));

        foreach (var server in servers)
            server.Group = remark;

        lock (ServerLock)
        {
            // A subscription may have been edited, disabled or removed while downloading.
            if (!ReferenceEquals(settings, Global.Settings) || !item.Enable || item.Remark != remark ||
                item.Link != link || item.UserAgent != userAgent || !ReferenceEquals(FindSubscriptionByGroup(remark), item))
                return 0;

            var previousNodes = settings.Server.Where(server => server.Group == remark)
                .ToLookup(server => (server.ConfigType, server.Remarks, server.Address, server.Port));
            foreach (var server in servers)
            {
                var previous = previousNodes[(server.ConfigType, server.Remarks, server.Address, server.Port)];
                if (previous.Count() == 1)
                {
                    var old = previous.Single();
                    if (server.ClashProxy != null && old.ClashProxy != null)
                        server.Core = old.Core;
                    server.MihomoOptions = old.MihomoOptions?.DeepClone().AsObject();
                }
            }
            settings.Server.RemoveAll(server => server.Group == remark);
            settings.Server.AddRange(servers);
        }

        return servers.Count;
    }
}
