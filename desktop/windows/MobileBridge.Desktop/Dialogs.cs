using Avalonia.Platform.Storage;
using Avalonia.Controls.Primitives;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MobileBridge.Core;

namespace MobileBridge.Desktop;

internal static class DialogStyle
{
    public static Palette P(Window w) => new(Application.Current?.ActualThemeVariant == ThemeVariant.Dark);
}

/// <summary>Hoja de confirmación al estilo macOS: icono, título, texto y botones a la derecha.</summary>
public sealed class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string text, string ok, string? big = null)
    {
        var p = DialogStyle.P(this);
        Title = "Comunicate"; Width = 420; SizeToContent = SizeToContent.Height; CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.B(p.Card); FontFamily = Palette.Font; Icon = new WindowIcon(Icons.App());
        var yes = Kit.Primary(p, ok, () => { Close(true); return Task.CompletedTask; });
        var no = Kit.Plain(p, "Cancelar", () => { Close(false); return Task.CompletedTask; });
        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 18), Spacing = 8 };
        body.Children.Add(new Image { Source = Icons.App(), Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Left });
        body.Children.Add(Kit.Text(title, 15, p.Label, FontWeight.Bold));
        if (big != null) { var b = Kit.Text(big, 40, p.Label, FontWeight.Bold); b.LetterSpacing = 6; b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, 6); body.Children.Add(b); }
        body.Children.Add(Kit.Text(text, 13, p.Secondary));
        var buttons = Kit.HStack(8, no, yes); buttons.HorizontalAlignment = HorizontalAlignment.Right; buttons.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(buttons);
        Content = body;
    }
}

/// <summary>Editor de la lista de comandos permitidos. El archivo está cifrado, así que se edita aquí y se valida al guardar.</summary>
public sealed class CommandsEditor : Window
{
    public CommandsEditor(Palette p, MobileBridge.Core.Features.CommandRunner runner)
    {
        Title = "Comunicate · Comandos permitidos"; Width = 640; Height = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.B(p.Card); FontFamily = Palette.Font; Icon = new WindowIcon(Icons.App());
        var box = new TextBox { Text = runner.RawJson(), AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace"), FontSize = 12.5, MinHeight = 320 };
        var error = Kit.Text("", 12.5, p.Red);
        var save = Kit.Primary(p, "Guardar", () =>
        {
            if (runner.SaveRaw(box.Text ?? "") is { } err) { error.Text = err; return Task.CompletedTask; }
            Close(true); return Task.CompletedTask;
        });
        var cancel = Kit.Plain(p, "Cancelar", () => { Close(false); return Task.CompletedTask; });
        var buttons = Kit.HStack(8, cancel, save); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var help = Kit.Text("Cada comando: id, name, exec (ejecutable), args (lista fija) y confirm (pedir confirmación en el PC). Sin shell: no se interpretan tuberías ni variables.", 12, p.Secondary);
        var dock = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(help, Dock.Top); help.Margin = new Thickness(0, 0, 0, 10); dock.Children.Add(help);
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { error, buttons } };
        DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
        dock.Children.Add(box);
        Content = dock;
    }
}

/// <summary>Busca móviles (difusión UDP, mDNS, puerta de enlace) o usa una IP y empareja con código de 6 dígitos.</summary>
public sealed class PairDialog : Window
{
    private readonly BridgeHost _host;
    private readonly StackPanel _list = new();
    private readonly TextBlock _status;
    private readonly Palette _p;

