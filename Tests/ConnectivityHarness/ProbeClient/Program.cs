using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// One invocation performs one direct probe. All destinations and payloads are
// synthetic; no system resolver, configured proxy, credentials, or user data is used.
// --protocol http|udp|dns --address <synthetic IPv4> --port <port> --nonce <32hex>
// HTTP also accepts --url <controlled HTTP URL>; DNS accepts --dns-answer <test IPv4>.
// stdout is one bounded JSON record; exit 0 = verified response, 1 = probe failed,
// 2 = invalid invocation. The harness must separately require upstream receipts.
var result = new ProbeResult();
var exitCode = 1;
try
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    if (args.Length % 2 != 0) throw new ArgumentException();
    for (var i = 0; i < args.Length; i += 2)
        if (!args[i].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException();
    if (options.Keys.Any(key => key is not ("--protocol" or "--address" or "--port" or "--nonce" or "--url" or "--dns-answer")))
        throw new ArgumentException();
    var protocol = options["--protocol"];
    var nonce = options["--nonce"];
    if (protocol is not ("http" or "udp" or "dns") || !Regex.IsMatch(nonce, "^[a-f0-9]{32}$"))
        throw new ArgumentException();
    if (!IPAddress.TryParse(options["--address"], out var address) ||
        address.ToString() != (protocol switch { "http" => "198.18.0.11", "udp" => "198.18.0.12", _ => "198.18.0.13" }) ||
        !int.TryParse(options["--port"], out var port) || port is < 1 or > 65535 || protocol == "dns" && port != 53)
        throw new ArgumentException();
    result.Protocol = protocol;
    result.Nonce = nonce;
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
    var token = deadline.Token;
    switch (protocol)
    {
        case "http":
        {
            var url = options["--url"];
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
                uri.Host != address.ToString() || uri.Port != port || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                throw new ArgumentException();
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                Proxy = null,
                Credentials = null,
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(8)
            };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, uri)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.ConnectionClose = true;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            using var stream = await response.Content.ReadAsStreamAsync(token);
            var expected = Encoding.UTF8.GetBytes("netch-smoke:" + nonce);
            var buffer = new byte[expected.Length + 1];
            var length = 0;
            while (length < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(length), token);
                if (count == 0) break;
                length += count;
            }
            Require(response.StatusCode == HttpStatusCode.OK && length == expected.Length &&
                buffer.AsSpan(0, length).SequenceEqual(expected));
            break;
        }
        case "udp":
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            var remote = new IPEndPoint(address, port);
            await socket.ConnectAsync(remote, token);
            var payload = Encoding.UTF8.GetBytes("netch-smoke:" + nonce);
            Require(await socket.SendAsync(payload, SocketFlags.None, token) == payload.Length);
            var buffer = new byte[256];
            var length = await socket.ReceiveAsync(buffer, SocketFlags.None, token);
            Require(buffer.AsSpan(0, length).SequenceEqual(payload));
            break;
        }
        case "dns":
        {
            if (!options.TryGetValue("--dns-answer", out var answer) || answer != "192.0.2.123")
                throw new ArgumentException();
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(new IPEndPoint(address, port), token);
            var query = CreateDnsQuery(nonce, out var transaction);
            Require(await socket.SendAsync(query, SocketFlags.None, token) == query.Length);
            var buffer = new byte[2048];
            var length = await socket.ReceiveAsync(buffer, SocketFlags.None, token);
            ValidateDnsAnswer(buffer.AsSpan(0, length), query, transaction, nonce, IPAddress.Parse(answer));
            break;
        }
    }
    result.Status = "pass";
    exitCode = 0;
}
catch (Exception exception)
{
    result.Status = "fail";
    result.FailureCategory = exception switch
    {
        ArgumentException or KeyNotFoundException or FormatException => "invalid_arguments",
        OperationCanceledException => "probe_timeout",
        InvalidDataException => "response_mismatch",
        SocketException or HttpRequestException or IOException => "direct_connection_failed",
        _ => "probe_execution_failed"
    };
    if (result.FailureCategory == "invalid_arguments") exitCode = 2;
}
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
return exitCode;

static void Require(bool condition)
{
    if (!condition) throw new InvalidDataException();
}

static byte[] CreateDnsQuery(string nonce, out ushort transaction)
{
    transaction = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
    using var output = new MemoryStream();
    output.Write(new byte[] { (byte)(transaction >> 8), (byte)transaction, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
    foreach (var label in new[] { nonce, "smoke", "invalid" })
    {
        output.WriteByte((byte)label.Length);
        output.Write(Encoding.ASCII.GetBytes(label));
    }
    output.Write(new byte[] { 0, 0, 1, 0, 1 });
    return output.ToArray();
}

static void ValidateDnsAnswer(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> query, ushort transaction,
    string nonce, IPAddress answer)
{
    Require(packet.Length >= query.Length && Read16(packet, 0) == transaction);
    var flags = Read16(packet, 2);
    Require((flags & 0x8000) != 0 && (flags & 0x7800) == 0 && (flags & 0x0200) == 0 && (flags & 15) == 0);
    Require(Read16(packet, 4) == 1 && Read16(packet, 6) == 1 && Read16(packet, 8) == 0 && Read16(packet, 10) == 0);
    var offset = 12;
    Require(ReadDnsName(packet, ref offset) == nonce + ".smoke.invalid");
    Require(Read16(packet, offset) == 1 && Read16(packet, offset + 2) == 1);
    offset += 4;
    Require(ReadDnsName(packet, ref offset) == nonce + ".smoke.invalid");
    Require(Read16(packet, offset) == 1 && Read16(packet, offset + 2) == 1 && Read16(packet, offset + 8) == 4);
    offset += 10;
    Require(offset + 4 == packet.Length && packet.Slice(offset, 4).SequenceEqual(answer.GetAddressBytes()));
}

static ushort Read16(ReadOnlySpan<byte> packet, int offset)
{
    Require(offset >= 0 && offset + 2 <= packet.Length);
    return BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset, 2));
}

static string ReadDnsName(ReadOnlySpan<byte> packet, ref int offset)
{
    var labels = new List<string>();
    var cursor = offset;
    var jumped = false;
    for (var hops = 0; hops < 64; hops++)
    {
        Require(cursor >= 0 && cursor < packet.Length);
        var length = packet[cursor++];
        if (length == 0)
        {
            if (!jumped) offset = cursor;
            return string.Join('.', labels);
        }
        if ((length & 0xC0) == 0xC0)
        {
            Require(cursor < packet.Length);
            var destination = ((length & 0x3F) << 8) | packet[cursor++];
            Require(destination < cursor - 2);
            if (!jumped) offset = cursor;
            jumped = true;
            cursor = destination;
            continue;
        }
        Require((length & 0xC0) == 0 && length <= 63 && cursor + length <= packet.Length);
        labels.Add(Encoding.ASCII.GetString(packet.Slice(cursor, length)));
        cursor += length;
    }
    throw new InvalidDataException();
}

internal sealed class ProbeResult
{
    public int SchemaVersion { get; } = 1;
    public string Protocol { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Status { get; set; } = "fail";
    public string? FailureCategory { get; set; }
}
