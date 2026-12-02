using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using MobileBridge.Core;
using MobileBridge.Core.Features;

namespace MobileBridge.Desktop;

/// <summary>Ventana principal al estilo macOS: barra lateral de dispositivos y contenido con control segmentado.</summary>
public sealed class MainWindow : Window
{
    private readonly BridgeHost _host;
    private readonly ContentControl _sidebar = new();
    private readonly ContentControl _detail = new();
    private string? _selected;
    private string _tab = Environment.GetEnvironmentVariable("MOBILEBRIDGE_TAB") ?? "resumen"; // la variable solo se usa para capturas de pantalla
    private readonly DispatcherTimer _clipTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private string? _lastClip;
    private bool _dirty;
    private string? _nApp = NullIfEmpty(Environment.GetEnvironmentVariable("MOBILEBRIDGE_NAPP")), _nConv = NullIfEmpty(Environment.GetEnvironmentVariable("MOBILEBRIDGE_NCONV"));
    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
    private static readonly System.Globalization.CultureInfo Es = new("es-ES"); // app/conversación abiertas (las variables solo para capturas)
    private readonly Dictionary<string, CallWindow> _calls = new();
    private Palette P => new(ActualThemeVariant == ThemeVariant.Dark);

    public MainWindow(BridgeHost host)
    {
        _host = host;
        Title = "Comunicate";
        Width = 1000; Height = 680; MinWidth = 760; MinHeight = 500;
        Icon = new WindowIcon(Icons.App());
        FontFamily = Palette.Font;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
        grid.Children.Add(_sidebar);
        var right = new ScrollViewer { Content = _detail, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _detail.Margin = new Thickness(28, 22, 28, 28);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        Content = grid;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);

        _host.Changed += () => { if (!_dirty) { _dirty = true; Dispatcher.UIThread.Post(() => { _dirty = false; Render(); }, DispatcherPriority.Background); } };
        _host.Toast += (t, b) => ToastWindow.Show(t, b);
        _host.SetClipboardUi = async t => { _lastClip = t; if (Clipboard != null) await Clipboard.SetTextAsync(t); };
        _host.ConfirmCommandUi = (d, c) => new ConfirmDialog($"{d.Name} quiere ejecutar «{c.Name}»", $"{c.Exec} {string.Join(' ', c.Args ?? new())}", "Ejecutar").ShowDialog<bool>(this);
        ActualThemeVariantChanged += (_, _) => Render();
        _host.NotificationArrived += OnNotificationArrived;
        _host.CallArrived += OnCall;
        _host.CallFinished += (d, e) =>
        {
            Sounds.StopCall();
            // Contestada o colgada en el móvil: el aviso de llamada del PC se cierra solo.
            if (_calls.TryGetValue(e.Key, out var w)) { _calls.Remove(e.Key); w.Close(); }
        };
        _clipTimer.Tick += async (_, _) => await PollClipboard();
        _clipTimer.Start();
        Closing += (_, e) => { e.Cancel = true; Hide(); }; // sigue en la bandeja
        Render();
    }

    // ---------------- portapapeles ----------------

    private async Task PollClipboard()
    {
        if (!_host.Settings.ClipboardAuto || Clipboard is null || _host.Connections.Values.All(c => c.Session is null)) return;
        string? text;
        try { text = await Clipboard.GetTextAsync(); } catch (Exception) { return; }
        if (string.IsNullOrEmpty(text) || text == _lastClip) return;
        _lastClip = text;
        foreach (var c in _host.Connections.Values) try { await c.SendClipboardAsync(text); } catch (IOException) { }
    }

    public async Task SendClipboardToAllAsync()
    {
        var text = Clipboard is null ? null : await Clipboard.GetTextAsync();
        if (string.IsNullOrEmpty(text)) { ToastWindow.Show("Portapapeles", "Está vacío"); return; }
        _lastClip = text;
        foreach (var c in _host.Connections.Values) try { await c.SendClipboardAsync(text, true); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        ToastWindow.Show("Portapapeles", "Enviado al móvil");
    }

    private DeviceConnection? Sel => _selected != null && _host.Connections.TryGetValue(_selected, out var c) ? c : null;

    // ---------------- dibujo ----------------

    private void Render()
    {
        var p = P;
        Background = Palette.B(p.Bg);
        var all = _host.Registry.All();
        if (_selected == null || all.All(d => d.Fingerprint != _selected)) _selected = all.FirstOrDefault()?.Fingerprint;
        _sidebar.Content = Safe(p, () => Sidebar(p, all));
        _detail.Content = Safe(p, () => Detail(p));
    }

    /// <summary>Si una sección falla al dibujarse, muestra el error en su lugar en vez de cerrar la app.</summary>
    private Control Safe(Palette p, Func<Control> build)
    {
        try { return build(); }
        catch (Exception e)
        {
            CrashLog.Write("render", e);
            _nConv = null;
            var detail = $"{e.GetType().Name}: {e.Message}";
            return new StackPanel { Margin = new Thickness(0, 20), Children = {
                Kit.Text("No se pudo mostrar esta sección", 16, p.Label, FontWeight.Bold),
                Kit.Text(detail, 12.5, p.Secondary),
                Kit.Text("Se ha guardado un informe (cifrado). Pulsa «Copiar informe» y envíamelo para corregirlo.", 12.5, p.Secondary),
                Kit.HStack(8, Kit.Plain(p, "Volver al resumen", () => { _tab = "resumen"; Render(); return Task.CompletedTask; }),
                    Kit.Plain(p, "Copiar informe", async () => { if (Clipboard != null) await Clipboard.SetTextAsync(CrashLog.Read()); })) } };
        }
    }

    private Control Sidebar(Palette p, IReadOnlyList<PairedDevice> all)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var d in all)
        {
            var st = _host.Connections.GetValueOrDefault(d.Fingerprint)?.Status ?? new LinkStatus(LinkState.Disconnected, "");
            bool sel = d.Fingerprint == _selected;
            var dot = st.State switch { LinkState.Connected => p.Green, LinkState.Paused => p.Red, LinkState.Disconnected => p.Tertiary, _ => p.Orange };
            var name = Kit.Text(d.Name, 13.5, sel ? p.SelText : p.Label, FontWeight.Medium, false);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var sub = Kit.Text(Short(st) + (st.Battery is int b ? $" · {b}%" : ""), 11.5, sel ? Color.FromArgb(210, 255, 255, 255) : p.Secondary, wrap: false);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Palette.B(sel ? Colors.White : dot), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
            var col = new StackPanel { Children = { name, sub } }; Grid.SetColumn(col, 1); row.Children.Add(col);
            var btn = new Button
            {
                Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                Background = sel ? Palette.B(p.Accent) : Brushes.Transparent,
            };
            btn.Click += (_, _) => { _selected = d.Fingerprint; Render(); };
            list.Children.Add(btn);
        }
        if (all.Count == 0) { var t = Kit.Text("Ningún móvil emparejado todavía.", 12.5, p.Secondary); t.Margin = new Thickness(10, 4); list.Children.Add(t); }

