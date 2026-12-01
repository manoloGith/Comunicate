using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MobileBridge.Core;

/// <summary>
/// Identidad del PC: EC P-256 autofirmada.
/// Windows: clave persistida y NO exportable en el almacén del usuario (CurrentUser\My, protegido por DPAPI/CNG).
/// Linux/macOS: PKCS#12 en el directorio de datos con permisos 0600 (sin almacén del sistema: limitación documentada).
/// </summary>
public sealed class ClientIdentity
{
    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }
    private ClientIdentity(X509Certificate2 c) { Certificate = c; Fingerprint = Core.Fingerprint.Of(c); }

    private sealed record Meta(string Thumbprint);
    private static readonly byte[] DpapiEntropy = "Comunicate-identity-v1"u8.ToArray();

    public static ClientIdentity LoadOrCreate(string dataDir, LocalVault? vault = null)
    {
        Directory.CreateDirectory(dataDir);
        var metaPath = Path.Combine(dataDir, "identity.json");
        var pfxPath = Path.Combine(dataDir, "identity.pfx");
        var dpapiPath = Path.Combine(dataDir, "identity.pfx.dpapi");
        // Windows, modo portable: PKCS#12 en la carpeta de datos, cifrado con DPAPI (solo esta cuenta de Windows lo abre).
        if (OperatingSystem.IsWindows() && !File.Exists(metaPath))
        {
            if (File.Exists(dpapiPath))
            {
                var pfx = ProtectedData.Unprotect(File.ReadAllBytes(dpapiPath), DpapiEntropy, DataProtectionScope.CurrentUser);
                return new ClientIdentity(new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet));
            }
            using var c0 = CreateSelfSigned();
            var bytes0 = c0.Export(X509ContentType.Pfx);
            File.WriteAllBytes(dpapiPath, ProtectedData.Protect(bytes0, DpapiEntropy, DataProtectionScope.CurrentUser));
            return new ClientIdentity(new X509Certificate2(bytes0, (string?)null, X509KeyStorageFlags.UserKeySet));
        }
        // Windows, identidad anterior en el almacén del usuario (se conserva para no tener que volver a emparejar).
        if (OperatingSystem.IsWindows())
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            if (File.Exists(metaPath))
            {
                var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaPath));
                var found = store.Certificates.Find(X509FindType.FindByThumbprint, meta!.Thumbprint, false);
                if (found.Count > 0 && found[0].HasPrivateKey) return new ClientIdentity(found[0]);
            }
            // El certificado ya no está en el almacén: se pasa a la identidad portable.
            File.Delete(metaPath);
            return LoadOrCreate(dataDir, vault);
        }
        // Linux/macOS con bóveda: PKCS#12 cifrado (identity.pfx.mbe); se migra el antiguo en claro.
        if (vault != null)
        {
            var encPath = Path.Combine(dataDir, "identity.pfx.mbe");
            byte[] pfx;
            if (File.Exists(encPath)) pfx = vault.Decrypt(File.ReadAllBytes(encPath));
            else
            {
                if (File.Exists(pfxPath)) pfx = File.ReadAllBytes(pfxPath);
                else { using var cn = CreateSelfSigned(); pfx = cn.Export(X509ContentType.Pfx); }
                vault.WriteBytes(encPath, pfx);
                LocalVault.Shred(pfxPath);
            }
            return new ClientIdentity(new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable));
        }
        if (File.Exists(pfxPath)) return new ClientIdentity(new X509Certificate2(File.ReadAllBytes(pfxPath), (string?)null, X509KeyStorageFlags.Exportable));
        using var c = CreateSelfSigned();
        var bytes = c.Export(X509ContentType.Pfx);
        File.WriteAllBytes(pfxPath, bytes);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(pfxPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return new ClientIdentity(new X509Certificate2(bytes, (string?)null, X509KeyStorageFlags.Exportable));
    }

    /// <summary>Identidad efímera (pruebas).</summary>
    public static ClientIdentity Ephemeral()
    {
        using var c = CreateSelfSigned();
        return new ClientIdentity(new X509Certificate2(c.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable));
    }

    /// <summary>Borra la identidad (equivale a olvidar todos los emparejamientos).</summary>
    public static void Reset(string dataDir)
    {
        var metaPath = Path.Combine(dataDir, "identity.json");
        if (OperatingSystem.IsWindows() && File.Exists(metaPath))
        {
            var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaPath));
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            foreach (var c in store.Certificates.Find(X509FindType.FindByThumbprint, meta!.Thumbprint, false)) store.Remove(c);
        }
        File.Delete(metaPath);
        File.Delete(Path.Combine(dataDir, "identity.pfx"));
        File.Delete(Path.Combine(dataDir, "identity.pfx.dpapi"));
        File.Delete(Path.Combine(dataDir, "identity.pfx.mbe"));
    }

    private static X509Certificate2 CreateSelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Comunicate PC", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
    }
}

/// <summary>Dispositivo Android emparejado. <see cref="Grants"/> = lo que este PC le permite.</summary>
public sealed record PairedDevice
{
    public required string Fingerprint { get; init; }
    public required string Name { get; init; }
    public string Platform { get; init; } = "android";
    public long PairedAt { get; init; }
    public HashSet<string> Grants { get; init; } = Perm.Default;
    public string? LastAddress { get; init; }
    public int LastPort { get; init; } = Protocol.DefaultTcpPort;
    public long? LastSeen { get; init; }
    /// <summary>Dispositivo Bluetooth del sistema con el que se conectó por última vez (si se usó Bluetooth).</summary>
    public string? BluetoothId { get; init; }
}

/// <summary>Registro local de emparejamientos (solo huellas públicas y metadatos).</summary>
public sealed class DeviceRegistry
{
    private readonly TextStore _store;
    private readonly object _lock = new();
    private Dictionary<string, PairedDevice> _items;
    public event Action? Changed;

    /// <param name="vault">Si se indica, el registro se guarda cifrado (y se migra <paramref name="legacyPlain"/>).</param>
    public DeviceRegistry(string path, LocalVault? vault = null, string? legacyPlain = null)
    {
        _store = new TextStore(path, vault, legacyPlain);
        _items = _store.Read() is { } text
            ? (JsonSerializer.Deserialize<List<PairedDevice>>(text, Protocol.Json) ?? new()).ToDictionary(d => d.Fingerprint)
            : new();
    }

    public IReadOnlyList<PairedDevice> All() { lock (_lock) return _items.Values.OrderBy(d => d.Name).ToList(); }
    public PairedDevice? Get(string fp) { lock (_lock) return _items.GetValueOrDefault(fp); }
    public PairedDevice? Find(string labelOrFp)
    {
        lock (_lock)
            return _items.Values.FirstOrDefault(d => d.Fingerprint.StartsWith(Fingerprint.Normalize(labelOrFp)) && labelOrFp.Length >= 4)
                ?? _items.Values.FirstOrDefault(d => string.Equals(d.Name, labelOrFp, StringComparison.OrdinalIgnoreCase));
    }
    public void Put(PairedDevice d) { lock (_lock) { _items[d.Fingerprint] = d; Save(); } Changed?.Invoke(); }
    public bool Remove(string fp) { bool r; lock (_lock) { r = _items.Remove(fp); if (r) Save(); } if (r) Changed?.Invoke(); return r; }

    private void Save() => _store.Write(JsonSerializer.Serialize(_items.Values.ToList(), new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));
}
