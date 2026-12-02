using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using MobileBridge.Core.Features;

namespace MobileBridge.Core;

public enum LinkState { Disconnected, Discovering, Connecting, Connected, Paused }

public sealed record LinkStatus(LinkState State, string Detail, string? Address = null, int? Battery = null, bool? Charging = null);

/// <summary>Política de reintentos: exponencial con jitter, tope, y espera a eventos de red tras N fallos (sin bucles).</summary>
public sealed class ReconnectPolicy
{
    public TimeSpan Initial { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Max { get; init; } = TimeSpan.FromSeconds(60);
    public int AttemptsBeforeIdle { get; init; } = 8;
    public TimeSpan IdleWait { get; init; } = TimeSpan.FromMinutes(5);
    private int _failures;
    private readonly Random _rng = new();

    public void Success() => _failures = 0;
    /// <summary>Devuelve la espera tras un fallo y si debe esperarse a un evento de red.</summary>
    public (TimeSpan Delay, bool WaitForNetwork) Failure()
    {
        _failures++;
        if (_failures > AttemptsBeforeIdle) return (IdleWait, true);
        var ms = Math.Min(Max.TotalMilliseconds, Initial.TotalMilliseconds * Math.Pow(2, _failures - 1));
        return (TimeSpan.FromMilliseconds(ms * (0.8 + 0.4 * _rng.NextDouble())), false);
    }
}

public sealed class BridgeSettings
{
    public string Profile { get; set; } = "immediate"; // immediate | saver
    public bool ClipboardAuto { get; set; } = true;
    public bool AutoAcceptFiles { get; set; } = true;
    public bool OpenSharedLinks { get; set; } = false;
    public bool Sounds { get; set; } = true;
    public int ToastSeconds { get; set; } = 10;
    public bool WindowsIntegration { get; set; } = true;
    /// <summary>Si la app no ofrece «Marcar como leído», descartar la notificación del móvil al leer la conversación en el PC.</summary>
    public bool DismissWhenRead { get; set; } = true;
    public bool ShareMediaToPhone { get; set; } = true;
    public bool ShowPhoneMedia { get; set; } = true;
    /// <summary>Si el Wi-Fi no conecta, usar Bluetooth (móvil emparejado en el Bluetooth del sistema).</summary>
    public bool Bluetooth { get; set; } = true;
    /// <summary>Reducir fotos grandes al enviarlas por Bluetooth.</summary>
    public bool ReducePhotosBluetooth { get; set; } = true;
    public int HeartbeatSec => Profile == "saver" ? 120 : 30;
}

/// <summary>Eventos de alto nivel para la interfaz.</summary>
public interface IBridgeUi
{
    void Status(PairedDevice d, LinkStatus s) { }
    void Notification(PairedDevice d, NotifPosted n) { }
    void CallIncoming(PairedDevice d, CallIncoming c) { }
    void CallEnded(PairedDevice d, CallEnded e) { }
    void CallSilenced(PairedDevice d, string mode) { }
    void AppIcon(PairedDevice d, string app, byte[] png) { }
    void NotificationImage(PairedDevice d, NotifImage meta, byte[] jpeg) { }
    void MediaState(PairedDevice d, MediaState s, byte[]? art) { }
    void MediaCommand(PairedDevice d, MediaCommand c) { }
    /// <param name="readOnPhone">true si la quitaste en el móvil (no la quitó este PC al marcar como leído/responder).</param>
    void NotificationRemoved(PairedDevice d, string key, bool readOnPhone) { }
    void SharedText(PairedDevice d, ShareText t) { }
    void ClipboardReceived(PairedDevice d, string text) { }
    void Transfer(PairedDevice d, TransferInfo t) { }
    Task<bool> ConfirmCommand(PairedDevice d, CommandDef c) => Task.FromResult(false);
    void Log(string line) { }
}

/// <summary>
/// Mantiene la conexión con un dispositivo emparejado: descubrimiento, conexión verificada,
/// heartbeat según perfil, reconexión con backoff por eventos de red, y despacho de mensajes
/// a los complementos con comprobación de permisos locales.
/// </summary>
public sealed class DeviceConnection : IAsyncDisposable
{
    private readonly ClientIdentity _id;
    private readonly DeviceRegistry _registry;
    private readonly BridgeSettings _settings;
    private readonly IBridgeUi _ui;
    private readonly IInputAdapter _input;
    private readonly CommandRunner _commands;
    private readonly SharedFolders _folders;
    private readonly Action<string> _setClipboard;
    private readonly CancellationTokenSource _cts = new();
    private readonly ReconnectPolicy _policy = new();
    private TaskCompletionSource _networkChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _loop;
    private int? _battery; private bool? _charging;

