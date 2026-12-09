using System.Text.Json;
using Netch.Enums;

namespace Netch.Models;

/// <summary>
///     用于读取和写入的配置的类
/// </summary>
public class Setting
{
    /// <summary>
    ///     节点地址预解析使用的 DNS 服务器地址，取 <see cref="OutboundDNSs"/> 的首条（保留字段，随列表同步）。
    /// </summary>
    public string OutboundDNS { get; set; } = "223.5.5.5";
    /// <summary>
    ///     DNS 覆写服务器（主 DNS）：DNS 覆写开启时用于解析上网域名；
    ///     覆写关闭且订阅没有 DNS 时作为兜底。首条同时作为节点地址预解析的服务器。
    /// </summary>
    public List<string> OutboundDNSs { get; set; } = ["223.5.5.5", "119.29.29.29"];
    /// <summary>
    ///     是否让 <see cref="OutboundDNSs"/> 参与节点服务器地址的解析：
    ///     true 时核心收到域名（由核心用 DNS 服务器解析）或由 Netch 预解析成 IP（见 <see cref="OutboundDNS_UseDomainName"/>）；
    ///     false 时节点地址原样交给核心，按核心默认方式处理。
    /// </summary>
    public bool OutboundDNS_Enabled { get; set; } = false;
    /// <summary>true 时核心收到域名，false 时 Netch 先把节点地址解析成 IP。</summary>
    public bool OutboundDNS_UseDomainName { get; set; } = true;

    /// <summary>
    ///     DNS 覆写主开关。
    ///     开启：无论订阅是否自带 DNS，一律使用 <see cref="OutboundDNSs"/> 解析上网域名（对 Xray / sing-box / Mihomo 生效）。
    ///     关闭：优先使用订阅自带的 DNS；订阅没有 DNS 的节点仍使用 <see cref="OutboundDNSs"/>。
    /// </summary>
    public bool DnsOverride { get; set; } = false;

    /// <summary>
    ///     引导 DNS（default-nameserver）：用于解析 <see cref="OutboundDNSs"/> 中 DoH / DoT 服务器自身的域名。
    /// </summary>
    public List<string> DnsBootstrapServers { get; set; } = ["223.5.5.5", "119.29.29.29"];

    /// <summary>
    ///     全局 TCP 保活开关。开启后向代理核心写入 keep-alive 参数，避免长时间空闲连接被
    ///     NAT / 防火墙回收后重新握手。默认关闭，保持既有连接行为不变。
    /// </summary>
    public bool TcpKeepAliveEnabled { get; set; } = false;

    /// <summary>
    ///     TCP 空闲多久后开始保活探测（秒），对应 Clash keep-alive-idle / sing-box tcp_keep_alive
    /// </summary>
    public int TcpKeepAliveIdle { get; set; } = 15;

    /// <summary>
    ///     TCP 保活探测间隔（秒），对应 Clash keep-alive-interval / sing-box tcp_keep_alive_interval
    /// </summary>
    public int TcpKeepAliveInterval { get; set; } = 15;

    public string MihomoLogLevel { get; set; } = "info";
    public bool MihomoIpv6 { get; set; } = true;

    public RedirectorConfig Redirector { get; set; } = new();

    /// <summary>
    ///     服务器列表
    /// </summary>
    public List<Server> Server { get; set; } = new();

    public AioDNSConfig AioDNS { get; set; } = new();

    /// <summary>
    ///     是否检查 Beta 更新
    /// </summary>
    public bool CheckBetaUpdate { get; set; } = false;

    /// <summary>
    ///     是否打开软件时检查更新
    /// </summary>
    public bool CheckUpdateWhenOpened { get; set; } = true;

    /// <summary>
    ///     测试所有服务器心跳/秒
    /// </summary>
    public int DetectionTick { get; set; } = 10;

    /// <summary>
    ///     是否关闭窗口时退出
    /// </summary>
    public bool ExitWhenClosed { get; set; } = false;

    /// <summary>
    ///     HTTP 本地端口
    /// </summary>
    public ushort HTTPLocalPort { get; set; } = 2802;

    /// <summary>
    ///     语言设置
    /// </summary>
    public string Language { get; set; } = "System";

    /// <summary>
    ///     HTTP 和 Socks5 本地代理地址
    /// </summary>
    public string LocalAddress { get; set; } = "127.0.0.1";

    /// <summary>
    ///     是否启动后自动最小化
    /// </summary>
    public bool MinimizeWhenStarted { get; set; } = false;

    /// <summary>
    ///     模式选择位置
    /// </summary>
    public int ModeComboBoxSelectedIndex { get; set; } = -1;

    /// <summary>
    ///     快捷配置数量
    /// </summary>
    public int ProfileCount { get; set; } = 4;

    /// <summary>
    ///     已保存的快捷配置
    /// </summary>
    public List<Profile> Profiles { get; set; } = new();

