using System.Text.Json;
using System.Text.Json.Nodes;
using Netch;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

// DNS 覆写端到端测试：
// 1. 解析真实 Clash 订阅 yaml，构造节点（带订阅 DNS 快照）。
// 2. 在不同覆写开关 / 设置 DNS 组合下生成三核运行配置，断言注入内容。
// 3. 用真实核心二进制（xray -test / sing-box check / mihomo -t）校验配置可用。

var repoRoot = FindRepoRoot();
var coresDir = Path.Combine(repoRoot, "Netch", "bin", "x64", "Debug", "bin");
var outDir = Path.Combine(AppContext.BaseDirectory, "dns-harness-out");
Directory.CreateDirectory(outDir);

var failures = new List<string>();
var checks = 0;

void Expect(bool condition, string message)
{
    checks++;
    if (condition)
        Console.WriteLine($"  PASS {message}");
    else
    {
        Console.WriteLine($"  FAIL {message}");
        failures.Add(message);
    }
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Netch.sln")))
        dir = dir.Parent!;
    return dir?.FullName ?? throw new Exception("repo root not found");
}

string GenerateXray(Server server)
{
    var config = V2rayConfigUtils.GenerateClientConfigAsync(server).GetAwaiter().GetResult();
    var path = Path.Combine(outDir, $"xray-{Guid.NewGuid():N}.json");
    File.WriteAllText(path, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    return path;
}

string GenerateSingbox(Server server)
{
    var config = SingboxConfigUtils.GenerateClientConfigAsync(server).GetAwaiter().GetResult();
    var path = Path.Combine(outDir, $"singbox-{Guid.NewGuid():N}.json");
    File.WriteAllText(path, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    return path;
}

bool RunCore(string exe, string args)
{
    var psi = new System.Diagnostics.ProcessStartInfo
    {
        FileName = Path.Combine(coresDir, exe),
        Arguments = args,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    using var process = System.Diagnostics.Process.Start(psi)!;
    var stdout = process.StandardOutput.ReadToEnd();
    var stderr = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        Console.WriteLine($"    [{exe}] exit {process.ExitCode}\n{stdout}\n{stderr}");
    return process.ExitCode == 0;
}

void ValidateAll(string xrayPath, string singboxPath, string mihomoPath, string label)
{
    checks++;
    var ok = RunCore("xray.exe", $"run -test -c \"{xrayPath}\"") &&
             RunCore("sing-box.exe", $"check -c \"{singboxPath}\"") &&
             RunCore("mihomo.exe", $"-t -f \"{mihomoPath}\" -d \"{coresDir}\"");
    if (ok)
        Console.WriteLine($"  PASS {label}: xray / sing-box / mihomo 配置校验通过");
    else
        failures.Add($"{label}: 真实核心配置校验失败");
}

// ---------- 准备设置 ----------
Global.Settings.DnsBootstrapServers = ["119.29.29.29"];
Global.Settings.OutboundDNS_Enabled = false; // 避免 harness 触发真实网络预解析
Global.Settings.OutboundDNS_UseDomainName = true;

// ---------- 场景数据 ----------
var subscriptionText = File.ReadAllText(@"G:\Users\Boyce\Downloads\Clash_1792739103.yaml");
ClashSubscriptionParser.TryParse(subscriptionText, out var subServers, out var summary);
Console.WriteLine($"订阅解析：{summary.InputKind}，节点 {summary.ProxyCount} 个，有效 {subServers.Count} 个");
Expect(subServers.Count > 0, "订阅解析出有效节点");
var subNode = subServers.FirstOrDefault(s => s is VMessServer) ?? subServers[0];
Expect(subNode.ClashDnsProfile?["dns"] is JsonObject, "节点带有订阅 DNS 快照");

// 域名地址节点的 SubscriptionDns / EffectiveDns（订阅节点地址多为 IP，IP 不需要解析）
const string domainYaml = """
dns:
  enable: true
  nameserver: ["114.114.114.114", "tcp://223.5.5.5"]
proxies:
  - name: dom-node
    type: ss
    server: node.example.com
    port: 443
    cipher: aes-128-gcm
    password: test
""";
ClashSubscriptionParser.TryParse(domainYaml, out var domainServers, out _);
var domainNode = domainServers.Single();
Expect(domainNode.SubscriptionDns == "114.114.114.114, tcp://223.5.5.5",
    $"域名节点 SubscriptionDns 来自订阅（实际 {domainNode.SubscriptionDns}）");
Expect(domainNode.EffectiveDns == domainNode.SubscriptionDns, "覆写默认关闭：EffectiveDns 来自订阅");

// Mihomo 生成器要求节点核心为 Mihomo：用原生 ss 代理包装，并携带相同的 DNS 数据。
MihomoServer MihomoNode(Server source) => new()
{
    Remarks = "mihomo-" + source.Remarks,
    Proxy = new JsonObject
    {
        ["type"] = "ss", ["name"] = "mh-" + source.Remarks,
        ["server"] = "1.2.3.4", ["port"] = 8388,
        ["cipher"] = "aes-128-gcm", ["password"] = "test"
    },
    ClashDnsProfile = source.ClashDnsProfile?.DeepClone().AsObject(),
    DnsServers = source.DnsServers is { Count: > 0 } ? [.. source.DnsServers] : null,
    SubscriptionDns = source.SubscriptionDns
};

string GenerateMihomo(Server server)
{
    var config = MihomoConfigUtils.GenerateClientConfigAsync(MihomoNode(server), Global.Settings.Socks5LocalPort)
        .GetAwaiter().GetResult();
    var path = Path.Combine(outDir, $"mihomo-{Guid.NewGuid():N}.json");
    File.WriteAllText(path, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    return path;
}

Server SimpleNode() => new ShadowsocksServer
{
    Remarks = "harness-ss",
    Address = "1.2.3.4",
    Port = 8388,
    Password = "test",
    ProtoExtra = new ProtocolExtraItem { SsMethod = "aes-128-gcm" }
};

Console.WriteLine();
Console.WriteLine("== S1 覆写开启：设置 DNS 替换订阅 DNS ==");
Global.Settings.DnsOverride = true;
Global.Settings.OutboundDNSs = ["223.5.5.5", "tls://112.74.48.57:10853"];
{
    var xray = JsonNode.Parse(File.ReadAllText(GenerateXray(subNode)))!.AsObject();
    var dns = xray["dns"]!.AsObject();
    var servers = dns["servers"]!.AsArray().Select(n => n!["address"]?.GetValue<string>()).Where(s => s != null).Select(s => s!).ToList();
    Expect(servers.Contains("223.5.5.5") && servers.Contains("tls://112.74.48.57:10853"), "Xray dns.servers 使用设置 DNS");
    Expect(!servers.Contains("114.114.114.114"), "Xray 不再包含订阅的 114.114.114.114");

    var sb = JsonNode.Parse(File.ReadAllText(GenerateSingbox(subNode)))!.AsObject();
    var sbServers = sb["dns"]!["servers"]!.AsArray()
        .Select(n => (server: n!["server"]?.GetValue<string>(), type: n!["type"]?.GetValue<string>())).ToList();
    Expect(sbServers.Any(s => s.server == "223.5.5.5" && s.type == "udp"), "sing-box udp 223.5.5.5");
    Expect(sbServers.Any(s => s.server == "112.74.48.57" && s.type == "tls"), "sing-box tls 112.74.48.57");
    Expect(!sbServers.Any(s => s.server == "114.114.114.114"), "sing-box 不包含订阅的 114.114.114.114");

    var mihomo = JsonNode.Parse(File.ReadAllText(GenerateMihomo(subNode)))!.AsObject();
    var nameservers = mihomo["dns"]!["nameserver"]!.AsArray().ToTextList();
    Expect(nameservers.SequenceEqual(["223.5.5.5", "tls://112.74.48.57:10853"]), "Mihomo dns.nameserver == 设置 DNS");
    Expect(mihomo["dns"]!["default-nameserver"]!.AsArray().ToTextList().SequenceEqual(["119.29.29.29"]), "Mihomo default-nameserver == 引导 DNS");
    Expect(!mihomo["dns"]!.AsObject().ContainsKey("fallback"), "Mihomo 覆写时不保留订阅 fallback");
    Expect(mihomo["dns"]!["enhanced-mode"]!.GetValue<string>() == "redir-host", "Mihomo 强制 redir-host");
    ValidateAll(GenerateXray(subNode), GenerateSingbox(subNode), GenerateMihomo(subNode), "S1");
}

Console.WriteLine();
Console.WriteLine("== S2 覆写关闭：使用订阅自带 DNS ==");
Global.Settings.DnsOverride = false;
{
    var xray = JsonNode.Parse(File.ReadAllText(GenerateXray(subNode)))!.AsObject();
    var servers = xray["dns"]!["servers"]!.AsArray().Select(n => n!["address"]?.GetValue<string>()).Where(s => s != null).Select(s => s!).ToList();
    Expect(servers.Contains("114.114.114.114") && servers.Contains("tcp://223.5.5.5"), "Xray 使用订阅 nameserver");
    Expect(servers.Contains("tls://223.5.5.5:853") && servers.Contains("https://223.5.5.5/dns-query"), "Xray 合并订阅 fallback");

    var mihomo = JsonNode.Parse(File.ReadAllText(GenerateMihomo(subNode)))!.AsObject();
    Expect(mihomo["dns"]!["nameserver"]!.AsArray().ToTextList().SequenceEqual(["114.114.114.114", "tcp://223.5.5.5"]), "Mihomo nameserver == 订阅");
    Expect(mihomo["dns"]!["fallback"]!.AsArray().ToTextList().SequenceEqual(["tls://223.5.5.5:853", "https://223.5.5.5/dns-query"]), "Mihomo fallback == 订阅");
    ValidateAll(GenerateXray(subNode), GenerateSingbox(subNode), GenerateMihomo(subNode), "S2");
}

Console.WriteLine();
Console.WriteLine("== S3 覆写关闭、订阅无 DNS：设置 DNS 兜底 ==");
{
    var node = SimpleNode();
    var xray = JsonNode.Parse(File.ReadAllText(GenerateXray(node)))!.AsObject();
    var servers = xray["dns"]!["servers"]!.AsArray().Select(n => n!["address"]?.GetValue<string>()).Where(s => s != null).Select(s => s!).ToList();
    Expect(servers.Contains("223.5.5.5") && servers.Contains("tls://112.74.48.57:10853"), "Xray 兜底使用设置 DNS");
    ValidateAll(GenerateXray(node), GenerateSingbox(node), GenerateMihomo(node), "S3");
}

Console.WriteLine();
Console.WriteLine("== S4 节点级 DNS 最高优先级（含 # 参数净化） ==");
{
    var node = SimpleNode();
    node.DnsServers = ["9.9.9.9#h3=true"];
    Global.Settings.DnsOverride = true;
    var xray = JsonNode.Parse(File.ReadAllText(GenerateXray(node)))!.AsObject();
    var servers = xray["dns"]!["servers"]!.AsArray().Select(n => n!["address"]?.GetValue<string>()).Where(s => s != null).Select(s => s!).ToList();
    Expect(servers.Contains("9.9.9.9"), "节点 DNS 9.9.9.9 生效");
    Expect(!servers.Contains("223.5.5.5") && !servers.Contains("tls://112.74.48.57:10853"), "覆写开启时设置 DNS 不参与");
    ValidateAll(GenerateXray(node), GenerateSingbox(node), GenerateMihomo(node), "S4");
}

Console.WriteLine();
Console.WriteLine("== S5 订阅 hosts 注入三核 ==");
{
    const string yaml = """
dns:
  enable: true
  nameserver: ["114.114.114.114"]
hosts:
  example.com: 1.2.3.4
  a.example.org: [5.6.7.8, "2001:db8::1"]
proxies:
  - name: vmess-node
    type: vmess
    server: 3.3.3.3
    port: 100
    uuid: 6d4faa1a-7b8c-4f5d-9e0f-1a2b3c4d5e6f
    alterId: 0
    cipher: auto
""";
    ClashSubscriptionParser.TryParse(yaml, out var hostsServers, out _);
    var node = hostsServers.Single();
    Expect(node.ClashDnsProfile!["hosts"] is JsonObject, "快照包含 hosts");

    var xray = JsonNode.Parse(File.ReadAllText(GenerateXray(node)))!.AsObject();
    Expect(xray["dns"]!["hosts"]?["example.com"]?.GetValue<string>() == "1.2.3.4", "Xray dns.hosts 注入");

    var sb = JsonNode.Parse(File.ReadAllText(GenerateSingbox(node)))!.AsObject();
    var answers = sb["dns"]!["rules"]!.AsArray().Select(r => r!.AsObject()).ToList();
    Expect(answers.Any(r => r["action"]?.GetValue<string>() == "predefined"), "sing-box predefined 规则注入");

    var mihomo = JsonNode.Parse(File.ReadAllText(GenerateMihomo(node)))!.AsObject();
    Expect(mihomo["hosts"]?["example.com"] is JsonArray, "Mihomo 根级 hosts 注入");
    ValidateAll(GenerateXray(node), GenerateSingbox(node), GenerateMihomo(node), "S5");
}

Console.WriteLine();
Console.WriteLine("== S6 EffectiveDns 语义 ==");
{
    var node = SimpleNode();
    node.SubscriptionDns = "114.114.114.114";
    Global.Settings.DnsOverride = true;
    Expect(node.EffectiveDns == null, "覆写开启：节点地址走全局设置（EffectiveDns 为空）");
    Global.Settings.DnsOverride = false;
    Expect(node.EffectiveDns == "114.114.114.114", "覆写关闭：使用订阅 DNS");
    node.DnsServers = ["tls://dns.google", "quic://bad.example"];
    Expect(node.EffectiveDns == "tls://dns.google", "节点 DNS 优先且跳过不支持的 quic://");
    node.DnsServers = null;
    Global.Settings.OutboundDNS_Enabled = true;
}

Console.WriteLine();
Console.WriteLine("== S7 兼容旧 settings.json（含 ClashDNS_Override / ImportClashDns 旧键） ==");
{
    var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
    Directory.CreateDirectory(dataDir);
    File.Copy(Path.Combine(repoRoot, "Netch", "bin", "x64", "Debug", "data", "settings.json"),
        Path.Combine(dataDir, "settings.json"), overwrite: true);
    try
    {
        Configuration.LoadAsync().GetAwaiter().GetResult();
        Expect(Global.Settings.Server.Count == 190, $"旧配置载入 190 个节点（实际 {Global.Settings.Server.Count}）");
        Expect(Global.Settings.DnsOverride == false, "新开关 DnsOverride 默认 false");
        Expect(Global.Settings.OutboundDNSs.Count == 3, "OutboundDNSs 原值保留");
    }
    finally
    {
        Global.Settings = new Setting();
        Global.Settings.DnsBootstrapServers = ["119.29.29.29"];
        Global.Settings.OutboundDNSs = ["223.5.5.5", "tls://112.74.48.57:10853"];
        Global.Settings.OutboundDNS_Enabled = false;
        Global.Settings.DnsOverride = false;
    }
}

Console.WriteLine();
Console.WriteLine($"共 {checks} 项检查，失败 {failures.Count} 项");
if (failures.Count > 0)
{
    foreach (var failure in failures)
        Console.WriteLine($"FAIL: {failure}");
    Environment.Exit(1);
}
Console.WriteLine("ALL GREEN");

static class Extensions
{
    public static List<string> ToTextList(this JsonArray array) =>
        array.Select(n => n?.GetValue<string>()).Where(s => s != null).Select(s => s!).ToList();
}
