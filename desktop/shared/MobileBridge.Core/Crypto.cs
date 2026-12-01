using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MobileBridge.Core;

public static class Fingerprint
{
    public static string Of(X509Certificate2 cert) => Hex(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
    public static string Normalize(string fp) => new string(fp.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
    public static string Short(string fp) => fp[..Math.Min(16, fp.Length)];
    public static string Pretty(string fp) => string.Join(' ', Enumerable.Range(0, (fp.Length + 3) / 4).Select(i => fp.Substring(i * 4, Math.Min(4, fp.Length - i * 4))));
    public static bool FixedTimeEquals(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
    public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
}

/// <summary>Comparación numérica con compromiso. Mismo algoritmo que dev.mobilebridge.core.Sas.</summary>
public static class Sas
{
    public const int NonceBytes = 32;
    public static byte[] Nonce() => RandomNumberGenerator.GetBytes(NonceBytes);
    public static string Commit(byte[] nonce) => Fingerprint.Hex(Hash(Encoding.ASCII.GetBytes("MB-COMMIT-v1"), nonce));

    public static string Code(string fpServer, string fpClient, byte[] nonceClient, byte[] nonceServer)
    {
        var h = Hash(Encoding.ASCII.GetBytes("MB-SAS-v1"), Convert.FromHexString(fpServer), Convert.FromHexString(fpClient), nonceClient, nonceServer);
        uint v = (uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]);
        return (v % 1_000_000).ToString("D6");
    }

    private static byte[] Hash(params byte[][] parts)
    {
        using var ih = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var p in parts) ih.AppendData(p);
        return ih.GetHashAndReset();
    }
}

public static class KeyPolicy
{
    public static bool Acceptable(X509Certificate2 c)
    {
        using var ec = c.GetECDsaPublicKey();
        if (ec != null) return ec.KeySize >= 256;
        using var rsa = c.GetRSAPublicKey();
        return rsa != null && rsa.KeySize >= 2048;
    }
}
