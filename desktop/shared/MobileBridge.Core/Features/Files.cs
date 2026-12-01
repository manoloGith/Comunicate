using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MobileBridge.Core.Features;

public sealed record FileEntry(string Path, long Size, string Sha256);
public sealed record FileOffer(string Tid, List<FileEntry> Files);
public sealed record FileAccept(string Tid, List<long> Offsets);
public sealed record FileReject(string Tid, string Reason);
public sealed record FileDone(string Tid, int Index, bool Ok, string? Error = null);
public sealed record FileCancel(string Tid);

public static class FileMsg { public const string Offer = "file_offer", Accept = "file_accept", Reject = "file_reject", Done = "file_done", Cancel = "file_cancel"; }

public enum TransferDirection { Incoming, Outgoing }
public enum TransferState { Offered, Active, Done, Failed, Cancelled, Rejected }

public sealed record TransferInfo(string Tid, string PeerName, TransferDirection Direction, IReadOnlyList<FileEntry> Files,
    long Transferred, TransferState State, string? Error = null, IReadOnlyList<string>? Locations = null)
{
    public long Total => Files.Sum(f => f.Size);
}

public static partial class PathSafety
{
    [GeneratedRegex("[\\u0000-\\u001f<>:\"|?*\\\\]")] private static partial Regex Bad();
    public static string? Sanitize(string rel)
    {
        if (rel.Length is 0 or > 1024) return null;
        var parts = rel.Split('/');
        if (parts.Any(p => p.Length is 0 or > 255 || p is "." or ".." || Bad().IsMatch(p) || p.EndsWith(' ') || p.EndsWith('.'))) return null;
        return string.Join('/', parts);
    }
}

/// <summary>
/// Motor de transferencias del lado PC (cliente). El PC abre siempre los canales de datos:
/// «push» para enviar al móvil y «pull» para recibir de él. Integridad SHA-256 y reanudación
/// por tamaño del parcial. Ver docs/protocol/v1.md §Archivos.
/// </summary>
public sealed class FileTransfers
{
    private readonly Func<DataChannelRequest, CancellationToken, Task<Stream>> _openData;
    private readonly Func<string, Task> _log;
    private readonly ConcurrentDictionary<string, Outgoing> _out = new();
    private readonly ConcurrentDictionary<string, TransferInfo> _infos = new();
    private readonly SemaphoreSlim _dataGate = new(1, 1);
    public string IncomingDir { get; set; }
    public string WorkDir => Path.Combine(IncomingDir, ".mobilebridge-partial");
    public long MaxTotalBytes { get; set; } = 64L << 30;
    public Func<FileOffer, string, bool> Decide { get; set; } = (_, _) => true;
    public event Action<TransferInfo>? Updated;
    public string PeerName { get; set; } = "?";

    private sealed record Outgoing(FileOffer Offer, List<string> LocalPaths) { public bool[] Done = new bool[LocalPaths.Count]; public long[] Sent = new long[LocalPaths.Count]; public int Retries; }

    public FileTransfers(string incomingDir, Func<DataChannelRequest, CancellationToken, Task<Stream>> openData, Func<string, Task>? log = null)
    { IncomingDir = incomingDir; _openData = openData; _log = log ?? (_ => Task.CompletedTask); }

    public IReadOnlyCollection<TransferInfo> Transfers => _infos.Values.ToList();

    private void Report(TransferInfo i) { _infos[i.Tid] = i; Updated?.Invoke(i); }

    public static string Sha256(string path)
    {
        using var f = File.OpenRead(path);
        return Fingerprint.Hex(SHA256.HashData(f));
    }

