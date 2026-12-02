using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia.Threading;
using MobileBridge.Core;
using MobileBridge.Core.Features;

namespace MobileBridge.Desktop;

/// <summary>Estado de la aplicación: identidad, registro, conexiones por dispositivo y eventos para la interfaz.</summary>
public sealed class BridgeHost : IBridgeUi
{
    /// <summary>
    /// Modo portable: los datos se guardan en «Comunicate-datos» junto al ejecutable. Si esa carpeta no se puede
    /// escribir, se usa la del perfil del usuario. COMUNICATE_DATA permite fijarla (pruebas).
    /// </summary>
    public static string DataDir { get; } = ResolveDataDir();
    public static string LegacyDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MobileBridge");
    public static bool Portable { get; private set; }

    private static string ResolveDataDir()
    {
        if (Environment.GetEnvironmentVariable("COMUNICATE_DATA") is { Length: > 0 } forced) return forced;
        var portable = Path.Combine(AppContext.BaseDirectory, "Comunicate-datos");
        try
        {
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".escritura");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
            MigrateLegacy(portable);
            Portable = true;
            return portable;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return LegacyDataDir; }
    }

    /// <summary>Primera ejecución portable: copia los datos de la versión anterior (perfil de usuario) a la carpeta portable.</summary>
    private static void MigrateLegacy(string portable)
    {
        var old = LegacyDataDir;
        if (!Directory.Exists(old) || new[] { "devices.json", "settings.json", "devices.mbe", "settings.mbe" }.Any(f => File.Exists(Path.Combine(portable, f)))) return;
        foreach (var f in new[] { "identity.json", "identity.pfx", "devices.json", "settings.json", "notifications.mbe", "vault.key", "commands.json", "shared-folders.json" })
        {
            var src = Path.Combine(old, f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(portable, f), false);
        }
        var icons = Path.Combine(old, "icons");
        if (Directory.Exists(icons))
        {
            Directory.CreateDirectory(Path.Combine(portable, "icons"));
            foreach (var f in Directory.GetFiles(icons)) File.Copy(f, Path.Combine(portable, "icons", Path.GetFileName(f)), true);
        }
        // (Sin nota en claro: al arrancar, los JSON copiados se cifran y se borran los originales de esta carpeta.)
    }

    private static LocalVault? _appVault;
    private static readonly object _vaultLock = new();
    /// <summary>Bóveda de la app (AES-256-GCM, clave protegida por DPAPI/llavero). Todo lo que se guarda en la carpeta de datos pasa por ella.</summary>
    public static LocalVault AppVault { get { lock (_vaultLock) return _appVault ??= LocalVault.Open(DataDir); } }
    public ClientIdentity Identity { get; }
    public DeviceRegistry Registry { get; }
    public BridgeSettings Settings { get; }
    public string IncomingDir { get; set; }
    public ConcurrentDictionary<string, DeviceConnection> Connections { get; } = new();
    public ConcurrentDictionary<string, TransferInfo> Transfers { get; } = new();
    public List<string> LogLines { get; } = new();
    public List<(DateTime Time, string Text)> History { get; } = new();
    private readonly IInputAdapter _input = InputAdapters.ForCurrentOs();
    public bool InputAvailable => _input.Available;

    public event Action? Changed;
    public event Action<string, string>? Toast;               // título, texto
    public Func<PairedDevice, CommandDef, Task<bool>>? ConfirmCommandUi;
    public Action<string>? SetClipboardUi;

    private sealed record SettingsFile(string Profile, bool ClipboardAuto, bool AutoAcceptFiles, bool OpenSharedLinks, string? IncomingDir, bool Sounds = true, int ToastSeconds = 10, bool WindowsIntegration = true, bool DismissWhenRead = true, bool ShareMediaToPhone = true, bool ShowPhoneMedia = true, bool Bluetooth = true, bool ReducePhotosBluetooth = true);
    /// <summary>Bluetooth del sistema (null si la plataforma no lo admite).</summary>
    public IBluetoothConnector? Bluetooth { get; } = BluetoothPlatform.Create();

    // ---- Multimedia «como un cast» ----
    public IMediaPlatform Media { get; } = MediaPlatforms.ForCurrentOs();
    private MediaState _localMedia = new(false);
    private string? _localArt;                       // última carátula del PC (base64), para quien se conecte después
    public sealed record PhoneMediaInfo(MediaState State, byte[]? Art, DateTime Received);
    public ConcurrentDictionary<string, PhoneMediaInfo> PhoneMedia { get; } = new();

    /// <summary>Empieza a vigilar la música del PC y la envía a los móviles conectados.</summary>
    public void StartMedia() => Media.Start(state =>
    {
        if (state.Art != null) _localArt = state.Art;
        _localMedia = state;
        if (!Settings.ShareMediaToPhone) return;
        foreach (var c in Connections.Values) _ = c.SendMediaStateAsync(state);
    });

    private void SendLocalMediaTo(DeviceConnection c)
    {
        if (Settings.ShareMediaToPhone && _localMedia.Active) _ = c.SendMediaStateAsync(_localMedia with { Art = _localArt });
    }

    public void MediaState(PairedDevice d, MediaState s, byte[]? art)
    {
        var prev = PhoneMedia.GetValueOrDefault(d.Fingerprint);
        var info = new PhoneMediaInfo(s, art ?? (prev?.State.Title == s.Title ? prev.Art : null), DateTime.UtcNow);
        if (s.Active) PhoneMedia[d.Fingerprint] = info; else PhoneMedia.TryRemove(d.Fingerprint, out _);
        Post(() =>
        {
            if (Settings.ShowPhoneMedia && s.Active && Connections.TryGetValue(d.Fingerprint, out var conn))
                Media.ShowRemote(s, info.Art, (action, pos) => _ = conn.PhoneMediaCommandAsync(action, pos));
            else if (PhoneMedia.IsEmpty) Media.ClearRemote();
            Changed?.Invoke();
        });
    }

    public void MediaCommand(PairedDevice d, MediaCommand c) => _ = Media.CommandAsync(c.Action, c.PositionMs);

    /// <summary>Historial de notificaciones, cifrado en disco (ver <see cref="LocalVault"/>).</summary>
    public NotificationHistory Notifications { get; }
    public LocalVault Vault { get; }
    public IconCache Icons { get; }
    public ImageStore Images { get; }
    public void CleanupImages() => Images.DeleteExcept(Notifications.ReferencedImages());
    /// <summary>Nuevas entradas del historial (dispositivo, entradas) para avisos y la pestaña Notificaciones.</summary>
    public event Action<PairedDevice, IReadOnlyList<HistoryEntry>>? NotificationArrived;
    public event Action<PairedDevice, CallIncoming>? CallArrived;
    public event Action<PairedDevice, CallEnded>? CallFinished;

    public BridgeHost()
    {
        Directory.CreateDirectory(DataDir);
        Vault = AppVault;
        Identity = ClientIdentity.LoadOrCreate(DataDir, Vault);
        Registry = new DeviceRegistry(Path.Combine(DataDir, "devices.mbe"), Vault, Path.Combine(DataDir, "devices.json"));
        Settings = new BridgeSettings();
        _settingsStore = new TextStore(Path.Combine(DataDir, "settings.mbe"), Vault, Path.Combine(DataDir, "settings.json"));
        Commands().Load(); SharedFolders().Load(); // migra los JSON antiguos en claro a archivos cifrados
        Notifications = new NotificationHistory(Path.Combine(DataDir, "notifications.mbe"), Vault);
        Icons = new IconCache(Path.Combine(DataDir, "icons"), Vault);
        Images = new ImageStore(Path.Combine(DataDir, "images"), Vault);
        CleanupImages();
        IncomingDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Comunicate");
        LoadSettings();
        Registry.Changed += () => Post(() => Changed?.Invoke());
    }

    private readonly TextStore _settingsStore;
    private void LoadSettings()
    {
        if (_settingsStore.Read() is not { } text) return;
        try
        {
            var s = JsonSerializer.Deserialize<SettingsFile>(text, Protocol.Json)!;
            Settings.Profile = s.Profile; Settings.ClipboardAuto = s.ClipboardAuto; Settings.AutoAcceptFiles = s.AutoAcceptFiles; Settings.OpenSharedLinks = s.OpenSharedLinks;
            if (!string.IsNullOrEmpty(s.IncomingDir)) IncomingDir = s.IncomingDir;
            Settings.Sounds = s.Sounds; Settings.ToastSeconds = Math.Clamp(s.ToastSeconds, 3, 60); Settings.WindowsIntegration = s.WindowsIntegration; Settings.DismissWhenRead = s.DismissWhenRead; Settings.ShareMediaToPhone = s.ShareMediaToPhone; Settings.ShowPhoneMedia = s.ShowPhoneMedia;
            Settings.Bluetooth = s.Bluetooth; Settings.ReducePhotosBluetooth = s.ReducePhotosBluetooth;
        }
        catch (JsonException) { }
    }
    public void SaveSettings()
    {
        _settingsStore.Write(JsonSerializer.Serialize(new SettingsFile(Settings.Profile, Settings.ClipboardAuto, Settings.AutoAcceptFiles, Settings.OpenSharedLinks, IncomingDir, Settings.Sounds, Settings.ToastSeconds, Settings.WindowsIntegration, Settings.DismissWhenRead, Settings.ShareMediaToPhone, Settings.ShowPhoneMedia, Settings.Bluetooth, Settings.ReducePhotosBluetooth), Protocol.Json));
        foreach (var c in Connections.Values) c.Files.IncomingDir = IncomingDir;
    }

    public CommandRunner Commands() => new(Path.Combine(DataDir, "commands.mbe"), Vault, Path.Combine(DataDir, "commands.json"));
    public SharedFolders SharedFolders() => new(Path.Combine(DataDir, "shared-folders.mbe"), Vault, Path.Combine(DataDir, "shared-folders.json"));

    public void StartAll() { foreach (var d in Registry.All()) StartDevice(d.Fingerprint); }

    public void StartDevice(string fp)
    {
        if (Connections.ContainsKey(fp)) return;
        var c = new DeviceConnection(fp, Identity, Registry, Settings, this, IncomingDir, DataDir, _input, t => Post(() => SetClipboardUi?.Invoke(t)), Vault);
        c.Bluetooth = Bluetooth;
        c.PhotoReducer = PhotoReduce.Reduce;
        Connections[fp] = c;
        c.Start();
    }

    public async Task RemoveDeviceAsync(string fp)
    {
        if (Connections.TryRemove(fp, out var c)) await c.UnpairAsync(); else Registry.Remove(fp);
        AddHistory("Dispositivo desemparejado");
    }

    public async Task StopAllAsync() { foreach (var c in Connections.Values) await c.DisposeAsync(); Connections.Clear(); }

    public void AddHistory(string text) { lock (History) { History.Insert(0, (DateTime.Now, text)); if (History.Count > 500) History.RemoveAt(History.Count - 1); } Post(() => Changed?.Invoke()); }
    private static void Post(Action a) => Dispatcher.UIThread.Post(a);

    // ---- IBridgeUi (llamado desde hilos de red) ----
    private readonly ConcurrentDictionary<string, LinkState> _lastState = new();
    public void Status(PairedDevice d, LinkStatus s)
    {
        var prev = _lastState.GetValueOrDefault(d.Fingerprint, LinkState.Disconnected);
        _lastState[d.Fingerprint] = s.State;
        if (prev != LinkState.Connected && s.State == LinkState.Connected)
        {
            AddHistory($"{d.Name} conectado"); Post(() => Toast?.Invoke("Conectado", d.Name));
            if (Connections.TryGetValue(d.Fingerprint, out var conn)) { SendLocalMediaTo(conn); _ = conn.SendBlocklistAsync(Notifications.Blocked().Select(b => b.App)); }
        }
        if (prev == LinkState.Connected && s.State != LinkState.Connected && PhoneMedia.TryRemove(d.Fingerprint, out _)) Post(() => { if (PhoneMedia.IsEmpty) Media.ClearRemote(); });
        if (prev == LinkState.Connected && s.State != LinkState.Connected) AddHistory($"{d.Name} desconectado");
        if (s.State == LinkState.Paused) Post(() => Toast?.Invoke(d.Name, s.Detail));
        Post(() => Changed?.Invoke());
    }
    public void Notification(PairedDevice d, NotifPosted n)
    {
        var added = Notifications.Add(d.Fingerprint, n); // se guarda cifrado; duplicados descartados
        if (added.Count > 0) Post(() => { NotificationArrived?.Invoke(d, added); Changed?.Invoke(); });
        else Post(() => Changed?.Invoke());
    }
    /// <summary>Bloquea o desbloquea una app y avisa a los móviles conectados.</summary>
    public void SetBlocked(string app, string appName, bool blocked)
    {
        if (blocked) Notifications.Block(app, appName); else Notifications.Unblock(app);
        var list = Notifications.Blocked().Select(b => b.App).ToList();
        foreach (var conn in Connections.Values) _ = conn.SendBlocklistAsync(list);
        AddHistory(blocked ? $"Notificaciones bloqueadas: {appName}" : $"Notificaciones desbloqueadas: {appName}");
        Post(() => Changed?.Invoke());
    }
    public void CallIncoming(PairedDevice d, CallIncoming c)
    {
        if (Notifications.IsBlocked(c.App)) return; // lista negra
        Notifications.Add(d.Fingerprint, new NotifPosted("call:" + c.Key + ":" + c.Time, "calls", "Llamadas", c.Caller, $"Llamada entrante · {c.AppName}", c.Time));
        AddHistory($"Llamada de {c.Caller} ({c.AppName})");
        Post(() => { CallArrived?.Invoke(d, c); Changed?.Invoke(); });
    }
    public void NotificationImage(PairedDevice d, NotifImage meta, byte[] jpeg)
    {
        var id = ImageStore.IdFor(meta.App, meta.Key, meta.Time);
        Images.Put(id, jpeg);
        Notifications.AttachImage(d.Fingerprint, meta.App, meta.Key, meta.Time, id);
        CleanupImages(); // por si el recorte a 100 por app dejó alguna huérfana
        Post(() => Changed?.Invoke());
    }
    public void AppIcon(PairedDevice d, string app, byte[] png) { Icons.Put(app, png); Post(() => Changed?.Invoke()); }
    public void CallEnded(PairedDevice d, CallEnded e) => Post(() => CallFinished?.Invoke(d, e));
    // Sin avisos de «silenciado/rechazado»: el resultado ya se ve en la ventana de la llamada. Solo se avisa si falla.
    public void CallSilenced(PairedDevice d, string mode) { if (mode == "failed") Post(() => Toast?.Invoke("Llamada", "No se pudo silenciar el móvil")); }
    // Desapareció del móvil (leída o descartada allí): deja de contar como no leída en el PC.
    /// <summary>Leída o quitada en el móvil → desaparece también aquí (salvo conversaciones fijadas). Quitada por el PC → solo leída.</summary>
    public void NotificationRemoved(PairedDevice d, string key, bool readOnPhone)
    {
        if (readOnPhone && Notifications.RemoveByKey(key) > 0) CleanupImages();
        else Notifications.MarkReadByKey(null, key);
        Post(() => { NotificationGone?.Invoke(key); Changed?.Invoke(); });
    }
    /// <summary>Una notificación ya no está en el móvil (para cerrar su aviso si sigue en pantalla).</summary>
    public event Action<string>? NotificationGone;
    public void SharedText(PairedDevice d, ShareText t)
    {
        AddHistory($"Texto recibido de {d.Name}");
        Post(() =>
        {
            SetClipboardUi?.Invoke(t.Text);
            Toast?.Invoke($"Compartido desde {d.Name}", (t.Url != null ? "Enlace copiado" : "Texto copiado") + " al portapapeles");
            if (t.Url != null && Settings.OpenSharedLinks) OpenUrl(t.Url);
        });
    }
    public void ClipboardReceived(PairedDevice d, string text) => Post(() => Toast?.Invoke("Portapapeles", $"Recibido de {d.Name}"));
    public void Transfer(PairedDevice d, TransferInfo t)
    {
        Transfers[t.Tid] = t;
        if (t.State is TransferState.Done or TransferState.Failed or TransferState.Rejected)
        {
            AddHistory($"{(t.Direction == TransferDirection.Incoming ? "Recibido de" : "Enviado a")} {d.Name}: {t.Files.Count} archivo(s) · {t.State}");
            Post(() => Toast?.Invoke(t.State == TransferState.Done ? (t.Direction == TransferDirection.Incoming ? "Archivos recibidos" : "Archivos enviados") : "Transferencia fallida",
                t.Direction == TransferDirection.Incoming && t.State == TransferState.Done ? IncomingDir : $"{t.Files.Count} archivo(s) {t.Error}"));
        }
        Post(() => Changed?.Invoke());
    }
    public Task<bool> ConfirmCommand(PairedDevice d, CommandDef c)
    {
        var tcs = new TaskCompletionSource<bool>();
        Post(async () => tcs.TrySetResult(ConfirmCommandUi is null ? false : await ConfirmCommandUi(d, c)));
        return tcs.Task;
    }
    public void Log(string line)
    {
        lock (LogLines) { LogLines.Add($"{DateTime.Now:HH:mm:ss} {line}"); if (LogLines.Count > 400) LogLines.RemoveAt(0); }
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { }
    }
    public static void OpenPath(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer.exe", path);
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
