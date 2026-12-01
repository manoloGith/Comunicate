using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MobileBridge.Core;

/// <summary>
/// Cliente mDNS/DNS-SD mínimo (RFC 6762/6763): una consulta PTR con el bit QU
/// (respuesta unicast) y análisis de PTR/SRV/TXT/A. Solo lo necesario para la Fase 1;
/// sin dependencias externas. Windows 10+ trae su propio respondedor mDNS en el puerto
/// 5353, por eso se envía desde un puerto efímero y se pide respuesta unicast.
/// </summary>
public static class MdnsDiscovery
{
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    public static async Task<IReadOnlyList<Candidate>> RunAsync(TimeSpan timeout, string service = Protocol.DnsSdService, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var query = BuildQuery(service);
        var sockets = new List<UdpClient>();
        foreach (var iface in NetworkInfo.ActiveInterfaces())
            foreach (var (addr, _) in iface.IPv4)
            {
                try
                {
                    var u = new UdpClient(new IPEndPoint(addr, 0));
                    u.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
                    u.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    sockets.Add(u);
                }
                catch (SocketException) { }
            }
        var results = new Dictionary<(IPAddress, int), Candidate>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var loops = sockets.Select(async u =>
            {
                try
                {
                    await u.SendAsync(query, Group, cts.Token).ConfigureAwait(false);
                    while (true)
                    {
                        var r = await u.ReceiveAsync(cts.Token).ConfigureAwait(false);
                        foreach (var c in ParseResponse(r.Buffer, r.RemoteEndPoint.Address, service, sw.Elapsed.TotalMilliseconds))
                            lock (results) results.TryAdd((c.Address, c.Port), c);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException) { }
            });
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        finally { foreach (var u in sockets) u.Dispose(); }
        return results.Values.ToList();
    }

    public static byte[] BuildQuery(string service)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }); // id=0, flags=0, qdcount=1
        WriteName(ms, service);
        ms.Write(new byte[] { 0, 12, 0x80, 1 }); // QTYPE=PTR, QCLASS=IN con bit QU
        return ms.ToArray();
    }

    private static void WriteName(Stream s, string name)
    {
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var b = Encoding.UTF8.GetBytes(label);
            if (b.Length is 0 or > 63) throw new ArgumentException("invalid label");
            s.WriteByte((byte)b.Length); s.Write(b);
        }
        s.WriteByte(0);
    }

    private sealed record Rr(string Name, ushort Type, byte[] Msg, int RdOff, int RdLen);

    public static IEnumerable<Candidate> ParseResponse(byte[] msg, IPAddress from, string service, double elapsedMs)
    {
        List<Rr> rrs;
        try { rrs = ParseRecords(msg); } catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException) { yield break; }
        var svc = service.TrimEnd('.').ToLowerInvariant();
        foreach (var ptr in rrs.Where(r => r.Type == 12 && r.Name.Equals(svc, StringComparison.OrdinalIgnoreCase)))
        {
            var instance = ReadName(msg, ptr.RdOff, out _);
            var srv = rrs.FirstOrDefault(r => r.Type == 33 && r.Name.Equals(instance, StringComparison.OrdinalIgnoreCase));
            if (srv is null) continue;
            int port = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(srv.RdOff + 4));
            var target = ReadName(msg, srv.RdOff + 6, out _);
            var a = rrs.FirstOrDefault(r => r.Type == 1 && r.RdLen == 4 && r.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            var addr = a is null ? from : new IPAddress(msg.AsSpan(a.RdOff, 4));
            string? fp = null;
            var txt = rrs.FirstOrDefault(r => r.Type == 16 && r.Name.Equals(instance, StringComparison.OrdinalIgnoreCase));
            if (txt != null)
                for (int i = txt.RdOff; i < txt.RdOff + txt.RdLen;)
                {
                    int l = msg[i];
                    var kv = Encoding.UTF8.GetString(msg, i + 1, l);
                    if (kv.StartsWith("fp=")) fp = kv[3..];
                    i += 1 + l;
                }
            var instName = instance.EndsWith("." + svc, StringComparison.OrdinalIgnoreCase) ? instance[..^(svc.Length + 1)] : instance;
            yield return new Candidate(DiscoveryMethod.Mdns, addr, port, fp, instName, elapsedMs);
        }
    }

    private static List<Rr> ParseRecords(byte[] m)
    {
        if (m.Length < 12) throw new ArgumentException("short");
        int qd = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(4)), an = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(6)),
            ns = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(8)), ar = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(10));
        int off = 12;
        for (int i = 0; i < qd; i++) { ReadName(m, off, out off); off += 4; }
        var list = new List<Rr>();
        for (int i = 0; i < an + ns + ar; i++)
        {
            var name = ReadName(m, off, out off);
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(off));
            int rdlen = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(off + 8));
            off += 10;
            if (off + rdlen > m.Length) throw new ArgumentException("rdata overflow");
            list.Add(new Rr(name, type, m, off, rdlen));
            off += rdlen;
        }
        return list;
    }

    /// <summary>Lee un nombre DNS con soporte de compresión; protegido contra bucles.</summary>
    public static string ReadName(byte[] m, int off, out int next)
    {
        var labels = new List<string>();
        next = -1;
        int jumps = 0;
        while (true)
        {
            int len = m[off];
            if (len == 0) { if (next < 0) next = off + 1; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (++jumps > 16) throw new FormatException("compression loop");
                if (next < 0) next = off + 2;
                off = ((len & 0x3F) << 8) | m[off + 1];
                continue;
            }
            if (off + 1 + len > m.Length) throw new ArgumentException("label overflow");
            labels.Add(Encoding.UTF8.GetString(m, off + 1, len));
            off += 1 + len;
        }
        return string.Join('.', labels);
    }
}
