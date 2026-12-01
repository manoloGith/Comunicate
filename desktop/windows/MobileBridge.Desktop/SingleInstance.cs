namespace MobileBridge.Desktop;

/// <summary>
/// Garantiza una sola instancia por usuario (dos instancias con la misma identidad competirían
/// por la conexión con el móvil). Una segunda ejecución pide a la primera que muestre su ventana y sale.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly FileStream? _lock;
    private FileSystemWatcher? _watcher;
    private static string LockPath => Path.Combine(BridgeHost.DataDir, "instance.lock");
    private static string ShowPath => Path.Combine(BridgeHost.DataDir, "show.request");
    public bool IsFirst => _lock != null;

    public SingleInstance()
    {
        Directory.CreateDirectory(BridgeHost.DataDir);
        try { _lock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { _lock = null; }
    }

    /// <summary>Segunda instancia: avisa a la primera.</summary>
    public static void SignalFirst() { try { File.WriteAllBytes(ShowPath, Array.Empty<byte>()); File.SetLastWriteTimeUtc(ShowPath, DateTime.UtcNow); } catch (IOException) { } } // solo una señal: sin contenido

    /// <summary>Primera instancia: ejecuta <paramref name="onShow"/> cuando otra ejecución lo pide.</summary>
    public void WatchShowRequests(Action onShow)
    {
        _watcher = new FileSystemWatcher(BridgeHost.DataDir, Path.GetFileName(ShowPath)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime };
        _watcher.Changed += (_, _) => onShow(); _watcher.Created += (_, _) => onShow();
        _watcher.EnableRaisingEvents = true;
    }

    private FileSystemWatcher? _sendWatcher;

    /// <summary>Avisa cuando otra ejecución deja archivos para enviar («Enviar a», menú contextual).</summary>
    public void WatchSendRequests(Action onRequest)
    {
        _sendWatcher = new FileSystemWatcher(BridgeHost.DataDir, WindowsShell.RequestPattern) { NotifyFilter = NotifyFilters.FileName };
        _sendWatcher.Renamed += (_, _) => onRequest(); _sendWatcher.Created += (_, _) => onRequest();
        _sendWatcher.EnableRaisingEvents = true;
    }

    public void Dispose() { _watcher?.Dispose(); _sendWatcher?.Dispose(); _lock?.Dispose(); }
}