    public PairDialog(BridgeHost host)
    {
        _host = host; _p = DialogStyle.P(this);
        Title = "Emparejar móvil"; Width = 540; Height = 560; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.B(_p.Bg); FontFamily = Palette.Font; Icon = new WindowIcon(Icons.App());
        _status = Kit.Text("", 12.5, _p.Secondary);
        var manual = new TextBox { Watermark = "IP del móvil, p. ej. 192.168.43.1", Width = 260, FontFamily = Palette.Font };
        var go = Kit.Primary(_p, "Emparejar", async () => { if (!string.IsNullOrWhiteSpace(manual.Text)) await Pair(manual.Text.Trim(), Protocol.DefaultTcpPort, manual.Text.Trim()); });
        var rescan = Kit.Plain(_p, "Buscar de nuevo", Scan);
        var top = new StackPanel { Spacing = 0 };
        top.Children.Add(Kit.LargeTitle(_p, "Emparejar móvil"));
        var steps = Kit.Text("Activa el punto de acceso en el móvil, conecta este PC a esa red y abre Comunicate en el móvil. Si el Wi-Fi no sirve (p. ej. VPN), empareja antes el móvil en el Bluetooth de Windows: aparecerá aquí como «Bluetooth».", 13, _p.Secondary);
        steps.Margin = new Thickness(0, 4, 0, 0); top.Children.Add(steps);
        top.Children.Add(Kit.Section(_p, "MÓVILES ENCONTRADOS"));
        var listBox = new Border { Child = new ScrollViewer { Content = _list, MaxHeight = 220 }, Background = Palette.B(_p.Card), CornerRadius = new CornerRadius(10), BorderBrush = Palette.B(_p.Separator), BorderThickness = new Thickness(1), MinHeight = 60 };
        top.Children.Add(listBox);
        var st = Kit.HStack(10, rescan, _status); st.Margin = new Thickness(0, 8, 0, 0); top.Children.Add(st);
        top.Children.Add(Kit.Section(_p, "O ESCRIBE SU DIRECCIÓN"));
        top.Children.Add(Kit.Group(_p, Kit.Row(_p, "Dirección IP", null, Kit.HStack(8, manual, go))));
        Content = new ScrollViewer { Content = new Border { Child = top, Padding = new Thickness(24, 18, 24, 24) } };
        Opened += async (_, _) => await Scan();
    }

