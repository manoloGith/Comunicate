using System.Security.Cryptography;
using System.Text;

namespace MobileBridge.Core.Features;

public sealed record ClipBody(string Text, string Hash);

/// <summary>Portapapeles con prevención de bucles (hash del último valor recibido y enviado).</summary>
public sealed class ClipboardSync
{
    public const string Type = "clip_set";
    public const int MaxChars = 30_000;
    private string? _lastRemote, _lastSent;
    public static string Hash(string t) => Fingerprint.Hex(SHA256.HashData(Encoding.UTF8.GetBytes(t)));

    /// <summary>Devuelve el texto a aplicar localmente, o null si es eco/duplicado/inválido.</summary>
    public string? OnRemote(ClipBody c)
    {
        if (c.Text.Length > MaxChars) throw new ProtocolException(ErrorCode.BadMessage, "clip too long");
        var h = Hash(c.Text);
        if (h == _lastRemote || h == _lastSent) return null;
        _lastRemote = h;
        return c.Text;
    }

    /// <summary>Devuelve el cuerpo a enviar, o null si no se debe enviar (eco del remoto, vacío, demasiado grande).</summary>
    public ClipBody? OnLocal(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxChars) return null;
        var h = Hash(text);
        if (h == _lastRemote || h == _lastSent) return null;
        _lastSent = h;
        return new ClipBody(text, h);
    }
}
