namespace Netch.Utils;

/// <summary>
///     TCP 保活参数的有效值。节点级显式设置优先于全局设置；均未开启时为 null 表示不写入核心。
/// </summary>
public sealed record KeepAliveOptions(bool Enabled, int Idle, int Interval)
{
    private const int MinSeconds = 1;
    private const int MaxSeconds = 86_400;

    /// <summary>解析某节点的最终保活参数。解析出的非法秒数会被夹到合法区间，不会抛异常。</summary>
    public static KeepAliveOptions Resolve(Models.Server server)
    {
        var enabled = server.TcpKeepAlive ?? Global.Settings.TcpKeepAliveEnabled;
        var idle = server.TcpKeepAliveIdle ?? Global.Settings.TcpKeepAliveIdle;
        var interval = server.TcpKeepAliveInterval ?? Global.Settings.TcpKeepAliveInterval;
        return new KeepAliveOptions(enabled, Clamp(idle), Clamp(interval));
    }

    private static int Clamp(int seconds) => Math.Clamp(seconds < MinSeconds ? MinSeconds : seconds, MinSeconds, MaxSeconds);
}