    private async Task Scan()
    {
        _list.Children.Clear(); _status.Text = "Buscando…";
        var t = TimeSpan.FromSeconds(3);
        // Teléfonos emparejados en el Bluetooth del sistema (alternativa cuando el Wi-Fi no sirve).
        var btTask = _host.Bluetooth is { Available: true } bt && _host.Settings.Bluetooth
            ? Task.Run(async () => { try { return await bt.PairedDevicesAsync(CancellationToken.None); } catch (Exception) { return (IReadOnlyList<BtDevice>)Array.Empty<BtDevice>(); } })
            : Task.FromResult((IReadOnlyList<BtDevice>)Array.Empty<BtDevice>());
        var r = await Task.WhenAll(UdpBroadcastDiscovery.RunAsync(t), MdnsDiscovery.RunAsync(t), GatewayProbe.RunAsync(t));
        var all = r.SelectMany(x => x).GroupBy(c => (c.Address.ToString(), c.Port)).Select(g => g.OrderBy(c => c.Name == null).First()).ToList();
        var bts = await btTask;
        _status.Text = all.Count + bts.Count == 0 ? "No se encontró ningún móvil. Escribe su IP abajo o empareja el móvil en el Bluetooth de Windows." : $"{all.Count + bts.Count} encontrado(s)";
        foreach (var b in bts)
        {
            if (_list.Children.Count > 0) _list.Children.Add(new Border { Height = 1, Background = Palette.B(_p.Separator), Margin = new Thickness(14, 0, 0, 0) });
            var known = _host.Registry.All().Any(d => d.BluetoothId == b.Id);
            _list.Children.Add(Kit.Row(_p, b.Name, "Bluetooth" + (known ? " · ya emparejado" : " · más lento que el Wi-Fi"),
                Kit.Primary(_p, "Emparejar", () => PairBluetooth(b)), _p.Accent));
        }
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (_list.Children.Count > 0) _list.Children.Add(new Border { Height = 1, Background = Palette.B(_p.Separator), Margin = new Thickness(14, 0, 0, 0) });
            var known = _host.Registry.All().Any(d => c.ShortFingerprint != null && d.Fingerprint.StartsWith(c.ShortFingerprint));
            _list.Children.Add(Kit.Row(_p, c.Name ?? "Dispositivo", $"{c.Address}:{c.Port}{(known ? " · ya emparejado" : "")}",
                Kit.Primary(_p, "Emparejar", () => Pair(c.Address.ToString(), c.Port, c.Name ?? c.Address.ToString())), _p.Green));
        }
    }

    private async Task<bool> ConfirmCode(string code)
    {
        var tcs = new TaskCompletionSource<bool>();
        await Dispatcher.UIThread.InvokeAsync(async () => tcs.TrySetResult(await new ConfirmDialog("¿Coincide el código?",
            "Comprueba que el móvil muestra exactamente este código y acepta también allí.", "Coincide", $"{code[..3]} {code[3..]}").ShowDialog<bool>(this)));
        return await tcs.Task;
    }

    private Task PairBluetooth(BtDevice b) => Pair(b.Name + " (Bluetooth, puede tardar unos segundos)", () =>
        Pairing.PairOverBluetoothAsync(_host.Identity, _host.Registry, _host.Bluetooth!, b, ConfirmCode));

    private Task Pair(string host, int port, string label) => Pair(label, () => Pairing.PairAsync(_host.Identity, _host.Registry, host, port, ConfirmCode));

    private async Task Pair(string label, Func<Task<(PairResultBody, PairedDevice?)>> run)
    {
        _status.Text = $"Conectando con {label}…";
        try
        {
            var (res, dev) = await run();
            if (res.Ok && dev != null)
            {
                _host.StartDevice(dev.Fingerprint);
                _host.AddHistory($"Emparejado con {dev.Name}");
                ToastWindow.Show("Emparejado", dev.Name);
                Close();
            }
            else _status.Text = res.Reason switch
            {
                "rejected_by_peer" => "Rechazado en el móvil.", "rejected_by_you" => "Indicaste que el código no coincide: no se ha emparejado.",
                "busy" => "El móvil está atendiendo otro emparejamiento.", "rate_limited" => "Demasiados intentos; espera un minuto.",
                _ => $"No se pudo emparejar ({res.Reason}).",
            };
        }
        catch (ConnectException e) { _status.Text = e.Stage == ConnectStage.Tls ? $"Error TLS: {e.Message}. Este PC necesita TLS 1.3 (Windows 11 o posterior)." : $"No se pudo conectar ({e.Stage}): {e.Message}. Si es por Bluetooth: Comunicate abierto en el móvil, Bluetooth encendido y permiso «Dispositivos cercanos»."; }
        catch (Exception e) when (e is IOException or TimeoutException or ProtocolException) { _status.Text = $"Error: {e.Message}"; }
        catch (Exception e) { CrashLog.Write("pair", e); _status.Text = $"Error: {e.Message}"; }
    }
}

/// <summary>
/// Aviso tipo banner de macOS (esquina superior derecha): icono de la app, título, remitente y texto.
/// Dura <see cref="Seconds"/> segundos, no se cierra mientras el ratón está encima y, al pulsarlo,
/// ejecuta su acción (p. ej. abrir la conversación).
/// </summary>
public sealed class ToastWindow : Window
{
    private static readonly List<ToastWindow> Open = new();
    public static int Seconds { get; set; } = 10;
    private DispatcherTimer? _timer;

