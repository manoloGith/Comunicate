using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MobileBridge.Core;

public enum ConnectStage { Tcp, Tls, Pin, Hello, Ready }

public sealed class ConnectException(ConnectStage stage, string message, Exception? inner = null) : Exception($"[{stage}] {message}", inner)
{
    public ConnectStage Stage { get; } = stage;
    /// <summary>Fallos de seguridad: no se debe reintentar automáticamente.</summary>
    public bool IsSecurityFailure => Stage == ConnectStage.Pin;
}

public sealed record ConnectOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = Protocol.DefaultTcpPort;
    public required ClientIdentity Identity { get; init; }
    /// <summary>Huella esperada del servidor; null solo para emparejar un dispositivo nuevo.</summary>
    public string? ExpectedFingerprint { get; init; }
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public string ClientName { get; init; } = Environment.MachineName;
    public string Platform { get; init; } = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other";
    public int? HeartbeatSec { get; init; }
    public IReadOnlyCollection<string> Grants { get; init; } = Array.Empty<string>();
    /// <summary>
    /// Transporte alternativo (Bluetooth): abre un flujo de bytes crudo hacia el móvil. Sobre él se hace el mismo
    /// TLS 1.3 con autenticación mutua y pin de huella que por TCP. Null = TCP a <see cref="Host"/>:<see cref="Port"/>.
    /// </summary>
    public Func<CancellationToken, Task<Stream>>? RawConnect { get; init; }
    /// <summary>"wifi" o "bluetooth" (informativo).</summary>
    public string Transport { get; init; } = Transports.Wifi;
}

public static class Transports { public const string Wifi = "wifi", Bluetooth = "bluetooth"; }

public sealed record ConnectTimings(double TcpMs, double TlsMs, double HelloMs) { public double TotalMs => TcpMs + TlsMs + HelloMs; }

