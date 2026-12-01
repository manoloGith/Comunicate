using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MobileBridge.Core;

public enum DiscoveryMethod { Mdns, UdpBroadcast, Gateway, Manual }

/// <summary>Candidato encontrado. <see cref="ShortFingerprint"/> solo sirve para elegir; la autenticación es el pin TLS.</summary>
public sealed record Candidate(DiscoveryMethod Method, IPAddress Address, int Port, string? ShortFingerprint, string? Name, double ElapsedMs);

public static class UdpBroadcastDiscovery
{
    /// <summary>
    /// Envía la sonda a 255.255.255.255 y a la difusión dirigida de cada interfaz activa
    /// y recoge respuestas unicast durante <paramref name="timeout"/>.
    /// </summary>
    public static async Task<IReadOnlyList<Candidate>> RunAsync(TimeSpan timeout, int udpPort = Protocol.DefaultUdpDiscoveryPort,
        IEnumerable<IPAddress>? extraTargets = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var i in NetworkInfo.ActiveInterfaces()) foreach (var b in i.BroadcastAddresses) targets.Add(b);
        if (extraTargets != null) foreach (var t in extraTargets) targets.Add(t);
        var probe = Encoding.ASCII.GetBytes(Protocol.DiscoveryProbe);
        foreach (var t in targets)
        {
            try { await udp.SendAsync(probe, new IPEndPoint(t, udpPort), ct).ConfigureAwait(false); }
            catch (SocketException) { /* interfaz sin ruta de difusión */ }
        }

        var found = new Dictionary<(IPAddress, int), Candidate>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var c = ParseReply(r.Buffer, r.RemoteEndPoint.Address, sw.Elapsed.TotalMilliseconds);
                if (c != null) found.TryAdd((c.Address, c.Port), c);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (SocketException) { }
        return found.Values.ToList();
    }

    public static Candidate? ParseReply(byte[] data, IPAddress from, double elapsedMs)
    {
        if (data.Length > 1024) return null;
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.GetProperty("svc").GetString() != "mobilebridge") return null;
            int port = root.GetProperty("port").GetInt32();
            if (port is <= 0 or > 65535) return null;
            return new Candidate(DiscoveryMethod.UdpBroadcast, from, port,
                root.TryGetProperty("fp", out var fp) ? fp.GetString() : null,
                root.TryGetProperty("name", out var n) ? n.GetString() : null, elapsedMs);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}

public static class GatewayProbe
{
    /// <summary>
    /// Hipótesis de hotspot: el móvil suele ser la puerta de enlace. Se comprueba con
    /// una conexión TCP corta al puerto del servicio (sin asumirlo: se registra el resultado).
    /// </summary>
    public static async Task<IReadOnlyList<Candidate>> RunAsync(TimeSpan timeout, int port = Protocol.DefaultTcpPort, CancellationToken ct = default)
    {
        var gws = NetworkInfo.ActiveInterfaces().SelectMany(i => i.Gateways).Distinct().ToList();
        var tasks = gws.Select(async gw =>
        {
            var sw = Stopwatch.StartNew();
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                await tcp.ConnectAsync(gw, port, cts.Token).ConfigureAwait(false);
                return new Candidate(DiscoveryMethod.Gateway, gw, port, null, null, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { return null; }
        });
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).Where(c => c != null).ToList()!;
    }
}