        var pair = Kit.Plain(p, "＋  Emparejar móvil", async () => await new PairDialog(_host).ShowDialog(this));
        pair.HorizontalAlignment = HorizontalAlignment.Stretch;
        var dock = new DockPanel { Margin = new Thickness(12, 16, 12, 14) };
        var title = Kit.Text("Comunicate", 15, p.Label, FontWeight.Bold); title.Margin = new Thickness(10, 0, 0, 14);
        var header = new StackPanel { Children = { title, Kit.Text("DISPOSITIVOS", 11, p.Secondary, FontWeight.SemiBold) } };
        ((TextBlock)header.Children[1]).Margin = new Thickness(10, 0, 0, 6);
        DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(pair, Dock.Bottom);
        dock.Children.Add(header); dock.Children.Add(pair); dock.Children.Add(new ScrollViewer { Content = list });
        return new Border { Child = dock, Background = Palette.B(p.Sidebar), BorderBrush = Palette.B(p.Separator), BorderThickness = new Thickness(0, 0, 1, 0) };
    }

    private static string Short(LinkStatus s) => s.State switch
    {
        LinkState.Connected => "Conectado", LinkState.Discovering => "Buscando…", LinkState.Connecting => "Conectando…",
        LinkState.Paused => "En pausa", _ => "Sin conexión",
    };

    private Control Detail(Palette p)
    {
        var root = new StackPanel { Spacing = 0, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
        var c = Sel;
        if (c is null)
        {
            root.Children.Add(Kit.LargeTitle(p, "Bienvenido"));
            root.Children.Add(Kit.Section(p, "PRIMEROS PASOS"));
            root.Children.Add(Kit.Group(p,
                Kit.Row(p, "1. Activa el punto de acceso en el móvil", "Y conecta este PC a esa red Wi-Fi"),
                Kit.Row(p, "2. Abre Comunicate en el móvil", "El servicio arranca solo"),
                Kit.Row(p, "3. Pulsa «Emparejar móvil»", "Y comprueba que el código coincide en ambas pantallas")));
            root.Children.Add(Kit.Footer(p, $"Huella de este PC: {Fingerprint.Pretty(_host.Identity.Fingerprint)}"));
            return root;
        }
        var s = c.Status;
        root.Children.Add(Kit.LargeTitle(p, c.Device.Name));
        var subtitle = Kit.Text(StateText(s) + (s.Battery is int b ? $" · batería {b}%{(s.Charging == true ? " (cargando)" : "")}" : ""), 13, p.Secondary);
        subtitle.Margin = new Thickness(0, 2, 0, 14);
        root.Children.Add(subtitle);
        root.Children.Add(Kit.Segmented(p, new[] { ("resumen", "Resumen"), ("notificaciones", "Notificaciones"), ("archivos", "Archivos"), ("permisos", "Permisos"), ("ajustes", "Ajustes"), ("actividad", "Actividad") },
            _tab, id => { _tab = id; Render(); }));
        var body = _tab switch
        {
            "notificaciones" => Notifications(p, c), "archivos" => Files(p, c), "permisos" => Permissions(p, c),
            "ajustes" => SettingsPanel(p), "actividad" => Activity(p), _ => Summary(p, c),
        };
        root.Children.Add(body);
        return root;
    }

    private static string StateText(LinkStatus s) => s.State switch
    {
        LinkState.Connected => "Conectado" + (s.Address != null ? $" · {s.Address}" : ""), LinkState.Discovering => "Buscando en la red…", LinkState.Connecting => "Conectando…",
        LinkState.Paused => s.Detail, _ => "Sin conexión" + (s.Detail.Length > 0 ? $" ({s.Detail})" : ""),
    };

    private Control Summary(Palette p, DeviceConnection c)
    {
        var st = new StackPanel();
        if (c.Status.State != LinkState.Connected)
        {
            st.Children.Add(Kit.Section(p, "CONEXIÓN"));
            st.Children.Add(Kit.Group(p, Kit.Row(p, "El móvil no está conectado", "Comprueba que el servicio está iniciado y que estáis en la misma red", Kit.Primary(p, "Reconectar", () => { c.Kick(); return Task.CompletedTask; }), p.Orange)));
            return st;
        }
        var sess = c.Session!;
        var drop = new Border
        {
            Background = Palette.B(p.Card), CornerRadius = new CornerRadius(12), Padding = new Thickness(24, 28), Margin = new Thickness(0, 18, 0, 0),
            BorderBrush = Palette.B(Color.FromArgb(110, p.Accent.R, p.Accent.G, p.Accent.B)), BorderThickness = new Thickness(1.5),
            Child = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4, Children = {
                Kit.Text("Suelta aquí archivos o carpetas", 15, p.Label, FontWeight.SemiBold),
                Kit.Text("Se enviarán al móvil y aparecerán en Descargas › Comunicate", 12.5, p.Secondary) } },
        };
        ((TextBlock)((StackPanel)drop.Child!).Children[0]).HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)((StackPanel)drop.Child!).Children[1]).HorizontalAlignment = HorizontalAlignment.Center;
        st.Children.Add(drop);
        st.Children.Add(Kit.Section(p, "ENVIAR AL MÓVIL"));
        var share = new TextBox { Watermark = "Texto o enlace", Width = 300, FontFamily = Palette.Font, CornerRadius = new CornerRadius(6) };
        st.Children.Add(Kit.Group(p,
            Kit.Row(p, "Archivos", "Elige uno o varios archivos", Kit.HStack(8, Kit.Plain(p, "Archivos…", () => PickAndSend(c, false)), Kit.Plain(p, "Carpeta…", () => PickAndSend(c, true)))),
            Kit.Row(p, "Portapapeles", "Envía lo que has copiado en este PC", Kit.Plain(p, "Enviar", SendClipboardToAllAsync)),
            Kit.Row(p, "Texto o enlace", null, Kit.HStack(8, share, Kit.Primary(p, "Compartir", async () => { if (!string.IsNullOrWhiteSpace(share.Text)) { await c.ShareTextAsync(share.Text!); share.Text = ""; } })))));
        st.Children.Add(Kit.Section(p, "MÚSICA DEL MÓVIL"));
        if (_host.PhoneMedia.TryGetValue(c.Fingerprint, out var pm) && pm.State.Active)
        {
            // «Suena en el móvil»: carátula, título, artista, progreso y controles (como un cast).
            st.Children.RemoveAt(st.Children.Count - 1);
            st.Children.Add(Kit.Section(p, "SUENA EN EL MÓVIL"));
            var s = pm.State;
            Control art = pm.Art is { } bytes && LoadBitmap(bytes) is { } bmp
                ? new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill } }
                : new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(10), Background = Palette.B(p.Fill), Child = new TextBlock { Text = "♪", FontSize = 34, Foreground = Palette.B(p.Secondary), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var title = Kit.Text(s.Title.Length > 0 ? s.Title : "Reproduciendo", 15, p.Label, FontWeight.Bold, false); title.TextTrimming = TextTrimming.CharacterEllipsis;
            var sub = Kit.Text(string.Join(" · ", new[] { s.Artist, s.App }.Where(x => x.Length > 0)), 12.5, p.Secondary, wrap: false); sub.TextTrimming = TextTrimming.CharacterEllipsis;
            _mediaProgress = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, s.DurationMs), Height = 4, Foreground = Palette.B(p.Accent), Margin = new Thickness(0, 8, 0, 4) };
            _mediaFp = c.Fingerprint; UpdateMediaProgress();
            var controls = Kit.HStack(6,
                Kit.IconButton(p, "previous", false, () => c.PhoneMediaCommandAsync("previous")),
                Kit.IconButton(p, s.Playing ? "pause" : "play", true, () => c.PhoneMediaCommandAsync(s.Playing ? "pause" : "play")),
                Kit.IconButton(p, "next", false, () => c.PhoneMediaCommandAsync("next")),
                Kit.IconButton(p, "minus", false, () => c.MediaAsync("volume_down")), Kit.IconButton(p, "plus", false, () => c.MediaAsync("volume_up")));
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, sub, _mediaProgress, controls } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(14, 12) };
            art.Margin = new Thickness(0, 0, 14, 0); grid.Children.Add(art);
            Grid.SetColumn(info, 1); grid.Children.Add(info);
            st.Children.Add(Kit.Group(p, grid));
        }
        else
        {
            _mediaProgress = null;
            st.Children.Add(Kit.Group(p, Kit.Row(p, "Reproducción", "No suena nada en el móvil ahora mismo", Kit.HStack(6,
                Kit.IconButton(p, "previous", false, () => c.MediaAsync("previous")), Kit.IconButton(p, "play", true, () => c.MediaAsync("play_pause")), Kit.IconButton(p, "next", false, () => c.MediaAsync("next")))),
                Kit.Row(p, "Volumen", null, Kit.HStack(6, Kit.IconButton(p, "minus", false, () => c.MediaAsync("volume_down")), Kit.IconButton(p, "plus", false, () => c.MediaAsync("volume_up"))))));
        }
        st.Children.Add(Kit.Section(p, "DISPOSITIVO"));
        st.Children.Add(Kit.Group(p,
            Kit.Row(p, "Buscar mi móvil", "Lo hace sonar al máximo aunque esté en silencio", Kit.HStack(6, Kit.Primary(p, "Hacer sonar", () => c.RingAsync(true)), Kit.Plain(p, "Detener", () => c.RingAsync(false)))),
            Kit.Row(p, "Latencia", "Tiempo de ida y vuelta por la red local", Kit.Plain(p, "Medir", async () => { var ms = await c.PingAsync(); ToastWindow.Show("Latencia", $"{ms:F0} ms"); })),
            Kit.Row(p, "Permisos del móvil a este PC", sess.PeerGrants.Count == 0 ? "Ninguno" : string.Join(", ", sess.PeerGrants.OrderBy(x => x)))));
        return st;
    }

    /// <summary>Archivos recibidos desde «Enviar a» o el menú contextual del Explorador.</summary>
    public async Task SendFromShellAsync(List<string> paths)
    {
        if (paths.Count == 0) return;
        // Esperar hasta 20 s a que haya un móvil conectado (p. ej. si la app se acaba de abrir).
        for (int i = 0; i < 40 && _host.Connections.Values.All(c => c.Session is null); i++) await Task.Delay(500);
        var live = _host.Connections.Values.Where(c => c.Session != null).ToList();
        if (live.Count == 0) { ToastWindow.Show("No enviado", "Ningún móvil conectado. Abre Comunicate y comprueba la conexión."); return; }
        var target = live.FirstOrDefault(c => c.Fingerprint == _selected) ?? live[0];
        try
        {
            await target.SendFilesAsync(paths);
            _host.AddHistory($"Enviando {paths.Count} elemento(s) a {target.Device.Name} desde el Explorador");
            ToastWindow.Show("Comunicate", Icons.App(), $"Enviando a {target.Device.Name}", $"{paths.Count} elemento(s): {string.Join(", ", paths.Take(3).Select(Path.GetFileName))}", () => OpenTab(target.Fingerprint, "archivos"));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException) { ToastWindow.Show("No enviado", e.Message); }
    }

    private void OpenTab(string fp, string tab) { _selected = fp; _tab = tab; Show(); WindowState = WindowState.Normal; Activate(); Render(); }

    // ---------------- avisos y llamadas ----------------

    private void OnNotificationArrived(PairedDevice d, IReadOnlyList<HistoryEntry> added)
    {
        var last = added[^1];
        if (_host.Settings.Sounds) Sounds.Notification();
        ToastWindow.Seconds = _host.Settings.ToastSeconds;
        var title = last.Conversation != null
            ? (last.Conversation == last.Sender || last.Sender == null ? last.Conversation : $"{last.Conversation} · {last.Sender}")
            : last.Title ?? last.AppName;
        var body = last.Text + (added.Count > 1 ? $"   (+{added.Count - 1} más)" : "");
        ToastWindow.Show(last.AppName, _host.Icons.Get(last.App), title, body, () => OpenNotification(d.Fingerprint, last.App, last.Conversation));
    }

    private void OnCall(PairedDevice d, CallIncoming call)
    {
        if (_calls.TryGetValue(call.Key, out var old)) old.Close();
        var conn = _host.Connections.GetValueOrDefault(d.Fingerprint);
        var w = new CallWindow(P, d.Name, call, _host.Icons.Get(call.App),
            async () => { if (conn != null) await conn.SilenceCallAsync(call.Key); },
            async id => { if (conn != null) await conn.RejectCallAsync(call.Key, id); });
        w.Closed += (_, _) => _calls.Remove(call.Key);
        _calls[call.Key] = w;
        if (_host.Settings.Sounds) Sounds.CallStart();
        w.Show();
    }

    /// <summary>Abre la ventana en la pestaña Notificaciones, en la app y conversación indicadas.</summary>
    public void OpenNotification(string fp, string app, string? conversation)
    {
        _selected = fp; _tab = "notificaciones"; _nApp = app; _nConv = conversation;
        Show(); WindowState = WindowState.Normal; Activate();
        Render();
    }

    private Control Notifications(Palette p, DeviceConnection c)
    {
        var st = new StackPanel();
        var h = _host.Notifications;
        var apps = h.Apps();
        if (!c.Device.Grants.Contains(Perm.Notifications))
        { st.Children.Add(Kit.Section(p, "NOTIFICACIONES")); st.Children.Add(Kit.Group(p, Kit.Row(p, "Desactivadas", "Actívalas en la pestaña Permisos", dot: p.Orange))); }
        if (apps.Count == 0)
        {
            st.Children.Add(Kit.Section(p, "HISTORIAL"));
            st.Children.Add(Kit.Group(p, Kit.Row(p, "Sin notificaciones todavía", "En el móvil: Ajustes › Enviar notificaciones al PC, y permite el acceso a notificaciones")));
            return st;
        }
        if (_nApp == null || apps.All(a => a.App != _nApp)) { _nApp = apps[0].App; _nConv = null; }
        // Leído en el PC → leído en el móvil: apps normales al abrir su pestaña; chats al abrir la conversación.
        if (!h.IsMessaging(_nApp)) { h.MarkRead(_nApp); SyncReadToPhone(c, _nApp, null); }
        else if (_nConv != null) { h.MarkRead(_nApp, _nConv); SyncReadToPhone(c, _nApp, _nConv); }

        // Pestañas por aplicación: icono, nombre, no leídas y, en cada una, iconos para eliminar y bloquear.
        var strip = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (var a in apps)
        {
            bool sel = a.App == _nApp, blockedApp = h.IsBlocked(a.App);
            var fg = sel ? Colors.White : p.Label;
            var iconBg = sel ? Color.FromArgb(56, 255, 255, 255) : (p.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
            var label = Kit.Text(a.AppName, 12.5, fg, sel ? FontWeight.SemiBold : FontWeight.Normal, false);
            var content = Kit.HStack(6, AppBadge.Make(a.AppName, 18, _host.Icons.Get(a.App)), label);
            if (a.Unread > 0 && !sel) content.Children.Add(new Border { Background = Palette.B(p.Red), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0), MinWidth = 16, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = a.Unread > 99 ? "99+" : a.Unread.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center } });
            var open = new Button { Content = content, Padding = new Thickness(10, 5, 4, 5), Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14) };
            open.Click += (_, _) => { _nApp = a.App; _nConv = null; Render(); };
            var pinned = h.IsMessaging(a.App) ? h.Conversations(a.App).Count(x => x.Pinned) : 0;
            var del = Kit.RoundIcon("trash", sel ? Colors.White : p.Red, iconBg, 22, pinned > 0 ? $"Eliminar todo lo de {a.AppName} (se conservan las {pinned} conversaciones fijadas)" : $"Eliminar todo lo de {a.AppName}", async () =>
            {
                var detail = pinned > 0 ? $"Se borra todo lo de {a.AppName} excepto las conversaciones fijadas ({pinned}), que se conservan con sus mensajes." : $"Se borran todas las notificaciones guardadas de {a.AppName}.";
                if (await new ConfirmDialog($"¿Eliminar {a.AppName}?", detail, "Eliminar").ShowDialog<bool>(this))
                { h.ClearApp(a.App); _host.CleanupImages(); if (_nApp == a.App) _nConv = null; Render(); }
            });
            var blk = Kit.RoundIcon("block", blockedApp ? Colors.White : fg, blockedApp ? p.Red : iconBg, 22,
                blockedApp ? $"{a.AppName} está en la lista negra · pulsa para desbloquear" : $"Añadir {a.AppName} a la lista negra", async () =>
            {
                if (blockedApp) { _host.SetBlocked(a.App, a.AppName, false); return; }
                if (await new ConfirmDialog($"¿Bloquear {a.AppName}?", "Dejarán de llegar sus notificaciones (el móvil ni las enviará). El historial no se borra. Se revierte con el mismo icono o en Ajustes › Apps bloqueadas.", "Bloquear").ShowDialog<bool>(this))
                    _host.SetBlocked(a.App, a.AppName, true);
            });
            var icons = Kit.HStack(4, del, blk); icons.Margin = new Thickness(2, 0, 6, 0); icons.VerticalAlignment = VerticalAlignment.Center;
            strip.Children.Add(new Border { Background = Palette.B(sel ? p.Accent : p.Fill), CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 6, 6),
                Child = Kit.HStack(0, open, icons) });
        }
        st.Children.Add(strip);

        var app = apps.First(a => a.App == _nApp);
        st.Children.Add(Kit.Footer(p, h.IsBlocked(app.App) ? $"{app.AppName} está en la lista negra: no se reciben sus notificaciones."
            : $"Se guardan cifradas las últimas {NotificationHistory.PerAppLimit} por aplicación ({_host.Vault.Protection})."));

        if (h.IsMessaging(app.App)) st.Children.Add(_nConv == null ? ConversationList(p, app) : ConversationView(p, c, app, _nConv));
        else
        {
            st.Children.Add(Kit.Section(p, app.AppName.ToUpperInvariant()));
            var rows = h.Entries(app.App).AsEnumerable().Reverse().Select(e =>
            {
                var active = c.Notifications.ContainsKey(e.Key ?? "");
                Control? trailing = active ? Kit.Plain(p, "Descartar", () => c.DismissNotificationAsync(e.Key!)) : Kit.Value(p, When(e.Time));
                var row = Kit.Row(p, e.Title ?? app.AppName, e.Text, trailing);
                var extras = new StackPanel { Margin = new Thickness(14, 0, 12, 8) };
                if (e.Image != null && _host.Images.Get(e.Image) is { } thumb) extras.Children.Add(Thumbnail(p, thumb, e.Image, e.Title ?? app.AppName));
                if (Links.For(p, e.Text) is { } links) extras.Children.Add(links);
                return extras.Children.Count == 0 ? row : new StackPanel { Children = { row, extras } };
            }).ToArray();
            st.Children.Add(Kit.Group(p, rows));
        }
        return st;
    }

    private Control ConversationList(Palette p, AppSummary app)
    {
        var st = new StackPanel();
        st.Children.Add(Kit.Section(p, "CONVERSACIONES"));
        var h = _host.Notifications;
        var rows = h.Conversations(app.App).Select(cv =>
        {
            // Filas homogéneas: nombre + hasta 4 líneas del último mensaje, siempre la misma altura.
            var preview = cv.Last == null ? "Sin mensajes · fijada para escribir desde aquí"
                : (cv.IsGroup && cv.Last.Sender != null ? cv.Last.Sender + ": " : "") + cv.Last.Text;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(12, 9, 6, 9), Height = 96 };
            var av = AppBadge.Person(38, AppBadge.ColorFor(cv.Name)); av.Margin = new Thickness(0, 0, 12, 0); av.VerticalAlignment = VerticalAlignment.Top; grid.Children.Add(av);
            var name = Kit.Text(cv.Name + (cv.IsGroup ? "  ·  grupo" : ""), 13.5, p.Label, cv.Unread > 0 ? FontWeight.Bold : FontWeight.SemiBold, false); name.TextTrimming = TextTrimming.CharacterEllipsis;
            var prev = Kit.Text(preview, 12.5, cv.Last == null ? p.Tertiary : p.Secondary); prev.MaxLines = 4; prev.TextTrimming = TextTrimming.CharacterEllipsis; prev.LineHeight = 17;
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Spacing = 2, Children = { name, prev } }; Grid.SetColumn(col, 1); grid.Children.Add(col);
            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Spacing = 3, Margin = new Thickness(10, 0, 0, 0) };
            if (cv.Last != null) meta.Children.Add(Kit.Text(When(cv.Last.Time), 11.5, cv.Unread > 0 ? p.Accent : p.Secondary, wrap: false));
            meta.Children.Add(cv.Unread > 0
                ? new Border { Background = Palette.B(p.Accent), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1), HorizontalAlignment = HorizontalAlignment.Right,
                    Child = new TextBlock { Text = cv.Unread > 99 ? "99+" : cv.Unread.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold } }
                : Kit.Text($"{cv.Count} msj.", 11.5, p.Tertiary, wrap: false));
            Grid.SetColumn(meta, 2); grid.Children.Add(meta);
            var open = new Button { Content = grid, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(0) };
            open.Click += (_, _) => { _nConv = cv.Name; Render(); };
            // Iconos redondos de la fila: fijar y eliminar (si está fijada, solo la vacía).
            var neutral = p.Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            var pin = Kit.RoundIcon("pin", cv.Pinned ? Colors.White : p.Label, cv.Pinned ? p.Accent : neutral, 30,
                cv.Pinned ? "Desfijar" : "Fijar: no se borra con el historial; al eliminarla solo se vacía", () => { h.SetPinned(app.App, app.AppName, cv.Name, !cv.Pinned); Render(); }, filled: cv.Pinned);
            var del = Kit.RoundIcon("trash", p.Red, p.Dark ? Color.FromArgb(46, 255, 69, 58) : Color.FromArgb(22, 255, 59, 48), 30,
                cv.Pinned ? "Vaciar la conversación (sigue fijada)" : "Eliminar la conversación", () => { h.ClearConversation(app.App, cv.Name); _host.CleanupImages(); Render(); });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Children = { pin, del } };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(open); Grid.SetColumn(actions, 1); row.Children.Add(actions);
            return (Control)row;
        }).ToArray();
        st.Children.Add(Kit.Group(p, rows));
        return st;
    }

    private Control ConversationView(Palette p, DeviceConnection c, AppSummary app, string conv)
    {
        var st = new StackPanel();
        var h = _host.Notifications;
        bool pinned = h.IsPinned(app.App, conv);
        var back = Kit.Plain(p, "‹  Conversaciones", () => { _nConv = null; Render(); return Task.CompletedTask; });
        var neutral = p.Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
        var pinB = Kit.RoundIcon("pin", pinned ? Colors.White : p.Label, pinned ? p.Accent : neutral, 32, pinned ? "Desfijar" : "Fijar",
            () => { h.SetPinned(app.App, app.AppName, conv, !pinned); Render(); }, filled: pinned);
        var del = Kit.RoundIcon("trash", p.Red, p.Dark ? Color.FromArgb(46, 255, 69, 58) : Color.FromArgb(22, 255, 59, 48), 32,
            pinned ? "Vaciar la conversación (sigue fijada)" : "Eliminar la conversación", () =>
        {
            h.ClearConversation(app.App, conv); _host.CleanupImages();
            if (!pinned) _nConv = null; // fijada: se queda abierta y vacía
            Render();
        });
        var bar = Kit.HStack(8, back, pinB, del); bar.Margin = new Thickness(0, 16, 0, 8);
        st.Children.Add(bar);
        var header = Kit.HStack(12, AppBadge.Person(44, AppBadge.ColorFor(conv)), Kit.Text(conv, 18, p.Label, FontWeight.Bold));
        ((Control)header.Children[1]).VerticalAlignment = VerticalAlignment.Center;
        st.Children.Add(header);
        var bubbles = new StackPanel { Spacing = 6, Margin = new Thickness(0, 12, 0, 0) };
        string? lastDay = null;
        foreach (var e in _host.Notifications.Entries(app.App, conv))
        {
            var day = DateTimeOffset.FromUnixTimeMilliseconds(e.Time).ToLocalTime().ToString("dddd, d 'de' MMMM", Es);
            if (day != lastDay) { var d = Kit.Text(day, 11.5, p.Secondary, FontWeight.SemiBold); d.HorizontalAlignment = HorizontalAlignment.Center; d.Margin = new Thickness(0, 8, 0, 2); bubbles.Children.Add(d); lastDay = day; }
            bool mine = e.Sender == NotificationHistory.Me;
            var inner = new StackPanel { Spacing = 2 };
            if (!mine && e.IsGroup && e.Sender != null) inner.Children.Add(Kit.Text(e.Sender, 12, AppBadge.ColorFor(e.Sender), FontWeight.SemiBold));
            if (e.Image != null && _host.Images.Get(e.Image) is { } thumb) inner.Children.Add(Thumbnail(p, thumb, e.Image, conv));
            if (!(e.Image != null && e.Text == "📷 Foto")) inner.Children.Add(new SelectableTextBlock { Text = e.Text, FontSize = 13.5, Foreground = Palette.B(mine ? Colors.White : p.Label), TextWrapping = TextWrapping.Wrap, FontFamily = Palette.Font });
            if (Links.For(p, e.Text, mine) is { } links) inner.Children.Add(links);
            var time = Kit.Text(DateTimeOffset.FromUnixTimeMilliseconds(e.Time).ToLocalTime().ToString("HH:mm"), 10.5, mine ? Color.FromArgb(200, 255, 255, 255) : p.Secondary); time.HorizontalAlignment = HorizontalAlignment.Right;
            inner.Children.Add(time);
            bubbles.Children.Add(new Border { Child = inner, Background = Palette.B(mine ? p.Accent : p.Card), BorderBrush = Palette.B(mine ? p.Accent : p.Separator), BorderThickness = new Thickness(1),
                CornerRadius = mine ? new CornerRadius(16, 4, 16, 16) : new CornerRadius(4, 16, 16, 16), Padding = new Thickness(12, 8),
                HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left, MaxWidth = 520 });
        }
        if (bubbles.Children.Count == 0)
        {
            var empty = Kit.Text("Sin mensajes. La conversación está fijada: puedes escribir desde aquí.", 12.5, p.Secondary);
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.Margin = new Thickness(0, 12, 0, 0);
            bubbles.Children.Add(empty);
        }
        st.Children.Add(bubbles);
        // Responder: con la notificación activa en el móvil o, si ya no está, con la última acción
        // «Responder» conocida de este chat (el móvil la guarda; deja de valer si la app se reinicia).
        var live = c.Notifications.Values.Where(n => n.App == app.App && (n.Conversation ?? n.Title) == conv).OrderByDescending(n => n.Time).FirstOrDefault();
        var liveReply = live?.Actions?.FirstOrDefault(a => a.Reply);
        var target = live != null && liveReply != null ? new ReplyTarget(live.Key, liveReply.Id, live.Time) : h.ReplyFor(app.App, conv);
        if (target != null)
        {
            var box = new TextBox { Watermark = $"Responder a {conv}…", FontFamily = Palette.Font, CornerRadius = new CornerRadius(16), MinWidth = 360 };
            var send = Kit.Primary(p, "Enviar", async () =>
            {
                if (string.IsNullOrWhiteSpace(box.Text)) return;
                var text = box.Text!.Trim();
                await c.NotificationActionAsync(target.Key, target.ActionId, text);
                _host.Notifications.AddOwnReply(c.Fingerprint, app.App, app.AppName, conv, text); // misma conversación, como «Tú»
                box.Text = ""; Render();
            });
            var row = Kit.HStack(8, box, EmojiPicker.Make(p, box), send); row.Margin = new Thickness(0, 14, 0, 0);
            // Intro envía (como en los chats).
            box.KeyDown += (_, k) => { if (k.Key == Avalonia.Input.Key.Enter && !string.IsNullOrWhiteSpace(box.Text)) { k.Handled = true; send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); } };
            st.Children.Add(row);
            if (live == null || liveReply == null)
                st.Children.Add(Kit.Footer(p, "La notificación ya no está en el móvil: se usa la última opción «Responder» de este chat. Si el mensaje no llega (p. ej. tras reiniciar el móvil o la app), espera a recibir un mensaje nuevo de este chat."));
        }
        else st.Children.Add(Kit.Footer(p, "Para escribir desde el PC hace falta haber recibido antes un mensaje de este chat con la opción «Responder»."));
        return st;
    }

    /// <summary>Miniatura de una imagen recibida; al pulsarla se abre el visor.</summary>
    private Control Thumbnail(Palette p, Avalonia.Media.Imaging.Bitmap bmp, string id, string title)
    {
        var b = new Button { Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(0, 2, 0, 4),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Content = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = new Image { Source = bmp, MaxWidth = 260, MaxHeight = 260, Stretch = Stretch.Uniform } } };
        ToolTip.SetTip(b, "Abrir imagen");
        b.Click += async (_, _) => { if (_host.Images.Bytes(id) is { } jpeg) await new ImageViewer(p, bmp, jpeg, title).ShowDialog(this); };
        return b;
    }

    // ---------------- multimedia ----------------

    private ProgressBar? _mediaProgress;
    private string? _mediaFp;
    private DispatcherTimer? _mediaTimer;

    /// <summary>Avanza la barra de progreso localmente entre actualizaciones del móvil (sin redibujar todo).</summary>
    private void UpdateMediaProgress()
    {
        _mediaTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateMediaProgress());
        if (_mediaProgress is null || _mediaFp is null || !_host.PhoneMedia.TryGetValue(_mediaFp, out var pm)) { _mediaTimer.Stop(); return; }
        var pos = pm.State.PositionMs + (pm.State.Playing ? (long)(DateTime.UtcNow - pm.Received).TotalMilliseconds : 0);
        _mediaProgress.Value = Math.Min(pm.State.DurationMs, pos);
        if (pm.State.Playing) _mediaTimer.Start(); else _mediaTimer.Stop();
    }

    private static Avalonia.Media.Imaging.Bitmap? LoadBitmap(byte[] bytes)
    {
        try { using var ms = new MemoryStream(bytes); return new Avalonia.Media.Imaging.Bitmap(ms); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    // ---------------- leído en el PC → leído en el móvil ----------------

    private readonly HashSet<string> _readSynced = new();

    /// <summary>
    /// Para las notificaciones aún activas en el móvil de esa app/conversación: pulsa su acción «Marcar como leído»
    /// si la ofrece; si no, en conversaciones (y con el ajuste activo) descarta la notificación del móvil.
    /// </summary>
    private void SyncReadToPhone(DeviceConnection c, string app, string? conversation)
    {
        if (c.Session is null || !_host.Settings.DismissWhenRead) return; // ajuste «Marcar como leído en el móvil»
        var live = c.Notifications.Values.Where(n => n.App == app && (conversation == null || (n.Conversation ?? n.Title) == conversation)).ToList();
        foreach (var n in live)
        {
            var tag = $"{n.Key}|{n.Time}";
            if (!_readSynced.Add(tag)) continue;
            var markRead = n.Actions?.FirstOrDefault(a => a.IsMarkRead);
            _ = Task.Run(async () =>
            {
                try
                {
                    if (markRead != null) await c.NotificationActionAsync(n.Key, markRead.Id, null);
                    else if (conversation != null) await c.DismissNotificationAsync(n.Key);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException) { }
            });
        }
        if (_readSynced.Count > 2000) _readSynced.Clear();
    }

    private DispatcherTimer? _debounce;
    private void DebounceRender()
    {
        _debounce?.Stop();
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _debounce.Tick += (_, _) => { _debounce?.Stop(); Render(); };
        _debounce.Start();
    }

    private static string When(long ms)
    {
        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
        var now = DateTimeOffset.Now;
        return t.Date == now.Date ? t.ToString("HH:mm") : t.Date == now.Date.AddDays(-1) ? "ayer" : t.ToString("dd/MM");
    }

    private Control Files(Palette p, DeviceConnection c)
    {
        var st = new StackPanel();
        st.Children.Add(Kit.Section(p, "RECEPCIÓN"));
        st.Children.Add(Kit.Group(p, Kit.Row(p, "Carpeta de descargas", _host.IncomingDir, Kit.Plain(p, "Abrir", () => { Directory.CreateDirectory(_host.IncomingDir); BridgeHost.OpenPath(_host.IncomingDir); return Task.CompletedTask; }))));
        st.Children.Add(Kit.Section(p, "TRANSFERENCIAS"));
        var list = _host.Transfers.Values.OrderByDescending(t => t.Tid).ToList();
        if (list.Count == 0) { st.Children.Add(Kit.Group(p, Kit.Row(p, "Sin transferencias", "Arrastra archivos sobre la ventana para enviarlos al móvil"))); return st; }
        var rows = new List<Control>();
        foreach (var t in list)
        {
            var name = t.Files.FirstOrDefault()?.Path.Split('/').Last() ?? "";
            if (t.Files.Count > 1) name += $" y {t.Files.Count - 1} más";
            var state = t.State switch { TransferState.Done => "Completado", TransferState.Active => "En curso", TransferState.Offered => "Esperando", TransferState.Failed => "Error", TransferState.Cancelled => "Cancelado", _ => "Rechazado" };
            var dot = t.State switch { TransferState.Done => p.Green, TransferState.Failed or TransferState.Rejected => p.Red, _ => p.Accent };
            Control trailing = t.State is TransferState.Offered or TransferState.Active
                ? Kit.HStack(10, new ProgressBar { Minimum = 0, Maximum = Math.Max(1, t.Total), Value = t.Transferred, Width = 140, Height = 5, Foreground = Palette.B(p.Accent) },
                    Kit.Plain(p, "Cancelar", () => c.Files.CancelAsync(c.Session, t.Tid)))
                : Kit.Value(p, Size(t.Total));
            rows.Add(Kit.Row(p, name, $"{(t.Direction == TransferDirection.Incoming ? "Del móvil" : "Al móvil")} · {state}{(t.Error != null ? " · " + t.Error : "")} · {Size(t.Transferred)} de {Size(t.Total)}{Eta(t)}", trailing, dot));
        }
        st.Children.Add(Kit.Group(p, rows.ToArray()));
        if (c.Transport == Transports.Bluetooth)
            st.Children.Add(Kit.Footer(p, "Conectado por Bluetooth: los archivos van más lentos (unos 100–300 KB/s) y de uno en uno." +
                (_host.Settings.ReducePhotosBluetooth ? " Las fotos grandes se reducen antes de enviarlas." : "")));
        return st;
    }

    // Tiempo restante estimado de cada transferencia (velocidad media desde que empezó).
    private readonly Dictionary<string, (DateTime Start, long Bytes)> _rates = new();
    private string Eta(TransferInfo t)
    {
        if (t.State != TransferState.Active) { _rates.Remove(t.Tid); return ""; }
        if (!_rates.TryGetValue(t.Tid, out var r)) { _rates[t.Tid] = (DateTime.UtcNow, t.Transferred); return ""; }
        var secs = (DateTime.UtcNow - r.Start).TotalSeconds;
        var done = t.Transferred - r.Bytes;
        if (secs < 2 || done <= 0) return "";
        var left = (t.Total - t.Transferred) / (done / secs);
        var speed = done / secs;
        var sp = speed >= 1_048_576 ? $"{speed / 1_048_576:F1} MB/s" : $"{speed / 1024:F0} KB/s";
        return left < 60 ? $" · {sp} · quedan {Math.Max(1, (int)left)} s" : $" · {sp} · quedan {(int)Math.Ceiling(left / 60)} min";
    }

    private static readonly (string Perm, string Label, string? Hint)[] PermRows =
    {
        (Perm.Files, "Enviarme archivos", null), (Perm.Clipboard, "Escribir en mi portapapeles", null), (Perm.Share, "Enviarme texto y enlaces", null),
        (Perm.Notifications, "Mostrarme sus notificaciones", null), (Perm.Battery, "Enviarme su batería", null), (Perm.Media, "Controlar mi música y volumen", null),
        (Perm.Input, "Controlar mi ratón y teclado", "Sensible: el móvil podrá mover el ratón y escribir"),
        (Perm.Commands, "Ejecutar mis comandos permitidos", "Sensible: solo los definidos en Ajustes"),
        (Perm.Browse, "Explorar mis carpetas compartidas", "Sensible: solo lectura, solo las carpetas elegidas"),
    };

    private Control Permissions(Palette p, DeviceConnection c)
    {
        var st = new StackPanel();
        st.Children.Add(Kit.Section(p, $"LO QUE PERMITO A {c.Device.Name.ToUpperInvariant()}"));
        var rows = PermRows.Select(r => Kit.Row(p, r.Label, r.Hint, Kit.Toggle(c.Device.Grants.Contains(r.Perm), async on =>
        {
            var g = c.Device.Grants.ToHashSet();
            if (on) g.Add(r.Perm); else g.Remove(r.Perm);
            await c.SetGrantsAsync(g);
            _host.AddHistory($"Permiso «{r.Label}» {(on ? "concedido" : "retirado")} a {c.Device.Name}");
        }), dot: Perm.Sensitive.Contains(r.Perm) ? p.Orange : null)).ToArray();
        st.Children.Add(Kit.Group(p, rows));
        if (!_host.InputAvailable) st.Children.Add(Kit.Footer(p, OperatingSystem.IsLinux() ? "Control remoto: instala «xdotool» (X11) para habilitarlo." : "El control remoto no está disponible en este sistema."));
        st.Children.Add(Kit.Section(p, "EMPAREJAMIENTO"));
        st.Children.Add(Kit.Group(p,
            Kit.Row(p, "Huella del móvil", Fingerprint.Pretty(c.Fingerprint)),
            Kit.Row(p, "Desemparejar este móvil", "El móvil y este PC se olvidarán mutuamente", Kit.Destructive(p, "Desemparejar", async () =>
            {
                if (await new ConfirmDialog($"¿Desemparejar {c.Device.Name}?", "Para volver a usarlo habrá que emparejar de nuevo.", "Desemparejar").ShowDialog<bool>(this))
                { await _host.RemoveDeviceAsync(c.Fingerprint); _selected = null; Render(); }
            }))));
        return st;
    }

    private Control SettingsPanel(Palette p)
    {
        var s = _host.Settings;
        var st = new StackPanel();
        st.Children.Add(Kit.Section(p, "GENERAL"));
        st.Children.Add(Kit.Group(p,
            Kit.Row(p, "Modo Ahorro", "Latido cada 120 s; reconexión más lenta", Kit.Toggle(s.Profile == "saver", v => { s.Profile = v ? "saver" : "immediate"; _host.SaveSettings(); ToastWindow.Show("Perfil", "Se aplica en la próxima conexión"); })),
            Kit.Row(p, "Sincronizar portapapeles", "Lo que copies en el PC llega al móvil", Kit.Toggle(s.ClipboardAuto, v => { s.ClipboardAuto = v; _host.SaveSettings(); })),
            Kit.Row(p, "Aceptar archivos automáticamente", null, Kit.Toggle(s.AutoAcceptFiles, v => { s.AutoAcceptFiles = v; _host.SaveSettings(); })),
            Kit.Row(p, "Sonido de notificaciones y llamadas", null, Kit.Toggle(s.Sounds, v => { s.Sounds = v; _host.SaveSettings(); })),
            Kit.Row(p, "Duración de los avisos", $"{s.ToastSeconds} segundos (no se cierran mientras el ratón está encima)", Kit.HStack(6,
                Kit.Plain(p, "−", () => { s.ToastSeconds = Math.Max(3, s.ToastSeconds - 2); _host.SaveSettings(); Render(); return Task.CompletedTask; }),
                Kit.Plain(p, "+", () => { s.ToastSeconds = Math.Min(60, s.ToastSeconds + 2); _host.SaveSettings(); Render(); return Task.CompletedTask; }),
                Kit.Plain(p, "Probar", () => { ToastSeconds(); return Task.CompletedTask; }))),
            Kit.Row(p, "Enviar desde el Explorador de Windows", "«Enviar a › Comunicate (móvil)» y «Enviar al móvil con Comunicate» en el menú del botón derecho",
                Kit.Toggle(s.WindowsIntegration, v => { s.WindowsIntegration = v; _host.SaveSettings(); _ = Task.Run(() => WindowsShell.Apply(v)); })),
            Kit.Row(p, "Marcar como leído en el móvil", "Al leer una conversación aquí se pulsa «Marcar como leído» en el móvil; si la app no lo ofrece, se descarta su notificación",
                Kit.Toggle(s.DismissWhenRead, v => { s.DismissWhenRead = v; _host.SaveSettings(); })),
            Kit.Row(p, "Mostrar en el móvil la música del PC", "Como al enviar a una tele: aparece en el control multimedia del móvil, con carátula",
                Kit.Toggle(s.ShareMediaToPhone, v => { s.ShareMediaToPhone = v; _host.SaveSettings(); })),
            Kit.Row(p, "Mostrar aquí la música del móvil", _host.Media.SystemIntegration ? "En el panel multimedia de Windows y en la tarjeta «Suena en el móvil»" : "En la tarjeta «Suena en el móvil» del Resumen",
                Kit.Toggle(s.ShowPhoneMedia, v => { s.ShowPhoneMedia = v; _host.SaveSettings(); if (!v) _host.Media.ClearRemote(); })),
            Kit.Row(p, "Abrir enlaces compartidos", "Los enlaces enviados desde el móvil se abren en el navegador", Kit.Toggle(s.OpenSharedLinks, v => { s.OpenSharedLinks = v; _host.SaveSettings(); })),
            Kit.Row(p, "Carpeta de descargas", _host.IncomingDir, Kit.Plain(p, "Cambiar…", async () =>
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (r.Count > 0 && r[0].TryGetLocalPath() is { } path) { _host.IncomingDir = path; _host.SaveSettings(); Render(); }
            }))));
        // Lista negra de notificaciones (reversible).
        st.Children.Add(Kit.Section(p, "APPS BLOQUEADAS · NOTIFICACIONES"));
        var blocked = _host.Notifications.Blocked().Select(b => (Control)Kit.Row(p, b.AppName, b.App,
            Kit.Plain(p, "Desbloquear", () => { _host.SetBlocked(b.App, b.AppName, false); return Task.CompletedTask; }))).ToList();
        if (blocked.Count == 0) blocked.Add(Kit.Row(p, "Ninguna", "Bloquea una app desde su pestaña en Notificaciones"));
        st.Children.Add(Kit.Group(p, blocked.ToArray()));
        st.Children.Add(Kit.Section(p, "BLUETOOTH"));
        st.Children.Add(Kit.Group(p,
            _host.Bluetooth is { Available: true }
                ? Kit.Row(p, "Conectar por Bluetooth si el Wi-Fi no funciona", "Útil si el PC usa una VPN que bloquea la red local. Empareja antes el móvil en Configuración › Bluetooth de Windows; vuelve al Wi-Fi solo en cuanto funcione",
                    Kit.Toggle(s.Bluetooth, v => { s.Bluetooth = v; _host.SaveSettings(); foreach (var cn in _host.Connections.Values) cn.Kick(); }))
                : Kit.Row(p, "Bluetooth", "No disponible en este sistema (solo Windows)"),
            Kit.Row(p, "Reducir fotos al enviar por Bluetooth", "Unas 10 veces más rápido (máx. 2560 px). Por Wi-Fi siempre van en tamaño original",
                Kit.Toggle(s.ReducePhotosBluetooth, v => { s.ReducePhotosBluetooth = v; _host.SaveSettings(); }))));
        st.Children.Add(Kit.Section(p, "CARPETAS COMPARTIDAS · SOLO LECTURA"));
        var sf = _host.SharedFolders();
        var folders = sf.Load().Select(f => Kit.Row(p, f.Name, f.Path, Kit.Plain(p, "Quitar", () => { sf.Save(sf.Load().Where(x => x.Id != f.Id).ToList()); Render(); return Task.CompletedTask; }))).ToList();
        folders.Add(Kit.Row(p, "Añadir carpeta…", null, titleColor: p.Accent, onClick: async () =>
        {
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            if (r.Count > 0 && r[0].TryGetLocalPath() is { } path)
            { var l = sf.Load(); l.Add(new SharedFolder(Guid.NewGuid().ToString("N")[..8], Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)), path)); sf.Save(l); Render(); }
        }));
        st.Children.Add(Kit.Group(p, folders.ToArray()));
        st.Children.Add(Kit.Section(p, "COMANDOS PERMITIDOS"));
        var cmds = _host.Commands().Load().Select(cmd => Kit.Row(p, cmd.Name, $"{cmd.Exec} {string.Join(' ', cmd.Args ?? new())}", cmd.Confirm ? Kit.Value(p, "Pide confirmación") : null)).ToList();
        cmds.Add(Kit.Row(p, "Editar comandos…", "Ejecutable y argumentos fijos, sin shell. Se guardan cifrados", titleColor: p.Accent, onClick: async () =>
        {
            if (await new CommandsEditor(p, _host.Commands()).ShowDialog<bool>(this)) Render();
        }));
        st.Children.Add(Kit.Group(p, cmds.ToArray()));
        st.Children.Add(Kit.Section(p, "ESTE PC"));
        st.Children.Add(Kit.Group(p,
            Kit.Row(p, "Huella", Fingerprint.Pretty(_host.Identity.Fingerprint)),
            Kit.Row(p, BridgeHost.Portable ? "Datos (modo portable)" : "Datos de la aplicación", BridgeHost.DataDir + $" · todo cifrado (AES-256-GCM, clave {(_host.Vault.Protection == "dpapi" ? "protegida para tu usuario de Windows" : _host.Vault.Protection)})", Kit.Plain(p, "Abrir", () => { BridgeHost.OpenPath(BridgeHost.DataDir); return Task.CompletedTask; })),
            Kit.Row(p, "Informe de errores", "Se guarda cifrado; cópialo para enviármelo", Kit.Plain(p, "Copiar", async () => { if (Clipboard != null) { await Clipboard.SetTextAsync(CrashLog.Read() is { Length: > 0 } t ? t : "(sin errores)"); ToastWindow.Show("Informe copiado", "Pégalo donde quieras enviarlo"); } }))));
        return st;
    }

    private void ToastSeconds()
    {
        ToastWindow.Seconds = _host.Settings.ToastSeconds;
        if (_host.Settings.Sounds) Sounds.Notification();
        ToastWindow.Show("WhatsApp", null, "Ana", "Así se verán los avisos de mensajes que lleguen al móvil.", () => { _tab = "notificaciones"; Render(); });
    }

    private Control Activity(Palette p)
    {
        var st = new StackPanel();
        st.Children.Add(Kit.Section(p, "HISTORIAL"));
        List<(DateTime, string)> h; lock (_host.History) h = _host.History.Take(100).ToList();
        st.Children.Add(Kit.Group(p, h.Count == 0 ? new[] { Kit.Row(p, "Sin actividad todavía") } : h.Select(x => Kit.Row(p, x.Item2, null, Kit.Value(p, x.Item1.ToString("dd/MM HH:mm")))).ToArray()));
        string log; lock (_host.LogLines) log = string.Join("\n", _host.LogLines.AsEnumerable().Reverse().Take(200));
        st.Children.Add(Kit.Section(p, "DIAGNÓSTICO"));
        var text = new SelectableTextBlock { Text = log, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.B(p.Secondary), Margin = new Thickness(14, 10) };
        st.Children.Add(Kit.Group(p, Kit.Row(p, "Registro técnico", $"{Environment.OSVersion} · .NET {Environment.Version}", Kit.Plain(p, "Copiar", async () => { if (Clipboard != null) await Clipboard.SetTextAsync(log); })), text));
        return st;
    }

    // ---------------- envío de archivos ----------------

    private async Task PickAndSend(DeviceConnection c, bool folder)
    {
        List<string> paths = folder
            ? (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = true })).Select(f => f.TryGetLocalPath()).OfType<string>().ToList()
            : (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true })).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await SendPaths(c, paths);
    }

    private async Task SendPaths(DeviceConnection c, List<string> paths)
    {
        await Try(async () => { await c.SendFilesAsync(paths); _host.AddHistory($"Enviando {paths.Count} elemento(s) a {c.Device.Name}"); });
        _tab = "archivos"; Render();
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var c = Sel;
        if (c?.Session is null) { ToastWindow.Show("Comunicate", "Selecciona un móvil conectado"); return; }
        var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? new();
        if (paths.Count > 0) await SendPaths(c, paths);
    }

    internal static async Task Try(Func<Task> a)
    {
        try { await a(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or TimeoutException or ProtocolException) { ToastWindow.Show("No se pudo completar", e.Message); }
    }

    private static string Size(long n) => n < 1024 ? $"{n} B" : n < 1 << 20 ? $"{n / 1024.0:F1} KB" : n < 1 << 30 ? $"{n / 1048576.0:F1} MB" : $"{n / 1073741824.0:F2} GB";
}