    private ToastWindow(string appName, Avalonia.Media.Imaging.Bitmap? icon, string title, string body, Action? onClick)
    {
        var p = new Palette(Application.Current?.ActualThemeVariant == ThemeVariant.Dark);
        SystemDecorations = SystemDecorations.None; Topmost = true; ShowActivated = false; ShowInTaskbar = false; CanResize = false;
        Width = 430; SizeToContent = SizeToContent.Height; Background = Brushes.Transparent; TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        FontFamily = Palette.Font;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(AppBadge.Make(appName, 22, icon));
        var app = Kit.Text(appName.ToUpperInvariant(), 11.5, p.Secondary, FontWeight.SemiBold, false); app.Margin = new Thickness(8, 0, 0, 0); app.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(app, 1); header.Children.Add(app);
        var now = Kit.Text("ahora", 11.5, p.Secondary, wrap: false); now.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(now, 2); header.Children.Add(now);
        var t = Kit.Text(title, 15, p.Label, FontWeight.Bold, false); t.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = Kit.Text(body, 14, p.Label); b.MaxLines = 4; b.TextTrimming = TextTrimming.CharacterEllipsis; b.Margin = new Thickness(0, 2, 0, 0);
        var stack = new StackPanel { Children = { header, t, b } };
        if (onClick != null) { var hint = Kit.Text("Pulsa para abrir", 11.5, p.Accent); hint.Margin = new Thickness(0, 8, 0, 0); stack.Children.Add(hint); }
        Content = new Border
        {
            Child = stack, Padding = new Thickness(16, 14), CornerRadius = new CornerRadius(16), Margin = new Thickness(8),
            Background = Palette.B(p.Dark ? Color.FromArgb(248, 44, 44, 46) : Color.FromArgb(250, 250, 250, 252)),
            BorderBrush = Palette.B(p.Separator), BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, OffsetY = 4, Color = Color.FromArgb(70, 0, 0, 0) }),
        };
        PointerPressed += (_, _) => { onClick?.Invoke(); Close(); };
        PointerEntered += (_, _) => _timer?.Stop();
        PointerExited += (_, _) => Arm(4);
    }

    private void Arm(int seconds)
    {
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _timer.Tick += (_, _) => { _timer?.Stop(); if (IsVisible) Close(); };
        _timer.Start();
    }

    public static void Show(string title, string body) => Show("Comunicate", Icons.App(), title, body, null);

    public static void Show(string appName, Avalonia.Media.Imaging.Bitmap? icon, string title, string body, Action? onClick)
    {
        // Máximo 4 avisos: se quitan de la lista ANTES de cerrarlos (Close no garantiza el evento Closed al instante).
        while (Open.Count >= 4) { var oldest = Open[0]; Open.RemoveAt(0); try { oldest.Close(); } catch (InvalidOperationException) { } }
        var w = new ToastWindow(appName, icon, title, body.Length > 400 ? body[..400] + "…" : body, onClick);
        w.Opened += (_, _) => Relayout();
        w.Closed += (_, _) => { Open.Remove(w); Relayout(); };
        Open.Add(w);
        w.Show();
        w.Arm(Seconds);
    }

    private static void Relayout()
    {
        int y = 0;
        foreach (var w in Open.ToList())
        {
            var screen = w.Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1280, 720);
            var scale = w.Screens.Primary?.Scaling ?? 1;
            w.Position = new PixelPoint(screen.Right - (int)(w.Width * scale) - 8, screen.Y + 8 + y);
            y += (int)(w.Bounds.Height * scale) + 2;
        }
    }
}

