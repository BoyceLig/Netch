using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Netch.Enums;
using Netch.Models;
using Netch.Servers;

namespace Netch.ConnectivityHarness;

/// <summary>Real local protocol servers. All destinations terminate inside ControlledNetwork.</summary>
internal sealed class LocalFixtures : IAsyncDisposable
{
    private const string TlsName = "smoke.invalid";
    private readonly string _privateDirectory;
    private readonly object _disposeGate = new();
    private CoreProcess? _server;
    private Task? _disposeTask;

    public List<FixtureNode> Nodes { get; } = [];
    public ControlledNetwork Network { get; }

    public ProbeSpec NewProbe()
    {
        var nonce = Secret(16);
        return new ProbeSpec(Network.HttpUrl(nonce), 200,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Network.ResponseBody(nonce)))).ToLowerInvariant(), nonce);
    }

    private LocalFixtures(string privateDirectory, ControlledNetwork network)
    {
        _privateDirectory = privateDirectory;
        Network = network;
    }

    public static async Task<LocalFixtures> StartAsync(string sandboxRoot)
    {
        LocalFixtures? fixtures = null;
        ControlledNetwork? network = null;
        string? privateDirectory = null;
        var phase = "sandbox";
        try
        {
            if (!Path.IsPathFullyQualified(sandboxRoot)) throw new FixtureFailure("sandbox-path-must-be-absolute");
            var root = Path.GetFullPath(sandboxRoot);
            var bin = Path.Combine(root, "bin");
            if (!Directory.Exists(root) || !Directory.Exists(bin)) throw new FixtureFailure("sandbox-bin-missing");
            var singbox = Path.Combine(bin, "sing-box.exe");
            var xray = Path.Combine(bin, "xray.exe");
            var useSingbox = File.Exists(singbox);
            var executable = useSingbox ? singbox : xray;
            if (!File.Exists(executable)) throw new FixtureFailure("server-binary-missing");

            phase = "private-directory";
            privateDirectory = Path.Combine(root, "local-fixtures-" + Guid.NewGuid().ToString("N"));
            CreatePrivateDirectory(privateDirectory);
            phase = "controlled-network";
            network = await ControlledNetwork.StartAsync().ConfigureAwait(false);
            fixtures = new LocalFixtures(privateDirectory, network);
            phase = useSingbox ? "sing-box-server" : "xray-server";
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            await fixtures.PrepareAsync(executable, bin, useSingbox, startup.Token).ConfigureAwait(false);
            return fixtures;
        }
        catch (Exception exception)
        {
            // Preserve the redacted startup category and make incomplete cleanup visible.
            var cleanupFailed = false;
            if (fixtures != null)
            {
                try { await fixtures.DisposeAsync().ConfigureAwait(false); }
                catch { cleanupFailed = true; }
            }
            else
            {
                if (network != null)
                {
                    try { await network.DisposeAsync().ConfigureAwait(false); }
                    catch { cleanupFailed = true; }
                }
                if (privateDirectory != null)
                {
                    try { if (Directory.Exists(privateDirectory)) Directory.Delete(privateDirectory, true); }
                    catch { cleanupFailed = true; }
                }
            }
            if (exception is FixtureFailure && !cleanupFailed) throw;
            var category = exception is FixtureFailure failure ? failure.Category : phase + "/" + exception.GetType().Name;
            throw new FixtureFailure(category + (cleanupFailed ? "/cleanup-incomplete" : ""));
        }
    }

    private async Task PrepareAsync(string executable, string bin, bool singbox, CancellationToken token)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + TlsName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(TlsName);
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var certificatePem = certificate.ExportCertificatePem();
        var certificateHash = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        var publicKeyHash = Convert.ToBase64String(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
        var certificatePath = Path.Combine(_privateDirectory, "server-cert.pem");
        var keyPath = Path.Combine(_privateDirectory, "server-key.pem");
        await File.WriteAllTextAsync(certificatePath, certificatePem, new UTF8Encoding(false), token).ConfigureAwait(false);
        await File.WriteAllTextAsync(keyPath, rsa.ExportPkcs8PrivateKeyPem(), new UTF8Encoding(false), token).ConfigureAwait(false);

        var leases = new List<PortLease>();
        try
        {
            int Port()
            {
                var lease = PortLease.Reserve();
                leases.Add(lease);
                return lease.Port;
            }

            var socks = Basic(new SocksServer(), Port(), "local-socks");
            socks.Username = Secret(12);
            socks.Password = Secret(24);
            var http = Basic(new HttpServer(), Port(), "local-http");
            http.Username = Secret(12);
            http.Password = Secret(24);
            var shadowsocks = Basic(new ShadowsocksServer(), Port(), "local-shadowsocks");
            shadowsocks.Password = Secret(24);
            shadowsocks.ProtoExtra.SsMethod = "aes-128-gcm";
            var vmess = Basic(new VMessServer(), Port(), "local-vmess");
            vmess.Password = Guid.NewGuid().ToString();
            vmess.ProtoExtra.AlterId = 0;
            vmess.ProtoExtra.VmessSecurity = "auto";
            var vless = Basic(new VLESSServer(), Port(), "local-vless");
            vless.Password = Guid.NewGuid().ToString();
            vless.ProtoExtra.VlessEncryption = "none";
            vless.ProtoExtra.Flow = "";
            var trojan = Basic(new TrojanServer(), Port(), "local-trojan");
            trojan.Password = Secret(24);
            ConfigureTls(vmess, certificateHash, publicKeyHash);
            ConfigureTls(vless, certificateHash, publicKeyHash);
            ConfigureTls(trojan, certificateHash, publicKeyHash);
            ConfigureMihomo(vmess);
            ConfigureMihomo(vless);
            ConfigureMihomo(trojan);
            var servers = new Server[] { socks, http, shadowsocks, vmess, vless, trojan };
            var config = singbox
                ? SingboxConfig(servers, certificatePath, keyPath)
                : XrayConfig(servers, certificatePath, keyPath);
            var configPath = Path.Combine(_privateDirectory, "protocol-servers.json");
            await File.WriteAllTextAsync(configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = false }),
                new UTF8Encoding(false), token).ConfigureAwait(false);

            // A failed check is fatal: switching to another server after an invalid
            // configuration would conceal a broken fixture or an incompatible binary.
            var checkArguments = singbox
                ? new[] { "check", "-c", configPath }
                : new[] { "run", "-test", "-c", configPath };
            await using (var check = CoreProcess.Start(executable, bin, checkArguments))
            {
                using var checkTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                checkTimeout.CancelAfter(TimeSpan.FromSeconds(25));
                try { await check.WaitForExitAsync(checkTimeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw new FixtureFailure("server-config-check-timeout"); }
                if (check.ExitCode != 0) throw new FixtureFailure("server-config-check-exit-" + check.ExitCode.ToString(CultureInfo.InvariantCulture));
            }
            foreach (var lease in leases) lease.Dispose();
            leases.Clear();
            _server = CoreProcess.Start(executable, bin, ["run", "-c", configPath]);
            foreach (var server in servers)
                await WaitForPortAsync(server.Port, _server, token).ConfigureAwait(false);
            if (_server.HasExited) throw new FixtureFailure("server-exited-after-startup");

            Nodes.AddRange(servers.Select(server => new FixtureNode(server.Remarks, server)));
            var native = Basic(new MihomoServer(), Network.Upstream.Port, "local-mihomo-socks");
            native.Proxy = new JsonObject
            {
                ["name"] = "local-mihomo-socks", ["type"] = "socks5", ["server"] = "127.0.0.1",
                ["port"] = Network.Upstream.Port, ["udp"] = true
            };
            Nodes.Add(new FixtureNode("local-mihomo-socks", native));
        }
        finally
        {
            foreach (var lease in leases) lease.Dispose();
        }
    }

    private static T Basic<T>(T server, int port, string id) where T : Server
    {
        server.Address = "127.0.0.1";
        server.Port = port;
        server.Remarks = id;
        server.Group = "local-smoke";
        server.IsSub = false;
        server.DisplayLog = false;
        server.Network = "tcp";
        server.HeaderType = "none";
        server.RequestHost = "";
        server.Path = "";
        server.StreamSecurity = "";
        server.AllowInsecure = false;
        server.MuxEnabled = false;
        server.TcpKeepAlive = false;
        return server;
    }

    private static void ConfigureTls(Server server, string certificateHash, string publicKeyHash)
    {
        server.StreamSecurity = "tls";
        server.Sni = TlsName;
        server.XrayOptions.Tls = new JsonObject
        {
            ["pinnedPeerCertSha256"] = certificateHash,
            ["disableSystemRoot"] = true,
            ["fingerprint"] = ""
        };
        server.SingboxOptions.Tls = new JsonObject
        {
            ["certificate_public_key_sha256"] = new JsonArray(publicKeyHash),
            ["insecure"] = false
        };
    }

    private static void ConfigureMihomo(Server server)
    {
        var proxy = new JsonObject
        {
            ["name"] = server.Remarks, ["server"] = "127.0.0.1", ["port"] = server.Port,
            ["tls"] = true, ["network"] = "tcp", ["servername"] = TlsName,
            // The pinned local core does not expose a Mihomo peer certificate pin.
            // Traffic remains restricted to the loopback-only fixture.
            ["skip-cert-verify"] = true, ["udp"] = true
        };
        switch (server.ConfigType)
        {
            case EConfigType.VMess:
                proxy["type"] = "vmess";
                proxy["uuid"] = server.Password;
                proxy["alterId"] = 0;
                proxy["cipher"] = "auto";
                break;
            case EConfigType.VLESS:
                proxy["type"] = "vless";
                proxy["uuid"] = server.Password;
                break;
            case EConfigType.Trojan:
                proxy["type"] = "trojan";
                proxy["password"] = server.Password;
                break;
            default:
                throw new FixtureFailure("unsupported-tls-base-protocol");
        }
        server.ClashProxy = proxy;
    }

    private JsonObject SingboxConfig(Server[] servers, string certificatePath, string keyPath)
    {
        var inbounds = new JsonArray();
        foreach (var server in servers)
        {
            var inbound = new JsonObject
            {
                ["type"] = server.ConfigType switch
                {
                    EConfigType.SOCKS => "socks", EConfigType.HTTP => "http", EConfigType.Shadowsocks => "shadowsocks",
                    EConfigType.VMess => "vmess", EConfigType.VLESS => "vless", EConfigType.Trojan => "trojan",
                    _ => throw new FixtureFailure("unsupported-base-protocol")
                },
                ["tag"] = server.Remarks, ["listen"] = "127.0.0.1", ["listen_port"] = server.Port
            };
            switch (server.ConfigType)
            {
                case EConfigType.SOCKS:
                case EConfigType.HTTP:
                    inbound["users"] = new JsonArray(new JsonObject { ["username"] = server.Username, ["password"] = server.Password });
                    break;
                case EConfigType.Shadowsocks:
                    inbound["method"] = server.ProtoExtra.SsMethod;
                    inbound["password"] = server.Password;
                    break;
                case EConfigType.VMess:
                case EConfigType.VLESS:
                    inbound["users"] = new JsonArray(new JsonObject { ["uuid"] = server.Password });
                    break;
                    case EConfigType.Trojan:
                        inbound["users"] = new JsonArray(new JsonObject { ["password"] = server.Password });
                        break;
                }
                if (server.ConfigType is EConfigType.VMess or EConfigType.VLESS or EConfigType.Trojan)
                    inbound["tls"] = new JsonObject
                    {
                        ["enabled"] = true, ["certificate_path"] = certificatePath, ["key_path"] = keyPath
                    };
                inbounds.Add(inbound);
        }
        return new JsonObject
        {
            ["log"] = new JsonObject { ["disabled"] = true },
            ["inbounds"] = inbounds,
            ["outbounds"] = new JsonArray(
                new JsonObject { ["type"] = "socks", ["tag"] = "controlled", ["server"] = "127.0.0.1", ["server_port"] = Network.Upstream.Port, ["version"] = "5" },
                new JsonObject { ["type"] = "direct", ["tag"] = "loopback-http" }),
            ["route"] = new JsonObject
            {
                ["rules"] = new JsonArray(new JsonObject
                {
                    ["ip_cidr"] = new JsonArray("127.0.0.1/32"), ["port"] = new JsonArray(Network.HttpBackendPort),
                    ["network"] = "tcp", ["action"] = "route", ["outbound"] = "loopback-http"
                }),
                ["final"] = "controlled"
            }
        };
    }

    private JsonObject XrayConfig(Server[] servers, string certificatePath, string keyPath)
    {
        var inbounds = new JsonArray();
        foreach (var server in servers)
        {
            var settings = new JsonObject();
            var protocol = server.ConfigType switch
            {
                EConfigType.SOCKS => "socks", EConfigType.HTTP => "http", EConfigType.Shadowsocks => "shadowsocks",
                EConfigType.VMess => "vmess", EConfigType.VLESS => "vless", EConfigType.Trojan => "trojan",
                _ => throw new FixtureFailure("unsupported-base-protocol")
            };
            switch (server.ConfigType)
            {
                case EConfigType.SOCKS:
                    settings["auth"] = "password";
                    settings["udp"] = true;
                    settings["ip"] = "127.0.0.1";
                    settings["accounts"] = new JsonArray(new JsonObject { ["user"] = server.Username, ["pass"] = server.Password });
                    break;
                case EConfigType.HTTP:
                    settings["accounts"] = new JsonArray(new JsonObject { ["user"] = server.Username, ["pass"] = server.Password });
                    break;
                case EConfigType.Shadowsocks:
                    settings["method"] = server.ProtoExtra.SsMethod;
                    settings["password"] = server.Password;
                    settings["network"] = "tcp,udp";
                    break;
                case EConfigType.VMess:
                    settings["clients"] = new JsonArray(new JsonObject { ["id"] = server.Password, ["alterId"] = 0 });
                    break;
                case EConfigType.VLESS:
                    settings["clients"] = new JsonArray(new JsonObject { ["id"] = server.Password });
                    settings["decryption"] = "none";
                    break;
                case EConfigType.Trojan:
                    settings["clients"] = new JsonArray(new JsonObject { ["password"] = server.Password });
                    break;
            }
            var inbound = new JsonObject
            {
                ["tag"] = server.Remarks, ["listen"] = "127.0.0.1", ["port"] = server.Port,
                ["protocol"] = protocol, ["settings"] = settings
            };
            if (server.ConfigType is EConfigType.VMess or EConfigType.VLESS or EConfigType.Trojan)
            {
                var stream = new JsonObject { ["network"] = "tcp", ["security"] = "tls" };
                stream["tlsSettings"] = new JsonObject
                {
                    ["certificates"] = new JsonArray(new JsonObject { ["certificateFile"] = certificatePath, ["keyFile"] = keyPath })
                };
                inbound["streamSettings"] = stream;
            }
            inbounds.Add(inbound);
        }
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none" },
            ["inbounds"] = inbounds,
            ["outbounds"] = new JsonArray(
                new JsonObject
                {
                    ["tag"] = "controlled", ["protocol"] = "socks",
                    ["settings"] = new JsonObject
                    {
                        ["servers"] = new JsonArray(new JsonObject { ["address"] = "127.0.0.1", ["port"] = Network.Upstream.Port })
                    },
                    ["mux"] = new JsonObject { ["enabled"] = false }
                },
                new JsonObject { ["tag"] = "loopback-http", ["protocol"] = "freedom", ["settings"] = new JsonObject { ["domainStrategy"] = "AsIs" } }),
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = new JsonArray(new JsonObject
                {
                    ["type"] = "field", ["ip"] = new JsonArray("127.0.0.1/32"),
                    ["port"] = Network.HttpBackendPort.ToString(CultureInfo.InvariantCulture),
                    ["network"] = "tcp", ["outboundTag"] = "loopback-http"
                })
            }
        };
    }

    private static async Task WaitForPortAsync(int port, CoreProcess process, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        while (!deadline.IsCancellationRequested)
        {
            if (process.HasExited) throw new FixtureFailure("server-exited-before-listen");
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            attempt.CancelAfter(TimeSpan.FromMilliseconds(400));
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, attempt.Token).ConfigureAwait(false);
                if (process.HasExited) throw new FixtureFailure("server-exited-during-listen");
                return;
            }
            catch (SocketException) { }
            catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
            try { await Task.Delay(100, deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        throw new FixtureFailure("server-listen-timeout");
    }

    private static void CreatePrivateDirectory(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new FixtureFailure("windows-user-sid-missing");
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
    }

    private static string Secret(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        var failed = new List<string>();
        if (_server != null)
        {
            try { await _server.DisposeAsync().ConfigureAwait(false); }
            catch { failed.Add("server-process"); }
        }
        try { await Network.DisposeAsync().ConfigureAwait(false); }
        catch { failed.Add("controlled-network"); }
        try { if (Directory.Exists(_privateDirectory)) Directory.Delete(_privateDirectory, recursive: true); }
        catch { failed.Add("private-directory"); }
        if (failed.Count != 0) throw new InvalidOperationException("Local fixture cleanup failed (" + string.Join(",", failed) + ").");
    }

    private sealed class FixtureFailure(string category) : InvalidOperationException(
        "Local fixture startup failed (" + category + "). Use sandbox/bin/sing-box.exe 1.14.7 or xray.exe 26.11.9 with the six base protocols; no fixture was skipped.")
    {
        public string Category { get; } = category;
    }

    private sealed class PortLease : IDisposable
    {
        private readonly TcpListener _tcp;
        private readonly UdpClient _udp;
        public int Port { get; }

        private PortLease(TcpListener tcp, UdpClient udp, int port) => (_tcp, _udp, Port) = (tcp, udp, port);

        public static PortLease Reserve()
        {
            for (var attempt = 0; attempt < 16; attempt++)
            {
                var tcp = new TcpListener(IPAddress.Loopback, 0);
                var udp = new UdpClient(AddressFamily.InterNetwork);
                try
                {
                    tcp.Start(1);
                    var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                    udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
                    return new PortLease(tcp, udp, port);
                }
                catch (SocketException)
                {
                    tcp.Stop();
                    udp.Dispose();
                }
                catch
                {
                    tcp.Stop();
                    udp.Dispose();
                    throw;
                }
            }
            throw new FixtureFailure("loopback-port-reservation");
        }

        public void Dispose()
        {
            _tcp.Stop();
            _udp.Dispose();
        }
    }

    private sealed class CoreProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly CancellationTokenSource _drainStop = new();
        private readonly Task[] _drains;
        private bool _disposed;
        public bool HasExited => _process.HasExited;
        public int ExitCode => _process.ExitCode;

        private CoreProcess(Process process)
        {
            _process = process;
            _drains = [DrainAsync(process.StandardOutput, _drainStop.Token), DrainAsync(process.StandardError, _drainStop.Token)];
        }

        public static CoreProcess Start(string executable, string workingDirectory, IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(executable), WorkingDirectory = Path.GetFullPath(workingDirectory),
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            var process = new Process { StartInfo = start };
            try
            {
                if (!process.Start()) throw new FixtureFailure("server-process-start");
                return new CoreProcess(process);
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { }
                process.Dispose();
                throw;
            }
        }

        public Task WaitForExitAsync(CancellationToken token) => _process.WaitForExitAsync(token);

        private static async Task DrainAsync(StreamReader reader, CancellationToken token)
        {
            var buffer = new char[2048];
            try
            {
                while (await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) != 0) { }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException) { }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            var terminated = false;
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                terminated = true;
            }
            finally
            {
                _drainStop.Cancel();
                _process.StandardOutput.Dispose();
                _process.StandardError.Dispose();
                try { await Task.WhenAll(_drains).ConfigureAwait(false); }
                finally
                {
                    _process.Dispose();
                    _drainStop.Dispose();
                }
            }
            if (!terminated) throw new InvalidOperationException("Local fixture server cleanup failed (process-termination).");
        }
    }
}
