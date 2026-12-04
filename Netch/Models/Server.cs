using Netch.Enums;
using Netch.Servers;
using Netch.Utils;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace Netch.Models;

public enum DelayTestState
{
    Untested,
    Testing,
    Reachable,
    Unreachable,
    Error
}

public abstract class Server : ICloneable
{
    private int _delay = -1;
    private int _lastCompletedDelay = -1;
    private int _pingGeneration;
    private object _delayLock = new();

    /// <summary>
    ///     Direct TCP/ICMP delay in milliseconds, or a legacy negative state code.
    /// </summary>
    [JsonIgnore]
    public int Delay => Volatile.Read(ref _delay);

    [JsonIgnore]
    public DelayTestState DelayState => Delay switch
    {
        -1 => DelayTestState.Untested,
        -3 => DelayTestState.Testing,
        -2 => DelayTestState.Unreachable,
        < 0 => DelayTestState.Error,
        _ => DelayTestState.Reachable
    };

    public event EventHandler? DelayChanged;

    /// <summary>
    ///     组
    /// </summary>
    public string Group { get; set; } = Constants.DefaultGroup;

    public int ConfigVersion { get; set; }
    public string Subid { get; set; }
    public bool IsSub { get; set; } = true;
    public int? PreSocksPort { get; set; }
    public bool DisplayLog { get; set; } = true;
    public string Remarks { get; set; }
    public string Address { get; set; }
    public int Port { get; set; }
    public string Password { get; set; }
    public string Username { get; set; }
    public string Network { get; set; }
    public string HeaderType { get; set; }
    public string RequestHost { get; set; }
    public string Path { get; set; }
    public string StreamSecurity { get; set; }
    public bool? AllowInsecure { get; set; }
    public string Sni { get; set; }
    public string Alpn { get; set; } = string.Empty;
    public string Fingerprint { get; set; }
    public string PublicKey { get; set; }
    public string ShortId { get; set; }
    public string SpiderX { get; set; }
    public string Mldsa65Verify { get; set; }
    public string Extra { get; set; }
    public bool? MuxEnabled { get; set; }
    public string Cert { get; set; }
    public string CertSha { get; set; }
    public string EchConfigList { get; set; }
    public string EchForceQuery { get; set; }

    public ProtocolExtraItem ProtoExtra { get; set; } = new ProtocolExtraItem();

    public ECoreType Core { get; set; } = ECoreType.Auto;
    public CoreProfileOptions XrayOptions { get; set; } = new();
    public CoreProfileOptions SingboxOptions { get; set; } = new();

    /// <summary>
    ///     倍率
    /// </summary>
    public double Rate { get; } = 1.0;

    /// <summary>
    ///     代理类型
    /// </summary>
    [JsonPropertyOrder(int.MinValue)]
    public abstract EConfigType ConfigType { get; }

    public object Clone()
    {
        var copy = (Server)MemberwiseClone();
        copy._delayLock = new object();
        copy._pingGeneration = 0;
        copy._delay = copy._lastCompletedDelay;
        copy.DelayChanged = null;
        copy.ProtoExtra = ProtoExtra is null ? new ProtocolExtraItem() : ProtoExtra with { };
        copy.XrayOptions = XrayOptions?.Clone() ?? new CoreProfileOptions();
        copy.SingboxOptions = SingboxOptions?.Clone() ?? new CoreProfileOptions();
        return copy;
    }

    /// <summary>
    ///     获取备注
    /// </summary>
    /// <returns>备注</returns>
    public override string ToString()
    {
        var remark = string.IsNullOrWhiteSpace(Remarks) ? $"{Address}:{Port}" : Remarks;

        var shortName = ServerHelper.GetUtilByTypeName(ConfigType.ToString()).ShortName;

        return $"[{shortName}][{Group}] {remark}";
    }

    public abstract string MaskedData();

    /// <summary>
    ///     测试延迟
    /// </summary>
    /// <returns>延迟</returns>
    public async Task<int> PingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int generation;
        lock (_delayLock)
            generation = ++_pingGeneration;
        UpdateDelay(generation, -3);

