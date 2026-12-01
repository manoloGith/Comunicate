using SkiaSharp;

namespace MobileBridge.Desktop;

/// <summary>
/// Reduce fotos antes de enviarlas por Bluetooth (lento): lado mayor ≤ 2560 px, JPEG calidad 85, respetando la
/// orientación EXIF. La copia va a la carpeta temporal del sistema (no a la de datos) y se limpia al día siguiente.
/// Los demás archivos y las fotos pequeñas se envían tal cual.
/// </summary>
public static class PhotoReduce
{
    private static readonly string[] Exts = { ".jpg", ".jpeg", ".png", ".webp" };
    private const long MinBytes = 700_000;
    private const int MaxSide = 2560;
    private static string Dir => Path.Combine(Path.GetTempPath(), "Comunicate-fotos-reducidas");

    public static string? Reduce(string path)
    {
        try
        {
            if (!Exts.Contains(Path.GetExtension(path).ToLowerInvariant()) || new FileInfo(path).Length < MinBytes) return null;
            Cleanup();
            using var codec = SKCodec.Create(path);
            if (codec is null) return null;
            using var full = SKBitmap.Decode(codec);
            if (full is null) return null;
            var scale = Math.Min(1f, (float)MaxSide / Math.Max(full.Width, full.Height));
            var w = Math.Max(1, (int)(full.Width * scale)); var h = Math.Max(1, (int)(full.Height * scale));
            using var scaled = scale < 1f ? full.Resize(new SKImageInfo(w, h), SKFilterQuality.High) : full.Copy();
            if (scaled is null) return null;
            using var oriented = Orient(scaled, codec.EncodedOrigin);
            var outDir = Path.Combine(Dir, Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(outDir);
            var target = Path.Combine(outDir, Path.GetFileNameWithoutExtension(path) + ".jpg");
            using (var fs = File.Create(target)) oriented.Encode(fs, SKEncodedImageFormat.Jpeg, 85);
            if (new FileInfo(target).Length >= new FileInfo(path).Length) { File.Delete(target); return null; }
            return target;
        }
        catch (Exception e) { CrashLog.Write("photo_reduce", e); return null; }
    }

    private static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        var deg = origin switch { SKEncodedOrigin.RightTop => 90, SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.LeftBottom => 270, _ => 0 };
        if (deg == 0) return src.Copy();
        var swap = deg != 180;
        var dst = new SKBitmap(swap ? src.Height : src.Width, swap ? src.Width : src.Height);
        using var c = new SKCanvas(dst);
        c.Translate(dst.Width / 2f, dst.Height / 2f);
        c.RotateDegrees(deg);
        c.Translate(-src.Width / 2f, -src.Height / 2f);
        c.DrawBitmap(src, 0, 0);
        return dst;
    }

    private static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var d in Directory.GetDirectories(Dir))
                if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(d, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
