using Netch.Controllers;

namespace Netch.Utils;

public static class SubscriptionUserAgents
{
    public const string Clash = "clash.meta";
    public const string V2rayN = "v2rayN/7.25.6";
    public static string Browser => WebUtil.DefaultUserAgent;
    public static string Netch => $"{UpdateChecker.Name}/{UpdateChecker.Version}";
}