        try
        {
            var target = CoreConnectionTargets.GetPingTarget(this);
            if (target == null)
                return Complete(-2);
            var destination = await DnsUtils.LookupAsync(hostname: target.Host, dns: Global.Settings.OutboundDNS).WaitAsync(cancellationToken);
            if (destination == null)
                return Complete(-2);

            const int timeout = 1000;
            var tcping = Global.Settings.ServerTCPing;
            var port = target.Port ?? Port;
            if (tcping && port is < 1 or > 65535)
                return Complete(-2);

            async Task<int> PingCoreAsync()
            {
                try
                {
                    return tcping
                        ? await Utils.Utils.TCPingAsync(destination, port, timeout, cancellationToken)
                        : await Utils.Utils.ICMPingAsync(destination, timeout);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    return -4;
                }
            }

            // Take the best of three direct probes; no proxy/authentication test
            // is implied by a reachable TCP port or an ICMP reply.
            var results = await Task.WhenAll(PingCoreAsync(), PingCoreAsync(), PingCoreAsync()).WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var succeeded = results.Where(r => r >= 0 && r < timeout).ToArray();
            return Complete(succeeded.Length > 0 ? succeeded.Min() : results.Any(r => r >= timeout || r == -2) ? -2 : -4);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A canceled connection's probe must not replace a newer result or
            // leave this server permanently marked as testing.
            RestoreDelay(generation);
            throw;
        }
        catch (Exception)
        {
            return Complete(-4);
        }

        int Complete(int delay)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                RestoreDelay(generation);
                cancellationToken.ThrowIfCancellationRequested();
            }
            UpdateDelay(generation, delay);
            return delay;
        }
    }

    private void RestoreDelay(int generation)
    {
        lock (_delayLock)
        {
            if (generation != _pingGeneration || _delay != -3)
                return;
            Volatile.Write(ref _delay, _lastCompletedDelay);
        }
        DelayChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateDelay(int generation, int delay)
    {
        lock (_delayLock)
        {
            if (generation != _pingGeneration)
                return;
            Volatile.Write(ref _delay, delay);
            if (delay != -3)
                _lastCompletedDelay = delay;
        }
        DelayChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<string>? GetAlpn()
    {
        return Alpn.IsNullOrEmpty() ? null : Utils.Utils.String2List(Alpn);
    }

    public string GetNetwork()
    {
        if (Network.IsNullOrEmpty() || !Constants.Networks.Contains(Network))
        {
            return Constants.DefaultNetwork;
        }
        return Network.TrimEx();
    }
}

public record ProtocolExtraItem
{
    // sing-box common
    public bool? Uot { get; set; }
    public string? CongestionControl { get; set; }

    // HTTP / MASQUE headers are stored as one header per line: Name: Value
    public string? HttpHeaders { get; set; }

    // vmess
    public int? AlterId { get; set; }
    public string? VmessSecurity { get; set; }

    // vless
    public string? Flow { get; set; }
    public string? VlessEncryption { get; set; }
    
    // SS
    public string? SsMethod { get; set; }

    // wireguard
    public string? WgPublicKey { get; set; }
    public string? WgPresharedKey { get; set; }
    public string? WgInterfaceAddress { get; set; }
    public string? WgReserved { get; set; }
    public int? WgMtu { get; set; }

    // hysteria2
    /// <summary>
    /// 混淆类型,目前只支持 salamander
    /// </summary>
    public string Obfs { get; set; } = Constants.Hysteria2Obfs[0];
    public string? SalamanderPass { get; set; }
    public int? UpMbps { get; set; }
    public int? DownMbps { get; set; }
    public string? Ports { get; set; }
    public string? HopInterval { get; set; }
    public string? Hy2RealmUrl { get; set; }
    public string? GeckoMinPacketSize { get; set; }
    public string? GeckoMaxPacketSize { get; set; }

    // NaiveProxy
    public int? InsecureConcurrency { get; set; }
    public bool? NaiveQuic { get; set; }

    // MASQUE
    public string? MasquePath { get; set; }
    public string? MasqueHeaders { get; set; }

    // Custom outbound compatibility marker used by v2rayN profiles.
    public bool? IsSingboxEndpoint { get; set; }

    // group profile
    public string? GroupType { get; set; }
    public string? ChildItems { get; set; }
    public string? SubChildItems { get; set; }
    public string? Filter { get; set; }
}

public static class ServerExtension
{
    public static async Task<string> AutoResolveHostnameAsync(this Server server, AddressFamily inet = AddressFamily.Unspecified)
    {
        // ! MainController cached
        return (await DnsUtils.LookupAsync(server.Address, inet))!.ToString();
    }

    public static bool IsInGroup(this Server server)
    {
        return server.Group is not Constants.DefaultGroup;
    }
}
