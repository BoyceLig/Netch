using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Netch.Servers;

namespace Netch.ConnectivityHarness;

/// <summary>A loopback-only network with an explicit destination allow list, never a general proxy.</summary>
internal sealed class ControlledNetwork : IAsyncDisposable
{
    public const string HttpAddress = "198.18.0.11";
    public const string UdpAddress = "198.18.0.12";
    public const string DnsAddress = "198.18.0.13";
    private const int MaxPacket = 4096;
    private const int MaxHeader = 8192;
    private const int MaxClients = 128;
    private const int MaxReceipts = 4096;
    private static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(3);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly TcpListener _http = new(IPAddress.Loopback, 0);
    private readonly TcpListener _dnsTcp = new(IPAddress.Loopback, 0);
    private readonly TcpListener _socks = new(IPAddress.Loopback, 0);
    private readonly UdpClient _echo = new(AddressFamily.InterNetwork);
    private readonly UdpClient _dnsUdp = new(AddressFamily.InterNetwork);
    private readonly HashSet<TcpClient> _clients = [];
    private readonly HashSet<Task> _sessions = [];
    private readonly List<Task> _workers = [];
    private readonly List<ProbeReceipt> _receipts = [];
    private readonly HashSet<ProbeReceipt> _seen = [];
    // The source port is registered before any bytes are sent to the real backend. Only
    // that backend may turn a successful request into synthetic-destination evidence.
    private readonly ConcurrentDictionary<(bool Datagram, int Backend, int Source), Destination> _origins = new();
    private Task? _disposeTask;
    private string? _failure;

    public SocksServer Upstream { get; }
    public int HttpPort => 18080;
    public int UdpPort => 18081;
    public int DnsPort => 53;
    public string DnsAnswer => "192.0.2.123";
    internal int HttpBackendPort => ((IPEndPoint)_http.LocalEndpoint).Port;
    internal int UdpBackendPort => ((IPEndPoint)_echo.Client.LocalEndPoint!).Port;
    internal int DnsUdpBackendPort => ((IPEndPoint)_dnsUdp.Client.LocalEndPoint!).Port;
    internal int DnsTcpBackendPort => ((IPEndPoint)_dnsTcp.LocalEndpoint).Port;

    public IReadOnlyList<ProbeReceipt> Receipts
    {
        get
        {
            lock (_gate)
            {
                ThrowIfFaulted();
                return Array.AsReadOnly(_receipts.ToArray());
            }
        }
    }

    private ControlledNetwork()
    {
        try
        {
            _http.Start(64);
            _dnsTcp.Start(64);
            _socks.Start(64);
            _echo.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            _dnsUdp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Upstream = new SocksServer("127.0.0.1", checked((ushort)((IPEndPoint)_socks.LocalEndpoint).Port))
            {
                Remarks = "controlled-loopback", MuxEnabled = false, DisplayLog = false,
                IsSub = false, Network = "tcp", AllowInsecure = false
            };
            _workers.Add(WatchAsync(() => AcceptAsync(_http, HandleHttpAsync)));
            _workers.Add(WatchAsync(() => AcceptAsync(_dnsTcp, HandleDnsTcpAsync)));
            _workers.Add(WatchAsync(() => AcceptAsync(_socks, HandleSocksAsync)));
            _workers.Add(WatchAsync(() => ReceiveBackendAsync(_echo, false)));
            _workers.Add(WatchAsync(() => ReceiveBackendAsync(_dnsUdp, true)));
        }
        catch
        {
            _stop.Cancel();
            _http.Stop();
            _dnsTcp.Stop();
            _socks.Stop();
            _echo.Dispose();
            _dnsUdp.Dispose();
            _stop.Dispose();
            throw new InvalidOperationException("Controlled network startup failed (loopback-listener). No external endpoint was contacted.");
        }
    }

    public static Task<ControlledNetwork> StartAsync() => Task.FromResult(new ControlledNetwork());

