using MobileBridge.Core;

namespace MobileBridge.Desktop;

/// <summary>Bluetooth del sistema según la plataforma: Windows (RFCOMM con WinRT); en Linux, de momento no.</summary>
public static class BluetoothPlatform
{
    public static IBluetoothConnector? Create()
    {
        // Pruebas: «Bluetooth» simulado sobre TCP (host:puertoControl:puertoDatos).
        if (TcpRawBluetooth.Parse(Environment.GetEnvironmentVariable("COMUNICATE_FAKE_BT")) is { } fake) return fake;
#if WINDOWS
        return new WindowsBluetooth();
#else
        return null;
#endif
    }
}

#if WINDOWS
/// <summary>
/// Cliente RFCOMM de Windows. Solo usa móviles ya emparejados en Configuración › Bluetooth; no busca ni empareja
/// por su cuenta. Funciona desde un .exe portable (no necesita paquete ni permisos especiales).
/// </summary>
public sealed class WindowsBluetooth : IBluetoothConnector
{
    public bool Available => true;

    public async Task<IReadOnlyList<BtDevice>> PairedDevicesAsync(CancellationToken ct)
    {
        var selector = Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true);
        var infos = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(selector).AsTask(ct);
        var phones = new List<BtDevice>(); var others = new List<BtDevice>();
        foreach (var info in infos)
        {
            try
            {
                using var dev = await Windows.Devices.Bluetooth.BluetoothDevice.FromIdAsync(info.Id).AsTask(ct);
                // Solo teléfonos: así no se despiertan auriculares, ratones, etc.
                if (dev?.ClassOfDevice.MajorClass == Windows.Devices.Bluetooth.BluetoothMajorClass.Phone) phones.Add(new BtDevice(info.Id, info.Name));
                else if (dev?.ClassOfDevice.MajorClass is Windows.Devices.Bluetooth.BluetoothMajorClass.Miscellaneous or Windows.Devices.Bluetooth.BluetoothMajorClass.Computer) others.Add(new BtDevice(info.Id, info.Name));
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
        }
        return phones.Count > 0 ? phones : others; // por si el móvil no se anuncia como teléfono
    }

    public async Task<Stream> ConnectAsync(string deviceId, bool data, CancellationToken ct)
    {
        using var dev = await Windows.Devices.Bluetooth.BluetoothDevice.FromIdAsync(deviceId).AsTask(ct)
            ?? throw new IOException("El dispositivo Bluetooth ya no está emparejado");
        var id = Windows.Devices.Bluetooth.Rfcomm.RfcommServiceId.FromUuid(data ? BluetoothIds.Data : BluetoothIds.Control);
        var res = await dev.GetRfcommServicesForIdAsync(id, Windows.Devices.Bluetooth.BluetoothCacheMode.Uncached).AsTask(ct);
        if (res.Error != Windows.Devices.Bluetooth.BluetoothError.Success || res.Services.Count == 0)
            throw new IOException($"Comunicate no está escuchando por Bluetooth en el móvil ({res.Error})");
        var svc = res.Services[0];
        var sock = new Windows.Networking.Sockets.StreamSocket();
        try { await sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, svc.ProtectionLevel).AsTask(ct); }
        catch { sock.Dispose(); throw; }
        // Los flujos WinRT rechazan operaciones de 0 bytes («El parámetro no es correcto»), que SslStream usa para esperar datos.
        return new ZeroReadSafeStream(new DuplexStream(sock.InputStream.AsStreamForRead(0), sock.OutputStream.AsStreamForWrite(0), sock));
    }
}

/// <summary>Une el flujo de lectura y el de escritura de un socket WinRT en uno solo (lo que necesita SslStream).</summary>
internal sealed class DuplexStream(Stream read, Stream write, IDisposable owner) : Stream
{
    private int _disposed;
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => write.Flush();
    public override Task FlushAsync(CancellationToken ct) => write.FlushAsync(ct);
    public override int Read(byte[] b, int o, int c) => read.Read(b, o, c);
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => read.ReadAsync(b, o, c, ct);
    public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) => read.ReadAsync(m, ct);
    public override void Write(byte[] b, int o, int c) { write.Write(b, o, c); write.Flush(); }
    public override async Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) { await write.WriteAsync(b.AsMemory(o, c), ct); await write.FlushAsync(ct); }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) { await write.WriteAsync(m, ct); await write.FlushAsync(ct); }
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    protected override void Dispose(bool d)
    {
        if (d && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try { read.Dispose(); } catch (Exception) { }
            try { write.Dispose(); } catch (Exception) { }
            try { owner.Dispose(); } catch (Exception) { }
        }
        base.Dispose(d);
    }
}
#endif
