namespace MobileBridge.Core.Features;

// Cuerpos de los complementos (deben coincidir con docs/protocol/v1.md y con la app Android).
public sealed record ShareText(string Text, string? Url = null);
public sealed record NotifAction(string Id, string Title, bool Reply = false, int? Semantic = null)
{
    /// <summary>¿Es la acción «Marcar como leído»? Por su acción semántica de Android (2) o, si no la indica, por el texto.</summary>
    public bool IsMarkRead => Semantic == 2 || (Semantic is null && !Reply && System.Text.RegularExpressions.Regex.IsMatch(Title, "(le[ií]d|mark.*read|als gelesen|lu\\b|letto)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
}
public sealed record NotifMessage(string Text, long Time, string? Sender = null);
public sealed record NotifPosted(string Key, string App, string AppName, string? Title, string? Text, long Time, List<NotifAction>? Actions = null,
    string? Conversation = null, bool IsGroup = false, List<NotifMessage>? Messages = null, string? ConversationId = null, string? SelfName = null);
public sealed record NotifKey(string Key);
/// <summary>Notificación quitada en el móvil. Reason: click, cancel, app_cancel, group, listener, timeout, other (null en versiones antiguas).</summary>
public sealed record NotifRemoved(string Key, string? Reason = null);
public sealed record NotifActionRequest(string Key, string ActionId, string? Text = null);
public sealed record BatteryBody(int Level, bool Charging);
public sealed record MediaKey(string Key);
public sealed record InputMove(int Dx, int Dy);
public sealed record InputClick(string Button, bool Double = false);
public sealed record InputButton(string Button, bool Down);
public sealed record InputScroll(int Dx, int Dy);
public sealed record InputKey(string Key, List<string>? Mods = null);
public sealed record InputText(string Text);
public sealed record CommandInfo(string Id, string Name, bool Confirm);
public sealed record CommandsList(List<CommandInfo> Commands);
public sealed record CommandRun(string Id);
public sealed record CommandResult(string Id, bool Ok, int? ExitCode = null, string? Error = null);
public sealed record FsRoot(string Id, string Name);
public sealed record FsRoots(List<FsRoot> Roots);
public sealed record FsPath(string Root, string Path);
public sealed record FsEntry(string Name, bool Dir, long Size, long Mtime);
public sealed record FsListResult(string Root, string Path, List<FsEntry> Entries);
public sealed record RingBody(bool On);
public sealed record CallIncoming(string Key, string App, string AppName, string Caller, string? Text, long Time, List<NotifAction>? Actions = null);
public sealed record CallEnded(string Key, string Reason);
public sealed record CallSilenced(string Mode);
public sealed record AppIcon(string App, string Png);
public sealed record NotifImage(string Key, string App, long Time, string Jpeg);
/// <summary>Lo que suena en un extremo; <c>Art</c> = carátula (JPEG/PNG en base64).</summary>
public sealed record MediaState(bool Active, string App = "", string Title = "", string Artist = "", string Album = "", long DurationMs = 0, long PositionMs = 0, bool Playing = false, string? Art = null);
public sealed record MediaCommand(string Action, long? PositionMs = null);

/// <summary>Apps cuyas notificaciones el PC no quiere recibir (lista negra, reversible).</summary>
public sealed record NotifBlocklist(List<string> Apps);

public static class FeatureMsg
{
    public const string ShareText = "share_text", NotifPosted = "notif_posted", NotifRemoved = "notif_removed", NotifAction = "notif_action",
        NotifDismiss = "notif_dismiss", Battery = "battery", MediaKey = "media_key", InputMove = "input_move", InputClick = "input_click",
        InputButton = "input_button", InputScroll = "input_scroll", InputKey = "input_key", InputText = "input_text",
        CommandsList = "commands_list", CommandRun = "command_run", CommandResult = "command_result",
        FsRoots = "fs_roots", FsRootsResult = "fs_roots_result", FsList = "fs_list", FsListResult = "fs_list_result", FsGet = "fs_get",
        Ring = "ring", CallIncoming = "call_incoming", CallEnded = "call_ended", CallSilence = "call_silence", CallReject = "call_reject", CallSilenced = "call_silenced", AppIcon = "app_icon", NotifImage = "notif_image", MediaState = "media_state", MediaCommand = "media_command", NotifBlocklist = "notif_blocklist";
    public static readonly string[] MediaKeys = { "play_pause", "next", "previous", "stop", "volume_up", "volume_down", "mute" };
}

/// <summary>Adaptador de entrada/multimedia del sistema operativo (Windows: SendInput; Linux: xdotool).</summary>
public interface IInputAdapter
{
    bool Available { get; }
    void Move(int dx, int dy);
    void Click(string button, bool dbl);
    void Button(string button, bool down);
    void Scroll(int dx, int dy);
    void Key(string key, IReadOnlyList<string> mods);
    void Text(string text);
    void Media(string key);
    /// <summary>Motivo del último fallo al inyectar teclado/ratón (p. ej. Windows lo bloquea), o null.</summary>
    string? TakeError() => null;
}

public sealed class NullInputAdapter : IInputAdapter
{
    public bool Available => false;
    public void Move(int dx, int dy) { } public void Click(string b, bool d) { } public void Button(string b, bool d) { }
    public void Scroll(int dx, int dy) { } public void Key(string k, IReadOnlyList<string> m) { } public void Text(string t) { } public void Media(string k) { }
}
