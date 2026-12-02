using System.Diagnostics;
using System.Globalization;
using System.Net;
using MobileBridge.Core;
using MobileBridge.Core.Features;

// Cliente de diagnóstico (protocolo v1). La aplicación de escritorio es MobileBridge.Desktop.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
if (args.Length == 0) return Usage();
var cmd = args[0];
var opt = ParseOpts(args.Skip(1).ToArray());
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
var ct = cancel.Token;
var dataDir = opt.GetValueOrDefault("data") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MobileBridge");
var incoming = opt.GetValueOrDefault("incoming") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Comunicate");
var registry = new DeviceRegistry(Path.Combine(dataDir, "devices.json"));
ClientIdentity Id() => ClientIdentity.LoadOrCreate(dataDir);

try
{
    return cmd switch
    {
        "identity" => Identity(),
        "netinfo" => NetInfo(),
        "discover" => await Discover(),
        "pair" => await Pair(),
        "devices" => Devices(),
        "unpair" => await Unpair(),
        "grants" => await Grants(),
        "connect" => await Connect(),
        "ping" => await Ping(),
        "reconnect" => await Reconnect(),
        "soak" => await Soak(),
        "send" => await RunWith(async c => { await c.SendFilesAsync(opt["files"].Split(';')); return await WaitTransfers(c); }),
        "clip" => await RunWith(async c => { await c.SendClipboardAsync(opt["text"], true); await Task.Delay(500); return 0; }),
        "share" => await RunWith(async c => { await c.ShareTextAsync(opt["text"]); await Task.Delay(500); return 0; }),
        "ring" => await RunWith(async c => { await c.RingAsync(!opt.ContainsKey("off")); await Task.Delay(500); return 0; }),
        "phonemedia" => await RunWith(async c => { await c.PhoneMediaCommandAsync(opt["action"]); await Task.Delay(800); return 0; }),
        "reject" => await RunWith(async c => { await c.RejectCallAsync(opt["key"], opt["action"]); await Task.Delay(800); return 0; }),
        "silence" => await RunWith(async c => { await c.SilenceCallAsync(opt["key"]); await Task.Delay(800); return 0; }),
        "media" => await RunWith(async c => { await c.MediaAsync(opt["key"]); await Task.Delay(500); return 0; }),
        "run" => await RunWith(async c => { await Task.Delay(TimeSpan.FromSeconds(D("duration", 3600)), ct); return 0; }),
        _ => Usage(),
    };
}
catch (ConnectException e) { Log("connect_failed", $"stage={e.Stage} msg=\"{e.Message}\""); return 1; }
catch (OperationCanceledException) { return 130; }
catch (Exception e) when (e is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
{ Console.Error.WriteLine($"error: {e.Message}"); return 2; }

int Identity() { var id = Id(); Console.WriteLine($"Huella de este PC: {Fingerprint.Pretty(id.Fingerprint)}"); return 0; }

int NetInfo()
{
    foreach (var i in NetworkInfo.ActiveInterfaces())
    {
        Console.WriteLine($"{i.Name} [{i.Type}{(i.IsWireless ? ", wifi" : "")}] {i.Description}");
        foreach (var (a, p) in i.IPv4) Console.WriteLine($"  ipv4 {a}/{p}  broadcast {NetworkInfo.Broadcast(a, p)}");
        foreach (var g in i.Gateways) Console.WriteLine($"  gateway {g}");
    }
    return 0;
}

async Task<int> Discover()
{
    var t = TimeSpan.FromSeconds(D("timeout", 3));
    var extra = opt.TryGetValue("udp-target", out var s) ? new[] { IPAddress.Parse(s) } : null;
    var lists = await Task.WhenAll(MdnsDiscovery.RunAsync(t, ct: ct),
        UdpBroadcastDiscovery.RunAsync(t, I("udp-port", Protocol.DefaultUdpDiscoveryPort), extra, ct),
        GatewayProbe.RunAsync(t, I("port", Protocol.DefaultTcpPort), ct));
    string[] names = { "mdns", "udp_broadcast", "gateway" };
    for (int k = 0; k < 3; k++)
    {
        Log("discovery_result", $"method={names[k]} found={lists[k].Count}");
        foreach (var c in lists[k]) Log("candidate", $"method={c.Method} addr={c.Address} port={c.Port} fp={c.ShortFingerprint ?? "-"} name=\"{c.Name ?? "-"}\" ms={c.ElapsedMs:F0}");
    }
    return lists.Any(l => l.Count > 0) ? 0 : 1;
}

async Task<int> Pair()
{
    var id = Id();
    Func<string, Task<bool>> confirm = code =>
    {
        Console.WriteLine($"\nCódigo de emparejamiento: {code[..3]} {code[3..]}");
        Console.WriteLine("Comprueba que el móvil muestra el MISMO código y acéptalo también allí.");
        Console.Write("¿Coincide? [s/N] ");
        var a = opt.ContainsKey("yes") ? "s" : Console.ReadLine();
        if (opt.ContainsKey("yes")) Console.WriteLine("s");
        return Task.FromResult(a?.Trim().ToLowerInvariant() is "s" or "si" or "sí" or "y" or "yes");
    };
    // --fake-bt: emparejar por «Bluetooth» simulado (sin Wi-Fi).
    var (res, dev) = TcpRawBluetooth.Parse(opt.GetValueOrDefault("fake-bt")) is { } bt
        ? await Pairing.PairOverBluetoothAsync(id, registry, bt, (await bt.PairedDevicesAsync(ct))[0], confirm, ct)
        : await Pairing.PairAsync(id, registry, opt["host"], I("port", Protocol.DefaultTcpPort), confirm, ct);
    if (!res.Ok) { Log("pair_failed", $"reason={res.Reason}"); return 1; }
    Log("paired", $"name=\"{dev!.Name}\" fp={dev.Fingerprint} grants_from_peer={string.Join(',', res.Grants ?? new())}");
    return 0;
}

int Devices()
{
    foreach (var d in registry.All())
        Console.WriteLine($"{d.Name}  fp={Fingerprint.Short(d.Fingerprint)}  addr={d.LastAddress}:{d.LastPort}  permisos={string.Join(',', d.Grants.OrderBy(x => x))}");
    return 0;
}

PairedDevice Dev() => registry.Find(opt.GetValueOrDefault("device") ?? registry.All().FirstOrDefault()?.Fingerprint ?? throw new ArgumentException("no paired devices"))
    ?? throw new ArgumentException("device not found");

async Task<int> Unpair()
{
    var d = Dev();
    var c = MakeConnection(d, new ConsoleUi(opt.ContainsKey("yes")));
    c.Start();
    await WaitConnected(c, 8);
    await c.UnpairAsync();
    Log("unpaired", $"name=\"{d.Name}\"");
    return 0;
}

async Task<int> Grants()
{
    var d = Dev();
    var set = opt["set"].Split(',', StringSplitOptions.RemoveEmptyEntries).Where(Perm.All.Contains).ToHashSet();
    registry.Put(d with { Grants = set });
    Log("grants_saved", string.Join(',', set.OrderBy(x => x)));
    await Task.CompletedTask;
    return 0;
}

ConnectOptions Opts(PairedDevice d) => new()
{
    Host = opt.GetValueOrDefault("host") ?? d.LastAddress ?? throw new ArgumentException("--host required"),
    Port = opt.ContainsKey("port") ? I("port", 0) : d.LastPort, Identity = Id(), ExpectedFingerprint = d.Fingerprint, Grants = d.Grants,
    HeartbeatSec = opt.ContainsKey("heartbeat") ? I("heartbeat", 30) : null,
};

async Task<int> Connect()
{
    var d = Dev();
    using var s = await BridgeClient.ConnectAsync(Opts(d), ct);
    Ready(s);
    if (!s.Ack.Paired) { Log("not_paired", "el móvil no reconoce este PC"); return 1; }
    var echo = await s.EchoAsync("mobile-bridge-echo", ct);
    Log("echo_ok", $"match={echo == "mobile-bridge-echo"}");
    await s.ByeAsync("connect");
    return 0;
}

async Task<int> Ping()
{
    using var s = await BridgeClient.ConnectAsync(Opts(Dev()), ct);
    Ready(s);
    int n = I("count", 10); var rtts = new List<double>();
    for (int i = 0; i < n; i++) { var r = await s.PingAsync(ct); rtts.Add(r); Log("pong", $"seq={i + 1} rtt_ms={r:F2}"); if (i < n - 1) await Task.Delay(TimeSpan.FromSeconds(D("interval", 1)), ct); }
    rtts.Sort();
    Log("ping_summary", $"n={n} min={rtts[0]:F2} p50={rtts[rtts.Count / 2]:F2} max={rtts[^1]:F2}");
    await s.ByeAsync("ping");
    return 0;
}

async Task<int> Reconnect()
{
    var o = Opts(Dev()); int cycles = I("cycles", 20), ok = 0; var totals = new List<double>();
    for (int i = 0; i < cycles && !ct.IsCancellationRequested; i++)
    {
        try { using var s = await BridgeClient.ConnectAsync(o, ct); await s.PingAsync(ct); await s.ByeAsync("reconnect"); ok++; totals.Add(s.Timings.TotalMs);
            Log("cycle_ok", $"i={i + 1} tcp_ms={s.Timings.TcpMs:F1} tls_ms={s.Timings.TlsMs:F1} hello_ms={s.Timings.HelloMs:F1}"); }
        catch (ConnectException e) { Log("cycle_failed", $"i={i + 1} stage={e.Stage}"); }
        await Task.Delay(TimeSpan.FromSeconds(D("pause", 1)), ct);
    }
    totals.Sort();
    Log("reconnect_summary", totals.Count == 0 ? $"ok=0/{cycles}" : $"ok={ok}/{cycles} total_ms_min={totals[0]:F1} p50={totals[totals.Count / 2]:F1} max={totals[^1]:F1}");
    return ok == cycles ? 0 : 1;
}

async Task<int> Soak()
{
    var d = Dev(); var ui = new ConsoleUi(false);
    var c = MakeConnection(d, ui);
    c.Start();
    var end = DateTime.UtcNow + TimeSpan.FromSeconds(D("duration", 600));
    while (DateTime.UtcNow < end && !ct.IsCancellationRequested) await Task.Delay(1000, ct);
    Log("soak_summary", $"drops={ui.Drops}");
    await c.DisposeAsync();
    return 0;
}

DeviceConnection MakeConnection(PairedDevice d, IBridgeUi ui)
{
    var settings = new BridgeSettings { Profile = opt.GetValueOrDefault("profile") ?? "immediate" };
    if (opt.TryGetValue("host", out var h)) registry.Put(d with { LastAddress = h, LastPort = opt.ContainsKey("port") ? I("port", 0) : d.LastPort });
    var c = new DeviceConnection(d.Fingerprint, Id(), registry, settings, ui, incoming, dataDir, new LoggingInput(), t => Log("clipboard_set", $"chars={t.Length}"));
    // --fake-bt host:puertoControl:puertoDatos → «Bluetooth» simulado sobre TCP (pruebas del transporte alternativo).
    c.Bluetooth = TcpRawBluetooth.Parse(opt.GetValueOrDefault("fake-bt"));
    return c;
}

async Task WaitConnected(DeviceConnection c, double seconds)
{
    var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
    while (c.Status.State != LinkState.Connected && DateTime.UtcNow < end) await Task.Delay(100, ct);
    if (c.Status.State != LinkState.Connected) throw new InvalidOperationException($"no conectado: {c.Status.Detail}");
}

async Task<int> RunWith(Func<DeviceConnection, Task<int>> action)
{
    var c = MakeConnection(Dev(), new ConsoleUi(opt.ContainsKey("yes")));
    c.Start();
    try { await WaitConnected(c, D("connect-timeout", 15)); return await action(c); }
    finally { await c.DisposeAsync(); }
}

async Task<int> WaitTransfers(DeviceConnection c)
{
    var end = DateTime.UtcNow + TimeSpan.FromSeconds(D("timeout", 600));
    while (DateTime.UtcNow < end)
    {
        var ts = c.Files.Transfers;
        if (ts.Count > 0 && ts.All(t => t.State is not (TransferState.Offered or TransferState.Active))) return ts.All(t => t.State == TransferState.Done) ? 0 : 1;
        await Task.Delay(200, ct);
    }
    return 1;
}

void Ready(BridgeSession s) =>
    Log("session_ready", $"tls={s.TlsProtocol} cipher={s.TlsCipher} server=\"{s.Ack.Name}\" paired={s.Ack.Paired} profile={s.Ack.Profile} heartbeat_s={s.Ack.HeartbeatSec} " +
        $"tcp_ms={s.Timings.TcpMs:F1} tls_ms={s.Timings.TlsMs:F1} hello_ms={s.Timings.HelloMs:F1}");

int I(string k, int d) => opt.TryGetValue(k, out var v) ? int.Parse(v) : d;
double D(string k, double d) => opt.TryGetValue(k, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : d;
static void Log(string ev, string detail) => Console.WriteLine($"{DateTime.UtcNow:O} {ev} {detail}");

static Dictionary<string, string> ParseOpts(string[] a)
{
    var d = new Dictionary<string, string>();
    for (int i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--")) throw new ArgumentException($"unexpected argument {a[i]}");
        var k = a[i][2..];
        if (i + 1 < a.Length && !a[i + 1].StartsWith("--")) d[k] = a[++i]; else d[k] = "true";
    }
    return d;
}

static int Usage()
{
    Console.Error.WriteLine("""
        mobile-bridge-probe <comando> [opciones]          (protocolo v1)
          identity | netinfo | discover [--timeout S]
          pair --host H [--yes]                 Empareja: compara el código de 6 dígitos en ambos lados
          devices | unpair [--device D] | grants --device D --set a,b,c
          connect | ping [--count N] | reconnect [--cycles N] | soak [--duration S] [--profile saver]
          send --files "a;b;carpeta" | clip --text T | share --text T | ring [--off] | media --key K
          run [--duration S]                    Conexión completa con todos los complementos (registra eventos)
        Opciones: --device NOMBRE|HUELLA  --host H --port N  --data DIR  --incoming DIR
        """);
    return 2;
}

sealed class ConsoleUi(bool autoConfirm) : IBridgeUi
{
    public int Drops;
    private LinkState _last = LinkState.Disconnected;
    static void L(string s) => Console.WriteLine($"{DateTime.UtcNow:O} {s}");
    public void Status(PairedDevice d, LinkStatus s)
    {
        if (_last == LinkState.Connected && s.State != LinkState.Connected) Drops++;
        _last = s.State;
        L($"status state={s.State} detail=\"{s.Detail}\" addr={s.Address} battery={s.Battery?.ToString() ?? "-"}");
    }
    public void Notification(PairedDevice d, NotifPosted n) => L($"notification app={n.App} title=\"{n.Title}\"");
    public void CallEnded(PairedDevice d, CallEnded e) => L($"call_ended key={e.Key} reason={e.Reason}");
    public void NotificationRemoved(PairedDevice d, string key, bool readOnPhone) => L($"notification_removed key={key} read_on_phone={readOnPhone}");
    public void CallIncoming(PairedDevice d, CallIncoming c) => L($"call_incoming app={c.App} caller_chars={c.Caller.Length}");
    public void CallSilenced(PairedDevice d, string mode) => L($"call_silenced mode={mode}");
    public void AppIcon(PairedDevice d, string app, byte[] png) => L($"app_icon app={app} bytes={png.Length}");
    public void MediaState(PairedDevice d, MediaState s, byte[]? art) => L($"media_state active={s.Active} playing={s.Playing} art_bytes={art?.Length ?? 0}");
    public void NotificationImage(PairedDevice d, NotifImage meta, byte[] jpeg) => L($"notif_image app={meta.App} bytes={jpeg.Length}");
    public void SharedText(PairedDevice d, ShareText t) => L($"shared_text chars={t.Text.Length} url={t.Url != null}");
    public void ClipboardReceived(PairedDevice d, string text) => L($"clipboard_received chars={text.Length}");
    public void Transfer(PairedDevice d, TransferInfo t) => L($"transfer tid={t.Tid} dir={t.Direction} state={t.State} {t.Transferred}/{t.Total} err={t.Error ?? "-"} {string.Join(';', t.Locations ?? Array.Empty<string>())}");
    public Task<bool> ConfirmCommand(PairedDevice d, CommandDef c) { L($"command_confirm id={c.Id} auto={autoConfirm}"); return Task.FromResult(autoConfirm); }
    public void Log(string line) => L(line);
}

sealed class LoggingInput : IInputAdapter
{
    public bool Available => true;
    static void L(string s) => Console.WriteLine($"{DateTime.UtcNow:O} input {s}");
    public void Move(int dx, int dy) => L($"move {dx} {dy}");
    public void Click(string b, bool d) => L($"click {b} double={d}");
    public void Button(string b, bool d) => L($"button {b} down={d}");
    public void Scroll(int dx, int dy) => L($"scroll {dx} {dy}");
    public void Key(string k, IReadOnlyList<string> m) => L($"key {k} mods={string.Join('+', m)}");
    public void Text(string t) => L($"text chars={t.Length}");
    public void Media(string k) => L($"media {k}");
}