/// <summary>Insignia circular con la inicial de la app y un color estable por app.</summary>
public static class AppBadge
{
    private static readonly Dictionary<string, Color> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WhatsApp"] = Color.FromRgb(37, 211, 102), ["WhatsApp Business"] = Color.FromRgb(37, 211, 102), ["Telegram"] = Color.FromRgb(42, 171, 238),
        ["Llamadas"] = Color.FromRgb(52, 199, 89), ["Gmail"] = Color.FromRgb(234, 67, 53), ["Instagram"] = Color.FromRgb(225, 48, 108),
        ["Messenger"] = Color.FromRgb(0, 132, 255), ["Signal"] = Color.FromRgb(58, 118, 240), ["Comunicate"] = Color.FromRgb(0, 122, 255),
    };
    private static readonly Color[] Fallback = { Color.FromRgb(255, 149, 0), Color.FromRgb(175, 82, 222), Color.FromRgb(88, 86, 214), Color.FromRgb(255, 45, 85), Color.FromRgb(90, 200, 250), Color.FromRgb(162, 132, 94) };

    /// <summary>Círculo con la silueta de una persona (avatar de llamada o de contacto).</summary>
    public static Control Person(double size, Color bg)
    {
        var fg = Color.FromArgb(235, 255, 255, 255);
        var head = new Avalonia.Controls.Shapes.Ellipse { Width = size * 0.36, Height = size * 0.36, Fill = Palette.B(fg) };
        // Hombros: geometría construida con coordenadas numéricas (no con texto, que depende del separador decimal del idioma).
        var shoulders = new StreamGeometry();
        using (var g = shoulders.Open())
        {
            g.BeginFigure(new Point(0, size * 0.30), true);
            g.CubicBezierTo(new Point(0, size * 0.10), new Point(size * 0.14, 0), new Point(size * 0.31, 0));
            g.CubicBezierTo(new Point(size * 0.48, 0), new Point(size * 0.62, size * 0.10), new Point(size * 0.62, size * 0.30));
            g.EndFigure(true);
        }
        var body = new Avalonia.Controls.Shapes.Path { Fill = Palette.B(fg), Data = shoulders };
        var canvas = new Canvas { Width = size, Height = size };
        Canvas.SetLeft(head, size * 0.32); Canvas.SetTop(head, size * 0.17);
        Canvas.SetLeft(body, size * 0.19); Canvas.SetTop(body, size * 0.58);
        canvas.Children.Add(head); canvas.Children.Add(body);
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), ClipToBounds = true,
            Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromRgb((byte)Math.Min(255, bg.R + 40), (byte)Math.Min(255, bg.G + 40), (byte)Math.Min(255, bg.B + 40)), 0), new GradientStop(bg, 1) } },
            Child = canvas };
    }

    public static Color ColorFor(string name) => Known.TryGetValue(name, out var c) ? c : Fallback[(int)((uint)name.Aggregate(17, (h, ch) => unchecked(h * 31 + ch)) % (uint)Fallback.Length)];

    /// <summary>Icono real de la app si se tiene; si no, inicial sobre color.</summary>
    public static Control Make(string name, double size, Avalonia.Media.Imaging.Bitmap? icon) => icon is null ? Make(name, size)
        : new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24), ClipToBounds = true, Child = new Image { Source = icon, Width = size, Height = size } };

    public static Control Make(string name, double size) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), Background = Palette.B(ColorFor(name)),
        Child = new TextBlock { Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?", Foreground = Brushes.White, FontWeight = FontWeight.Bold, FontSize = size * 0.55,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = Palette.Font },
    };
}

/// <summary>Aviso de llamada entrante: grande, permanece hasta que se cierra, con silenciar y acciones.</summary>
public sealed class CallWindow : Window
{
    private readonly TextBlock _state;
    public string Key { get; }

