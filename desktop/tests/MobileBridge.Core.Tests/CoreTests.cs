using System.Buffers.Binary;
using System.Net;
using System.Text;
using MobileBridge.Core;
using MobileBridge.Core.Features;
using Xunit;

namespace MobileBridge.Core.Tests;

public class ProtocolTests
{
    private static async Task<Message?> RoundTrip(Message m)
    {
        var ms = new MemoryStream(); await Framing.WriteAsync(ms, m); ms.Position = 0; return await Framing.ReadAsync(ms);
    }

    [Fact] public async Task RoundTripKeepsBody() =>
        Assert.Equal(42L, (long)(await RoundTrip(new Message { Type = "ping", Id = 1, Body = Protocol.Body(new PingBody(42)) }))!.Body["ts"]!);

    [Fact] public void CanonicalEncodingMatchesKotlin() =>
        Assert.Equal("""{"v":1,"type":"ping","id":1,"body":{"ts":5}}""", Encoding.UTF8.GetString(new Message { Type = "ping", Id = 1, Body = Protocol.Body(new PingBody(5)) }.Encode()));

    [Fact] public async Task CleanEof() => Assert.Null(await Framing.ReadAsync(new MemoryStream()));

    [Fact] public async Task Oversized()
    {
        var hdr = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(hdr, Protocol.MaxFrameBytes + 1);
        Assert.Equal(ErrorCode.BadFrame, (await Assert.ThrowsAsync<ProtocolException>(() => Framing.ReadAsync(new MemoryStream(hdr)))).Code);
    }

    [Theory]
    [InlineData("""{"v":0,"type":"ping","id":1}""", ErrorCode.UnsupportedVersion)]
    [InlineData("""{"v":1,"type":"Ping!","id":1}""", ErrorCode.BadMessage)]
    [InlineData("""{"v":1,"type":"ping","id":0}""", ErrorCode.BadMessage)]
    [InlineData("""nope""", ErrorCode.BadMessage)]
    public void Invalid(string json, string code) => Assert.Equal(code, Assert.Throws<ProtocolException>(() => Message.Decode(Encoding.UTF8.GetBytes(json))).Code);

    [Fact] public void ExamplesAreValid()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "protocol", "examples"))) dir = dir.Parent;
        foreach (var f in Directory.GetFiles(Path.Combine(dir!.FullName, "protocol", "examples"), "*.json").Where(f => !Path.GetFileName(f).StartsWith("discovery")))
            Message.Decode(File.ReadAllBytes(f));
    }

    /// <summary>Vector de prueba compartido con Kotlin (FramingTest.sasCrossLanguageVector).</summary>
    [Fact] public void SasCrossLanguageVector()
    {
        var code = Sas.Code(string.Concat(Enumerable.Repeat("aa", 32)), string.Concat(Enumerable.Repeat("bb", 32)), Enumerable.Repeat((byte)1, 32).ToArray(), Enumerable.Repeat((byte)2, 32).ToArray());
        Assert.Equal(SasVector.Expected, code);
        Assert.Equal(64, Sas.Commit(new byte[32]).Length);
    }

    [Fact] public void PathSafetyRules()
    {
        Assert.Equal("a/b.txt", PathSafety.Sanitize("a/b.txt"));
        foreach (var bad in new[] { "../x", "/etc/passwd", "a//b", "C:\\x", "a/./b", "con:x", "a/b.", "" }) Assert.Null(PathSafety.Sanitize(bad));
    }
}

public static class SasVector { public const string Expected = "666549"; }

public class FeatureTests
{
    [Fact] public void ClipboardLoopPrevention()
    {
        var c = new ClipboardSync();
        Assert.Equal("x", c.OnRemote(new ClipBody("x", ClipboardSync.Hash("x"))));
        Assert.Null(c.OnLocal("x"));               // el eco del valor recibido no se reenvía
        Assert.NotNull(c.OnLocal("y"));
        Assert.Null(c.OnLocal("y"));               // duplicado
        Assert.Null(c.OnRemote(new ClipBody("y", ClipboardSync.Hash("y")))); // vuelve lo que enviamos
    }

