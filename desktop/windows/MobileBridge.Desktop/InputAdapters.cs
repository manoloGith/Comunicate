using System.Diagnostics;
using System.Runtime.InteropServices;
using MobileBridge.Core.Features;

namespace MobileBridge.Desktop;

public static class InputAdapters
{
    public static IInputAdapter ForCurrentOs() =>
        OperatingSystem.IsWindows() ? new WindowsInput() : OperatingSystem.IsLinux() ? new XdotoolInput() : new NullInputAdapter();
}

/// <summary>Windows: SendInput (user32). No requiere privilegios; no funciona sobre ventanas elevadas (UIPI).</summary>
public sealed class WindowsInput : IInputAdapter
{
    public bool Available => OperatingSystem.IsWindows();

    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanW(char ch);

    private const uint MOUSE = 0, KEYBOARD = 1;
    private const uint MOVE = 0x1, LDOWN = 0x2, LUP = 0x4, RDOWN = 0x8, RUP = 0x10, MDOWN = 0x20, MUP = 0x40, WHEEL = 0x800, HWHEEL = 0x1000;
    private const uint KEYUP = 0x2, UNICODE = 0x4, EXTENDED = 0x1;

    private string? _error;
    public string? TakeError() { var e = _error; _error = null; return e; }

    private void Send(params INPUT[] i)
    {
        var n = SendInput((uint)i.Length, i, Marshal.SizeOf<INPUT>());
        if (n < i.Length)
        {
            var err = Marshal.GetLastWin32Error();
            // 5 = acceso denegado: la ventana activa tiene más privilegios (administrador) o hay una pantalla protegida.
            _error = err == 5 ? "La ventana activa del PC no admite pulsaciones de otras apps (se ejecuta como administrador o es una pantalla protegida)"
                              : $"Windows rechazó la pulsación (error {err})";
        }
    }
    private static INPUT M(uint flags, int dx = 0, int dy = 0, int data = 0) => new() { type = MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };
    private static INPUT K(ushort vk, bool up, bool ext = false) => new() { type = KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? KEYUP : 0) | (ext ? EXTENDED : 0) } } };
    private static INPUT U(char c, bool up) => new() { type = KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = UNICODE | (up ? KEYUP : 0) } } };

    public void Move(int dx, int dy) => Send(M(MOVE, dx, dy));
    public void Click(string b, bool dbl) { for (int i = 0; i < (dbl ? 2 : 1); i++) { Button(b, true); Button(b, false); } }
    public void Button(string b, bool down) => Send(M(b switch { "right" => down ? RDOWN : RUP, "middle" => down ? MDOWN : MUP, _ => down ? LDOWN : LUP }));
    public void Scroll(int dx, int dy) { if (dy != 0) Send(M(WHEEL, data: dy * 120)); if (dx != 0) Send(M(HWHEEL, data: dx * 120)); }

    private static readonly Dictionary<string, (ushort Vk, bool Ext)> Keys = new()
    {
        ["enter"] = (0x0D, false), ["esc"] = (0x1B, false), ["tab"] = (0x09, false), ["backspace"] = (0x08, false), ["delete"] = (0x2E, true),
        ["space"] = (0x20, false), ["left"] = (0x25, true), ["up"] = (0x26, true), ["right"] = (0x27, true), ["down"] = (0x28, true),
        ["home"] = (0x24, true), ["end"] = (0x23, true), ["pageup"] = (0x21, true), ["pagedown"] = (0x22, true), ["win"] = (0x5B, true),
        ["ctrl"] = (0x11, false), ["alt"] = (0x12, false), ["shift"] = (0x10, false),
        ["play_pause"] = (0xB3, true), ["next"] = (0xB0, true), ["previous"] = (0xB1, true), ["stop"] = (0xB2, true),
        ["volume_up"] = (0xAF, true), ["volume_down"] = (0xAE, true), ["mute"] = (0xAD, true),
    };

    private static (ushort, bool)? Vk(string key)
    {
        if (Keys.TryGetValue(key, out var k)) return k;
        if (key.Length == 1 && char.IsLetterOrDigit(key[0])) return ((ushort)char.ToUpperInvariant(key[0]), false);
        if (key.Length is 2 or 3 && key[0] == 'f' && int.TryParse(key[1..], out var n) && n is >= 1 and <= 12) return ((ushort)(0x70 + n - 1), false);
        return null;
    }

    public void Key(string key, IReadOnlyList<string> mods)
    {
        if (Vk(key) is not var (vk, ext)) return;
        var seq = new List<INPUT>();
        foreach (var m in mods) if (Vk(m) is var (mv, me)) seq.Add(K(mv, false, me));
        seq.Add(K(vk, false, ext)); seq.Add(K(vk, true, ext));
        foreach (var m in mods.Reverse()) if (Vk(m) is var (mv, me)) seq.Add(K(mv, true, me));
        Send(seq.ToArray());
    }

    /// <summary>
    /// Escribe texto como un teclado real: cada carácter se traduce a su tecla en la distribución actual (con
    /// Mayús/Ctrl/Alt si hace falta, p. ej. AltGr). Es lo que mejor aceptan escritorio remoto, Citrix y muchos
    /// programas. Solo los caracteres que no existen en la distribución se envían como Unicode.
    /// </summary>
    public void Text(string text)
    {
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { Key("enter", Array.Empty<string>()); continue; }
            var scan = VkKeyScanW(c);
            if (scan == -1 || (scan & 0xFF) == 0xFF) { Send(U(c, false), U(c, true)); continue; }
            var vk = (ushort)(scan & 0xFF); var shift = (scan >> 8) & 0xFF;
            var mods = new List<ushort>();
            if ((shift & 2) != 0) mods.Add(0x11); // Ctrl
            if ((shift & 4) != 0) mods.Add(0x12); // Alt (Ctrl+Alt = AltGr)
            if ((shift & 1) != 0) mods.Add(0x10); // Mayús
            var seq = new List<INPUT>();
            foreach (var m in mods) seq.Add(K(m, false));
            seq.Add(K(vk, false)); seq.Add(K(vk, true));
            for (int i = mods.Count - 1; i >= 0; i--) seq.Add(K(mods[i], true));
            Send(seq.ToArray());
        }
    }
    public void Media(string key) => Key(key, Array.Empty<string>());
}

