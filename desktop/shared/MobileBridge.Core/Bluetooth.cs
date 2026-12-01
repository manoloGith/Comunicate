using System.Net.Sockets;

namespace MobileBridge.Core;

/// <summary>Dispositivo Bluetooth emparejado en el sistema (candidato a ser el móvil).</summary>
public sealed record BtDevice(string Id, string Name);

/// <summary>
/// Acceso a Bluetooth clásico (RFCOMM) del sistema. Implementación real en la app de Windows; en otros sistemas no hay.
/// El móvil publica dos servicios: control y datos (RFCOMM admite una conexión por canal entre dos equipos).
/// </summary>
public interface IBluetoothConnector
{
    bool Available { get; }
    Task<IReadOnlyList<BtDevice>> PairedDevicesAsync(CancellationToken ct);
    /// <summary>Abre un flujo crudo con el servicio de Comunicate del dispositivo (control o datos).</summary>
    Task<Stream> ConnectAsync(string deviceId, bool data, CancellationToken ct);
}

public static class BluetoothIds
{
    public static readonly Guid Control = Guid.Parse("6f1f0c1e-7c3a-4e57-9a51-c0a1ab1e0001");
    public static readonly Guid Data = Guid.Parse("6f1f0c1e-7c3a-4e57-9a51-c0a1ab1e0002");
}

/// <summary>
/// «Bluetooth» simulado sobre TCP en claro (pruebas de interoperabilidad): el servidor de pruebas entrega esas
/// conexiones al mismo camino que usa el móvil para RFCOMM. Formato: host:puertoControl:puertoDatos.
/// </summary>
public sealed class TcpRawBluetooth(string host, int controlPort, int dataPort) : IBluetoothConnector
{
    public bool Available => true;
    public Task<IReadOnlyList<BtDevice>> PairedDevicesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BtDevice>>(new[] { new BtDevice("sim", "Móvil (simulado)") });
    public async Task<Stream> ConnectAsync(string deviceId, bool data, CancellationToken ct)
    {
        var c = new TcpClient { NoDelay = true };
        try { await c.ConnectAsync(host, data ? dataPort : controlPort, ct).ConfigureAwait(false); }
        catch { c.Dispose(); throw; }
        // Se comporta como el flujo RFCOMM de Windows (rechaza lecturas/escrituras de 0 bytes) para que las pruebas lo cubran.
        Stream st = new WinRtLikeStream(c.GetStream());
        if (Environment.GetEnvironmentVariable("COMUNICATE_NO_ZERO_READ_FIX") != "1") st = new ZeroReadSafeStream(st);
        return new OwnedStream(st, c);
    }

    public static TcpRawBluetooth? Parse(string? spec)
    {
        var p = spec?.Split(':');
        return p is { Length: 3 } && int.TryParse(p[1], out var a) && int.TryParse(p[2], out var b) ? new TcpRawBluetooth(p[0], a, b) : null;
    }
}

/// <summary>Envuelve un flujo y ejecuta acciones al liberarlo (cerrar el socket, soltar un cerrojo…).</summary>
public sealed class OwnedStream(Stream inner, params IDisposable[] owners) : Stream
{
    private int _disposed;
    public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] b, int o, int c) => inner.Read(b, o, c);
    public override int Read(Span<byte> b) => inner.Read(b);
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => inner.ReadAsync(b, o, c, ct);
    public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) => inner.ReadAsync(m, ct);
    public override void Write(byte[] b, int o, int c) => inner.Write(b, o, c);
    public override void Write(ReadOnlySpan<byte> b) => inner.Write(b);
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => inner.WriteAsync(b, o, c, ct);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) => inner.WriteAsync(m, ct);
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    protected override void Dispose(bool d)
    {
        if (d && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try { inner.Dispose(); } catch (Exception) { }
            foreach (var o in owners) try { o.Dispose(); } catch (Exception) { }
        }
        base.Dispose(d);
    }
}

/// <summary>
/// Imita el flujo de un socket WinRT (Bluetooth en Windows): una lectura o escritura de 0 bytes falla con
/// «El parámetro no es correcto» (E_INVALIDARG). Solo para pruebas.
/// </summary>
public sealed class WinRtLikeStream(Stream inner) : Stream
{
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    private static void Check(int n) { if (n == 0) throw new ArgumentException("El parámetro no es correcto."); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] b, int o, int c) { Check(c); return inner.Read(b, o, c); }
    public override int Read(Span<byte> b) { Check(b.Length); return inner.Read(b); }
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) { Check(c); return inner.ReadAsync(b, o, c, ct); }
    public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) { Check(m.Length); return inner.ReadAsync(m, ct); }
    public override void Write(byte[] b, int o, int c) { Check(c); inner.Write(b, o, c); }
    public override void Write(ReadOnlySpan<byte> b) { Check(b.Length); inner.Write(b); }
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) { Check(c); return inner.WriteAsync(b, o, c, ct); }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) { Check(m.Length); return inner.WriteAsync(m, ct); }
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    protected override void Dispose(bool d) { if (d) inner.Dispose(); base.Dispose(d); }
}

/// <summary>
/// Adapta flujos que no admiten operaciones de 0 bytes (sockets WinRT): SslStream hace lecturas de 0 bytes para
/// esperar datos sin reservar memoria. Aquí esa espera se convierte en una lectura real a un búfer interno, y las
/// escrituras vacías se ignoran.
/// </summary>
public sealed class ZeroReadSafeStream(Stream inner) : Stream
{
    private readonly byte[] _buf = new byte[16 * 1024];
    private int _pos, _len;
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);

    public override int Read(byte[] b, int o, int c) => Read(b.AsSpan(o, c));
    public override int Read(Span<byte> b)
    {
        if (_pos < _len) return Take(b);
        if (b.Length == 0) { _len = inner.Read(_buf, 0, _buf.Length); _pos = 0; return 0; }
        return inner.Read(b);
    }
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default)
    {
        if (_pos < _len) return Take(m.Span);
        if (m.Length == 0) { _len = await inner.ReadAsync(_buf.AsMemory(), ct).ConfigureAwait(false); _pos = 0; return 0; } // esperar datos
        return await inner.ReadAsync(m, ct).ConfigureAwait(false);
    }
    private int Take(Span<byte> dst) { var n = Math.Min(dst.Length, _len - _pos); _buf.AsSpan(_pos, n).CopyTo(dst); _pos += n; return n; }

    public override void Write(byte[] b, int o, int c) { if (c > 0) inner.Write(b, o, c); }
    public override void Write(ReadOnlySpan<byte> b) { if (b.Length > 0) inner.Write(b); }
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => c > 0 ? inner.WriteAsync(b, o, c, ct) : Task.CompletedTask;
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) => m.Length > 0 ? inner.WriteAsync(m, ct) : ValueTask.CompletedTask;
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    protected override void Dispose(bool d) { if (d) inner.Dispose(); base.Dispose(d); }
}
