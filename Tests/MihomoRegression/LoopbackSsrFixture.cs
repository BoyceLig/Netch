using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Netch;
using Netch.Controllers;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;
using Netch.Utils;

internal static class LoopbackSsrFixture
{
    private const string Password = "fixture-password:@/\"%2F=+雪";
    private const string ProtocolParam = "42:fixture-protocol-secret:%2F=+雪";
    private const string ObfsParam = "fixture-obfs-secret.invalid";
    private const string RejectedCipher = "fixture-unsupported-secret-cipher";
    private const string ReadyLog = "Mihomo SOCKS listener is ready.";
    private const string FailureLog = "Mihomo reported a startup failure. Check the proxy node configuration and local port.";
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(40);

    public static async Task RunAsync()
    {
        Check(MainController.ServerController is null && MainController.ModeController is null,
            "Mihomo checks require isolated controller state.");
        Check(File.Exists(Path.Combine(Global.NetchDir, "bin", "mihomo.exe")), "The isolated pinned Mihomo binary is missing.");

        // Scope Netch's real temporary-file creation to this process and test run, so cleanup
        // assertions never inspect or delete temporary files belonging to another Netch instance.
        var directory = Directory.CreateTempSubdirectory("netch-ssr-regression-");
        var originalTmp = Environment.GetEnvironmentVariable("TMP");
        var originalTemp = Environment.GetEnvironmentVariable("TEMP");
        var originalOutboundDns = Global.Settings.OutboundDNSs;
        try
        {
            // The numeric loopback transport fixture requires Mihomo's resolver to be disabled.
            Global.Settings.OutboundDNSs = [];
            Environment.SetEnvironmentVariable("TMP", directory.FullName);
            Environment.SetEnvironmentVariable("TEMP", directory.FullName);
            Check(string.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), directory.FullName, StringComparison.OrdinalIgnoreCase),
                "Could not isolate Mihomo configuration files in the test temp directory.");