/// <summary>Linux (X11): usa xdotool si está instalado. En Wayland puede no funcionar (limitación documentada).</summary>
public sealed class XdotoolInput : IInputAdapter
{
    private readonly bool _available = Which("xdotool");
    public bool Available => _available;
    private static bool Which(string bin) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(p => File.Exists(Path.Combine(p, bin)));
    private static void Run(params string[] args)
    {
        var psi = new ProcessStartInfo("xdotool") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try { using var p = Process.Start(psi); p?.WaitForExit(2000); } catch (System.ComponentModel.Win32Exception) { }
    }
    private static string Btn(string b) => b switch { "right" => "3", "middle" => "2", _ => "1" };
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["enter"] = "Return", ["esc"] = "Escape", ["tab"] = "Tab", ["backspace"] = "BackSpace", ["delete"] = "Delete", ["space"] = "space",
        ["left"] = "Left", ["up"] = "Up", ["right"] = "Right", ["down"] = "Down", ["home"] = "Home", ["end"] = "End", ["pageup"] = "Prior", ["pagedown"] = "Next",
        ["win"] = "super", ["ctrl"] = "ctrl", ["alt"] = "alt", ["shift"] = "shift",
        ["play_pause"] = "XF86AudioPlay", ["next"] = "XF86AudioNext", ["previous"] = "XF86AudioPrev", ["stop"] = "XF86AudioStop",
        ["volume_up"] = "XF86AudioRaiseVolume", ["volume_down"] = "XF86AudioLowerVolume", ["mute"] = "XF86AudioMute",
    };
    private static string? Name(string k) => Keys.TryGetValue(k, out var n) ? n : k.Length == 1 && char.IsLetterOrDigit(k[0]) ? k : k.StartsWith('f') && int.TryParse(k[1..], out var f) && f is >= 1 and <= 12 ? k.ToUpperInvariant() : null;

    public void Move(int dx, int dy) => Run("mousemove_relative", "--", dx.ToString(), dy.ToString());
    public void Click(string b, bool dbl) => Run(dbl ? new[] { "click", "--repeat", "2", Btn(b) } : new[] { "click", Btn(b) });
    public void Button(string b, bool down) => Run(down ? "mousedown" : "mouseup", Btn(b));
    public void Scroll(int dx, int dy) { if (dy != 0) Run("click", "--repeat", Math.Abs(dy).ToString(), dy > 0 ? "4" : "5"); if (dx != 0) Run("click", "--repeat", Math.Abs(dx).ToString(), dx > 0 ? "7" : "6"); }
    public void Key(string key, IReadOnlyList<string> mods) { var n = Name(key); if (n is null) return; Run("key", string.Join('+', mods.Select(m => Name(m) ?? m).Append(n))); }
    public void Text(string text) => Run("type", "--", text);
    public void Media(string key) => Key(key, Array.Empty<string>());
}