    public CallWindow(Palette p, string device, MobileBridge.Core.Features.CallIncoming call, Avalonia.Media.Imaging.Bitmap? appIcon, Func<Task> silence, Func<string, Task> action)
    {
        Key = call.Key;
        SystemDecorations = SystemDecorations.None; Topmost = true; ShowInTaskbar = true; CanResize = false; Title = $"Llamada de {call.Caller}";
        Width = 420; SizeToContent = SizeToContent.Height; Background = Brushes.Transparent; TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        FontFamily = Palette.Font; Icon = new WindowIcon(Icons.App());
        _state = Kit.Text($"Llamada entrante · {call.AppName}", 13, p.Secondary, FontWeight.SemiBold);
        var avatar = AppBadge.Person(84, Color.FromRgb(142, 142, 147));
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        var appRow = Kit.HStack(6, AppBadge.Make(call.AppName, 18, appIcon), _state);
        appRow.HorizontalAlignment = HorizontalAlignment.Center;
        var name = Kit.Text(call.Caller, 24, p.Label, FontWeight.Bold); name.HorizontalAlignment = HorizontalAlignment.Center; name.TextAlignment = TextAlignment.Center;
        _state.HorizontalAlignment = HorizontalAlignment.Center;
        var sub = Kit.Text($"{call.Text ?? ""}  ·  {device}".Trim(' ', '·'), 12.5, p.Secondary); sub.HorizontalAlignment = HorizontalAlignment.Center;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        void Add(Button b) { b.Margin = new Thickness(4); b.FontSize = 14; b.Padding = new Thickness(16, 9); buttons.Children.Add(b); }
        var mute = Kit.Primary(p, "", async () => { Sounds.StopCall(); await silence(); _state.Text = "Móvil silenciado"; });
        mute.Content = Kit.HStack(8, BellSlash(16), new TextBlock { Text = "Silenciar", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Add(mute);
        // Solo Silenciar, Rechazar (si la app lo ofrece) y Cerrar. Rechazar cierra el aviso sin más mensajes.
        var decline = (call.Actions ?? new()).FirstOrDefault(a => IsDecline(a.Title));
        if (decline != null) Add(Kit.Destructive(p, "Rechazar", async () => { Sounds.StopCall(); await action(decline.Id); Close(); }));
        Add(Kit.Plain(p, "Cerrar", () => { Close(); return Task.CompletedTask; }));
        Content = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(22, 22, 22, 16), CornerRadius = new CornerRadius(20),
            Background = Palette.B(p.Dark ? Color.FromArgb(250, 44, 44, 46) : Color.FromArgb(252, 252, 252, 254)),
            BorderBrush = Palette.B(p.Separator), BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 24, OffsetY = 6, Color = Color.FromArgb(90, 0, 0, 0) }),
            Child = new StackPanel { Spacing = 6, Children = { avatar, name, appRow, sub, buttons } },
        };
        Opened += (_, _) =>
        {
            var screen = Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1280, 720);
            var scale = Screens.Primary?.Scaling ?? 1;
            // Arriba en el centro, para no taparse con los avisos (que van a la derecha).
            Position = new PixelPoint(screen.X + (screen.Width - (int)(Bounds.Width * scale)) / 2, screen.Y + 8);
        };
        Closed += (_, _) => Sounds.StopCall();
    }

    public void SetState(string text) => _state.Text = text;

    private static bool IsDecline(string title)
    {
        var t = title.ToLowerInvariant();
        return t.Contains("rechaz") || t.Contains("declin") || t.Contains("colgar") || t.Contains("cortar") || t.Contains("reject") || t.Contains("decline") || t.Contains("ignorar");
    }

    /// <summary>Icono de campana tachada dibujado (silenciar).</summary>
    private static Control BellSlash(double s) => new Avalonia.Controls.Shapes.Path
    {
        Stroke = Brushes.White, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, Width = s, Height = s, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
        Data = Geometry.Parse("M 6,17 L 6,11 C 6,7.5 8.5,5 12,5 C 15.5,5 18,7.5 18,11 L 18,17 L 20,19 L 4,19 L 6,17 M 10,21 C 10.5,22 13.5,22 14,21 M 3,3 L 21,21"),
    };
}

/// <summary>Visor de imagen de una notificación (en memoria); «Guardar como…» la escribe donde elija el usuario.</summary>
public sealed class ImageViewer : Window
{
    public ImageViewer(Palette p, Avalonia.Media.Imaging.Bitmap bmp, byte[] jpeg, string title)
    {
        Title = title; Icon = new WindowIcon(Icons.App()); FontFamily = Palette.Font; Background = Palette.B(p.Dark ? Colors.Black : Color.FromRgb(240, 240, 242));
        Width = Math.Min(900, Math.Max(360, bmp.PixelSize.Width + 40)); Height = Math.Min(760, Math.Max(300, bmp.PixelSize.Height + 110));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var save = Kit.Primary(p, "Guardar como…", async () =>
        {
            var f = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { SuggestedFileName = $"comunicate-{DateTime.Now:yyyyMMdd-HHmmss}.jpg", DefaultExtension = "jpg" });
            if (f?.TryGetLocalPath() is { } path) { await File.WriteAllBytesAsync(path, jpeg); ToastWindow.Show("Imagen guardada", path); }
        });
        var close = Kit.Plain(p, "Cerrar", () => { Close(); return Task.CompletedTask; });
        var bar = Kit.HStack(8, close, save); bar.HorizontalAlignment = HorizontalAlignment.Right; bar.Margin = new Thickness(12);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom); dock.Children.Add(bar);
        dock.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(12, 12, 12, 0) });
        Content = dock;
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }
}