    [Fact] public void ReconnectPolicyBacksOffThenWaitsForNetwork()
    {
        var p = new ReconnectPolicy { Initial = TimeSpan.FromSeconds(1), Max = TimeSpan.FromSeconds(8), AttemptsBeforeIdle = 5 };
        var delays = Enumerable.Range(0, 5).Select(_ => p.Failure()).ToList();
        Assert.All(delays, d => Assert.False(d.WaitForNetwork));
        Assert.True(delays[4].Delay <= TimeSpan.FromSeconds(8 * 1.2));
        Assert.True(delays[1].Delay > delays[0].Delay * 1.2);
        Assert.True(p.Failure().WaitForNetwork);
        p.Success();
        Assert.False(p.Failure().WaitForNetwork);
    }

    [Fact] public void SharedFoldersDoNotEscape()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var cfg = Path.Combine(root, "cfg.json");
        Directory.CreateDirectory(Path.Combine(root, "share", "sub"));
        File.WriteAllText(Path.Combine(root, "share", "sub", "f.txt"), "x");
        File.WriteAllText(Path.Combine(root, "secret.txt"), "s");
        var sf = new SharedFolders(cfg);
        sf.Save(new() { new SharedFolder("s", "Share", Path.Combine(root, "share")) });
        Assert.NotNull(sf.Resolve("s", "sub/f.txt"));
        Assert.Null(sf.Resolve("s", "../secret.txt"));
        Assert.Null(sf.Resolve("nope", ""));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(root, "share", "link"), Path.Combine(root, "secret.txt"));
            Assert.Null(sf.Resolve("s", "link"));
            Assert.DoesNotContain(sf.List("s", "")!.Entries, e => e.Name == "link");
        }
        Assert.Contains(sf.List("s", "")!.Entries, e => e.Name == "sub" && e.Dir);
        Directory.Delete(root, true);
    }

    [Fact] public async Task CommandsOnlyFromAllowlist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cmd-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """[{"id":"a","name":"A","exec":"definitely-not-a-binary-xyz","confirm":true}]""");
        var r = new CommandRunner(path);
        Assert.Equal("not_allowed", (await r.RunAsync("rm -rf /", _ => Task.FromResult(true))).Error);
        Assert.Equal("declined", (await r.RunAsync("a", _ => Task.FromResult(false))).Error);
        Assert.Equal("start_failed", (await r.RunAsync("a", _ => Task.FromResult(true))).Error);
        File.Delete(path);
    }

    [Fact] public void RegistryPersists()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reg-{Guid.NewGuid():N}.json");
        var r = new DeviceRegistry(path);
        r.Put(new PairedDevice { Fingerprint = "ab12cd34", Name = "Móvil" });
        var r2 = new DeviceRegistry(path);
        Assert.Equal("Móvil", r2.Find("ab12")!.Name);
        Assert.Equal("ab12cd34", r2.Find("móvil")!.Fingerprint);
        Assert.DoesNotContain(Perm.Input, r2.Get("ab12cd34")!.Grants);
        Assert.True(r2.Remove("ab12cd34"));
        File.Delete(path);
    }

    [Fact] public void EphemeralIdentityHasStableFingerprint()
    {
        var id = ClientIdentity.Ephemeral();
        Assert.Equal(64, id.Fingerprint.Length);
        Assert.True(id.Certificate.HasPrivateKey);
        Assert.True(KeyPolicy.Acceptable(id.Certificate));
    }
}

