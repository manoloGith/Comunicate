using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MobileBridge.Core.Features;

/// <summary>Entrada del historial. <see cref="Conversation"/> != null → mensaje de una conversación (chat).</summary>
public sealed record HistoryEntry(string Id, string Device, string App, string AppName, string? Conversation, string? Sender,
    string? Title, string Text, long Time, string? Key, bool IsGroup, string? Image = null);

public sealed record AppSummary(string App, string AppName, int Count, int Unread, long LastTime);
/// <summary>Resumen de conversación. <see cref="Last"/> es null si está fijada y sin mensajes.</summary>
public sealed record ConversationSummary(string Name, int Count, HistoryEntry? Last, bool IsGroup, int Unread = 0, bool Pinned = false);
/// <summary>Última acción «Responder» conocida de una conversación (para escribir aunque ya no haya notificación).</summary>
public sealed record ReplyTarget(string Key, string ActionId, long Time);
public sealed record BlockedApp(string App, string AppName);

/// <summary>
/// Historial local de notificaciones del móvil, por aplicación y (en apps de mensajería) por conversación.
/// Elimina duplicados (las apps de mensajería vuelven a publicar los mensajes anteriores), limita a
/// <see cref="PerAppLimit"/> entradas por aplicación y se guarda en disco.
/// </summary>
public sealed class NotificationHistory
{
    public const int PerAppLimit = 100;
    private readonly string _path;
    private readonly LocalVault _vault;
    private readonly object _lock = new();
    private List<HistoryEntry> _items = new();
    private Dictionary<string, long> _lastRead = new();
    private Dictionary<string, string> _convIds = new();   // id estable del chat → nombre de la conversación
    public const string Me = "Tú";

    /// <summary>Apps de mensajería conocidas: si no usan MessagingStyle, el título de la notificación es el chat.</summary>
    public static readonly HashSet<string> MessagingApps = new()
    {
        "com.whatsapp", "com.whatsapp.w4b", "org.telegram.messenger", "org.telegram.messenger.web", "org.thunderdog.challegram",
        "org.thoughtcrime.securesms", "com.facebook.orca", "com.instagram.android", "com.google.android.apps.messaging",
        "com.samsung.android.messaging", "com.discord", "com.Slack", "com.microsoft.teams", "com.viber.voip", "jp.naver.line.android",
        "com.skype.raider", "com.google.android.apps.dynamite", "ch.threema.app", "im.vector.app",
    };

    private HashSet<string> _pinned = new();                       // app|conversación
    private Dictionary<string, string> _pinnedNames = new();       // app → nombre visible (para apps sin mensajes)
    private Dictionary<string, ReplyTarget> _replies = new();      // app|conversación → última acción de responder
    private Dictionary<string, string> _blocked = new();           // app → nombre (lista negra)

    private sealed record Store(List<HistoryEntry> Items, Dictionary<string, long> LastRead, Dictionary<string, string>? ConvIds = null,
        HashSet<string>? Pinned = null, Dictionary<string, string>? PinnedNames = null, Dictionary<string, ReplyTarget>? Replies = null, Dictionary<string, string>? Blocked = null);

    /// <summary>El historial se guarda cifrado con <paramref name="vault"/> (AES-256-GCM); nunca en claro.</summary>
    public NotificationHistory(string path, LocalVault vault)
    {
        _path = path; _vault = vault;
        try
        {
            var json = vault.ReadFile(path);
            if (json != null && JsonSerializer.Deserialize<Store>(json, Protocol.Json) is { } s) { _items = s.Items; _lastRead = s.LastRead; _convIds = s.ConvIds ?? new(); _pinned = s.Pinned ?? new(); _pinnedNames = s.PinnedNames ?? new(); _replies = s.Replies ?? new(); _blocked = s.Blocked ?? new(); }
        }
        catch (Exception e) when (e is JsonException or System.Security.Cryptography.CryptographicException or IOException)
        {
            // Ilegible (otra cuenta, clave restablecida o archivo alterado): se descarta, nunca se lee en claro.
            LoadError = e.GetType().Name;
        }
    }

    public string? LoadError { get; }