    public string HttpUrl(string nonce, bool synthetic = true)
    {
        RequireNonce(nonce);
        return synthetic
            ? $"http://{HttpAddress}:{HttpPort}/probe/{nonce}"
            : $"http://127.0.0.1:{HttpBackendPort}/probe/{nonce}";
    }

    public string ResponseBody(string nonce)
    {
        RequireNonce(nonce);
        return "netch-smoke:" + nonce;
    }

    public bool Saw(string protocol, string nonce)
    {
        lock (_gate)
        {
            ThrowIfFaulted();
            var destination = protocol switch
            {
                "http" => new Destination(HttpAddress, HttpPort),
                "udp" => new Destination(UdpAddress, UdpPort),
                "dns" => new Destination(DnsAddress, DnsPort),
                _ => default
            };
            return destination.Address != null &&
                _seen.Contains(new ProbeReceipt(protocol, nonce, destination.Address, destination.Port));
        }
    }

    private void ThrowIfFaulted()
    {
        if (_failure != null)
            throw new InvalidOperationException("Controlled network failed (" + _failure + ").");
    }

    private async Task WatchAsync(Func<Task> action)
    {
        try { await action().ConfigureAwait(false); }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        catch (Exception exception)
        {
            lock (_gate) _failure ??= exception.GetType().Name;
            _stop.Cancel();
        }
    }