public static class BridgeClient
{
    public static async Task<BridgeSession> ConnectAsync(ConnectOptions o, CancellationToken ct = default)
    {
        var (tcp, ssl, fp, tcpMs, tlsMs) = await OpenTlsAsync(o, ct).ConfigureAwait(false);
        var sw = Stopwatch.StartNew();
        var session = new BridgeSession(tcp, ssl, fp) { Host = o.Host, Transport = o.Transport };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(o.HandshakeTimeout);
            await Framing.WriteAsync(ssl, new Message { Type = MsgType.Hello, Id = session.NextId(), Body = Protocol.Body(new HelloBody(
                Trunc(o.ClientName, 64), o.Platform, Protocol.Version, Protocol.Version, "control", o.HeartbeatSec, o.Grants.ToList())) }, cts.Token).ConfigureAwait(false);
            var ack = await Framing.ReadAsync(ssl, cts.Token).ConfigureAwait(false) ?? throw new IOException("closed before hello_ack");
            if (ack.Type != MsgType.HelloAck) throw new ConnectException(ConnectStage.Hello, $"server answered {ack.Type}:{ack.Str("code")}");
            session.Ack = ack.BodyAs<HelloAckBody>();
            session.Timings = new ConnectTimings(tcpMs, tlsMs, sw.Elapsed.TotalMilliseconds);
            session.Start();
            return session;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ProtocolException && !ct.IsCancellationRequested)
        { session.Dispose(); throw new ConnectException(ConnectStage.Hello, e.Message, e); }
        catch { session.Dispose(); throw; }
    }

    /// <summary>Abre un canal de datos para una transferencia y devuelve el flujo TLS tras el hello.</summary>
    public static async Task<Stream> OpenDataChannelAsync(ConnectOptions o, DataChannelRequest req, CancellationToken ct = default)
    {
        if (o.ExpectedFingerprint is null) throw new ArgumentException("data channel requires a pinned server");
        var (tcp, ssl, _, _, _) = await OpenTlsAsync(o, ct).ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(o.HandshakeTimeout);
            await Framing.WriteAsync(ssl, new Message { Type = MsgType.Hello, Id = 1, Body = Protocol.Body(new HelloBody(
                Trunc(o.ClientName, 64), o.Platform, Protocol.Version, Protocol.Version, "data", null, null, req)) }, cts.Token).ConfigureAwait(false);
            var ack = await Framing.ReadAsync(ssl, cts.Token).ConfigureAwait(false) ?? throw new IOException("closed");
            if (ack.Type != MsgType.HelloAck) throw new ProtocolException(ack.Str("code") ?? ErrorCode.BadMessage, "data channel refused");
            return new OwningStream(ssl, tcp);
        }
        catch { ssl.Dispose(); tcp.Dispose(); throw; }
    }

    private static async Task<(IDisposable, SslStream, string, double, double)> OpenTlsAsync(ConnectOptions o, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        IDisposable owner;
        Stream rawStream;
        if (o.RawConnect is { } raw)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(o.ConnectTimeout);
            try { rawStream = await raw(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ConnectException(ConnectStage.Tcp, "timeout"); }
            catch (Exception e) when (e is IOException or SocketException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            { throw new ConnectException(ConnectStage.Tcp, e.Message, e); }
            owner = rawStream;
        }
        else
        {
            var tcpc = new TcpClient { NoDelay = true };
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(o.ConnectTimeout);
                try { await tcpc.ConnectAsync(o.Host, o.Port, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { tcpc.Dispose(); throw new ConnectException(ConnectStage.Tcp, "timeout"); }
                catch (SocketException e) { tcpc.Dispose(); throw new ConnectException(ConnectStage.Tcp, e.SocketErrorCode.ToString(), e); }
            }
            owner = tcpc; rawStream = tcpc.GetStream();
        }
        var tcp = owner;
        try
        {
            double tcpMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
            string? seenFp = null; bool pinMismatch = false, badKey = false;
            var ssl = new SslStream(rawStream, false);
            var auth = new SslClientAuthenticationOptions
            {
                TargetHost = "mobilebridge",
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ClientCertificates = new X509CertificateCollection { o.Identity.Certificate },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => o.Identity.Certificate,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    using var c2 = new X509Certificate2(cert);
                    if (!KeyPolicy.Acceptable(c2)) { badKey = true; return false; }
                    seenFp = Fingerprint.Of(c2);
                    if (o.ExpectedFingerprint is null) return true;
                    pinMismatch = !Fingerprint.FixedTimeEquals(seenFp, Fingerprint.Normalize(o.ExpectedFingerprint));
                    return !pinMismatch;
                },
            };
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(o.HandshakeTimeout);
                try { await ssl.AuthenticateAsClientAsync(auth, cts.Token).ConfigureAwait(false); }
                catch (Exception e) when (e is AuthenticationException or IOException or OperationCanceledException or PlatformNotSupportedException)
                {
                    ssl.Dispose();
                    if (pinMismatch) throw new ConnectException(ConnectStage.Pin, $"fingerprint mismatch (got {seenFp})", e);
                    throw new ConnectException(ConnectStage.Tls, badKey ? "unacceptable server key" : e.Message, e);
                }
            }
            if (ssl.SslProtocol != SslProtocols.Tls13) { ssl.Dispose(); throw new ConnectException(ConnectStage.Tls, $"negotiated {ssl.SslProtocol}, TLS 1.3 required"); }
            return (tcp, ssl, seenFp!, tcpMs, sw.Elapsed.TotalMilliseconds);
        }
        catch { tcp.Dispose(); throw; }
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];
}

/// <summary>Flujo que libera también el TcpClient.</summary>
internal sealed class OwningStream(Stream inner, IDisposable owner) : Stream
{
    public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override int Read(byte[] b, int o, int c) => inner.Read(b, o, c);
    public override ValueTask<int> ReadAsync(Memory<byte> m, CancellationToken ct = default) => inner.ReadAsync(m, ct);
    public override void Write(byte[] b, int o, int c) => inner.Write(b, o, c);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> m, CancellationToken ct = default) => inner.WriteAsync(m, ct);
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    protected override void Dispose(bool d) { if (d) { inner.Dispose(); owner.Dispose(); } base.Dispose(d); }
}

/// <summary>
/// Sesión de control establecida: bucle de lectura en segundo plano, peticiones con
/// correlación por <c>re</c> y mensajes no solicitados entregados a <see cref="OnMessage"/>.
/// </summary>
public sealed class BridgeSession : IDisposable
{
    private readonly IDisposable _tcp;
    private readonly SslStream _ssl;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<Message>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private long _id, _lastIn;
    private int _closed;