    /// <summary>Añade una notificación y devuelve solo las entradas nuevas (vacío si era un duplicado).</summary>
    public IReadOnlyList<HistoryEntry> Add(string device, NotifPosted n)
    {
        var added = new List<HistoryEntry>();
        lock (_lock) if (_blocked.ContainsKey(n.App)) return added; // lista negra
        bool messaging = n.Messages is { Count: > 0 } || n.Conversation != null || MessagingApps.Contains(n.App);
        lock (_lock)
        {
            var known = _items.Where(e => e.App == n.App).Select(e => e.Id).ToHashSet();
            void Push(string? conv, string? sender, string? title, string text, long time)
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                var id = Hash($"{n.App}|{conv}|{sender}|{time}|{text}");
                if (!known.Add(id)) return;
                // Eco de una respuesta enviada desde el PC (la app la vuelve a publicar como mensaje propio).
                if (sender == Me && _items.Any(e => e.App == n.App && e.Conversation == conv && e.Sender == Me && e.Text == text && Math.Abs(e.Time - time) < 600_000)) return;
                // Re-publicaciones con otra hora (apps sin MessagingStyle): mismo chat, remitente y texto en 10 min → duplicado.
                if (_items.Any(e => e.App == n.App && e.Conversation == conv && e.Sender == sender && e.Text == text && Math.Abs(e.Time - time) < 600_000)) return;
                var e = new HistoryEntry(id, device, n.App, n.AppName, conv, sender, title, text, time, n.Key, n.IsGroup);
                _items.Add(e); added.Add(e);
            }
            if (messaging)
            {
                // El nombre del chat se fija la primera vez por su id estable: si la app cambia el título (p. ej. tras
                // responder), los mensajes siguen en la misma conversación.
                var conv = n.Conversation ?? n.Title ?? n.AppName;
                if (n.ConversationId is { Length: > 0 } cid) { if (_convIds.TryGetValue(n.App + "|" + cid, out var known0)) conv = known0; else _convIds[n.App + "|" + cid] = conv; }
                if (n.Messages is { Count: > 0 })
                    foreach (var m in n.Messages)
                    {
                        // En MessagingStyle, remitente nulo = el propio usuario.
                        var sender = m.Sender == null || (n.SelfName != null && m.Sender == n.SelfName) ? Me : m.Sender;
                        Push(conv, sender, n.Title, m.Text, m.Time > 0 ? m.Time : n.Time);
                    }
                else
                {
                    // Sin MessagingStyle: WhatsApp en grupos usa «Grupo: Remitente» como título.
                    string? sender = n.Title; var c = conv;
                    if (n.Title is { } t && t.Contains(": ") && n.Conversation == null) { c = t[..t.IndexOf(": ", StringComparison.Ordinal)]; sender = t[(t.IndexOf(": ", StringComparison.Ordinal) + 2)..]; }
                    Push(c, sender, n.Title, n.Text ?? "", n.Time);
                }
            }
            else
            {
                // Las apps normales actualizan la misma notificación: duplicado si coinciden clave, título y texto.
                var id = Hash($"{n.App}|{n.Key}|{n.Title}|{n.Text}");
                if (known.Add(id) && !string.IsNullOrWhiteSpace((n.Title ?? "") + (n.Text ?? "")))
                {
                    var e = new HistoryEntry(id, device, n.App, n.AppName, null, null, n.Title, n.Text ?? "", n.Time, n.Key, false);
                    _items.Add(e); added.Add(e);
                }
            }
            // Recordar la acción «Responder» de esta conversación (sirve para escribir más tarde desde el PC).
            if (messaging && n.Actions?.FirstOrDefault(a => a.Reply) is { } reply && added.Count > 0 && added[^1].Conversation is { } rc)
                _replies[n.App + "|" + rc] = new ReplyTarget(n.Key, reply.Id, n.Time);
            if (added.Count > 0) { Trim(n.App); Save(); }
        }
        return added;
    }

    private void Trim(string app)
    {
        var mine = _items.Where(e => e.App == app).OrderBy(e => e.Time).ToList();
        if (mine.Count <= PerAppLimit) return;
        var drop = mine.Take(mine.Count - PerAppLimit).Select(e => e.Id).ToHashSet();
        _items.RemoveAll(e => e.App == app && drop.Contains(e.Id));
    }

    /// <summary>
    /// Asocia una imagen (id del almacén cifrado) al mensaje más cercano en el tiempo de esa notificación.
    /// Si no hay mensaje (p. ej. una foto sin texto), crea una entrada «📷 Foto».
    /// </summary>
    public HistoryEntry AttachImage(string device, string app, string key, long time, string imageId)
    {
        lock (_lock)
        {
            var candidates = _items.Select((e, i) => (e, i)).Where(x => x.e.App == app && x.e.Image == null && Math.Abs(x.e.Time - time) <= 5000
                && (x.e.Key == key || x.e.Conversation != null && _items.Any(o => o.Key == key && o.Conversation == x.e.Conversation))).OrderBy(x => Math.Abs(x.e.Time - time)).ToList();
            HistoryEntry result;
            if (candidates.Count > 0) { var (e, i) = candidates[0]; result = _items[i] = e with { Image = imageId }; }
            else
            {
                var same = _items.LastOrDefault(e => e.Key == key);
                result = new HistoryEntry(Hash($"{app}|img|{imageId}"), device, app, same?.AppName ?? app, same?.Conversation, same?.Sender, same?.Title, "📷 Foto", time, key, same?.IsGroup ?? false, imageId);
                _items.Add(result); Trim(app);
            }
            Save();
            return result;
        }
    }

    /// <summary>Ids de imagen todavía referenciados (para borrar las huérfanas del disco).</summary>
    public HashSet<string> ReferencedImages() { lock (_lock) return _items.Where(e => e.Image != null).Select(e => e.Image!).ToHashSet(); }

    /// <summary>Respuesta enviada desde el PC: se guarda en la conversación como «Tú».</summary>
    public HistoryEntry AddOwnReply(string device, string app, string appName, string conversation, string text)
    {
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var e = new HistoryEntry(Hash($"{app}|{conversation}|{Me}|{now}|{text}"), device, app, appName, conversation, Me, null, text, now, null, false);
            _items.Add(e); Trim(app); Save();
            return e;
        }
    }

    public IReadOnlyList<AppSummary> Apps()
    {
        lock (_lock)
        {
            var list = _items.GroupBy(e => e.App).Select(g =>
            {
                var read = _lastRead.GetValueOrDefault(g.Key);
                // No leídos: por conversación si es una app de mensajería; si no, por app.
                int unread = g.Count(e => e.Sender != Me && e.Time > Math.Max(read, e.Conversation is null ? 0 : _lastRead.GetValueOrDefault(g.Key + "|" + e.Conversation)));
                return new AppSummary(g.Key, g.OrderByDescending(e => e.Time).First().AppName, g.Count(), unread, g.Max(e => e.Time));
            }).ToList();
            // Apps que solo tienen conversaciones fijadas (sin mensajes) siguen apareciendo.
            foreach (var app in _pinned.Select(p => p[..p.IndexOf('|')]).Distinct().Where(a => list.All(x => x.App != a)))
                list.Add(new AppSummary(app, _pinnedNames.GetValueOrDefault(app, app), 0, 0, 0));
            return list.OrderByDescending(a => a.LastTime).ToList();
        }
    }

    public IReadOnlyList<HistoryEntry> Entries(string app, string? conversation = null)
    {
        lock (_lock) return _items.Where(e => e.App == app && (conversation == null || e.Conversation == conversation)).OrderBy(e => e.Time).ToList();
    }

    public bool IsMessaging(string app) { lock (_lock) return _items.Any(e => e.App == app && e.Conversation != null) || _pinned.Any(p => p.StartsWith(app + "|")); }

    /// <summary>Conversaciones de la app: primero las fijadas, luego por fecha. Las fijadas aparecen aunque no tengan mensajes.</summary>
    public IReadOnlyList<ConversationSummary> Conversations(string app)
    {
        lock (_lock)
        {
            var list = _items.Where(e => e.App == app && e.Conversation != null).GroupBy(e => e.Conversation!)
                .Select(g =>
                {
                    var last = g.OrderBy(e => e.Time).Last();
                    var read = Math.Max(_lastRead.GetValueOrDefault(app), _lastRead.GetValueOrDefault(app + "|" + g.Key));
                    return new ConversationSummary(g.Key, g.Count(), last, g.Any(e => e.IsGroup), g.Count(e => e.Time > read && e.Sender != Me), _pinned.Contains(app + "|" + g.Key));
                }).ToList();
            foreach (var p in _pinned.Where(p => p.StartsWith(app + "|")))
            {
                var name = p[(app.Length + 1)..];
                if (list.All(c => c.Name != name)) list.Add(new ConversationSummary(name, 0, null, false, 0, true));
            }
            return list.OrderByDescending(c => c.Pinned).ThenByDescending(c => c.Last?.Time ?? 0).ToList();
        }
    }

    // ---- Fijar conversaciones ----
    public bool IsPinned(string app, string conv) { lock (_lock) return _pinned.Contains(app + "|" + conv); }
    public void SetPinned(string app, string appName, string conv, bool pinned)
    {
        lock (_lock)
        {
            if (pinned) { _pinned.Add(app + "|" + conv); _pinnedNames[app] = appName; } else _pinned.Remove(app + "|" + conv);
            Save();
        }
    }
    public ReplyTarget? ReplyFor(string app, string conv) { lock (_lock) return _replies.GetValueOrDefault(app + "|" + conv); }

    // ---- Lista negra ----
    public IReadOnlyList<BlockedApp> Blocked() { lock (_lock) return _blocked.Select(kv => new BlockedApp(kv.Key, kv.Value)).OrderBy(b => b.AppName).ToList(); }
    public bool IsBlocked(string app) { lock (_lock) return _blocked.ContainsKey(app); }
    public void Block(string app, string appName) { lock (_lock) { _blocked[app] = appName; Save(); } }
    public void Unblock(string app) { lock (_lock) { _blocked.Remove(app); Save(); } }

    /// <summary>Marca como leída una app (o solo una conversación). Devuelve si había algo sin leer.</summary>
    public bool MarkRead(string app, string? conversation = null)
    {
        lock (_lock)
        {
            var key = conversation is null ? app : app + "|" + conversation;
            var before = _lastRead.GetValueOrDefault(key);
            var newest = _items.Where(e => e.App == app && (conversation is null || e.Conversation == conversation)).Select(e => e.Time).DefaultIfEmpty(0).Max();
            if (newest <= before) return false;
            _lastRead[key] = newest; Save();
            return true;
        }
    }

    /// <summary>La notificación desapareció del móvil (leída o descartada allí): sus mensajes cuentan como leídos.</summary>
    public void MarkReadByKey(string? app, string key)
    {
        lock (_lock)
        {
            var e = _items.Where(x => (app == null || x.App == app) && x.Key == key).OrderBy(x => x.Time).LastOrDefault();
            if (e is null) return;
            var k = e.Conversation is null ? e.App : e.App + "|" + e.Conversation;
            if (_lastRead.GetValueOrDefault(k) < e.Time) { _lastRead[k] = e.Time; Save(); }
        }
    }
    /// <summary>
    /// La notificación se leyó/quitó en el móvil: se borran sus entradas del historial, salvo las de conversaciones
    /// fijadas, que solo se marcan como leídas. Devuelve cuántas se borraron.
    /// </summary>
    public int RemoveByKey(string key)
    {
        lock (_lock)
        {
            var mine = _items.Where(x => x.Key == key).ToList();
            if (mine.Count == 0) return 0;
            int n = 0;
            foreach (var e in mine)
            {
                if (e.Conversation != null && _pinned.Contains(e.App + "|" + e.Conversation))
                {
                    var k = e.App + "|" + e.Conversation;
                    if (_lastRead.GetValueOrDefault(k) < e.Time) _lastRead[k] = e.Time;
                }
                else { _items.Remove(e); n++; }
            }
            Save();
            return n;
        }
    }
    /// <summary>Borra todo lo de la app excepto las conversaciones fijadas, que se conservan con sus mensajes.</summary>
    public void ClearApp(string app) { lock (_lock) { _items.RemoveAll(e => e.App == app && !(e.Conversation != null && _pinned.Contains(app + "|" + e.Conversation))); Save(); } }
    /// <summary>Borra los mensajes de la conversación; si está fijada, la conversación sigue (vacía).</summary>
    public void ClearConversation(string app, string conv) { lock (_lock) { _items.RemoveAll(e => e.App == app && e.Conversation == conv); if (!_pinned.Contains(app + "|" + conv)) _replies.Remove(app + "|" + conv); Save(); } }
    public void ClearAll() { lock (_lock) { _items.Clear(); _lastRead.Clear(); Save(); } }
    public int Count { get { lock (_lock) return _items.Count; } }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            _vault.WriteFile(_path, JsonSerializer.Serialize(new Store(_items, _lastRead, _convIds, _pinned, _pinnedNames, _replies, _blocked), Protocol.Json));
        }
        catch (IOException) { }
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..20];
}