            using var upstream = new LoopbackPair();
            using var destination = new LoopbackPair();
            await CheckConfigurationsAsync(upstream.Port, destination.Port, directory);
            await CheckTypedProxyConfigsAsync(destination.Port, directory);
            await CheckEarlyCancellationAsync(upstream.Port, destination.Port, directory);
            await CheckPortCollisionAsync(upstream.Port, directory);
            await CheckTransportAndStopAsync(upstream, destination, directory);
            await CheckUnexpectedExitAsync(upstream.Port, directory);
        }
        finally
        {
            Global.Settings.OutboundDNSs = originalOutboundDns;
            Environment.SetEnvironmentVariable("TMP", originalTmp);
            Environment.SetEnvironmentVariable("TEMP", originalTemp);
            directory.Delete(recursive: true);
        }
    }

    private static ShadowsocksRServer Node(ushort port) => new()
    {
        Address = IPAddress.Loopback.ToString(),
        Port = port,
        Password = Password,
        EncryptMethod = "aes-128-cfb",
        Protocol = "origin",
        OBFS = "plain",
        UdpEnabled = true
    };

    private static async Task CheckConfigurationsAsync(ushort upstreamPort, ushort localPort, DirectoryInfo directory)
    {
        var baseline = Node(upstreamPort);
        baseline.ProtocolParam = ProtocolParam;
        baseline.OBFSParam = ObfsParam;
        baseline.PreSocksPort = upstreamPort;
        await CheckConfigAsync("origin/plain baseline and explicit local-port override", baseline, localPort, localPort, directory);

        // One option at a time against the baseline; this is parser coverage, not interoperability.
        foreach (var cipher in ShadowsocksRUtil.EncryptMethods.Where(value => value != baseline.EncryptMethod))
        {
            var node = Node(upstreamPort);
            node.EncryptMethod = cipher;
            await CheckConfigAsync("cipher " + cipher, node, localPort, localPort, directory);
        }
        foreach (var protocol in ShadowsocksRUtil.Protocols.Where(value => value != baseline.Protocol))
        {
            var node = Node(upstreamPort);
            node.Protocol = protocol;
            node.ProtocolParam = ProtocolParam;
            await CheckConfigAsync("protocol " + protocol, node, localPort, localPort, directory);
        }
        foreach (var obfs in ShadowsocksRUtil.ObfsTypes.Where(value => value != baseline.OBFS))
        {
            var node = Node(upstreamPort);
            node.OBFS = obfs;
            node.OBFSParam = ObfsParam;
            await CheckConfigAsync("obfuscation " + obfs, node, localPort, localPort, directory);
        }
        var ipv6 = Node(upstreamPort);
        ipv6.Address = "[::1]";
        ipv6.UdpEnabled = false;
        ipv6.Core = ECoreType.Mihomo;
        ipv6.PreSocksPort = localPort;
        await CheckConfigAsync("bracketed IPv6, UDP disabled and node local port", ipv6, null, localPort, directory);
        var defaultPortConfig = await MihomoConfigUtils.GenerateClientConfigAsync(Node(upstreamPort));
        Equal(defaultPortConfig, "socks-port", (int)Global.Settings.Socks5LocalPort, "settings local-port fallback");

        (string Field, Action<ShadowsocksRServer> Change, string Reason)[] invalid =
        [
            ("address", node => node.Address = "invalid address " + ObfsParam, "valid address and port"),
            ("upstream port", node => node.Port = 65536, "valid address and port"),
            ("password", node => node.Password = "", "ShadowsocksR.Password"),
            ("cipher", node => node.EncryptMethod = RejectedCipher, "ShadowsocksR.EncryptMethod"),
            ("protocol", node => node.Protocol = ProtocolParam, "ShadowsocksR.Protocol"),
            ("obfuscation", node => node.OBFS = ObfsParam, "ShadowsocksR.OBFS"),
            ("selected core", node => node.Core = ECoreType.Singbox, "selected core does not support")
        ];
        foreach (var (field, change, reason) in invalid)
        {
            var node = Node(upstreamPort);
            node.ProtocolParam = ProtocolParam;
            node.OBFSParam = ObfsParam;
            change(node);
            await ExpectRejectedAsync(() => MihomoConfigUtils.GenerateClientConfigAsync(node, localPort), field, reason);
        }
        await ExpectRejectedAsync(() => MihomoConfigUtils.GenerateClientConfigAsync(baseline, 0), "explicit local port", "valid local SOCKS port");
        await ExpectRejectedAsync(() => MihomoConfigUtils.GenerateClientConfigAsync(new SocksServer("127.0.0.1", upstreamPort), localPort),
            "non-Mihomo node", "selected node does not use Mihomo");

        // Bypass Netch's field validation after successful generation to exercise rejection by
        // the real core, and the generic diagnostic that replaces its raw parser output.
        var rejected = await MihomoConfigUtils.GenerateClientConfigAsync(baseline, localPort);
        rejected["proxies"]![0]!["cipher"] = RejectedCipher;
        await ExpectRejectedAsync(() => CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, rejected), "core config check",
            "Mihomo proxy configuration check failed. Check the node type, endpoint and protocol options.", exact: true);
        CheckTempEmpty(directory, "rejected config check");
    }

    private static async Task CheckConfigAsync(string label, ShadowsocksRServer node, ushort? overridePort, ushort port, DirectoryInfo directory)
    {
        var config = await MihomoConfigUtils.GenerateClientConfigAsync(node, overridePort);
        Equal(config, "socks-port", (int)port, label);
        Equal(config, "bind-address", IPAddress.Loopback.ToString(), label);
        Equal(config, "allow-lan", false, label);
        Equal(config, "mode", "rule", label);
        Equal(config["dns"]!, "enable", false, label);
        Equal(config["tun"]!, "enable", false, label);
        Equal(config, "geo-auto-update", false, label);
        Check(config["hosts"] is null && config["external-controller"] is null && config["proxy-providers"] is null,
            label + ": numeric fixture config unexpectedly defines hosts, a management endpoint or remote providers.");
        Check(config["proxies"] is JsonArray { Count: 1 } && config["rules"] is JsonArray { Count: 1 } &&
              config["rules"]![0]!.GetValue<string>() == $"MATCH,{MihomoConfigUtils.ProxyName}",
            label + ": the generated config must route only through its one selected proxy.");
        var proxy = config["proxies"]![0]!;
        Equal(proxy, "name", MihomoConfigUtils.ProxyName, label);
        Equal(proxy, "type", "ssr", label);
        Equal(proxy, "server", node.Address.Trim('[', ']'), label);
        Equal(proxy, "port", node.Port, label);
        Equal(proxy, "cipher", node.EncryptMethod, label);
        Equal(proxy, "password", node.Password, label);
        Equal(proxy, "protocol", node.Protocol, label);
        Equal(proxy, "protocol-param", node.ProtocolParam, label);
        Equal(proxy, "obfs", node.OBFS, label);
        Equal(proxy, "obfs-param", node.OBFSParam, label);
        Equal(proxy, "udp", node.UdpEnabled, label);
        try
        {
            await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, config);
        }
        catch (MessageException error)
        {
            CheckRedacted(error.ToString(), label);
            throw new InvalidOperationException(label + ": the pinned core did not accept the generated config.", error);
        }
        CheckTempEmpty(directory, label);
    }

    private static async Task CheckTypedProxyConfigsAsync(ushort port, DirectoryInfo directory)
    {
        var nodes = new (Server Server, string Type)[]
        {
            (new ShadowsocksServer { Address = "127.0.0.1", Port = port, Password = "mihomo-fixture-password", ProtoExtra = new ProtocolExtraItem { SsMethod = "aes-128-gcm" } }, "ss"),
            (new SocksServer("127.0.0.1", port), "socks5"),
            (new HttpServer("127.0.0.1", port), "http"),
            (new VMessServer { Address = "127.0.0.1", Port = port, Password = "11111111-1111-1111-1111-111111111111" }, "vmess"),
            (new VLESSServer { Address = "127.0.0.1", Port = port, Password = "11111111-1111-1111-1111-111111111111" }, "vless"),
            (new TrojanServer { Address = "127.0.0.1", Port = port, Password = "mihomo-fixture-password" }, "trojan"),
            (new Hysteria2Server { Address = "127.0.0.1", Port = port, Password = "mihomo-fixture-password" }, "hysteria2"),
            (new TUICServer { Address = "127.0.0.1", Port = port, Username = "11111111-1111-1111-1111-111111111111", Password = "mihomo-fixture-password" }, "tuic"),
            (new AnytlsServer { Address = "127.0.0.1", Port = port, Password = "mihomo-fixture-password" }, "anytls"),
            (new SnellServer { Address = "127.0.0.1", Port = port, Password = "mihomo-fixture-password" }, "snell"),
            (new WireGuardServer
            {
                Address = "127.0.0.1", Port = port, Password = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
                ProtoExtra = new ProtocolExtraItem
                {
                    WgPublicKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", WgInterfaceAddress = "10.0.0.2/32"
                }
            }, "wireguard")
        };
        foreach (var (server, expectedType) in nodes)
        {
            server.Core = ECoreType.Mihomo;
            var config = await MihomoConfigUtils.GenerateClientConfigAsync(server, Global.Settings.Socks5LocalPort);
            Check(config["proxies"] is JsonArray { Count: 1 } &&
                  config["proxies"]![0]!["type"]!.GetValue<string>() == expectedType,
                expectedType + ": the generated configuration contains the mapped proxy type.");
            try
            {
                await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, config);
            }
            catch (MessageException error)
            {
                CheckRedacted(error.ToString(), expectedType);
                throw new InvalidOperationException(expectedType + ": the pinned Mihomo core rejected the typed proxy configuration.", error);
            }
            CheckTempEmpty(directory, expectedType);
        }

        var raw = new MihomoServer { Core = ECoreType.Mihomo };
        raw.LoadProxy(JsonNode.Parse("{\"name\":\"raw-fixture\",\"type\":\"vmess\",\"server\":\"127.0.0.1\",\"port\":" + port + ",\"uuid\":\"11111111-1111-1111-1111-111111111111\",\"alterId\":0,\"cipher\":\"auto\"}")!.AsObject());
        var rawConfig = await MihomoConfigUtils.GenerateClientConfigAsync(raw, Global.Settings.Socks5LocalPort);
        await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, rawConfig);
        CheckTempEmpty(directory, "raw vmess proxy");

        foreach (var name in new[] { "DIRECT", "REJECT", "REJECT-DROP", "COMPATIBLE", "PASS", "PASS-RULE", "GLOBAL", "\tDIRECT\t", "x,REJECT", "line\r\nbreak", "🇯🇵 fixture" })
        {
            var named = new MihomoServer
            {
                Core = ECoreType.Mihomo,
                Proxy = new JsonObject { ["name"] = name, ["type"] = "socks5", ["server"] = "127.0.0.1", ["port"] = port }
            };
            var namedConfig = await MihomoConfigUtils.GenerateClientConfigAsync(named, Global.Settings.Socks5LocalPort);
            Check(namedConfig["rules"]![0]!.GetValue<string>() == "MATCH," + namedConfig["proxies"]![0]!["name"]!.GetValue<string>(),
                "The managed MATCH rule must select the effective sanitized proxy name.");
            await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, namedConfig);
            CheckTempEmpty(directory, "reserved or punctuated node name");
        }

        foreach (var server in new Server[]
        {
            new VMessServer { Password = "11111111-1111-1111-1111-111111111111" },
            new VLESSServer { Password = "11111111-1111-1111-1111-111111111111" },
            new TrojanServer { Password = "mihomo-fixture-password" }
        })
        {
            server.Core = ECoreType.Mihomo;
            server.Address = "127.0.0.1";
            server.Port = port;
            foreach (var network in CoreCapabilities.AvailableTransports(server.ConfigType, ECoreType.Mihomo))
            {
                server.Network = network;
                server.Path = "/fixture";
                server.RequestHost = "localhost";
                var config = await MihomoConfigUtils.GenerateClientConfigAsync(server, Global.Settings.Socks5LocalPort);
                try
                {
                    await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, config);
                }
                catch (MessageException error)
                {
                    CheckRedacted(error.ToString(), server.ConfigType + " " + network);
                    throw new InvalidOperationException(server.ConfigType + " " + network + ": the pinned Mihomo core rejected the transport configuration.", error);
                }
                CheckTempEmpty(directory, server.ConfigType + " " + network);
            }
        }

        using var masqueClientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var masqueServerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var masque = new MihomoServer
        {
            Core = ECoreType.Mihomo,
            Proxy = new JsonObject
            {
                ["type"] = "masque", ["server"] = "127.0.0.1", ["port"] = port, ["ip"] = "10.0.0.2",
                ["private-key"] = Convert.ToBase64String(masqueClientKey.ExportECPrivateKey()),
                ["public-key"] = Convert.ToBase64String(masqueServerKey.ExportSubjectPublicKeyInfo())
            }
        };
        var masqueConfig = await MihomoConfigUtils.GenerateClientConfigAsync(masque, Global.Settings.Socks5LocalPort);
        await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, masqueConfig);
        CheckTempEmpty(directory, "native MASQUE with ECDSA keys");

        using var caKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=Mihomo regression CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var openVpn = new MihomoServer
        {
            Core = ECoreType.Mihomo,
            Proxy = new JsonObject
            {
                ["type"] = "openvpn", ["server"] = "127.0.0.1", ["port"] = port,
                ["ca"] = certificate.ExportCertificatePem(), ["username"] = "fixture-user", ["password"] = "fixture-password"
            }
        };
        var openVpnConfig = await MihomoConfigUtils.GenerateClientConfigAsync(openVpn, Global.Settings.Socks5LocalPort);
        await CoreRuntime.ValidateConfigurationAsync(ECoreType.Mihomo, openVpnConfig);
        CheckTempEmpty(directory, "native OpenVPN with CA");
    }

    private static async Task CheckEarlyCancellationAsync(ushort upstreamPort, ushort localPort, DirectoryInfo directory)
    {
        var controller = new MihomoController { Socks5LocalPort = localPort };
        try
        {
            // Cancel as soon as the launch yields for validation, not on an arbitrary sleep.
            var starting = controller.StartAsync(Node(upstreamPort));
            controller.CancelStartup();
            await ExpectRejectedAsync(() => starting, "early cancellation", "Mihomo startup was canceled.", exact: true);
            CheckTempEmpty(directory, "early cancellation");
        }
        finally
        {
            await controller.StopAsync();
        }
    }

    private static async Task CheckPortCollisionAsync(ushort upstreamPort, DirectoryInfo directory)
    {
        // Keep the exclusive TCP listener open for the entire failed launch. No port-eviction
        // logic or user process enumeration is used; the colliding TCP listener belongs to us.
        using var occupied = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        occupied.Start();
        var port = checked((ushort)((IPEndPoint)occupied.LocalEndpoint).Port);
        var controller = new MihomoController { Socks5LocalPort = port };
        try
        {
            await ExpectRejectedAsync(() => StartAsync(controller, Node(upstreamPort)), "occupied SOCKS TCP port", "Mihomo 控制器启动失败");
            CheckTempEmpty(directory, "occupied SOCKS TCP port");
            await CheckLogAsync("occupied SOCKS TCP port", FailureLog);
            using var timeout = new CancellationTokenSource(IoTimeout);
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            using var accepted = await occupied.AcceptTcpClientAsync(timeout.Token);
        }
        finally
        {
            await controller.StopAsync();
        }
    }

    private static async Task CheckTransportAndStopAsync(LoopbackPair upstream, LoopbackPair destination, DirectoryInfo directory)
    {
        var port = FindSocksPort();
        var controller = new MihomoController { Socks5LocalPort = port };
        try
        {
            await StartAsync(controller, Node(upstream.Port));
            CheckLiveConfig(directory);
            using var process = ObserveOwnedProcess(controller);
            // The test destination is held open but never serves TCP or UDP. Only the
            // fixed-destination synthetic SSR peer knows the replies; direct routing cannot pass.
            var address = AddressHeader(destination.Port);
            await CheckTcpWithReadinessRetryAsync(port, upstream.Tcp, address);
            using (var udpTimeout = new CancellationTokenSource(IoTimeout))
                await CheckUdpAsync(port, upstream.Udp, address, udpTimeout.Token);
            await controller.StopAsync();
            Check(process.HasExited, "Normal stop left the owned Mihomo process running.");
            CheckTempEmpty(directory, "normal stop");
            await CheckLogAsync("TCP/UDP and normal stop", ReadyLog);
        }
        finally
        {
            await controller.StopAsync();
        }
    }

    private static async Task CheckUnexpectedExitAsync(ushort upstreamPort, DirectoryInfo directory)
    {
        var controller = new MihomoController { Socks5LocalPort = FindSocksPort() };
        try
        {
            await StartAsync(controller, Node(upstreamPort));
            CheckLiveConfig(directory);
            using var process = ObserveOwnedProcess(controller);
            // Kill only the process actually launched by this controller. Do not register as
            // MainController.ServerController: status/GUI ownership is tested separately.
            controller.Instance.Kill();
            using var timeout = new CancellationTokenSource(IoTimeout);
            await process.WaitForExitAsync(timeout.Token);
            while (directory.EnumerateFileSystemInfos().Any() && !timeout.IsCancellationRequested)
                await Task.Delay(25);
            CheckTempEmpty(directory, "unexpected exit (before explicit stop)");
            await CheckLogAsync("unexpected exit", ReadyLog);
        }
        finally
        {
            await controller.StopAsync();
        }
    }

    private static async Task StartAsync(MihomoController controller, ShadowsocksRServer node)
    {
        var port = controller.Socks5LocalPort;
        using var timeout = new CancellationTokenSource(StartTimeout);
        using var cancellation = timeout.Token.Register(controller.CancelStartup);
        var socks = await controller.StartAsync(node);
        Check(socks.Address == IPAddress.Loopback.ToString() && socks.Port == port && socks.RemoteHostname == node.Address &&
              controller.Socks5LocalPort == port, "Mihomo did not return the intended loopback SOCKS endpoint and upstream address.");
    }

    private static Process ObserveOwnedProcess(MihomoController controller)
    {
        var process = Process.GetProcessById(controller.Instance.Id);
        // Hold a separate observation handle across Guard's disposal of Instance. Only Instance
        // is ever used to terminate a process, never an independently looked-up process by PID.
        _ = process.SafeHandle;
        return process;
    }

    private static async Task CheckTcpAsync(ushort port, TcpListener upstream, byte[] destination, CancellationToken token)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, token);
        using var stream = client.GetStream();
        await NegotiateAsync(stream, 1, destination, token); // CONNECT
        var request = "synthetic TCP payload over multiple cipher blocks"u8.ToArray();
        var reply = "synthetic TCP reply over multiple cipher blocks"u8.ToArray();
        await stream.WriteAsync(request, token);

        using var transport = await AcceptUpstreamAsync(upstream, port, token);
        using var wire = transport.GetStream();
        var packet = await ReadAsync(wire, 16 + destination.Length + request.Length, token);
        Check(OpenPacket(packet).AsSpan().SequenceEqual((byte[])[.. destination, .. request]),
            "SSR TCP wire did not carry the fixed destination and expected payload.");
        await wire.WriteAsync(SealPacket(reply), token);
        Check((await ReadAsync(stream, reply.Length, token)).AsSpan().SequenceEqual(reply), "SOCKS TCP reply did not traverse SSR.");
    }

    private static async Task CheckTcpWithReadinessRetryAsync(ushort port, TcpListener upstream, byte[] destination)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            attempt.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                await CheckTcpAsync(port, upstream, destination, attempt.Token);
                return;
            }
            catch (MihomoStartupNotReadyException) when (!deadline.IsCancellationRequested)
            {
                await Task.Delay(50, deadline.Token);
            }
        }
    }

    private static async Task<TcpClient> AcceptUpstreamAsync(TcpListener upstream, ushort socksPort, CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            return await upstream.AcceptTcpClientAsync(token);
        }
        catch (OperationCanceledException error)
        {
            // A loopback dial completes in milliseconds. Record what the kernel still holds so a
            // stalled dial can be told apart from a connection that arrived but was never accepted.
            var upstreamPort = (ushort)((IPEndPoint)upstream.LocalEndpoint).Port;
            var states = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Where(c => c.LocalEndPoint.Port == upstreamPort || c.LocalEndPoint.Port == socksPort ||
                            c.RemoteEndPoint.Port == upstreamPort || c.RemoteEndPoint.Port == socksPort)
                .Select(c => $"{c.LocalEndPoint} -> {c.RemoteEndPoint} {c.State}")
                .ToArray();
            var detail = $"Mihomo did not connect to the synthetic SSR upstream within {stopwatch.Elapsed.TotalSeconds:0.#} s. " +
                         $"TCP state at timeout: {(states.Length == 0 ? "none" : string.Join("; ", states))}.";
            if (states.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(2))
                throw new MihomoStartupNotReadyException(detail, error);
            throw new InvalidOperationException(detail, error);
        }
    }

    private sealed class MihomoStartupNotReadyException(string message, Exception innerException)
        : IOException(message, innerException);

    private static async Task CheckUdpAsync(ushort port, UdpClient upstream, byte[] destination, CancellationToken token)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        using var datagrams = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await client.ConnectAsync(IPAddress.Loopback, port, token);
        using var stream = client.GetStream();
        var localPort = checked((ushort)((IPEndPoint)datagrams.Client.LocalEndPoint!).Port);
        var relay = await NegotiateAsync(stream, 3, AddressHeader(localPort), token); // UDP ASSOCIATE
        Check((relay.Address.Equals(IPAddress.Loopback) || relay.Address.Equals(IPAddress.Any)) && relay.Port == port,
            "Mihomo UDP associate did not return its local SOCKS relay endpoint.");
        datagrams.Connect(IPAddress.Loopback, relay.Port);
        byte[] request = "synthetic UDP request"u8.ToArray(), reply = "synthetic UDP reply"u8.ToArray();
        byte[] socksRequest = [0, 0, 0, .. destination, .. request];
        await datagrams.SendAsync(socksRequest.AsMemory(), token);

        var packet = await upstream.ReceiveAsync(token);
        Check(packet.RemoteEndPoint.Address.Equals(IPAddress.Loopback) && packet.Buffer.Length == 16 + destination.Length + request.Length &&
              OpenPacket(packet.Buffer).AsSpan().SequenceEqual((byte[])[.. destination, .. request]),
            "SSR UDP wire did not carry the fixed destination and expected payload.");
        await upstream.SendAsync(SealPacket([.. destination, .. reply]).AsMemory(), packet.RemoteEndPoint, token);
        var response = await datagrams.ReceiveAsync(token);
        Check(response.Buffer.AsSpan().SequenceEqual((byte[])[0, 0, 0, .. destination, .. reply]), "SOCKS UDP reply did not traverse SSR.");
    }

    private static async Task<IPEndPoint> NegotiateAsync(NetworkStream stream, byte command, byte[] address, CancellationToken token)
    {
        await stream.WriteAsync(new byte[] { 5, 1, 0 }, token);
        Check((await ReadAsync(stream, 2, token)).AsSpan().SequenceEqual(new byte[] { 5, 0 }), "SOCKS5 did not accept the no-auth greeting.");
        byte[] request = [5, command, 0, .. address];
        await stream.WriteAsync(request, token);
        var header = await ReadAsync(stream, 4, token);
        Check(header[0] == 5 && header[1] == 0 && header[2] == 0 && header[3] is 1 or 4,
            $"SOCKS5 command {command} did not return success with a numeric address (status {header[1]}).");
        var boundAddress = new IPAddress(await ReadAsync(stream, header[3] == 1 ? 4 : 16, token));
        var boundPort = BinaryPrimitives.ReadUInt16BigEndian(await ReadAsync(stream, 2, token));
        return new IPEndPoint(boundAddress, boundPort);
    }

    private static byte[] AddressHeader(ushort port)
    {
        byte[] header = [1, 127, 0, 0, 1, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(5), port);
        return header;
    }

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int length, CancellationToken token)
    {
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, token);
        return data;
    }

    // Only the legacy SS origin/plain AES-128-CFB framing needed by these one-shot exchanges.
    // With a 16-byte key, the first EVP_BytesToKey MD5 digest is the whole key. The Go cipher uses
    // CFB128; zero-extending a final partial block just lets .NET process it without wire padding.
    private static byte[] Transform(ReadOnlySpan<byte> data, ReadOnlySpan<byte> iv, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = MD5.HashData(Encoding.UTF8.GetBytes(Password));
        var padded = new byte[(data.Length + 15) & ~15];
        data.CopyTo(padded);
        var result = encrypt ? aes.EncryptCfb(padded.AsSpan(), iv, PaddingMode.None, 128)
                             : aes.DecryptCfb(padded.AsSpan(), iv, PaddingMode.None, 128);
        return result[..data.Length];
    }

    private static byte[] OpenPacket(byte[] packet) => Transform(packet.AsSpan(16), packet.AsSpan(0, 16), encrypt: false);

    private static byte[] SealPacket(byte[] data)
    {
        var iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. Transform(data, iv, encrypt: true)];
    }

    private static ushort FindSocksPort()
    {
        using var reservation = new LoopbackPair();
        return reservation.Port;
    }

    private sealed class LoopbackPair : IDisposable
    {
        public LoopbackPair()
        {
            // TCP and UDP allocations are independent. Try a new kernel-assigned TCP port if
            // the same UDP port happens to be in use, never reconfigure another application.
            for (var attempt = 0; ; attempt++)
            {
                Tcp = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
                Udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
                try
                {
                    Tcp.Start();
                    Port = checked((ushort)((IPEndPoint)Tcp.LocalEndpoint).Port);
                    Udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, Port));
                    return;
                }
                catch (SocketException error) when (attempt < 7 && error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    Dispose();
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
        }

        public TcpListener Tcp { get; }
        public UdpClient Udp { get; }
        public ushort Port { get; }

        public void Dispose()
        {
            Udp.Dispose();
            Tcp.Dispose();
        }
    }

    private static void CheckLiveConfig(DirectoryInfo directory)
    {
        var entries = directory.EnumerateFileSystemInfos().ToArray();
        Check(entries is [DirectoryInfo config] && config.Name.StartsWith("netch-mihomo-", StringComparison.Ordinal) &&
              File.Exists(Path.Combine(config.FullName, "config.json")),
            "Running Mihomo must retain just its own temporary configuration directory.");
    }

    private static void CheckTempEmpty(DirectoryInfo directory, string label) =>
        Check(!directory.EnumerateFileSystemInfos().Any(), label + ": a temporary Mihomo file or directory remained.");

    private static async Task CheckLogAsync(string label, string expected)
    {
        var lines = await File.ReadAllLinesAsync(Path.Combine(Global.NetchDir, "logging", "Mihomo.log"));
        Check(lines.Contains(expected, StringComparer.Ordinal) && lines.All(line => line is ReadyLog or FailureLog),
            label + ": the Guard log lacked the expected sanitized marker or exposed raw core output.");
    }

    private static async Task ExpectRejectedAsync(Func<Task> operation, string label, string expected, bool exact = false)
    {
        try
        {
            await operation();
        }
        catch (MessageException error)
        {
            CheckRedacted(error.ToString(), label);
            Check(error.InnerException is null && (exact ? error.Message == expected : error.Message.Contains(expected, StringComparison.Ordinal)),
                label + ": did not produce the expected safe failure.");
            return;
        }
        throw new InvalidOperationException(label + ": unexpectedly succeeded.");
    }

    private static void CheckRedacted(string message, string label)
    {
        foreach (var marker in new[] { "fixture-password", "fixture-protocol-secret", "fixture-obfs-secret", RejectedCipher })
            Check(!message.Contains(marker, StringComparison.Ordinal), label + ": the diagnostic leaked a synthetic secret.");
    }

    private static void Equal<T>(JsonNode node, string field, T expected, string label) =>
        Check(node[field] is JsonValue value && EqualityComparer<T>.Default.Equals(value.GetValue<T>(), expected),
            label + ": unexpected generated field " + field + ".");

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
