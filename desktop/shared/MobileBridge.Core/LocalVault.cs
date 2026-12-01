using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace MobileBridge.Core;

/// <summary>
/// Cifrado en reposo de datos locales sensibles (historial de notificaciones): AES-256-GCM con una clave
/// aleatoria por usuario protegida por el sistema operativo.
/// - Windows: DPAPI (CurrentUser): solo esta cuenta de Windows puede descifrarla.
/// - Linux: llavero del sistema (libsecret, «secret-tool») si existe; si no, archivo 0600 (más débil).
/// Formato del archivo cifrado: "MBE1" ‖ nonce(12) ‖ tag(16) ‖ datos cifrados.
/// </summary>
public sealed class LocalVault
{
    private static readonly byte[] Magic = "MBE1"u8.ToArray();
    private readonly byte[] _key;
    public string Protection { get; }

    private LocalVault(byte[] key, string protection) { _key = key; Protection = protection; }

    /// <summary>Clave explícita (pruebas).</summary>
    public static LocalVault WithKey(byte[] key) => new(key, "test");

    public static LocalVault Open(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var keyFile = Path.Combine(dataDir, "vault.key");
        if (OperatingSystem.IsWindows())
        {
            if (File.Exists(keyFile))
                try { return new(ProtectedData.Unprotect(File.ReadAllBytes(keyFile), Magic, DataProtectionScope.CurrentUser), "dpapi"); }
                catch (CryptographicException) { /* clave de otra cuenta o dañada: se genera otra (el historial antiguo será ilegible) */ }
            var k = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(keyFile, ProtectedData.Protect(k, Magic, DataProtectionScope.CurrentUser));
            return new(k, "dpapi");
        }
        if (SecretTool.TryGet(out var existing)) return new(existing, "keyring");
        if (File.Exists(keyFile) && File.ReadAllBytes(keyFile) is { Length: 32 } fileKey)
        {
            if (SecretTool.TryStore(fileKey)) { File.Delete(keyFile); return new(fileKey, "keyring"); }
            return new(fileKey, "file-0600");
        }
        var key = RandomNumberGenerator.GetBytes(32);
        if (SecretTool.TryStore(key)) return new(key, "keyring");
        File.WriteAllBytes(keyFile, key);
        File.SetUnixFileMode(keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return new(key, "file-0600");
    }

    public byte[] Encrypt(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(_key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Magic);
        return Magic.Concat(nonce).Concat(tag).Concat(cipher).ToArray();
    }

    /// <summary>Descifra; lanza <see cref="CryptographicException"/> si la clave no corresponde o los datos se alteraron.</summary>
    public byte[] Decrypt(byte[] data)
    {
        if (data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new CryptographicException("not a vault file");
        var plain = new byte[data.Length - 32];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(data.AsSpan(4, 12), data.AsSpan(32), data.AsSpan(16, 16), plain, Magic);
        return plain;
    }

    public void WriteFile(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Encrypt(Encoding.UTF8.GetBytes(text)));
        File.Move(tmp, path, true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public string? ReadFile(string path) => File.Exists(path) ? Encoding.UTF8.GetString(Decrypt(File.ReadAllBytes(path))) : null;

    public void WriteBytes(string path, byte[] plain)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Encrypt(plain));
        File.Move(tmp, path, true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Borra un archivo en claro sobrescribiéndolo antes (mejor esfuerzo: en SSD no se garantiza).</summary>
    public static void Shred(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var len = new FileInfo(path).Length;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Write)) { f.Write(new byte[len]); f.Flush(true); }
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }


    /// <summary>Llavero de Linux mediante «secret-tool» (paquete libsecret-tools).</summary>
    private static class SecretTool
    {
        private static readonly string[] Attr = { "application", "comunicate", "key", "vault" };
        private static bool Available => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(p => File.Exists(Path.Combine(p, "secret-tool")))
                                         && Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") != null;

        public static bool TryGet(out byte[] key)
        {
            key = Array.Empty<byte>();
            if (!Available) return false;
            var (ok, output) = Run(new[] { "lookup" }.Concat(Attr), null);
            if (!ok) return false;
            try { key = Convert.FromBase64String(output.Trim()); return key.Length == 32; } catch (FormatException) { return false; }
        }

        public static bool TryStore(byte[] key)
        {
            if (!Available) return false;
            return Run(new[] { "store", "--label=Comunicate" }.Concat(Attr), Convert.ToBase64String(key)).Ok && TryGet(out var back) && back.SequenceEqual(key);
        }

        private static (bool Ok, string Output) Run(IEnumerable<string> args, string? stdin)
        {
            try
            {
                var psi = new ProcessStartInfo("secret-tool") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                if (stdin != null) p.StandardInput.Write(stdin);
                p.StandardInput.Close();
                var o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(5000)) { p.Kill(); return (false, ""); }
                return (p.ExitCode == 0, o);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (false, ""); }
        }
    }
}

/// <summary>
/// Archivo de texto (JSON) guardado cifrado con <see cref="LocalVault"/>. Si existe la versión antigua en claro
/// (<c>legacyPlain</c>), se cifra la primera vez y se borra el original. Sin bóveda (pruebas/herramientas) se guarda en claro.
/// </summary>
public sealed class TextStore(string path, LocalVault? vault, string? legacyPlain = null)
{
    public string Path { get; } = path;
    public bool Encrypted => vault != null;

    public string? Read()
    {
        if (vault == null) return File.Exists(Path) ? File.ReadAllText(Path) : null;
        if (File.Exists(Path))
        {
            try { return vault.ReadFile(Path); }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // Clave de otra cuenta/equipo o archivo alterado: se aparta (no se borra) y se empieza de cero.
                try { File.Move(Path, Path + ".ilegible", true); } catch (IOException) { }
                return null;
            }
        }
        if (legacyPlain != null && File.Exists(legacyPlain))
        {
            var text = File.ReadAllText(legacyPlain);
            Write(text);
            LocalVault.Shred(legacyPlain);
            return text;
        }
        return null;
    }

    public void Write(string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        if (vault != null) { vault.WriteFile(Path, text); return; }
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, Path, true);
    }

    public bool Exists => File.Exists(Path) || (vault != null && legacyPlain != null && File.Exists(legacyPlain));
}