/// <summary>Selector de emoticonos para la respuesta (inserta en la posición del cursor).</summary>
public static class EmojiPicker
{
    private static readonly (string Name, string Emojis)[] Groups =
    {
        ("Caras", "😀😃😄😁😆😅😂🤣😊😇🙂😉😍🥰😘😋😛😜🤪😎🤩🥳😏😒😞😔😟😕🙁😣😖😫😩🥺😢😭😤😠😡🤯😳😱😨😰🤗🤔🤭🤫😶😐😬🙄😯😮😴🤤😪😵🤐🥴🤢🤮🤧😷🤒🤕"),
        ("Gestos", "👍👎👌✌️🤞🤟🤘🤙👈👉👆👇☝️✋🤚🖐️🖖👋🤝🙏👏🙌👐🤲💪✍️"),
        ("Corazones", "❤️🧡💛💚💙💜🖤🤍🤎💔❣️💕💞💓💗💖💘💝"),
        ("Objetos", "🎉🎊🎁🎂🍰☕🍺🍷🍕🍔⚽🏆📷📞💻📱📎📌📅⏰💡🔥⭐✨🌞🌙🌧️❄️🚗✈️🏠"),
        ("Símbolos", "✅❌⚠️❓❗💯🆗🆕🔝➡️⬅️⬆️⬇️🔁🔔🔕💤"),
    };

    public static Button Make(Palette p, TextBox target)
    {
        var tabs = new TabControl { Width = 340, Height = 250, Padding = new Thickness(0) };
        foreach (var (name, emojis) in Groups)
        {
            var wrap = new WrapPanel();
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(emojis);
            while (e.MoveNext())
            {
                var em = (string)e.Current;
                var b = new Button { Content = em, FontSize = 20, Padding = new Thickness(4, 0), Margin = new Thickness(1), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    FontFamily = new FontFamily("Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji, sans-serif") };
                b.Click += (_, _) =>
                {
                    var t = target.Text ?? ""; var i = Math.Clamp(target.CaretIndex, 0, t.Length);
                    target.Text = t.Insert(i, em); target.CaretIndex = i + em.Length; target.Focus();
                };
                wrap.Children.Add(b);
            }
            tabs.Items.Add(new TabItem { Header = new TextBlock { Text = name, FontSize = 12.5, FontFamily = Palette.Font }, Content = new ScrollViewer { Content = wrap } });
        }
        var btn = new Button { Content = "😊", FontSize = 17, Padding = new Thickness(10, 3), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(0),
            Background = Palette.B(p.Fill), FontFamily = new FontFamily("Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji, sans-serif") };
        ToolTip.SetTip(btn, "Insertar emoticono");
        btn.Flyout = new Flyout { Content = tabs, Placement = PlacementMode.TopEdgeAlignedLeft };
        return btn;
    }
}

/// <summary>Enlaces dentro del texto de una notificación: botones que abren el navegador (solo http/https).</summary>
public static class Links
{
    private static readonly System.Text.RegularExpressions.Regex Url = new(@"https?://[^\s<>""]+", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static Control? For(Palette p, string text, bool onAccent = false)
    {
        var urls = Url.Matches(text).Select(m => m.Value.TrimEnd('.', ',', ')', ';', '!', '?')).Distinct().Take(4).ToList();
        if (urls.Count == 0) return null;
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var u in urls)
        {
            var label = Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Host + (uri.AbsolutePath.Length > 1 ? Shorten(uri.AbsolutePath) : "") : u;
            var b = new Button { Content = new TextBlock { Text = "🔗 " + label, TextDecorations = TextDecorations.Underline, Foreground = Palette.B(onAccent ? Colors.White : p.Accent), FontSize = 12.5, FontFamily = Palette.Font },
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
            ToolTip.SetTip(b, u);
            b.Click += (_, _) => BridgeHost.OpenUrl(u);
            panel.Children.Add(b);
        }
        return panel;
    }

    private static string Shorten(string path) => path.Length > 28 ? path[..28] + "…" : path;
}