public class DiscoveryTests
{
    [Theory]
    [InlineData("192.168.43.25", 24, "192.168.43.255")]
    [InlineData("10.0.0.5", 8, "10.255.255.255")]
    [InlineData("172.20.10.2", 28, "172.20.10.15")]
    public void BroadcastAddress(string ip, int prefix, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), NetworkInfo.Broadcast(IPAddress.Parse(ip), prefix));

    [Fact] public void UdpReplyRejectsOtherServicesAndBadPorts()
    {
        Assert.Null(UdpBroadcastDiscovery.ParseReply("""{"svc":"other","port":1}"""u8.ToArray(), IPAddress.Loopback, 0));
        Assert.Null(UdpBroadcastDiscovery.ParseReply("""{"svc":"mobilebridge","port":70000}"""u8.ToArray(), IPAddress.Loopback, 0));
        Assert.Null(UdpBroadcastDiscovery.ParseReply("garbage"u8.ToArray(), IPAddress.Loopback, 0));
    }

    [Fact] public void MdnsQueryFormat()
    {
        var q = MdnsDiscovery.BuildQuery(Protocol.DnsSdService);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(q.AsSpan(4)));
        Assert.Equal("_mobilebridge._tcp.local", MdnsDiscovery.ReadName(q, 12, out var next));
        Assert.Equal(12, BinaryPrimitives.ReadUInt16BigEndian(q.AsSpan(next)));
        Assert.Equal(0x8001, BinaryPrimitives.ReadUInt16BigEndian(q.AsSpan(next + 2)));
    }

    [Fact] public void MdnsResponseParsedWithCompression()
    {
        var b = new DnsBuilder();
        b.Header(answers: 1, additional: 3);
        int svcOff = b.Name("_mobilebridge._tcp.local");
        b.RrHeader(12, () => b.LabelThenPointer("Pixel-test", svcOff));          // PTR → instancia (comprimida)
        int instOff = b.LastRdataOffset;
        b.NamePointer(instOff); b.RrHeader(33, () => { b.U16(0); b.U16(0); b.U16(47100); b.Name("android-host.local"); }); // SRV
        int hostOff = b.LastRdataOffset + 6;
        b.NamePointer(instOff); b.RrHeader(16, () => { b.Txt("v=0"); b.Txt("fp=0123456789abcdef"); });
        b.NamePointer(hostOff); b.RrHeader(1, () => b.Raw(new byte[] { 192, 168, 43, 1 }));
        var c = Assert.Single(MdnsDiscovery.ParseResponse(b.ToArray(), IPAddress.Loopback, Protocol.DnsSdService, 1));
        Assert.Equal(IPAddress.Parse("192.168.43.1"), c.Address);
        Assert.Equal(47100, c.Port);
        Assert.Equal("0123456789abcdef", c.ShortFingerprint);
        Assert.Equal("Pixel-test", c.Name);
    }

    [Fact] public void MdnsCompressionLoopDoesNotHang()
    {
        var m = new byte[] { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 12 };
        Assert.Empty(MdnsDiscovery.ParseResponse(m, IPAddress.Loopback, Protocol.DnsSdService, 0));
    }

    [Fact] public void MdnsTruncatedPacketIgnored() =>
        Assert.Empty(MdnsDiscovery.ParseResponse(new byte[] { 0, 0, 0x84, 0, 0, 0, 0, 5, 0, 0, 0, 0, 3 }, IPAddress.Loopback, Protocol.DnsSdService, 0));

    /// <summary>Constructor mínimo de paquetes DNS para pruebas.</summary>
    private sealed class DnsBuilder
    {
        private readonly List<byte> _b = new();
        public int LastRdataOffset { get; private set; }
        public void Header(int answers, int additional)
        { U16(0); U16(0x8400); U16(0); U16(answers); U16(0); U16(additional); }
        public void U16(int v) { _b.Add((byte)(v >> 8)); _b.Add((byte)v); }
        public void Raw(byte[] x) => _b.AddRange(x);
        public int Name(string n)
        {
            int off = _b.Count;
            foreach (var l in n.Split('.')) { _b.Add((byte)l.Length); _b.AddRange(Encoding.ASCII.GetBytes(l)); }
            _b.Add(0); return off;
        }
        public void NamePointer(int off) { _b.Add((byte)(0xC0 | off >> 8)); _b.Add((byte)off); }
        public void LabelThenPointer(string label, int off) { _b.Add((byte)label.Length); _b.AddRange(Encoding.ASCII.GetBytes(label)); NamePointer(off); }
        public void Txt(string s) { _b.Add((byte)s.Length); _b.AddRange(Encoding.ASCII.GetBytes(s)); }
        public void RrHeader(int type, Action rdata)
        {
            U16(type); U16(0x8001); U16(0); U16(120);
            int lenPos = _b.Count; U16(0);
            LastRdataOffset = _b.Count;
            rdata();
            int len = _b.Count - LastRdataOffset;
            _b[lenPos] = (byte)(len >> 8); _b[lenPos + 1] = (byte)len;
        }
        public byte[] ToArray() => _b.ToArray();
    }
}


public class NotificationHistoryTests
{
    private static string Tmp() => Path.Combine(Path.GetTempPath(), $"hist-{Guid.NewGuid():N}.json");
    private static readonly LocalVault Vault = LocalVault.WithKey(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());

