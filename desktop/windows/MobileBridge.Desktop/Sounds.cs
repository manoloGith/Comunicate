using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MobileBridge.Desktop;

/// <summary>Sonidos del sistema: Windows (esquema de sonidos de Windows, winmm) y Linux (canberra/paplay).</summary>
public static class Sounds
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern bool PlaySound(string? name, IntPtr hmod, uint flags);
    private const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_LOOP = 0x8, SND_ALIAS = 0x10000;
    private static Process? _linuxLoop;
    private static CancellationTokenSource? _loopCts;

    private static DateTime _lastNotification = DateTime.MinValue;

    public static void Notification()
    {
        // Ráfagas (varios mensajes seguidos): un solo sonido cada 1,5 s.
        if ((DateTime.UtcNow - _lastNotification).TotalMilliseconds < 1500) return;
        _lastNotification = DateTime.UtcNow;
        if (OperatingSystem.IsWindows()) { if (!PlaySound("Notification.IM", IntPtr.Zero, SND_ALIAS | SND_ASYNC | SND_NODEFAULT)) PlaySound("SystemNotification", IntPtr.Zero, SND_ALIAS | SND_ASYNC); }
        else Linux("message-new-instant", "/usr/share/sounds/freedesktop/stereo/message-new-instant.oga");
    }

    /// <summary>Tono de llamada en bucle hasta <see cref="StopCall"/>.</summary>
    public static void CallStart()
    {
        StopCall();
        if (OperatingSystem.IsWindows()) { if (!PlaySound("Notification.Looping.Call", IntPtr.Zero, SND_ALIAS | SND_ASYNC | SND_LOOP | SND_NODEFAULT)) PlaySound("SystemExclamation", IntPtr.Zero, SND_ALIAS | SND_ASYNC); return; }
        var cts = _loopCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 20 && !cts.IsCancellationRequested; i++)
            {
                _linuxLoop = Linux("phone-incoming-call", "/usr/share/sounds/freedesktop/stereo/phone-incoming-call.oga");
                try { await Task.Delay(3000, cts.Token); } catch (OperationCanceledException) { }
            }
        });
    }

    public static void StopCall()
    {
        if (OperatingSystem.IsWindows()) { PlaySound(null, IntPtr.Zero, 0); return; }
        _loopCts?.Cancel(); _loopCts = null;
        try { _linuxLoop?.Kill(); } catch (InvalidOperationException) { }
    }

    private static Process? Linux(string eventId, string file)
    {
        foreach (var (bin, args) in new[] { ("canberra-gtk-play", new[] { "-i", eventId }), ("paplay", new[] { file }), ("pw-play", new[] { file }) })
        {
            if (!(Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(p => File.Exists(Path.Combine(p, bin)))) continue;
            if (bin != "canberra-gtk-play" && !File.Exists(file)) continue;
            try
            {
                var psi = new ProcessStartInfo(bin) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
                return Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        return null;
    }
}