    public string Fingerprint { get; }
    public BridgeSession? Session { get; private set; }
    /// <summary>Bluetooth del sistema (null = no disponible en esta plataforma).</summary>
    public IBluetoothConnector? Bluetooth { get; set; }
    /// <summary>Transporte de la sesión actual: "wifi" o "bluetooth".</summary>
    public string Transport => Session?.Transport ?? Transports.Wifi;
    // RFCOMM: un canal de datos a la vez por Bluetooth.
    private readonly SemaphoreSlim _btData = new(1, 1);
    private DateTime _nextWifiProbe = DateTime.MaxValue;
    private DateTime _nextInputWarn = DateTime.MinValue;
    public LinkStatus Status { get; private set; } = new(LinkState.Disconnected, "");
    public FileTransfers Files { get; }
    public ClipboardSync Clipboard { get; } = new();
    /// <summary>Notificaciones activas en el móvil. Concurrente: la red escribe mientras la interfaz lee.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, NotifPosted> Notifications { get; } = new();
    public PairedDevice Device => _registry.Get(Fingerprint) ?? throw new InvalidOperationException("device removed");

    public DeviceConnection(string fingerprint, ClientIdentity id, DeviceRegistry registry, BridgeSettings settings, IBridgeUi ui,
        string incomingDir, string dataDir, IInputAdapter? input = null, Action<string>? setClipboard = null, LocalVault? vault = null)
    {
        Fingerprint = fingerprint; _id = id; _registry = registry; _settings = settings; _ui = ui;
        _input = input ?? new NullInputAdapter(); _setClipboard = setClipboard ?? (_ => { });
        // Con bóveda: archivos cifrados (.mbe); sin ella (herramientas de prueba), JSON en claro.
        _commands = vault != null ? new CommandRunner(Path.Combine(dataDir, "commands.mbe"), vault, Path.Combine(dataDir, "commands.json")) : new CommandRunner(Path.Combine(dataDir, "commands.json"));
        _folders = vault != null ? new SharedFolders(Path.Combine(dataDir, "shared-folders.mbe"), vault, Path.Combine(dataDir, "shared-folders.json")) : new SharedFolders(Path.Combine(dataDir, "shared-folders.json"));
        Files = new FileTransfers(incomingDir, OpenDataAsync, l => { _ui.Log(l); return Task.CompletedTask; })
        { Decide = (_, _) => _settings.AutoAcceptFiles, PeerName = registry.Get(fingerprint)?.Name ?? "?" };
        Files.Updated += t => { if (_registry.Get(Fingerprint) is { } d) _ui.Transfer(d, t); };
    }

    public void Start()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailability;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>Fuerza un reintento inmediato (p. ej. el usuario pulsa «Reconectar»).</summary>
    public void Kick() { if (Status.State == LinkState.Paused) SetStatus(LinkState.Disconnected, "reintento manual"); _networkChanged.TrySetResult(); }

    private void OnNetworkChanged(object? s, EventArgs e) => _networkChanged.TrySetResult();
    private void OnNetworkAvailability(object? s, NetworkAvailabilityEventArgs e) => _networkChanged.TrySetResult();

    private void SetStatus(LinkState st, string detail, string? addr = null)
    {
        Status = new LinkStatus(st, detail, addr ?? Status.Address, _battery, _charging);
        if (_registry.Get(Fingerprint) is { } d) _ui.Status(d, Status);
    }

    private ConnectOptions Options(string host, int port) => new()
    {
        Host = host, Port = port, Identity = _id, ExpectedFingerprint = Fingerprint,
        HeartbeatSec = _settings.HeartbeatSec, Grants = Device.Grants,
    };

    private ConnectOptions BtOptions(string deviceId, bool data) => Options("Bluetooth", 0) with
    {
        Transport = Transports.Bluetooth,
        RawConnect = ct => Bluetooth!.ConnectAsync(deviceId, data, ct),
        ConnectTimeout = TimeSpan.FromSeconds(20),   // búsqueda del servicio + conexión RFCOMM
        HandshakeTimeout = TimeSpan.FromSeconds(30),
    };