    [Fact] public void HistoryIsEncryptedAtRestAndTamperEvident()
    {
        var path = Tmp();
        var h = new NotificationHistory(path, Vault);
        h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Ana", "secreto-12345", 1, Messages: new() { new("secreto-12345", 1, "Ana") }));
        var raw = File.ReadAllBytes(path);
        Assert.DoesNotContain("secreto", System.Text.Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("Ana", System.Text.Encoding.UTF8.GetString(raw));
        Assert.Single(new NotificationHistory(path, Vault).Entries("com.whatsapp"));
        // Otra clave: no se puede leer.
        var other = new NotificationHistory(path, LocalVault.WithKey(new byte[32]));
        Assert.Empty(other.Apps()); Assert.NotNull(other.LoadError);
        // Un byte alterado: se detecta (GCM) y no se carga nada.
        raw[^1] ^= 1; File.WriteAllBytes(path, raw);
        Assert.Empty(new NotificationHistory(path, Vault).Apps());
    }

    [Fact] public void VaultOpensWithOsProtection()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var v = LocalVault.Open(dir);
        Assert.Equal("hola", System.Text.Encoding.UTF8.GetString(v.Decrypt(v.Encrypt("hola"u8.ToArray()))));
        var v2 = LocalVault.Open(dir); // misma clave al reabrir
        Assert.Equal("hola", System.Text.Encoding.UTF8.GetString(v2.Decrypt(v.Encrypt("hola"u8.ToArray()))));
        Assert.Contains(v.Protection, new[] { "dpapi", "keyring", "file-0600" });
    }