    /// <summary>Construye la lista (archivos y carpetas recursivas) con rutas relativas seguras.</summary>
    public static List<(string Local, string Rel)> Expand(IEnumerable<string> paths)
    {
        var list = new List<(string, string)>();
        foreach (var p in paths)
        {
            if (File.Exists(p)) list.Add((p, Path.GetFileName(p)));
            else if (Directory.Exists(p))
            {
                var root = Path.GetDirectoryName(Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar)) ?? "";
                foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                    list.Add((f, Path.GetRelativePath(root, f).Replace('\\', '/')));
            }
        }
        return list;
    }

    // ---------- Envío PC → móvil ----------

    /// <param name="transform">Opcional: sustituye un archivo por otro antes de ofrecerlo (p. ej. foto reducida para Bluetooth). Devuelve la nueva ruta o null.</param>
    public async Task<string> OfferAsync(BridgeSession s, IEnumerable<string> paths, CancellationToken ct = default, Func<string, string?>? transform = null)
    {
        var items = Expand(paths);
        if (transform != null)
            items = await Task.Run(() => items.Select(i => transform(i.Local) is { } t
                ? (t, i.Rel[..(i.Rel.Length - Path.GetFileName(i.Rel).Length)] + Path.GetFileName(t)) : i).ToList(), ct);
        if (items.Count == 0) throw new ArgumentException("no files");
        var entries = new List<FileEntry>();
        foreach (var (local, rel) in items)
            entries.Add(new FileEntry(PathSafety.Sanitize(rel) ?? throw new ArgumentException($"unsupported name: {rel}"), new FileInfo(local).Length, await Task.Run(() => Sha256(local), ct)));
        var tid = Fingerprint.Hex(RandomNumberGenerator.GetBytes(12));
        var o = new Outgoing(new FileOffer(tid, entries), items.Select(i => i.Local).ToList());
        _out[tid] = o;
        Report(new TransferInfo(tid, PeerName, TransferDirection.Outgoing, entries, 0, TransferState.Offered));
        await s.SendAsync(FileMsg.Offer, Protocol.Body(o.Offer), ct: ct);
        await _log($"transfer_offered tid={tid} files={entries.Count}");
        return tid;
    }

    /// <summary>Re-ofrece los envíos pendientes tras reconectar.</summary>
    public async Task ResumePendingAsync(BridgeSession s)
    {
        foreach (var o in _out.Values) await s.SendAsync(FileMsg.Offer, Protocol.Body(o.Offer));
    }

    public async Task CancelAsync(BridgeSession? s, string tid)
    {
        _out.TryRemove(tid, out _);
        if (s != null) try { await s.SendAsync(FileMsg.Cancel, Protocol.Body(new FileCancel(tid))); } catch (IOException) { }
        if (_infos.TryGetValue(tid, out var i)) Report(i with { State = TransferState.Cancelled });
        try { Directory.Delete(Path.Combine(WorkDir, tid), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task PushAsync(BridgeSession s, Outgoing o, List<long> offsets, CancellationToken ct)
    {
        await _dataGate.WaitAsync(ct);
        try
        {
            for (int i = 0; i < o.LocalPaths.Count; i++)
            {
                if (o.Done[i]) continue;
                var size = o.Offer.Files[i].Size;
                if (offsets[i] >= size) { o.Sent[i] = size; continue; } // el receptor ya lo tiene (o tamaño 0)
                await using var data = await _openData(new DataChannelRequest(o.Offer.Tid, i, offsets[i], "push"), ct);
                await using var f = File.OpenRead(o.LocalPaths[i]);
                f.Seek(offsets[i], SeekOrigin.Begin);
                var buf = new byte[64 * 1024]; long sent = offsets[i]; var last = DateTime.UtcNow;
                int n;
                while (sent < size && (n = await f.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, size - sent)), ct)) > 0)
                {
                    await data.WriteAsync(buf.AsMemory(0, n), ct); sent += n; o.Sent[i] = sent;
                    if ((DateTime.UtcNow - last).TotalMilliseconds > 300) { last = DateTime.UtcNow; Report(Info(o, TransferState.Active)); }
                }
                await data.FlushAsync(ct);
                // El receptor confirmará con file_done (verificación de hash).
            }
        }
        finally { _dataGate.Release(); }
    }

    private TransferInfo Info(Outgoing o, TransferState st, string? err = null) =>
        new(o.Offer.Tid, PeerName, TransferDirection.Outgoing, o.Offer.Files, o.Sent.Sum(), st, err);

    // ---------- Mensajes recibidos ----------

    /// <summary>Gestiona un mensaje de archivos. <paramref name="allowIncoming"/> = permiso local «files» para este par.</summary>
    public async Task HandleAsync(BridgeSession s, Message m, bool allowIncoming)
    {
        switch (m.Type)
        {
            case FileMsg.Offer:
                if (!allowIncoming) { await s.SendErrorAsync(m, ErrorCode.Forbidden, Perm.Files); return; }
                _ = Task.Run(() => ReceiveAsync(s, m.BodyAs<FileOffer>()));
                break;
            case FileMsg.Accept:
            {
                var a = m.BodyAs<FileAccept>();
                if (!_out.TryGetValue(a.Tid, out var o) || a.Offsets.Count != o.LocalPaths.Count) return;
                Report(Info(o, TransferState.Active));
                _ = Task.Run(async () =>
                {
                    try { await PushAsync(s, o, a.Offsets, CancellationToken.None); }
                    catch (Exception e) when (e is IOException or ProtocolException or ConnectException or OperationCanceledException or UnauthorizedAccessException)
                    { Report(Info(o, TransferState.Active, "interrupted: " + e.GetType().Name)); await _log($"transfer_interrupted tid={o.Offer.Tid}"); }
                });
                break;
            }
            case FileMsg.Reject:
            {
                var r = m.BodyAs<FileReject>();
                if (_out.TryRemove(r.Tid, out var o)) Report(Info(o, TransferState.Rejected, r.Reason));
                break;
            }
            case FileMsg.Done:
            {
                var d = m.BodyAs<FileDone>();
                if (!_out.TryGetValue(d.Tid, out var o) || d.Index < 0 || d.Index >= o.Done.Length) return;
                if (d.Ok) o.Done[d.Index] = true;
                else if (o.Retries++ < 2) { o.Sent[d.Index] = 0; await s.SendAsync(FileMsg.Offer, Protocol.Body(o.Offer)); } // reintento completo
                else { _out.TryRemove(d.Tid, out _); Report(Info(o, TransferState.Failed, d.Error)); return; }
                if (o.Done.All(x => x)) { _out.TryRemove(d.Tid, out _); Report(Info(o, TransferState.Done)); await _log($"transfer_done tid={d.Tid} dir=out"); }
                else Report(Info(o, TransferState.Active, d.Error));
                break;
            }
            case FileMsg.Cancel:
            {
                var c = m.BodyAs<FileCancel>();
                _out.TryRemove(c.Tid, out _);
                if (_infos.TryGetValue(c.Tid, out var i)) Report(i with { State = TransferState.Cancelled });
                break;
            }
        }
    }

    // ---------- Recepción móvil → PC ----------

    private async Task ReceiveAsync(BridgeSession s, FileOffer offer)
    {
        async Task Reject(string reason) => await s.SendAsync(FileMsg.Reject, Protocol.Body(new FileReject(offer.Tid, reason)));
        if (!Regex.IsMatch(offer.Tid, "^[0-9a-f]{8,64}$") || offer.Files.Count is 0 or > 10_000) { await Reject("bad_offer"); return; }
        if (offer.Files.Any(f => f.Size < 0 || !Regex.IsMatch(f.Sha256, "^[0-9a-f]{64}$") || PathSafety.Sanitize(f.Path) != f.Path)) { await Reject("bad_entry"); return; }
        var total = offer.Files.Sum(f => f.Size);
        var dir = Path.Combine(WorkDir, offer.Tid);
        bool known = Directory.Exists(dir);
        if (total > MaxTotalBytes) { await Reject("too_large"); return; }
        if (!known && !Decide(offer, PeerName)) { await Reject("declined"); return; }
        Directory.CreateDirectory(dir);
        var offsets = offer.Files.Select((f, i) =>
        {
            var part = Path.Combine(dir, $"{i}.part");
            if (File.Exists(Path.Combine(dir, $"{i}.done"))) return f.Size;
            var len = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (len > f.Size) { File.Delete(part); len = 0; }
            return len;
        }).ToList();
        await s.SendAsync(FileMsg.Accept, Protocol.Body(new FileAccept(offer.Tid, offsets)));
        var locations = new List<string>();
        long Transferred() => offer.Files.Select((f, i) => File.Exists(Path.Combine(dir, $"{i}.done")) ? f.Size : File.Exists(Path.Combine(dir, $"{i}.part")) ? new FileInfo(Path.Combine(dir, $"{i}.part")).Length : 0).Sum();
        void R(TransferState st, string? err = null) => Report(new TransferInfo(offer.Tid, PeerName, TransferDirection.Incoming, offer.Files, Transferred(), st, err, locations));
        R(TransferState.Active);
        await _dataGate.WaitAsync();
        try
        {
            for (int i = 0; i < offer.Files.Count; i++)
            {
                if (File.Exists(Path.Combine(dir, $"{i}.done"))) continue;
                var f = offer.Files[i];
                var part = Path.Combine(dir, $"{i}.part");
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have < f.Size)
                {
                    await using var data = await _openData(new DataChannelRequest(offer.Tid, i, have, "pull"), CancellationToken.None);
                    await using var fs = new FileStream(part, FileMode.Append, FileAccess.Write);
                    var buf = new byte[64 * 1024]; var last = DateTime.UtcNow; int n;
                    while (have < f.Size && (n = await data.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, f.Size - have)))) > 0)
                    {
                        await fs.WriteAsync(buf.AsMemory(0, n)); have += n;
                        if ((DateTime.UtcNow - last).TotalMilliseconds > 300) { last = DateTime.UtcNow; R(TransferState.Active); }
                    }
                    await fs.FlushAsync();
                    if (have < f.Size) { R(TransferState.Active, "interrupted"); await _log($"transfer_interrupted tid={offer.Tid}"); return; }
                }
                else if (!File.Exists(part)) File.Create(part).Dispose();
                bool ok = Sha256(part) == f.Sha256;
                if (ok)
                {
                    var target = UniquePath(Path.Combine(IncomingDir, f.Path.Replace('/', Path.DirectorySeparatorChar)));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(part, target);
                    File.WriteAllText(Path.Combine(dir, $"{i}.done"), "");
                    locations.Add(target);
                }
                else File.Delete(part);
                await s.SendAsync(FileMsg.Done, Protocol.Body(new FileDone(offer.Tid, i, ok, ok ? null : "hash_mismatch")));
                if (!ok) { R(TransferState.Failed, "hash_mismatch"); return; }
            }
            try { Directory.Delete(dir, true); } catch (IOException) { }
            R(TransferState.Done);
            await _log($"transfer_done tid={offer.Tid} dir=in");
        }
        catch (Exception e) when (e is IOException or ConnectException or ProtocolException or UnauthorizedAccessException)
        { R(TransferState.Active, "interrupted: " + e.GetType().Name); }
        finally { _dataGate.Release(); }
    }

    private static string UniquePath(string p)
    {
        if (!File.Exists(p)) return p;
        var dir = Path.GetDirectoryName(p)!; var name = Path.GetFileNameWithoutExtension(p); var ext = Path.GetExtension(p);
        for (int i = 1; ; i++) { var c = Path.Combine(dir, $"{name} ({i}){ext}"); if (!File.Exists(c)) return c; }
    }
}