    internal BridgeSession(IDisposable tcp, SslStream ssl, string fp) { _tcp = tcp; _ssl = ssl; ServerFingerprint = fp; }

    public string ServerFingerprint { get; }
    /// <summary>Dirección (IP) o «Bluetooth».</summary>
    public string Host { get; internal init; } = "";
    public string Transport { get; internal init; } = Transports.Wifi;
    public HelloAckBody Ack { get; internal set; } = null!;
    public ConnectTimings Timings { get; internal set; } = null!;
    public string TlsCipher => _ssl.NegotiatedCipherSuite.ToString();
    public SslProtocols TlsProtocol => _ssl.SslProtocol;
    public HashSet<string> PeerGrants { get; private set; } = new();
    public bool IsOpen => _closed == 0;
    public Task<string> Completion => _done.Task;
    private readonly TaskCompletionSource<string> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Mensajes no solicitados del servidor. Se invoca en el hilo de lectura.</summary>
    public Func<Message, Task>? OnMessage { get; set; }

    internal long NextId() => Interlocked.Increment(ref _id);

    internal void Start()
    {
        PeerGrants = (Ack.Grants ?? new()).ToHashSet();
        _ = Task.Run(ReadLoop);
    }

    private async Task ReadLoop()
    {
        string reason = "eof";
        try
        {
            while (true)
            {
                var m = await Framing.ReadAsync(_ssl, _cts.Token).ConfigureAwait(false);
                if (m is null) break;
                if (m.Id <= _lastIn) { reason = "bad_sequence"; break; }
                _lastIn = m.Id;
                if (m.Re is long re && _pending.TryRemove(re, out var tcs)) { tcs.TrySetResult(m); continue; }
                if (m.Type == MsgType.Bye) { reason = "bye:" + (m.Str("reason") ?? ""); break; }
                if (m.Type == MsgType.Ping) { await SendAsync(MsgType.Pong, m.Body, m.Id).ConfigureAwait(false); continue; }
                if (m.Type == MsgType.Perms) { PeerGrants = m.BodyAs<PermsBody>().Grants.ToHashSet(); }
                if (m.Type == MsgType.Revoked) { reason = "revoked"; }
                if (OnMessage is { } h)
                {
                    try { await h(m).ConfigureAwait(false); }
                    catch (ProtocolException e) { await SendErrorAsync(m, e.Code, e.Message).ConfigureAwait(false); }
                    catch (Exception) { await SendErrorAsync(m, ErrorCode.Internal, null).ConfigureAwait(false); }
                }
            }
        }
        catch (OperationCanceledException) { reason = "closed"; }
        catch (Exception e) when (e is IOException or ProtocolException or ObjectDisposedException or AuthenticationException) { reason = e.GetType().Name; }
        Close(reason);
    }

