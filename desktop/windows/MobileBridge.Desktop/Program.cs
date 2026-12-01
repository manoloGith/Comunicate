using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;

namespace MobileBridge.Desktop;

public static class Program
{
    public static SingleInstance Instance { get; private set; } = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        // «Enviar a» / menú contextual: Comunicate.exe --send ruta1 ruta2…
        var sendPaths = args.Length > 0 && args[0] == "--send" ? args.Skip(1).ToList() : new List<string>();
        Instance = new SingleInstance();
        if (sendPaths.Count > 0) WindowsShell.WriteRequest(sendPaths);
        if (!Instance.IsFirst) { if (sendPaths.Count == 0) SingleInstance.SignalFirst(); return 0; } // la instancia principal se encarga
        try { return AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown); }
        finally { Instance.Dispose(); }
    }
}

public sealed class App : Application
{
    public static BridgeHost Host { get; private set; } = null!;
    private MainWindow? _window;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        // Sigue el tema del sistema; MOBILEBRIDGE_THEME=dark|light lo fuerza.
        RequestedThemeVariant = Environment.GetEnvironmentVariable("MOBILEBRIDGE_THEME") switch
        { "dark" => Avalonia.Styling.ThemeVariant.Dark, "light" => Avalonia.Styling.ThemeVariant.Light, _ => Avalonia.Styling.ThemeVariant.Default };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CrashLog.Install();
        Host = new BridgeHost();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _window = new MainWindow(Host);
            desktop.MainWindow = _window;
            if (!(desktop.Args?.Contains("--minimized") ?? false) && !(desktop.Args?.FirstOrDefault() == "--send")) _window.Show();
            SetupTray(desktop);
            Program.Instance.WatchShowRequests(() => Avalonia.Threading.Dispatcher.UIThread.Post(ShowWindow));
            Program.Instance.WatchSendRequests(() => Avalonia.Threading.Dispatcher.UIThread.Post(async () => await _window!.SendFromShellAsync(WindowsShell.TakeRequests())));
            Host.StartAll();
            Host.StartMedia();
            _ = Task.Run(() => WindowsShell.Apply(Host.Settings.WindowsIntegration));
            // Arrancada desde «Enviar a» sin otra instancia abierta: enviar cuando conecte.
            var pending = WindowsShell.TakeRequests();
            if (pending.Count > 0) Avalonia.Threading.Dispatcher.UIThread.Post(async () => await _window!.SendFromShellAsync(pending));
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var menu = new NativeMenu();
        var open = new NativeMenuItem("Abrir Comunicate"); open.Click += (_, _) => ShowWindow();
        var clip = new NativeMenuItem("Enviar portapapeles al móvil"); clip.Click += async (_, _) => await _window!.SendClipboardToAllAsync();
        var quit = new NativeMenuItem("Salir"); quit.Click += async (_, _) => { await Host.StopAllAsync(); desktop.Shutdown(); };
        menu.Items.Add(open); menu.Items.Add(clip); menu.Items.Add(new NativeMenuItemSeparator()); menu.Items.Add(quit);
        var tray = new TrayIcon { Icon = new WindowIcon(Icons.App()), ToolTipText = "Comunicate", Menu = menu };
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    private void ShowWindow() { _window!.Show(); _window.WindowState = WindowState.Normal; _window.Activate(); }
}

public static class Icons
{
    private static Bitmap? _app;

    /// <summary>Icono de la app (diseño «Puente»), incrustado como recurso.</summary>
    public static Bitmap App()
    {
        if (_app != null) return _app;
        try { using var st = AssetLoader.Open(new Uri("avares://Comunicate/Assets/comunicate-256.png")); return _app = new Bitmap(st); }
        catch (Exception e) when (e is FileNotFoundException or InvalidOperationException or IOException) { return _app = Fallback(); }
    }

    private static Bitmap Fallback()
    {
        const int s = 32;
        var wb = new WriteableBitmap(new PixelSize(s, s), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = wb.Lock();
        var arr = Enumerable.Repeat(unchecked((int)0xFF2F6FEB), s * s).ToArray();
        System.Runtime.InteropServices.Marshal.Copy(arr, 0, fb.Address, arr.Length);
        return wb;
    }
}