    private async Task<Stream> OpenDataAsync(DataChannelRequest req, CancellationToken ct)
    {
        var d = Device;
        if (Transport == Transports.Bluetooth && d.BluetoothId is { } bt && Bluetooth != null)
        {
            // Un único canal de datos RFCOMM: las transferencias por Bluetooth van de una en una.
            await _btData.WaitAsync(ct);
            try { return new OwnedStream(await BridgeClient.OpenDataChannelAsync(BtOptions(bt, true), req, ct), new Releaser(_btData)); }
            catch { _btData.Release(); throw; }
        }
        return await BridgeClient.OpenDataChannelAsync(Options(Session?.Host is { Length: > 0 } h && Session.Transport == Transports.Wifi ? h : d.LastAddress ?? throw new IOException("no address"), d.LastPort), req, ct);
    }

    private sealed class Releaser(SemaphoreSlim s) : IDisposable { private int _done; public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) s.Release(); } }

    /// <summary>Intenta la conexión por Bluetooth con los dispositivos emparejados del sistema (primero el último que funcionó).</summary>
    private async Task<BridgeSession?> TryBluetoothAsync(CancellationToken ct, bool quiet = false)
    {
        if (!_settings.Bluetooth || Bluetooth is not { Available: true } bt) return null;
        IReadOnlyList<BtDevice> devices;
        try { devices = await bt.PairedDevicesAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException) { _ui.Log($"bt_list_failed {e.GetType().Name}"); return null; }
        var last = Device.BluetoothId;
        foreach (var dev in devices.OrderByDescending(x => x.Id == last))
        {
            if (!quiet) SetStatus(LinkState.Connecting, $"Bluetooth · {dev.Name}", "Bluetooth");
            try
            {
                var s = await BridgeClient.ConnectAsync(BtOptions(dev.Id, false), ct);
                if (Device.BluetoothId != dev.Id) _registry.Put(Device with { BluetoothId = dev.Id });
                return s;
            }
            catch (ConnectException e) { _ui.Log($"bt_candidate_failed stage={e.Stage}"); } // otro dispositivo, sin el servicio o con otra identidad
        }
        return null;
    }

    private async Task<IReadOnlyList<(string Host, int Port)>> CandidatesAsync(CancellationToken ct, bool quiet = false)
    {
        var d = Device;
        var list = new List<(string, int)>();
        if (d.LastAddress != null) list.Add((d.LastAddress, d.LastPort));
        if (!quiet) SetStatus(LinkState.Discovering, "buscando");
        var shortFp = Core.Fingerprint.Short(Fingerprint);
        var t = TimeSpan.FromSeconds(2);
        var udp = UdpBroadcastDiscovery.RunAsync(t, ct: ct);
        var gw = GatewayProbe.RunAsync(TimeSpan.FromSeconds(1.5), ct: ct);
        var mdns = MdnsDiscovery.RunAsync(t, ct: ct);
        foreach (var c in (await udp).Concat(await mdns).Where(c => c.ShortFingerprint == shortFp)) list.Add((c.Address.ToString(), c.Port));
        foreach (var c in await gw) list.Add((c.Address.ToString(), c.Port));
        return list.Distinct().ToList();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (_registry.Get(Fingerprint) is null) { SetStatus(LinkState.Disconnected, "desemparejado"); return; }
            if (Status.State == LinkState.Paused) { await WaitNetworkOr(TimeSpan.FromDays(1), ct); continue; }
            BridgeSession? s = null;
            try
            {
                foreach (var (host, port) in await CandidatesAsync(ct))
                {
                    SetStatus(LinkState.Connecting, host, host);
                    try { s = await BridgeClient.ConnectAsync(Options(host, port), ct); break; }
                    catch (ConnectException e) when (e.IsSecurityFailure)
                    { SetStatus(LinkState.Paused, "¡La identidad del móvil no coincide! Revisa el emparejamiento."); _ui.Log($"security_failure {e.Message}"); s = null; break; }
                    catch (ConnectException e) { _ui.Log($"candidate_failed host={host} stage={e.Stage}"); }
                }
            }
            catch (OperationCanceledException) { return; }
            if (Status.State == LinkState.Paused) continue;
            // Sin Wi-Fi (p. ej. una VPN bloquea la red local): probar Bluetooth.
            if (s is null) { try { s = await TryBluetoothAsync(ct); } catch (OperationCanceledException) { return; } }
            if (s is null)
            {
                var (delay, waitNet) = _policy.Failure();
                SetStatus(LinkState.Disconnected, waitNet ? "sin conexión; esperando cambio de red" : $"reintento en {delay.TotalSeconds:F0} s");
                await WaitNetworkOr(delay, ct);
                continue;
            }
            if (!s.Ack.Paired)
            {
                await s.ByeAsync("not_paired");
                SetStatus(LinkState.Paused, "El móvil ya no reconoce este PC (revocado). Vuelve a emparejar.");
                continue;
            }
            _policy.Success();
            // Una sesión puede dar paso a otra (de Bluetooth a Wi-Fi cuando vuelve a estar disponible).
            for (BridgeSession? next = s; next != null && !ct.IsCancellationRequested;) next = await RunSessionAsync(next, ct);
        }
    }

    /// <summary>Estando por Bluetooth, comprueba sin ruido si el Wi-Fi vuelve a funcionar. Devuelve la sesión Wi-Fi o null.</summary>
    private async Task<BridgeSession?> ProbeWifiAsync(CancellationToken ct)
    {
        try
        {
            foreach (var (host, port) in await CandidatesAsync(ct, quiet: true))
            {
                try
                {
                    var w = await BridgeClient.ConnectAsync(Options(host, port) with { ConnectTimeout = TimeSpan.FromSeconds(3) }, ct);
                    if (w.Ack.Paired) return w;
                    w.Dispose();
                }
                catch (ConnectException) { }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { }
        return null;
    }

    private async Task WaitNetworkOr(TimeSpan delay, CancellationToken ct)
    {
        var net = _networkChanged.Task;
        try { await Task.WhenAny(net, Task.Delay(delay, ct)); } catch (OperationCanceledException) { }
        if (net.IsCompleted) { _networkChanged = new(TaskCreationOptions.RunContinuationsAsynchronously); try { await Task.Delay(1500, ct); } catch (OperationCanceledException) { } }
    }

    /// <summary>Atiende una sesión hasta que termina. Devuelve otra sesión si se cambió de transporte (Bluetooth → Wi-Fi).</summary>
    private async Task<BridgeSession?> RunSessionAsync(BridgeSession s, CancellationToken ct)
    {
        Session = s;
        bool bt = s.Transport == Transports.Bluetooth;
        var host = bt ? "Bluetooth" : s.Host;
        _registry.Put(Device with { Name = s.Ack.Name, LastAddress = bt ? Device.LastAddress : host, LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        Files.PeerName = s.Ack.Name;
        s.OnMessage = m => DispatchAsync(s, m);
        SetStatus(LinkState.Connected, bt ? $"por Bluetooth · TLS 1.3 · perfil {s.Ack.Profile}" : $"TLS 1.3 · perfil {s.Ack.Profile}", host);
        _ui.Log($"session_ready transport={s.Transport} tcp_ms={s.Timings.TcpMs:F0} tls_ms={s.Timings.TlsMs:F0}");
        _nextWifiProbe = bt ? DateTime.UtcNow.AddSeconds(30) : DateTime.MaxValue;
        BridgeSession? upgrade = null;
        try
        {
            if (Device.Grants.Contains(Perm.Commands)) await s.SendAsync(FeatureMsg.CommandsList, Protocol.Body(new CommandsList(_commands.Public())));
            await Files.ResumePendingAsync(s);
            var hb = TimeSpan.FromSeconds(s.Ack.HeartbeatSec);
            while (s.IsOpen && !ct.IsCancellationRequested)
            {
                var net = _networkChanged.Task;
                var done = await Task.WhenAny(s.Completion, Task.Delay(bt ? TimeSpan.FromSeconds(Math.Min(hb.TotalSeconds, 30)) : hb, ct), bt ? net : Task.Delay(Timeout.Infinite, ct));
                if (done == s.Completion) break;
                if (bt && (net.IsCompleted || DateTime.UtcNow >= _nextWifiProbe))
                {
                    if (net.IsCompleted) _networkChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _nextWifiProbe = DateTime.UtcNow.AddMinutes(2);
                    // Vuelve el Wi-Fi: la nueva sesión sustituye a la de Bluetooth en el móvil (más rápida).
                    if (await ProbeWifiAsync(ct) is { } w) { upgrade = w; _ui.Log("transport_upgrade wifi"); break; }
                }
                try { await s.PingAsync(ct); }
                catch (Exception e) when (e is TimeoutException or IOException or ProtocolException) { _ui.Log("heartbeat_failed"); break; }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        var why = s.Completion.IsCompleted ? s.Completion.Result : "heartbeat";
        s.Dispose();
        Session = null;
        if (upgrade != null) return upgrade; // mismo móvil, ahora por Wi-Fi: se conservan las notificaciones activas
        Notifications.Clear();
        if (why == "revoked") { SetStatus(LinkState.Paused, "El móvil ha revocado este PC."); return null; }
        if (why == "bye:superseded")
        {
            // Otra conexión con la misma identidad (p. ej. otra instancia de la app) ha ocupado el sitio: no competir con ella.
            SetStatus(LinkState.Paused, "Otra instancia de Comunicate en este PC está conectada a este móvil. Cierra la otra o pulsa «Reconectar».");
            return null;
        }
        SetStatus(LinkState.Disconnected, $"desconectado ({why})");
        return null;
    }

    /// <summary>Permiso local concedido a este dispositivo.</summary>
    private bool Allowed(string perm) => _registry.Get(Fingerprint)?.Grants.Contains(perm) == true;

    private async Task DispatchAsync(BridgeSession s, Message m)
    {
        var d = Device;
        async Task<bool> Need(string perm)
        {
            if (Allowed(perm)) return true;
            await s.SendErrorAsync(m, ErrorCode.Forbidden, perm); return false;
        }
        switch (m.Type)
        {
            case MsgType.Revoked: return;
            case MsgType.Perms: return;
            case MsgType.Error: _ui.Log($"peer_error code={m.Str("code")}"); return;
            case FileMsg.Offer or FileMsg.Accept or FileMsg.Reject or FileMsg.Done or FileMsg.Cancel:
                await Files.HandleAsync(s, m, Allowed(Perm.Files)); return;
            case ClipboardSync.Type:
                if (!await Need(Perm.Clipboard)) return;
                var txt = Clipboard.OnRemote(m.BodyAs<ClipBody>());
                if (txt != null) { _setClipboard(txt); _ui.ClipboardReceived(d, txt); }
                return;
            case FeatureMsg.ShareText:
                if (!await Need(Perm.Share)) return;
                var st = m.BodyAs<ShareText>();
                if (st.Text.Length > 30_000) throw new ProtocolException(ErrorCode.BadMessage, "too long");
                _ui.SharedText(d, st); return;
            case FeatureMsg.NotifPosted:
                if (!await Need(Perm.Notifications)) return;
                var n = m.BodyAs<NotifPosted>();
                if (Notifications.Count > 200) foreach (var old in Notifications.Values.OrderBy(x => x.Time).Take(Notifications.Count - 200).ToList()) Notifications.TryRemove(old.Key, out _);
                Notifications[n.Key] = n; _ui.Notification(d, n); return;
            case FeatureMsg.CallIncoming:
                if (!await Need(Perm.Notifications)) return;
                _ui.CallIncoming(d, m.BodyAs<CallIncoming>()); return;
            case FeatureMsg.CallEnded:
                if (!Allowed(Perm.Notifications)) return;
                _ui.CallEnded(d, m.BodyAs<CallEnded>()); return;
            case FeatureMsg.AppIcon:
            {
                if (!Allowed(Perm.Notifications)) return;
                var ic = m.BodyAs<AppIcon>();
                byte[] png;
                try { png = Convert.FromBase64String(ic.Png); } catch (FormatException) { throw new ProtocolException(ErrorCode.BadMessage, "icon"); }
                // Solo PNG pequeños: firma PNG y ≤ 48 KB.
                if (png.Length is < 8 or > 48_000 || png[0] != 0x89 || png[1] != (byte)'P' || ic.App.Length > 200) throw new ProtocolException(ErrorCode.BadMessage, "icon");
                _ui.AppIcon(d, ic.App, png); return;
            }
            case FeatureMsg.NotifImage:
            {
                if (!Allowed(Perm.Notifications)) return;
                var im = m.BodyAs<NotifImage>();
                byte[] jpeg;
                try { jpeg = Convert.FromBase64String(im.Jpeg); } catch (FormatException) { throw new ProtocolException(ErrorCode.BadMessage, "image"); }
                if (jpeg.Length is < 4 or > 48_000 || jpeg[0] != 0xFF || jpeg[1] != 0xD8 || im.App.Length > 200 || im.Key.Length > 400) throw new ProtocolException(ErrorCode.BadMessage, "image");
                _ui.NotificationImage(d, im, jpeg); return;
            }
            case FeatureMsg.MediaState:
            {
                if (!Allowed(Perm.Media)) return;
                var ms = m.BodyAs<MediaState>();
                byte[]? art = null;
                if (ms.Art is { Length: > 0 and < 60_000 }) try { art = Convert.FromBase64String(ms.Art); } catch (FormatException) { }
                _ui.MediaState(d, ms with { Art = null }, art); return;
            }
            case FeatureMsg.MediaCommand:
                if (!await Need(Perm.Media)) return;
                _ui.MediaCommand(d, m.BodyAs<MediaCommand>()); return;
            case FeatureMsg.CallSilenced:
                _ui.CallSilenced(d, m.BodyAs<CallSilenced>().Mode); return;
            case FeatureMsg.NotifRemoved:
                if (!Allowed(Perm.Notifications)) return;
                var nr = m.BodyAs<NotifRemoved>(); var k = nr.Key; Notifications.TryRemove(k, out _);
                bool byPc = _pcActed.TryRemove(k, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(60);
                _ui.NotificationRemoved(d, k, !byPc && nr.Reason is "click" or "cancel" or "app_cancel" or "group"); return;
            case FeatureMsg.Battery:
                if (!await Need(Perm.Battery)) return;
                var b = m.BodyAs<BatteryBody>(); _battery = Math.Clamp(b.Level, 0, 100); _charging = b.Charging;
                SetStatus(Status.State, Status.Detail); return;
            case FeatureMsg.MediaKey:
                if (!await Need(Perm.Media)) return;
                var mk = m.BodyAs<MediaKey>().Key;
                if (FeatureMsg.MediaKeys.Contains(mk)) _input.Media(mk); return;
            case FeatureMsg.InputMove or FeatureMsg.InputClick or FeatureMsg.InputButton or FeatureMsg.InputScroll or FeatureMsg.InputKey or FeatureMsg.InputText:
                if (!await Need(Perm.Input)) return;
                Input(m);
                // Si el sistema rechazó la pulsación, avisar al móvil (como mucho una vez cada 10 s).
                if (_input.TakeError() is { } inErr)
                {
                    _ui.Log($"input_blocked type={m.Type} err={inErr}");
                    if (DateTime.UtcNow > _nextInputWarn) { _nextInputWarn = DateTime.UtcNow.AddSeconds(10); await s.SendErrorAsync(m, "input_blocked", inErr); }
                }
                return;
            case FeatureMsg.CommandRun:
                if (!await Need(Perm.Commands)) return;
                var id = m.BodyAs<CommandRun>().Id;
                _ = Task.Run(async () =>
                {
                    var r = await _commands.RunAsync(id, def => _ui.ConfirmCommand(d, def));
                    _ui.Log($"command id={id} ok={r.Ok}");
                    try { await s.SendAsync(FeatureMsg.CommandResult, Protocol.Body(r), m.Id); } catch (IOException) { }
                });
                return;
            case FeatureMsg.FsRoots:
                if (!await Need(Perm.Browse)) return;
                await s.SendAsync(FeatureMsg.FsRootsResult, Protocol.Body(new FsRoots(_folders.Load().Select(f => new FsRoot(f.Id, f.Name)).ToList())), m.Id); return;
            case FeatureMsg.FsList:
            {
                if (!await Need(Perm.Browse)) return;
                var p = m.BodyAs<FsPath>();
                var res = _folders.List(p.Root, p.Path);
                if (res is null) await s.SendErrorAsync(m, ErrorCode.NotFound, null);
                else await s.SendAsync(FeatureMsg.FsListResult, Protocol.Body(res), m.Id);
                return;
            }
            case FeatureMsg.FsGet:
            {
                if (!await Need(Perm.Browse)) return;
                var p = m.BodyAs<FsPath>();
                var full = _folders.Resolve(p.Root, p.Path);
                if (full is null || (!File.Exists(full) && !Directory.Exists(full))) { await s.SendErrorAsync(m, ErrorCode.NotFound, null); return; }
                _ = Task.Run(() => Files.OfferAsync(s, new[] { full }));
                return;
            }
            default:
                await s.SendErrorAsync(m, ErrorCode.UnknownType, m.Type); return;
        }
    }

    private void Input(Message m)
    {
        if (!_input.Available) return;
        switch (m.Type)
        {
            case FeatureMsg.InputMove: var mv = m.BodyAs<InputMove>(); _input.Move(Math.Clamp(mv.Dx, -2000, 2000), Math.Clamp(mv.Dy, -2000, 2000)); break;
            case FeatureMsg.InputClick: var c = m.BodyAs<InputClick>(); if (c.Button is "left" or "right" or "middle") _input.Click(c.Button, c.Double); break;
            case FeatureMsg.InputButton: var bt = m.BodyAs<InputButton>(); if (bt.Button is "left" or "right" or "middle") _input.Button(bt.Button, bt.Down); break;
            case FeatureMsg.InputScroll: var sc = m.BodyAs<InputScroll>(); _input.Scroll(Math.Clamp(sc.Dx, -50, 50), Math.Clamp(sc.Dy, -50, 50)); break;
            case FeatureMsg.InputKey: var k = m.BodyAs<InputKey>(); if (k.Key.Length <= 24) _input.Key(k.Key, (k.Mods ?? new()).Where(x => x is "ctrl" or "alt" or "shift" or "win").ToList()); break;
            case FeatureMsg.InputText: var t = m.BodyAs<InputText>(); if (t.Text.Length <= 1000) _input.Text(t.Text); break;
        }
    }

    // ---- Acciones iniciadas por el PC ----

    private BridgeSession Live => Session ?? throw new IOException("no conectado");
    private void RequirePeer(string perm) { if (!Live.PeerGrants.Contains(perm)) throw new InvalidOperationException($"el móvil no permite '{perm}' a este PC"); }

    /// <summary>Reduce una foto para enviarla por Bluetooth (lo pone la app de escritorio). Devuelve la ruta reducida o null.</summary>
    public Func<string, string?>? PhotoReducer { get; set; }

    public Task<string> SendFilesAsync(IEnumerable<string> paths)
    {
        RequirePeer(Perm.Files);
        var reduce = Transport == Transports.Bluetooth && _settings.ReducePhotosBluetooth ? PhotoReducer : null;
        return Files.OfferAsync(Live, paths, transform: reduce);
    }
    public async Task SendClipboardAsync(string text, bool force = false)
    {
        if (Session is null || !Live.PeerGrants.Contains(Perm.Clipboard)) return;
        var body = Clipboard.OnLocal(text);
        if (body is null && force) body = new ClipBody(text, ClipboardSync.Hash(text));
        if (body != null) await Live.SendAsync(ClipboardSync.Type, Protocol.Body(body));
    }
    public async Task ShareTextAsync(string text) { RequirePeer(Perm.Share); await Live.SendAsync(FeatureMsg.ShareText, Protocol.Body(new ShareText(text, Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.ToString() : null))); }
    public async Task RingAsync(bool on) { RequirePeer(Perm.Ring); await Live.SendAsync(FeatureMsg.Ring, Protocol.Body(new RingBody(on))); }
    public async Task MediaAsync(string key) { RequirePeer(Perm.Media); await Live.SendAsync(FeatureMsg.MediaKey, Protocol.Body(new MediaKey(key))); }
    /// <summary>Envía al móvil la lista negra para que no reenvíe esas apps (ahorra batería y datos).</summary>
    public async Task SendBlocklistAsync(IEnumerable<string> apps)
    {
        if (Session is not { } live || !live.PeerGrants.Contains(Perm.Notifications)) return;
        try { await live.SendAsync(FeatureMsg.NotifBlocklist, Protocol.Body(new NotifBlocklist(apps.ToList()))); } catch (IOException) { }
    }
    // ---- Multimedia «como un cast» ----
    /// <summary>Envía al móvil lo que suena en el PC (si el móvil lo permite).</summary>
    public async Task SendMediaStateAsync(MediaState s)
    {
        if (Session is not { } live || !live.PeerGrants.Contains(Perm.Media)) return;
        try { await live.SendAsync(FeatureMsg.MediaState, Protocol.Body(s)); } catch (IOException) { }
    }
    public async Task PhoneMediaCommandAsync(string action, long? positionMs = null) { RequirePeer(Perm.Media); await Live.SendAsync(FeatureMsg.MediaCommand, Protocol.Body(new MediaCommand(action, positionMs))); }

    // ---- Aplicaciones del móvil (permiso «apps» del móvil; el móvil siempre pide confirmación) ----

    /// <summary>Rechaza la llamada con la acción de la propia app; el móvil no publicará avisos de «rechazada».</summary>
    public async Task RejectCallAsync(string key, string actionId) { RequirePeer(Perm.Notifications); await Live.SendAsync(FeatureMsg.CallReject, Protocol.Body(new NotifActionRequest(key, actionId))); }
    public async Task SilenceCallAsync(string key) { RequirePeer(Perm.Notifications); await Live.SendAsync(FeatureMsg.CallSilence, new System.Text.Json.Nodes.JsonObject { ["key"] = key }); }
    // Notificaciones que este PC ha descartado o sobre las que ha actuado: su retirada no cuenta como «leída en el móvil».
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _pcActed = new();
    public async Task DismissNotificationAsync(string key) { RequirePeer(Perm.Notifications); _pcActed[key] = DateTime.UtcNow; await Live.SendAsync(FeatureMsg.NotifDismiss, Protocol.Body(new NotifKey(key))); }
    public async Task NotificationActionAsync(string key, string actionId, string? text) { RequirePeer(Perm.Notifications); _pcActed[key] = DateTime.UtcNow; await Live.SendAsync(FeatureMsg.NotifAction, Protocol.Body(new NotifActionRequest(key, actionId, text))); }
    public async Task<double> PingAsync() => await Live.PingAsync();

    /// <summary>Cambia lo que este PC permite al móvil y lo notifica si está conectado.</summary>
    public async Task SetGrantsAsync(HashSet<string> grants)
    {
        _registry.Put(Device with { Grants = grants });
        if (Session is { } s) try
        {
            await s.SendAsync(MsgType.Perms, Protocol.Body(new PermsBody(grants.OrderBy(x => x).ToList())));
            if (grants.Contains(Perm.Commands)) await s.SendAsync(FeatureMsg.CommandsList, Protocol.Body(new CommandsList(_commands.Public())));
        }
        catch (IOException) { }
    }

    /// <summary>Desemparejar: avisa al móvil si está conectado y borra el registro local.</summary>
    public async Task UnpairAsync()
    {
        if (Session is { } s) { try { await s.RequestAsync(MsgType.Unpair, timeout: TimeSpan.FromSeconds(3)); } catch (Exception e) when (e is IOException or TimeoutException) { } }
        _registry.Remove(Fingerprint);
        await DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailability;
        _cts.Cancel();
        if (Session is { } s) await s.ByeAsync("shutdown");
        if (_loop != null) try { await _loop; } catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or IOException) { }
    }
}

/// <summary>Emparejamiento de un dispositivo nuevo (fuera del bucle de conexión).</summary>
public static class Pairing
{
    public static Task<(PairResultBody Result, PairedDevice? Device)> PairAsync(ClientIdentity id, DeviceRegistry registry, string host, int port,
        Func<string, Task<bool>> confirm, CancellationToken ct = default) =>
        PairWithAsync(new ConnectOptions { Host = host, Port = port, Identity = id, Grants = Perm.Default }, registry, confirm, ct);

    /// <summary>Emparejamiento por Bluetooth (móvil ya emparejado en el Bluetooth del sistema): mismo TLS y mismo código de 6 dígitos.</summary>
    public static Task<(PairResultBody Result, PairedDevice? Device)> PairOverBluetoothAsync(ClientIdentity id, DeviceRegistry registry, IBluetoothConnector bt, BtDevice dev,
        Func<string, Task<bool>> confirm, CancellationToken ct = default) =>
        PairWithAsync(new ConnectOptions
        {
            Host = "Bluetooth", Port = 0, Identity = id, Grants = Perm.Default, Transport = Transports.Bluetooth,
            RawConnect = c => bt.ConnectAsync(dev.Id, false, c), ConnectTimeout = TimeSpan.FromSeconds(20), HandshakeTimeout = TimeSpan.FromSeconds(30),
        }, registry, confirm, ct, dev.Id);

    private static async Task<(PairResultBody Result, PairedDevice? Device)> PairWithAsync(ConnectOptions o, DeviceRegistry registry,
        Func<string, Task<bool>> confirm, CancellationToken ct, string? bluetoothId = null)
    {
        var host = o.Transport == Transports.Bluetooth ? null : o.Host; var port = o.Transport == Transports.Bluetooth ? Protocol.DefaultTcpPort : o.Port;
        var id = o.Identity;
        using var s = await BridgeClient.ConnectAsync(o, ct);
        if (s.Ack.Paired && registry.Get(s.ServerFingerprint) != null) return (new PairResultBody(true, "already_paired"), registry.Get(s.ServerFingerprint));
        var r = await s.PairAsync(id.Fingerprint, confirm, ct);
        if (!r.Ok) return (r, null);
        var d = new PairedDevice
        {
            Fingerprint = s.ServerFingerprint, Name = s.Ack.Name, Platform = s.Ack.Platform, PairedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            LastAddress = host, LastPort = port, Grants = Perm.Default, BluetoothId = bluetoothId,
        };
        registry.Put(d);
        await s.ByeAsync("paired");
        return (r, d);
    }
}