    public async Task<long> SendAsync(string type, JsonObject? body = null, long? re = null, CancellationToken ct = default)
    {
        // El id se asigna dentro del cerrojo de escritura para que salgan estrictamente en orden.
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = NextId();
            await Framing.WriteAsync(_ssl, new Message { Type = type, Id = id, Re = re, Body = body ?? new JsonObject() }, ct).ConfigureAwait(false);
            return id;
        }
        finally { _writeLock.Release(); }
    }

    public Task SendErrorAsync(Message to, string code, string? message) =>
        SafeSend(MsgType.Error, Protocol.Body(new ErrorBody(code, message?.Length > 256 ? message[..256] : message)), to.Id);

    private async Task SafeSend(string type, JsonObject body, long? re) { try { await SendAsync(type, body, re).ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { } }

    /// <summary>Envía y espera la respuesta (mensaje con re = id) o un error.</summary>
    public async Task<Message> RequestAsync(string type, JsonObject? body = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Interlocked.Read(ref _id) + 1;
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            id = NextId();
            _pending[id] = tcs;
            await Framing.WriteAsync(_ssl, new Message { Type = type, Id = id, Body = body ?? new JsonObject() }, ct).ConfigureAwait(false);
        }
        catch { _pending.TryRemove(id, out _); throw; }
        finally { _writeLock.Release(); }
        using var reg = ct.Register(() => tcs.TrySetCanceled());
        var winner = await Task.WhenAny(tcs.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(15), ct), _done.Task).ConfigureAwait(false);
        _pending.TryRemove(id, out _);
        if (winner == tcs.Task) return await tcs.Task.ConfigureAwait(false);
        if (winner == _done.Task) throw new IOException("session closed: " + _done.Task.Result);
        throw new TimeoutException($"no reply to {type}");
    }

    public async Task<double> PingAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var r = await RequestAsync(MsgType.Ping, Protocol.Body(new PingBody(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())), TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        if (r.Type != MsgType.Pong) throw new ProtocolException(r.Str("code") ?? ErrorCode.BadMessage, $"expected pong, got {r.Type}");
        return sw.Elapsed.TotalMilliseconds;
    }

    public async Task<string> EchoAsync(string text, CancellationToken ct = default)
    {
        var r = await RequestAsync("echo", new JsonObject { ["text"] = text }, ct: ct).ConfigureAwait(false);
        if (r.Type != "echo_reply") throw new ProtocolException(r.Str("code") ?? ErrorCode.BadMessage, $"expected echo_reply, got {r.Type}");
        return r.Str("text")!;
    }

    /// <summary>
    /// Emparejamiento por comparación numérica con compromiso. <paramref name="confirm"/> recibe el
    /// código de 6 dígitos y devuelve si el usuario lo acepta. Devuelve el resultado del servidor.
    /// </summary>
    public async Task<PairResultBody> PairAsync(string localFingerprint, Func<string, Task<bool>> confirm, CancellationToken ct = default)
    {
        var nc = Sas.Nonce();
        var ch = await RequestAsync(MsgType.PairRequest, Protocol.Body(new PairRequestBody(Sas.Commit(nc))), TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        if (ch.Type == MsgType.Error) return new PairResultBody(false, ch.Str("code"));
        var ns = Convert.FromHexString(ch.BodyAs<PairChallengeBody>().Nonce);
        var code = Sas.Code(ServerFingerprint, localFingerprint, nc, ns);
        // El servidor responde a la revelación solo si rechaza; si acepta, responde al confirm.
        var resultTcs = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prev = OnMessage;
        OnMessage = m => { if (m.Type is MsgType.PairResult or MsgType.Error) resultTcs.TrySetResult(m); return prev?.Invoke(m) ?? Task.CompletedTask; };
        try
        {
            var revealId = await SendAsync(MsgType.PairReveal, Protocol.Body(new PairRevealBody(Fingerprint.Hex(nc))), ct: ct).ConfigureAwait(false);
            _pending[revealId] = resultTcs;
            var userTask = confirm(code);
            var first = await Task.WhenAny(userTask, resultTcs.Task).ConfigureAwait(false);
            if (first == resultTcs.Task) return (await resultTcs.Task.ConfigureAwait(false)).BodyAs<PairResultBody>(); // rechazado por el móvil o error
            bool accept = await userTask.ConfigureAwait(false);
            var r = await RequestAsync(MsgType.PairConfirm, Protocol.Body(new PairConfirmBody(accept)), TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
            if (r.Type == MsgType.Error) return new PairResultBody(false, r.Str("code"));
            var res = r.BodyAs<PairResultBody>();
            if (res.Ok) PeerGrants = (res.Grants ?? new()).ToHashSet();
            return res;
        }
        finally { OnMessage = prev; foreach (var k in _pending.Where(kv => kv.Value == resultTcs).Select(kv => kv.Key).ToList()) _pending.TryRemove(k, out _); }
    }

    public async Task ByeAsync(string reason = "client")
    {
        try { await SendAsync(MsgType.Bye, new JsonObject { ["reason"] = reason }).ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { }
        Dispose();
    }

    private void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _cts.Cancel();
        _ssl.Dispose(); _tcp.Dispose();
        foreach (var p in _pending.Values) p.TrySetException(new IOException("session closed: " + reason));
        _done.TrySetResult(reason);
    }

    public void Dispose() => Close("disposed");
}
