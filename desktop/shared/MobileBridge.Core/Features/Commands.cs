using System.Diagnostics;
using System.Text.Json;

namespace MobileBridge.Core.Features;

/// <summary>Comando permitido. Se ejecuta sin shell, con argumentos fijos: no hay shell remota.</summary>
public sealed record CommandDef(string Id, string Name, string Exec, List<string>? Args = null, bool Confirm = true);

public sealed class CommandRunner
{
    private readonly TextStore _store;
    /// <param name="vault">Si se indica, la lista se guarda cifrada (y se migra <paramref name="legacyPlain"/>).</param>
    public CommandRunner(string path, LocalVault? vault = null, string? legacyPlain = null) { _store = new TextStore(path, vault, legacyPlain); }

    public List<CommandDef> Load()
    {
        var text = _store.Read();
        if (text == null) { WriteExample(); text = _store.Read(); }
        try { return JsonSerializer.Deserialize<List<CommandDef>>(text!, Protocol.Json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>JSON actual (para editarlo dentro de la app: el archivo está cifrado).</summary>
    public string RawJson() { Load(); return _store.Read() ?? "[]"; }

    /// <summary>Valida y guarda el JSON editado. Devuelve un mensaje de error o null si se guardó.</summary>
    public string? SaveRaw(string json)
    {
        List<CommandDef>? list;
        try { list = JsonSerializer.Deserialize<List<CommandDef>>(json, Protocol.Json); }
        catch (JsonException e) { return "JSON no válido: " + e.Message; }
        if (list == null) return "La lista está vacía o no es válida";
        if (list.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Exec))) return "Cada comando necesita id, name y exec";
        if (list.GroupBy(c => c.Id).Any(g => g.Count() > 1)) return "Hay ids repetidos";
        _store.Write(JsonSerializer.Serialize(list, new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));
        return null;
    }

    private void WriteExample()
    {
        var example = OperatingSystem.IsWindows()
            ? new List<CommandDef> { new("lock", "Bloquear sesión", "rundll32.exe", new() { "user32.dll,LockWorkStation" }, false),
                                     new("notepad", "Abrir Bloc de notas", "notepad.exe", null, false) }
            : new List<CommandDef> { new("lock", "Bloquear sesión", "loginctl", new() { "lock-session" }, false) };
        _store.Write(JsonSerializer.Serialize(example, new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));
    }

    public List<CommandInfo> Public() => Load().Select(c => new CommandInfo(c.Id, c.Name, c.Confirm)).ToList();

    public async Task<CommandResult> RunAsync(string id, Func<CommandDef, Task<bool>> confirm)
    {
        var def = Load().FirstOrDefault(c => c.Id == id);
        if (def is null) return new CommandResult(id, false, Error: "not_allowed");
        if (def.Confirm && !await confirm(def)) return new CommandResult(id, false, Error: "declined");
        try
        {
            var psi = new ProcessStartInfo(def.Exec) { UseShellExecute = false, CreateNoWindow = false };
            foreach (var a in def.Args ?? new()) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return new CommandResult(id, false, Error: "start_failed");
            var exited = await Task.Run(() => p.WaitForExit(10_000));
            return new CommandResult(id, true, exited ? p.ExitCode : null);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        { return new CommandResult(id, false, Error: "start_failed"); }
    }
}

public sealed record SharedFolder(string Id, string Name, string Path);

/// <summary>Explorador remoto de solo lectura limitado a carpetas compartidas, sin seguir enlaces simbólicos.</summary>
public sealed class SharedFolders
{
    private readonly TextStore _store;
    public SharedFolders(string path, LocalVault? vault = null, string? legacyPlain = null) { _store = new TextStore(path, vault, legacyPlain); }
    public List<SharedFolder> Load()
    {
        if (_store.Read() is not { } text) return new();
        try { return JsonSerializer.Deserialize<List<SharedFolder>>(text, Protocol.Json) ?? new(); } catch (JsonException) { return new(); }
    }
    public void Save(List<SharedFolder> list) => _store.Write(JsonSerializer.Serialize(list, new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));

    /// <summary>Resuelve una ruta relativa dentro de la carpeta; null si escapa o atraviesa un enlace.</summary>
    public string? Resolve(string rootId, string rel)
    {
        var root = Load().FirstOrDefault(r => r.Id == rootId);
        if (root is null) return null;
        var basePath = System.IO.Path.GetFullPath(root.Path).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (rel.Length > 0 && PathSafety.Sanitize(rel) is null) return null;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(basePath, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (full != basePath && !full.StartsWith(basePath + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        // No atravesar enlaces simbólicos/uniones.
        for (var p = full; p.Length > basePath.Length; p = System.IO.Path.GetDirectoryName(p)!)
        {
            FileSystemInfo fi = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
            if (fi.Exists && fi.LinkTarget != null) return null;
        }
        return full;
    }

    public FsListResult? List(string rootId, string rel)
    {
        var full = Resolve(rootId, rel);
        if (full is null || !Directory.Exists(full)) return null;
        var d = new DirectoryInfo(full);
        var entries = d.EnumerateFileSystemInfos().Where(e => e.LinkTarget == null && !e.Attributes.HasFlag(FileAttributes.Hidden))
            .Take(2000)
            .Select(e => new FsEntry(e.Name, e is DirectoryInfo, e is FileInfo f ? f.Length : 0, new DateTimeOffset(e.LastWriteTimeUtc).ToUnixTimeMilliseconds()))
            .OrderByDescending(e => e.Dir).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new FsListResult(rootId, rel, entries);
    }
}
