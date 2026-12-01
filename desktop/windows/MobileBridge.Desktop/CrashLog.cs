using System.Text;
using MobileBridge.Core;

namespace MobileBridge.Desktop;

/// <summary>
/// Informe de errores local (sin contenido de notificaciones ni claves: tipo, mensaje y pila). Se guarda en
/// la carpeta de datos para poder diagnosticar cierres inesperados.
/// </summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private static TextStore Store => new(System.IO.Path.Combine(BridgeHost.DataDir, "errores.mbe"), BridgeHost.AppVault, System.IO.Path.Combine(BridgeHost.DataDir, "errores.log"));

    /// <summary>Añade el error al informe, que se guarda cifrado (errores.mbe); se conservan las últimas 2000 líneas.</summary>
    public static void Write(string where, Exception e)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(BridgeHost.DataDir);
                var sb = new StringBuilder(Store.Read() ?? "");
                sb.AppendLine($"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{where}] {Environment.OSVersion} .NET {Environment.Version}");
                sb.AppendLine(Sanitize(e.ToString()));
                var lines = sb.ToString().Split('\n');
                Store.Write(lines.Length > 2000 ? string.Join('\n', lines.TakeLast(2000)) : sb.ToString());
            }
        }
        catch (Exception) { /* el informe nunca debe provocar otro error */ }
    }

    public static string Read() { try { lock (Gate) return Store.Read() ?? ""; } catch (Exception) { return ""; } }

    // Los mensajes de excepción no deberían llevar contenido, pero por si acaso se recortan las líneas largas.
    private static string Sanitize(string s) => string.Join('\n', s.Split('\n').Select(l => l.Length > 400 ? l[..400] + "…" : l));

    /// <summary>Captura errores no controlados: los de la interfaz se registran y la app sigue abierta.</summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception e) Write("fatal", e); };
        TaskScheduler.UnobservedTaskException += (_, a) => { Write("task", a.Exception); a.SetObserved(); };
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, a) => { Write("ui", a.Exception); a.Handled = true; };
    }
}
