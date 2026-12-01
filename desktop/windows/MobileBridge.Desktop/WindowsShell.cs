using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace MobileBridge.Desktop;

/// <summary>
/// Integración con el Explorador de Windows sin instalador ni permisos de administrador (todo en el perfil del usuario):
/// - «Enviar a» → «Comunicate (móvil)»: acceso directo en %APPDATA%\Microsoft\Windows\SendTo.
/// - Menú contextual «Enviar al móvil con Comunicate» para archivos y carpetas (HKCU\Software\Classes).
/// El panel «Compartir» de Windows 11 requiere una app empaquetada (MSIX), no disponible en modo portable.
/// </summary>
public static class WindowsShell
{
    private const string Verb = "ComunicateEnviar";
    private static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Comunicate.exe");
    private static string SendToLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "SendTo", "Comunicate (móvil).lnk");

    public static void Apply(bool enabled)
    {
        if (!OperatingSystem.IsWindows() || !Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
        try { if (enabled) Install(); else Uninstall(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception) { CrashLog.Write("shell", e); }
    }

    [SupportedOSPlatform("windows")]
    private static void Install()
    {
        // Menú contextual (archivos y carpetas). Con varios elementos, Explorer abre una instancia por elemento:
        // la instancia única los reúne y los envía juntos.
        foreach (var cls in new[] { @"Software\Classes\*\shell\" + Verb, @"Software\Classes\Directory\shell\" + Verb })
        {
            using var k = Registry.CurrentUser.CreateSubKey(cls);
            k.SetValue("MUIVerb", "Enviar al móvil con Comunicate");
            k.SetValue("Icon", $"\"{Exe}\",0");
            using var cmd = k.CreateSubKey("command");
            cmd.SetValue("", $"\"{Exe}\" --send \"%1\"");
        }
        // «Enviar a»: acceso directo creado con el objeto COM de Windows Script Host (vía PowerShell, sin dependencias).
        var link = SendToLink.Replace("'", "''");
        var target = Exe.Replace("'", "''");
        var ps = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{link}');$s.TargetPath='{target}';$s.Arguments='--send';$s.IconLocation='{target},0';$s.Description='Enviar al móvil con Comunicate';$s.Save()";
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", ps }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        p?.WaitForExit(15_000);
    }

    [SupportedOSPlatform("windows")]
    private static void Uninstall()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\*\shell\" + Verb, false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Directory\shell\" + Verb, false);
        if (File.Exists(SendToLink)) File.Delete(SendToLink);
    }

    // ---- Peticiones de envío entre instancias ----

    public static string RequestPattern => "send-*.req";

    /// <summary>Segunda instancia lanzada desde «Enviar a»/menú: deja la petición a la instancia principal.</summary>
    public static void WriteRequest(IEnumerable<string> paths)
    {
        var list = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToList();
        if (list.Count == 0) return;
        Directory.CreateDirectory(BridgeHost.DataDir);
        // Las rutas se guardan cifradas con la bóveda de la app (la instancia principal la abre con la misma clave).
        var tmp = Path.Combine(BridgeHost.DataDir, $"send-{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tmp, BridgeHost.AppVault.Encrypt(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(list))));
        File.Move(tmp, Path.ChangeExtension(tmp, ".req"));
    }

    /// <summary>Lee y borra las peticiones pendientes.</summary>
    public static List<string> TakeRequests()
    {
        var all = new List<string>();
        if (!Directory.Exists(BridgeHost.DataDir)) return all;
        foreach (var f in Directory.GetFiles(BridgeHost.DataDir, RequestPattern))
        {
            try { all.AddRange(JsonSerializer.Deserialize<List<string>>(BridgeHost.AppVault.Decrypt(File.ReadAllBytes(f))) ?? new()); File.Delete(f); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { try { File.Delete(f); } catch (IOException) { } }
        }
        return all.Distinct().ToList();
    }
}