    [Fact] public void MessagingStyleGroupsByConversationAndDeduplicates()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        var m1 = new NotifMessage("Hola", 1000, "Ana");
        var n1 = new NotifPosted("k1", "com.whatsapp", "WhatsApp", "Ana", "Hola", 1000, Messages: new() { m1 });
        Assert.Single(h.Add("pc", n1));
        // WhatsApp vuelve a publicar la notificación con el mensaje anterior + uno nuevo.
        var n2 = n1 with { Text = "¿Vienes?", Time = 2000, Messages = new() { m1, new NotifMessage("¿Vienes?", 2000, "Ana") } };
        var added = h.Add("pc", n2);
        Assert.Single(added);
        Assert.Equal("¿Vienes?", added[0].Text);
        var conv = Assert.Single(h.Conversations("com.whatsapp"));
        Assert.Equal("Ana", conv.Name); Assert.Equal(2, conv.Count);
    }

    [Fact] public void RepostWithNewTimestampIsNotDuplicated()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Ana", "Hola", 1000));
        Assert.Empty(h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Ana", "Hola", 5000)));
        Assert.Single(h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Ana", "Hola", 5000 + 700_000))); // mismo texto mucho después: nuevo
    }

    [Fact] public void ReplyFromPcStaysInSameConversationWithoutDuplicates()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("k1", "com.whatsapp", "WhatsApp", "Ana", "Hola", 1000, ConversationId: "chat-ana", Messages: new() { new("Hola", 1000, "Ana") }));
        h.AddOwnReply("pc", "com.whatsapp", "WhatsApp", "Ana", "¡Hola Ana!");
        // Tras responder, WhatsApp re-publica con otro título y el mensaje propio (remitente nulo).
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        h.Add("pc", new NotifPosted("k2", "com.whatsapp", "WhatsApp", "Tú", "¡Hola Ana!", now, ConversationId: "chat-ana",
            Messages: new() { new("Hola", 1000, "Ana"), new("¡Hola Ana!", now, null) }));
        var conv = Assert.Single(h.Conversations("com.whatsapp"));
        Assert.Equal("Ana", conv.Name);
        Assert.Equal(new[] { "Ana", NotificationHistory.Me }, h.Entries("com.whatsapp", "Ana").Select(e => e.Sender));
    }

    [Fact] public void ImagesAttachToNearestMessageOrCreatePhotoEntry()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Ana", "Mira esto", 1000, ConversationId: "c", Messages: new() { new("Mira esto", 1000, "Ana") }));
        Assert.Equal("img1", h.AttachImage("pc", "com.whatsapp", "k", 1200, "img1").Image);
        Assert.Equal("img1", Assert.Single(h.Entries("com.whatsapp", "Ana")).Image);
        var photo = h.AttachImage("pc", "com.whatsapp", "k", 90_000, "img2");
        Assert.Equal("📷 Foto", photo.Text); Assert.Equal("Ana", photo.Conversation);
        Assert.Equal(new HashSet<string> { "img1", "img2" }, h.ReferencedImages());
    }

    [Fact] public void MarkReadActionDetection()
    {
        Assert.True(new NotifAction("1", "Marcar como leído").IsMarkRead);
        Assert.True(new NotifAction("1", "Mark as read").IsMarkRead);
        Assert.True(new NotifAction("1", "Leer", Semantic: 2).IsMarkRead);
        Assert.False(new NotifAction("0", "Responder", true).IsMarkRead);
        Assert.False(new NotifAction("1", "Silenciar", Semantic: 6).IsMarkRead);
    }

    [Fact] public void ReadOnPhoneRemovesExceptPinned()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("kA", "com.whatsapp", "WhatsApp", "Ana", "Hola", 1000, ConversationId: "ana", Messages: new() { new("Hola", 1000, "Ana") }));
        h.Add("pc", new NotifPosted("kL", "com.whatsapp", "WhatsApp", "Luis", "Ey", 2000, ConversationId: "luis", Messages: new() { new("Ey", 2000, "Luis") }));
        h.SetPinned("com.whatsapp", "WhatsApp", "Luis", true);
        Assert.Equal(1, h.RemoveByKey("kA"));                       // leída en el móvil: desaparece
        Assert.Equal(0, h.RemoveByKey("kL"));                       // fijada: se queda, marcada como leída
        var c = Assert.Single(h.Conversations("com.whatsapp"));
        Assert.Equal("Luis", c.Name); Assert.Equal(1, c.Count); Assert.Equal(0, c.Unread);
    }

    [Fact] public void ConfigFilesAreEncryptedAndPlaintextIsMigrated()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mb-enc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var plain = Path.Combine(dir, "devices.json");
        File.WriteAllText(plain, "[{\"fingerprint\":\"" + new string('a', 64) + "\",\"name\":\"Movil secreto\"}]");
        var enc = Path.Combine(dir, "devices.mbe");
        var r = new DeviceRegistry(enc, Vault, plain);
        Assert.Equal("Movil secreto", Assert.Single(r.All()).Name);
        Assert.False(File.Exists(plain));                                            // el original en claro se borra
        Assert.DoesNotContain("Movil", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(enc)));
        Assert.Equal("Movil secreto", new DeviceRegistry(enc, Vault, plain).All()[0].Name);
        // Comandos: se crean cifrados y el editor valida
        var cr = new CommandRunner(Path.Combine(dir, "commands.mbe"), Vault, Path.Combine(dir, "commands.json"));
        Assert.NotEmpty(cr.Load());
        Assert.DoesNotContain("Exec", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "commands.mbe"))), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(cr.SaveRaw("{no es json"));
        Assert.Null(cr.SaveRaw("[{\"id\":\"x\",\"name\":\"X\",\"exec\":\"true\"}]"));
        Assert.Equal("x", Assert.Single(cr.Load()).Id);
        Assert.Empty(new DeviceRegistry(enc, LocalVault.WithKey(new byte[32])).All());   // otra clave: no se lee ni rompe
        Assert.True(File.Exists(enc + ".ilegible"));
    }

    [Fact] public void PinnedConversationsSurviveClearingAndBlocklistFilters()
    {
        var path = Tmp();
        var h = new NotificationHistory(path, Vault);
        h.Add("pc", new NotifPosted("k1", "com.whatsapp", "WhatsApp", "Ana", "Hola", 1000, new() { new("0", "Responder", true) }, ConversationId: "ana", Messages: new() { new("Hola", 1000, "Ana") }));
        h.Add("pc", new NotifPosted("k2", "com.whatsapp", "WhatsApp", "Luis", "Ey", 2000, ConversationId: "luis", Messages: new() { new("Ey", 2000, "Luis") }));
        h.SetPinned("com.whatsapp", "WhatsApp", "Ana", true);
        Assert.Equal("Ana", h.Conversations("com.whatsapp")[0].Name);          // fijadas primero
        h.ClearApp("com.whatsapp");                                             // icono eliminar de la pestaña
        var c = Assert.Single(h.Conversations("com.whatsapp"));                 // Luis se borra; Ana (fijada) se conserva con su historial
        Assert.True(c.Pinned); Assert.Equal("Ana", c.Name); Assert.Equal(1, c.Count);
        Assert.Contains(h.Apps(), a => a.App == "com.whatsapp");               // la pestaña sigue por la fijada
        Assert.Equal(new ReplyTarget("k1", "0", 1000), h.ReplyFor("com.whatsapp", "Ana")); // se puede escribir desde ahí
        h.ClearConversation("com.whatsapp", "Ana");                             // vaciar la fijada
        c = Assert.Single(h.Conversations("com.whatsapp"));
        Assert.Null(c.Last); Assert.Equal(0, c.Count);
        h.SetPinned("com.whatsapp", "WhatsApp", "Ana", false);
        Assert.Empty(h.Conversations("com.whatsapp"));
        // Lista negra (persistente y reversible)
        h.Block("com.spam", "Spam");
        Assert.Empty(h.Add("pc", new NotifPosted("s", "com.spam", "Spam", "Oferta", "x", 5)));
        Assert.True(new NotificationHistory(path, Vault).IsBlocked("com.spam"));
        h.Unblock("com.spam");
        Assert.Single(h.Add("pc", new NotifPosted("s", "com.spam", "Spam", "Oferta", "x", 6)));
    }

    [Fact] public void GroupChatsUseConversationTitleAndSender()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("k", "org.telegram.messenger", "Telegram", "Familia", "x", 5, Conversation: "Familia", IsGroup: true,
            Messages: new() { new("Hola a todos", 5, "Luis"), new("Hola", 6, "Eva") }));
        var e = h.Entries("org.telegram.messenger", "Familia");
        Assert.Equal(new[] { "Luis", "Eva" }, e.Select(x => x.Sender));
        Assert.True(h.Conversations("org.telegram.messenger")[0].IsGroup);
    }

    [Fact] public void LegacyWhatsAppGroupTitleIsSplit()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        h.Add("pc", new NotifPosted("k", "com.whatsapp", "WhatsApp", "Trabajo: Marta", "Reunión a las 5", 9));
        var e = Assert.Single(h.Entries("com.whatsapp"));
        Assert.Equal("Trabajo", e.Conversation); Assert.Equal("Marta", e.Sender);
    }

    [Fact] public void NormalAppsDeduplicateUpdatesAndLimitPerApp()
    {
        var path = Tmp();
        var h = new NotificationHistory(path, Vault);
        var n = new NotifPosted("key", "com.mail", "Correo", "Asunto", "Texto", 1);
        Assert.Single(h.Add("pc", n));
        Assert.Empty(h.Add("pc", n with { Time = 2 }));        // misma notificación re-publicada
        for (int i = 0; i < 150; i++) h.Add("pc", new NotifPosted($"k{i}", "com.mail", "Correo", $"T{i}", "x", 10 + i));
        Assert.Equal(NotificationHistory.PerAppLimit, h.Entries("com.mail").Count);
        Assert.Equal("T149", h.Entries("com.mail").Last().Title);
        Assert.Equal(100, new NotificationHistory(path, Vault).Entries("com.mail").Count); // persistido
        Assert.False(h.IsMessaging("com.mail"));
    }

    [Fact] public void UnreadAndClearing()
    {
        var h = new NotificationHistory(Tmp(), Vault);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        h.Add("pc", new NotifPosted("a", "com.whatsapp", "WhatsApp", "Ana", "1", now, Messages: new() { new("1", now, "Ana") }));
        h.Add("pc", new NotifPosted("b", "com.whatsapp", "WhatsApp", "Luis", "2", now, Messages: new() { new("2", now, "Luis") }));
        Assert.Equal(2, h.Apps()[0].Unread);
        Assert.True(h.MarkRead("com.whatsapp", "Ana"));       // leer solo la conversación de Ana
        Assert.Equal(1, h.Apps()[0].Unread);
        Assert.Equal(0, h.Conversations("com.whatsapp").First(c => c.Name == "Ana").Unread);
        Assert.False(h.MarkRead("com.whatsapp", "Ana"));      // ya estaba leída
        h.MarkReadByKey("com.whatsapp", "b");                 // Luis leído en el móvil
        Assert.Equal(0, h.Apps()[0].Unread);
        h.ClearConversation("com.whatsapp", "Ana");
        Assert.Single(h.Conversations("com.whatsapp"));
        h.ClearApp("com.whatsapp");
        Assert.Empty(h.Apps());
    }
}
