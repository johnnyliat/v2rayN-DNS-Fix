using System.Net;
using System.Net.Sockets;

namespace DnsFix.Core;

/// <summary>
/// Minimal DNS wire client: sends one A query directly to a candidate server
/// over UDP (TCP fallback), parses only enough of the response to know it is a
/// well-formed DNS answer for our query. This bypasses the Windows DNS Client
/// service on purpose — it answers "does this server answer at all through the
/// TUN?", not "what does the OS resolver do?". No external packages.
/// </summary>
public static class RawDnsProbe
{
    /// <summary>Probe one server. Returns (reachable, milliseconds, detail).</summary>
    public static async Task<(bool Reachable, long Milliseconds, string Detail)> ProbeAsync(
        string server, string domain, int timeoutMs, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!IPAddress.TryParse(server, out var ip)) return (false, sw.ElapsedMilliseconds, "not an IP address");
            var query = BuildQuery(domain, 1); // QTYPE A = 1
            // UDP first.
            using var udp = new UdpClient(ip.AddressFamily);
            udp.Client.ReceiveTimeout = timeoutMs;
            udp.Client.SendTimeout = timeoutMs;
            await udp.SendAsync(query, new IPEndPoint(ip, 53), ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var result = await udp.ReceiveAsync(cts.Token);
            sw.Stop();
            return ParseResponse(result.Buffer, query) is { } detail
                ? (true, sw.ElapsedMilliseconds, detail)
                : (false, sw.ElapsedMilliseconds, "malformed response");
        }
        catch (OperationCanceledException)
        {
            // UDP timed out: one TCP attempt, same question. Some networks drop UDP 53.
            return await ProbeTcpAsync(server, domain, timeoutMs, ct);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return await ProbeTcpAsync(server, domain, timeoutMs, ct);
        }
    }

    private static async Task<(bool Reachable, long Milliseconds, string Detail)> ProbeTcpAsync(
        string server, string domain, int timeoutMs, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!IPAddress.TryParse(server, out var ip)) return (false, 0, "not an IP address");
            using var tcp = new TcpClient(ip.AddressFamily);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(new IPEndPoint(ip, 53), cts.Token);
            var query = BuildQuery(domain, 1);
            var stream = tcp.GetStream();
            var framed = new byte[2 + query.Length];
            framed[0] = (byte)(query.Length >> 8);
            framed[1] = (byte)query.Length;
            query.CopyTo(framed, 2);
            await stream.WriteAsync(framed, cts.Token);
            var lenBuf = new byte[2];
            await ReadExactAsync(stream, lenBuf, cts.Token);
            var len = (lenBuf[0] << 8) | lenBuf[1];
            if (len is <= 0 or > 8192) return (false, sw.ElapsedMilliseconds, "bad TCP length");
            var resp = new byte[len];
            await ReadExactAsync(stream, resp, cts.Token);
            sw.Stop();
            return ParseResponse(resp, query) is { } detail
                ? (true, sw.ElapsedMilliseconds, "TCP: " + detail)
                : (false, sw.ElapsedMilliseconds, "malformed TCP response");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, sw.ElapsedMilliseconds, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buf, CancellationToken ct)
    {
        var read = 0;
        while (read < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(read, buf.Length - read), ct);
            if (n == 0) throw new IOException("connection closed");
            read += n;
        }
    }

    private static byte[] BuildQuery(string domain, ushort qtype)
    {
        // Fixed transaction id per call is fine for a probe; response id is checked.
        var id = (ushort)Random.Shared.Next(1, 0xFFFF);
        using var ms = new MemoryStream();
        ms.WriteByte((byte)(id >> 8)); ms.WriteByte((byte)id);
        ms.WriteByte(0x01); ms.WriteByte(0x00); // RD=1
        ms.WriteByte(0x00); ms.WriteByte(0x01); // QDCOUNT=1
        ms.WriteByte(0x00); ms.WriteByte(0x00); // ANCOUNT
        ms.WriteByte(0x00); ms.WriteByte(0x00); // NSCOUNT
        ms.WriteByte(0x00); ms.WriteByte(0x00); // ARCOUNT
        foreach (var label in domain.TrimEnd('.').Split('.'))
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0x00);
        ms.WriteByte((byte)(qtype >> 8)); ms.WriteByte((byte)qtype);
        ms.WriteByte(0x00); ms.WriteByte(0x01); // QCLASS IN
        return ms.ToArray();
    }

    /// <summary>Returns a short description when the buffer is a DNS response to our query, else null.</summary>
    private static string? ParseResponse(byte[] resp, byte[] query)
    {
        if (resp.Length < 12) return null;
        if (resp[0] != query[0] || resp[1] != query[1]) return null; // transaction id mismatch
        var rcode = resp[3] & 0x0F;
        var anCount = (resp[6] << 8) | resp[7];
        return rcode switch
        {
            0 => $"NOERROR answers={anCount}",
            3 => "NXDOMAIN (server answered, name does not exist — still reachable)",
            _ => $"RCODE={rcode} (server answered)",
        };
    }
}