    /// <summary>
    ///     配置最大列数
    /// </summary>
    public byte ProfileTableColumnCount { get; set; } = 5;

    /// <summary>
    ///     网页请求超时 毫秒
    /// </summary>
    public int RequestTimeout { get; set; } = 10000;

    /// <summary>
    ///     是否开机启动软件
    /// </summary>
    public bool RunAtStartup { get; set; } = false;

    /// <summary>
    ///     服务器选择位置
    /// </summary>
    public int ServerComboBoxSelectedIndex { get; set; } = -1;

    /// <summary>
    ///     服务器测试方式 false.ICMPing true.TCPing
    /// </summary>
    public bool ServerTCPing { get; set; } = true;

    /// <summary>
    ///     Socks5 本地端口
    /// </summary>
    public ushort Socks5LocalPort { get; set; } = 2801;

    /// <summary>
    ///     启动后延迟测试间隔/秒
    /// </summary>
    public int StartedPingInterval { get; set; } = -1;

    /// <summary>
    ///     是否打开软件时启动加速
    /// </summary>
    public bool StartWhenOpened { get; set; } = false;

    /// <summary>
    ///     是否退出时停止
    /// </summary>
    public bool StopWhenExited { get; set; } = false;

    /// <summary>
    ///     STUN测试服务器
    /// </summary>
    public string STUN_Server { get; set; } = "stun.syncthing.net";

    /// <summary>
    ///     STUN测试服务器
    /// </summary>
    public int STUN_Server_Port { get; set; } = 3478;

    /// <summary>
    ///     订阅链接列表
    /// </summary>
    public List<Subscription> Subscription { get; set; } = new();

    public List<string> SubscriptionUserAgentHistory { get; set; } = new();

    /// <summary>
    ///     TUNTAP 适配器配置
    /// </summary>
    public TUNConfig TUNTAP { get; set; } = new();

    /// <summary>
    ///     是否打开软件时更新订阅
    /// </summary>
    public bool UpdateServersWhenOpened { get; set; } = false;

    /// <summary>
    ///     节点自动选择时优先使用的核心
    /// </summary>
    public ECoreType DefaultCore { get; set; } = ECoreType.Auto;

    public V2rayConfig V2RayConfig { get; set; } = new();
    public SingboxConfig SingboxConfig { get; set; } = new();
    public HysteriaItem HysteriaItem { get; set; } = new();
    public bool NoSupportDialog { get; set; } = false;

    /// <summary>
    ///     加速期间提升 Netch 与代理核心进程优先级，并关闭 Windows 电源节流（EcoQoS）
    /// </summary>
    public bool GameProcessBoost { get; set; } = true;

    #region Migration

    [Obsolete]
    public JsonElement SubscribeLink
    {
        set
        {
            if (Subscription == null! || !Subscription.Any())
                Subscription = value.Deserialize<List<Subscription>>()!;
        }
    }

    #endregion

    public Setting DeepCopy()
    {
        var options = Global.NewCustomJsonSerializerOptions();
        options.Converters.Add(new Netch.JsonConverter.ServerConverterWithTypeDiscriminator());
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return JsonSerializer.Deserialize<Setting>(JsonSerializer.Serialize(this, options), options)
            ?? throw new MessageException("无法创建设置编辑副本。");
    }

    /// <summary>Isolated editable preferences without copying live node, subscription, or profile snapshots.</summary>
    public Setting CreatePreferencesDraft()
    {
        var preferences = ShallowCopy();
        preferences.Server = new List<Server>();
        preferences.Subscription = new List<Subscription>();
        preferences.Profiles = new List<Profile>();
        return preferences.DeepCopy();
    }

    public Setting ShallowCopy()
    {
        return (Setting)MemberwiseClone();
    }

    public Setting WithPreferencesFrom(Setting preferences)
    {
        var result = ShallowCopy();
        // Lists and selection indices can change while the settings dialog is open.
        // Keep the live objects instead of publishing the dialog's old snapshot.
        foreach (var property in typeof(Setting).GetProperties())
        {
            if (!property.CanRead || !property.CanWrite || property.Name is nameof(Server) or nameof(Subscription) or nameof(SubscriptionUserAgentHistory)
                or nameof(Profiles) or nameof(ServerComboBoxSelectedIndex) or nameof(ModeComboBoxSelectedIndex))
                continue;
            property.SetValue(result, property.GetValue(preferences));
        }
        return result;
    }

    public void Set(Setting value)
    {
        foreach (var p in typeof(Setting).GetProperties())
            p.SetValue(this, p.GetValue(value));
    }
}

[Serializable]
public class HysteriaItem
{
    public int UpMbps { get; set; } = 0;
    public int DownMbps { get; set; } = 0;
    public int HopInterval { get; set; } = 30;
}