    private async Task AcceptAsync(TcpListener listener, Func<TcpClient, CancellationToken, Task> handler)
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposeTask != null || _clients.Count >= MaxClients ||
                    client.Client.RemoteEndPoint is not IPEndPoint remote || !remote.Address.Equals(IPAddress.Loopback))
                {
                    client.Dispose();
                    continue;
                }
                client.NoDelay = true;
                _clients.Add(client);
                var session = ServeAsync(client, handler);
                _sessions.Add(session);
                _ = session.ContinueWith(completed =>
                {
                    lock (_gate) _sessions.Remove(completed);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private async Task ServeAsync(TcpClient client, Func<TcpClient, CancellationToken, Task> handler)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ConnectionLifetime);
        try { await handler(client, timeout.Token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or
                                                   ObjectDisposedException or InvalidDataException) { }
        catch (Exception exception)
        {
            lock (_gate) _failure ??= exception.GetType().Name;
            _stop.Cancel();
        }
        finally
        {
            client.Dispose();
            lock (_gate) _clients.Remove(client);
        }
    }

    private async Task HandleHttpAsync(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        headersTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        var header = await ReadHeaderAsync(stream, headersTimeout.Token).ConfigureAwait(false);
        var nonce = HttpNonce(header);
        if (nonce == null)
        {
            await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token).ConfigureAwait(false);
            return;
        }
        var body = Encoding.UTF8.GetBytes(ResponseBody(nonce));
        RecordBackend(client, "http", nonce, HttpBackendPort);
        var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(response, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
    }

    private static async Task<string> ReadHeaderAsync(Stream stream, CancellationToken token)
    {
        var data = new byte[MaxHeader];
        var single = new byte[1];
        for (var size = 0; size < data.Length; size++)
        {
            await stream.ReadExactlyAsync(single, token).ConfigureAwait(false);
            var value = single[0];
            if (value is not (9 or 10 or 13) && value is < 32 or > 126)
                throw new InvalidDataException("Invalid HTTP header.");
            data[size] = value;
            if (size >= 3 && data[size - 3] == 13 && data[size - 2] == 10 && data[size - 1] == 13 && value == 10)
                return Encoding.ASCII.GetString(data, 0, size + 1);
        }
        throw new InvalidDataException("HTTP header limit exceeded.");
    }

    private static string? HttpNonce(string header)
    {
        var lineEnd = header.IndexOf("\r\n", StringComparison.Ordinal);
        if (lineEnd < 0) return null;
        var fields = header[..lineEnd].Split(' ');
        if (fields.Length != 3 || fields[0] != "GET" || fields[2] is not ("HTTP/1.1" or "HTTP/1.0")) return null;
        var path = fields[1];
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute)) path = absolute.AbsolutePath;
        const string prefix = "/probe/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var nonce = path[prefix.Length..];
        return IsNonce(nonce) ? nonce : null;
    }

    private async Task ReceiveBackendAsync(UdpClient socket, bool dns)
    {
        var backend = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        while (!_stop.IsCancellationRequested)
        {
            var packet = await socket.ReceiveAsync(_stop.Token).ConfigureAwait(false);
            if (!packet.RemoteEndPoint.Address.Equals(IPAddress.Loopback) || packet.Buffer.Length > MaxPacket) continue;
            byte[]? response;
            string? nonce;
            if (dns) response = DnsResponse(packet.Buffer, out nonce);
            else
            {
                nonce = UdpNonce(packet.Buffer);
                response = nonce == null ? null : packet.Buffer;
            }
            if (response == null || nonce == null) continue;
            if (_origins.TryGetValue((true, backend, packet.RemoteEndPoint.Port), out var origin))
                Record(dns ? "dns" : "udp", nonce, origin);
            await socket.SendAsync(response, packet.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
        }
    }

    private async Task HandleDnsTcpAsync(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        var prefix = new byte[2];
        while (!token.IsCancellationRequested)
        {
            var first = await stream.ReadAsync(prefix.AsMemory(0, 1), token).ConfigureAwait(false);
            if (first == 0) return;
            await stream.ReadExactlyAsync(prefix.AsMemory(1, 1), token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadUInt16BigEndian(prefix);
            if (length is < 12 or > MaxPacket) throw new InvalidDataException("DNS message limit exceeded.");
            var query = new byte[length];
            await stream.ReadExactlyAsync(query, token).ConfigureAwait(false);
            var response = DnsResponse(query, out var nonce);
            if (response == null || nonce == null) return;
            BinaryPrimitives.WriteUInt16BigEndian(prefix, checked((ushort)response.Length));
            RecordBackend(client, "dns", nonce, DnsTcpBackendPort);
            await stream.WriteAsync(prefix, token).ConfigureAwait(false);
            await stream.WriteAsync(response, token).ConfigureAwait(false);
        }
    }

    private byte[]? DnsResponse(byte[] query, out string? nonce)
    {
        nonce = null;
        if (query.Length < 12 || query.Length > MaxPacket || (query[2] & 0xf8) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(4, 2)) != 1) return null;
        var labels = new List<string>(3);
        var index = 12;
        var nameSize = 0;
        while (index < query.Length)
        {
            var length = query[index++];
            if (length == 0) break;
            if (length > 63 || index + length > query.Length || (nameSize += length + 1) > 254 || labels.Count >= 3) return null;
            for (var i = index; i < index + length; i++)
                if (query[i] is < 33 or > 126) return null;
            labels.Add(Encoding.ASCII.GetString(query, index, length));
            index += length;
        }
        if (labels.Count != 3 || index > query.Length || index + 4 > query.Length || query[index - 1] != 0 ||
            !labels[1].Equals("smoke", StringComparison.OrdinalIgnoreCase) ||
            !labels[2].Equals("invalid", StringComparison.OrdinalIgnoreCase) || !IsNonce(labels[0]) ||
            BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(index, 2)) != 1 ||
            BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(index + 2, 2)) != 1) return null;
        index += 4;
        var answer = new byte[index + 16];
        Buffer.BlockCopy(query, 0, answer, 0, index);
        answer[2] = (byte)(0x84 | (query[2] & 1)); // QR, AA, and the request's RD bit.
        answer[3] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(6, 2), 1);
        answer[8] = answer[9] = answer[10] = answer[11] = 0;
        byte[] resource = [0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, 192, 0, 2, 123];
        Buffer.BlockCopy(resource, 0, answer, index, resource.Length);
        nonce = labels[0];
        return answer;
    }

    private static string? UdpNonce(byte[] payload)
    {
        if (payload.Length is < 1 or > 128 || payload.Any(value => value > 127)) return null;
        var text = Encoding.ASCII.GetString(payload);
        const string prefix = "netch-smoke:";
        // The mode child uses the prefixed payload; bare nonces are also useful to
        // callers testing the echo fixture itself. Both are echoed byte-for-byte.
        var nonce = text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;
        return IsNonce(nonce) ? nonce : null;
    }

    private async Task HandleSocksAsync(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(10));
        var greeting = new byte[2];
        await stream.ReadExactlyAsync(greeting, handshake.Token).ConfigureAwait(false);
        if (greeting[0] != 5 || greeting[1] == 0) return;
        var methods = new byte[greeting[1]];
        await stream.ReadExactlyAsync(methods, handshake.Token).ConfigureAwait(false);
        if (!methods.Contains((byte)0))
        {
            await stream.WriteAsync(new byte[] { 5, 255 }, handshake.Token).ConfigureAwait(false);
            return;
        }
        await stream.WriteAsync(new byte[] { 5, 0 }, handshake.Token).ConfigureAwait(false);
        var request = new byte[4];
        await stream.ReadExactlyAsync(request, handshake.Token).ConfigureAwait(false);
        if (request[0] != 5 || request[2] != 0) return;
        var destination = await ReadDestinationAsync(stream, request[3], handshake.Token).ConfigureAwait(false);
        if (request[1] == 3)
        {
            if (destination.Address is not ("0.0.0.0" or "127.0.0.1" or "::"))
            {
                await SocksReplyAsync(stream, 2, 0, handshake.Token).ConfigureAwait(false);
                return;
            }
            await AssociateAsync(client, stream, destination.Port, token).ConfigureAwait(false);
            return;
        }
        if (request[1] != 1)
        {
            await SocksReplyAsync(stream, 7, 0, handshake.Token).ConfigureAwait(false);
            return;
        }
        var backend = TcpBackend(destination);
        if (backend == 0)
        {
            await SocksReplyAsync(stream, 2, 0, handshake.Token).ConfigureAwait(false);
            return;
        }
        using var outgoing = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        await outgoing.ConnectAsync(IPAddress.Loopback, backend, handshake.Token).ConfigureAwait(false);
        var key = (false, backend, ((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
        var synthetic = destination.Address is HttpAddress or DnsAddress;
        if (synthetic && !_origins.TryAdd(key, destination)) throw new InvalidOperationException("Duplicate backend origin.");
        try
        {
            await SocksReplyAsync(stream, 0, ((IPEndPoint)outgoing.Client.LocalEndPoint!).Port, handshake.Token).ConfigureAwait(false);
            await RelayAsync(client, outgoing, token).ConfigureAwait(false);
        }
        finally { if (synthetic) _origins.TryRemove(key, out _); }
    }

    private int TcpBackend(Destination destination)
    {
        if (destination == new Destination(HttpAddress, HttpPort)) return HttpBackendPort;
        if (destination == new Destination(DnsAddress, DnsPort)) return DnsTcpBackendPort;
        if (destination.Address == "127.0.0.1" &&
            (destination.Port == HttpBackendPort || destination.Port == DnsTcpBackendPort)) return destination.Port;
        return 0;
    }

    private int UdpBackend(Destination destination)
    {
        if (destination == new Destination(UdpAddress, UdpPort)) return UdpBackendPort;
        if (destination == new Destination(DnsAddress, DnsPort)) return DnsUdpBackendPort;
        if (destination.Address == "127.0.0.1" &&
            (destination.Port == UdpBackendPort || destination.Port == DnsUdpBackendPort)) return destination.Port;
        return 0;
    }

    private static async Task<Destination> ReadDestinationAsync(Stream stream, byte type, CancellationToken token)
    {
        int size;
        if (type == 1) size = 4;
        else if (type == 4) size = 16;
        else if (type == 3)
        {
            var length = new byte[1];
            await stream.ReadExactlyAsync(length, token).ConfigureAwait(false);
            size = length[0];
            if (size == 0) throw new InvalidDataException("Empty SOCKS address.");
        }
        else throw new InvalidDataException("Unsupported SOCKS address.");
        var data = new byte[size + 2];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        var address = type == 3 ? Encoding.ASCII.GetString(data, 0, size) : new IPAddress(data.AsSpan(0, size)).ToString();
        // Domains are never resolved, including localhost. Numeric domain encodings
        // can be canonicalized without a DNS request.
        if (type == 3 && IPAddress.TryParse(address, out var numeric)) address = numeric.ToString();
        return new Destination(address, BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(size, 2)));
    }

    private static Task SocksReplyAsync(Stream stream, byte status, int port, CancellationToken token)
    {
        byte[] reply = [5, status, 0, 1, 127, 0, 0, 1, (byte)(port >> 8), (byte)port];
        return stream.WriteAsync(reply, token).AsTask();
    }

    private async Task AssociateAsync(TcpClient control, NetworkStream stream, int requestedPort, CancellationToken token)
    {
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        await SocksReplyAsync(stream, 0, ((IPEndPoint)relay.Client.LocalEndPoint!).Port, token).ConfigureAwait(false);
        var relayTask = RelayUdpAsync(relay, requestedPort, lifetime.Token);
        var closed = WaitForCloseAsync(stream, lifetime.Token);
        try
        {
            var finished = await Task.WhenAny(relayTask, closed).ConfigureAwait(false);
            await finished.ConfigureAwait(false);
        }
        finally
        {
            lifetime.Cancel();
            relay.Dispose();
            try { control.Client.Shutdown(SocketShutdown.Both); }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException) { }
            try { await IgnoreCancellationAsync(relayTask).ConfigureAwait(false); }
            finally { await IgnoreCancellationAsync(closed).ConfigureAwait(false); }
        }
    }

    private static async Task WaitForCloseAsync(Stream stream, CancellationToken token)
    {
        var data = new byte[1];
        // RFC 1928 binds the UDP association to this TCP connection's lifetime.
        if (await stream.ReadAsync(data, token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Unexpected SOCKS association data.");
    }

    private async Task RelayUdpAsync(UdpClient relay, int requestedPort, CancellationToken token)
    {
        IPEndPoint? sender = requestedPort == 0 ? null : new IPEndPoint(IPAddress.Loopback, requestedPort);
        while (!token.IsCancellationRequested)
        {
            var packet = await relay.ReceiveAsync(token).ConfigureAwait(false);
            if (!packet.RemoteEndPoint.Address.Equals(IPAddress.Loopback) || packet.Buffer.Length > MaxPacket + 262 ||
                sender != null && !sender.Equals(packet.RemoteEndPoint)) continue;
            if (!TryUdpDestination(packet.Buffer, out var destination, out var headerSize)) continue;
            var backend = UdpBackend(destination);
            if (backend == 0 || packet.Buffer.Length - headerSize > MaxPacket) continue;
            sender ??= packet.RemoteEndPoint;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var outgoing = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            outgoing.Connect(IPAddress.Loopback, backend);
            var key = (true, backend, ((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
            var synthetic = destination.Address is UdpAddress or DnsAddress;
            if (synthetic && !_origins.TryAdd(key, destination)) throw new InvalidOperationException("Duplicate backend origin.");
            try
            {
                await outgoing.SendAsync(packet.Buffer.AsMemory(headerSize), timeout.Token).ConfigureAwait(false);
                var answer = await outgoing.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (answer.Buffer.Length > MaxPacket) continue;
                var response = new byte[headerSize + answer.Buffer.Length];
                Buffer.BlockCopy(packet.Buffer, 0, response, 0, headerSize);
                Buffer.BlockCopy(answer.Buffer, 0, response, headerSize, answer.Buffer.Length);
                await relay.SendAsync(response, sender, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            finally { if (synthetic) _origins.TryRemove(key, out _); }
        }
    }

    private static bool TryUdpDestination(byte[] packet, out Destination destination, out int headerSize)
    {
        destination = default;
        headerSize = 0;
        if (packet.Length < 4 || packet[0] != 0 || packet[1] != 0 || packet[2] != 0) return false;
        var index = 4;
        var type = packet[3];
        int length;
        if (type == 1) length = 4;
        else if (type == 4) length = 16;
        else if (type == 3)
        {
            if (packet.Length < 5) return false;
            length = packet[index++];
            if (length == 0) return false;
        }
        else return false;
        if (index + length + 2 > packet.Length) return false;
        var address = type == 3 ? Encoding.ASCII.GetString(packet, index, length) : new IPAddress(packet.AsSpan(index, length)).ToString();
        if (type == 3 && IPAddress.TryParse(address, out var numeric)) address = numeric.ToString();
        destination = new Destination(address, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(index + length, 2)));
        headerSize = index + length + 2;
        return true;
    }

    private static async Task RelayAsync(TcpClient incoming, TcpClient outgoing, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var upload = RelayDirectionAsync(incoming.GetStream(), outgoing.GetStream(), outgoing.Client, lifetime.Token);
        var download = RelayDirectionAsync(outgoing.GetStream(), incoming.GetStream(), incoming.Client, lifetime.Token);
        try
        {
            // Preserve both TCP half-closes. In particular, do not cancel the
            // upload pump merely because the HTTP backend completed its response;
            // a sibling cancellation can turn a valid Content-Length response
            // into a reset before the core has consumed it.
            await Task.WhenAll(upload, download).ConfigureAwait(false);
        }
        catch
        {
            lifetime.Cancel();
            try { await Task.WhenAll(upload, download).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or IOException or SocketException or InvalidDataException) { }
            throw;
        }
    }

    private static async Task RelayDirectionAsync(Stream source, Stream target, Socket targetSocket, CancellationToken token)
    {
        await CopyBoundedAsync(source, target, token).ConfigureAwait(false);
        try { targetSocket.Shutdown(SocketShutdown.Send); }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException) { }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, CancellationToken token)
    {
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            var count = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) return;
            if ((total += count) > 65536) throw new InvalidDataException("Controlled stream limit exceeded.");
            await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or IOException or SocketException or InvalidDataException) { }
    }

    private void RecordBackend(TcpClient client, string protocol, string nonce, int backend)
    {
        if (client.Client.RemoteEndPoint is IPEndPoint remote && _origins.TryGetValue((false, backend, remote.Port), out var origin))
            Record(protocol, nonce, origin);
    }

    private void Record(string protocol, string nonce, Destination origin)
    {
        var expected = protocol switch
        {
            "http" => new Destination(HttpAddress, HttpPort),
            "udp" => new Destination(UdpAddress, UdpPort),
            "dns" => new Destination(DnsAddress, DnsPort),
            _ => default
        };
        if (origin != expected) return;
        var receipt = new ProbeReceipt(protocol, nonce, origin.Address, origin.Port);
        lock (_gate)
        {
            if (_seen.Contains(receipt)) return;
            if (_receipts.Count >= MaxReceipts) throw new InvalidOperationException("Receipt limit exceeded.");
            _seen.Add(receipt);
            _receipts.Add(receipt);
        }
    }

    private static bool IsNonce(string? nonce) => nonce is { Length: > 0 and <= 63 } &&
        nonce.All(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    private static void RequireNonce(string nonce)
    {
        if (!IsNonce(nonce)) throw new ArgumentException("The probe nonce must be 1–63 ASCII letters, digits, hyphens or underscores.", nameof(nonce));
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        _stop.Cancel();
        _http.Stop();
        _dnsTcp.Stop();
        _socks.Stop();
        _echo.Dispose();
        _dnsUdp.Dispose();
        lock (_gate)
            foreach (var client in _clients.ToArray()) client.Dispose();
        await Task.WhenAll(_workers).ConfigureAwait(false);
        Task[] sessions;
        lock (_gate) sessions = _sessions.ToArray();
        await Task.WhenAll(sessions).ConfigureAwait(false);
        _origins.Clear();
        _stop.Dispose();
    }

    private readonly record struct Destination(string Address, int Port);
}
