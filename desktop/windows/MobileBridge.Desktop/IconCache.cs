using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using MobileBridge.Core;

namespace MobileBridge.Desktop;

/// <summary>Iconos de las apps del móvil, guardados cifrados (revelan qué apps hay instaladas).</summary>
public sealed class IconCache
{
    private readonly string _dir;
    private readonly LocalVault _vault;
    private readonly Dictionary<string, Bitmap?> _mem = new();

    public IconCache(string dir, LocalVault vault) { _dir = dir; _vault = vault; Directory.CreateDirectory(dir); }

    private string PathFor(string app) => Path.Combine(_dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(app)))[..24] + ".mbe");

    public void Put(string app, byte[] png)
    {
        try
        {
            using var ms = new MemoryStream(png);
            var bmp = new Bitmap(ms); // valida que es una imagen
            lock (_mem) _mem[app] = bmp;
            File.WriteAllBytes(PathFor(app), _vault.Encrypt(png));
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException) { }
    }

    public Bitmap? Get(string app)
    {
        lock (_mem) if (_mem.TryGetValue(app, out var b)) return b;
        Bitmap? bmp = null;
        try
        {
            var p = PathFor(app);
            if (File.Exists(p)) { using var ms = new MemoryStream(_vault.Decrypt(File.ReadAllBytes(p))); bmp = new Bitmap(ms); }
        }
        catch (Exception e) when (e is IOException or CryptographicException or ArgumentException or InvalidOperationException or NotSupportedException) { }
        lock (_mem) _mem[app] = bmp;
        return bmp;
    }
}

/// <summary>Imágenes de notificaciones (miniaturas JPEG), cifradas en disco y nunca escritas en claro.</summary>
public sealed class ImageStore
{
    private readonly string _dir;
    private readonly LocalVault _vault;
    public ImageStore(string dir, LocalVault vault) { _dir = dir; _vault = vault; Directory.CreateDirectory(dir); }
    private string PathFor(string id) => Path.Combine(_dir, id + ".mbe");

    public static string IdFor(string app, string key, long time) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{app}|{key}|{time}")))[..24];

    public void Put(string id, byte[] jpeg) { try { File.WriteAllBytes(PathFor(id), _vault.Encrypt(jpeg)); } catch (IOException) { } }

    public byte[]? Bytes(string id)
    {
        try { var p = PathFor(id); return File.Exists(p) ? _vault.Decrypt(File.ReadAllBytes(p)) : null; }
        catch (Exception e) when (e is IOException or CryptographicException) { return null; }
    }

    public Bitmap? Get(string id)
    {
        var b = Bytes(id);
        if (b is null) return null;
        try { using var ms = new MemoryStream(b); return new Bitmap(ms); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    /// <summary>Borra del disco las imágenes que ya no están en el historial.</summary>
    public void DeleteExcept(HashSet<string> keep)
    {
        try { foreach (var f in Directory.GetFiles(_dir, "*.mbe")) if (!keep.Contains(Path.GetFileNameWithoutExtension(f))) File.Delete(f); }
        catch (IOException) { }
    }
}
