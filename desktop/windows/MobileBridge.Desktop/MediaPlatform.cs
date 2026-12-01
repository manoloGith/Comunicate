using System.Diagnostics;
using Avalonia.Media.Imaging;
using MobileBridge.Core.Features;

namespace MobileBridge.Desktop;

/// <summary>
/// Integración multimedia del sistema del PC:
/// - Leer lo que suena en el PC y controlarlo (para mostrarlo en el móvil).
/// - Publicar en el sistema lo que suena en el móvil (panel multimedia de Windows).
/// </summary>
public interface IMediaPlatform
{
    /// <summary>Empieza a vigilar la música del PC; <paramref name="changed"/> recibe cada cambio (Active=false si nada suena).</summary>
    void Start(Action<MediaState> changed);
    Task CommandAsync(string action, long? positionMs);
    /// <summary>Muestra en el sistema lo que suena en el móvil; <paramref name="button"/> recibe play/pause/next/previous/seek.</summary>
    void ShowRemote(MediaState state, byte[]? art, Action<string, long?> button);
    void ClearRemote();
    bool SystemIntegration { get; }
}

public static class MediaPlatforms
{
    public static IMediaPlatform ForCurrentOs()
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return new WindowsMedia();
#endif
        return OperatingSystem.IsLinux() ? new PlayerctlMedia() : new NullMedia();
    }

    /// <summary>Reduce la carátula a ≤ 128 px (PNG) para que quepa en un mensaje.</summary>
    public static string? Thumb(byte[]? image)
    {
        if (image is null || image.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(image);
            using var bmp = new Bitmap(ms);
            var scale = Math.Min(1.0, 128.0 / Math.Max(bmp.PixelSize.Width, bmp.PixelSize.Height));
            using var small = bmp.CreateScaledBitmap(new Avalonia.PixelSize(Math.Max(1, (int)(bmp.PixelSize.Width * scale)), Math.Max(1, (int)(bmp.PixelSize.Height * scale))));
            using var outMs = new MemoryStream();
            small.Save(outMs);
            return outMs.Length <= 40_000 ? Convert.ToBase64String(outMs.ToArray()) : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { return null; }
    }
}

public sealed class NullMedia : IMediaPlatform
{
    public bool SystemIntegration => false;
    public void Start(Action<MediaState> changed) { }
    public Task CommandAsync(string action, long? positionMs) => Task.CompletedTask;
    public void ShowRemote(MediaState state, byte[]? art, Action<string, long?> button) { }
    public void ClearRemote() { }
}

/// <summary>Linux: MPRIS con «playerctl» (si está instalado). Solo lectura y control; el móvil se muestra dentro de la app.</summary>
public sealed class PlayerctlMedia : IMediaPlatform
{
    public bool SystemIntegration => false;
    private static bool Has => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(p => File.Exists(Path.Combine(p, "playerctl")));

    public void Start(Action<MediaState> changed)
    {
        if (!Has) return;
        _ = Task.Run(async () =>
        {
            var psi = new ProcessStartInfo("playerctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "--follow", "metadata", "--format", "{{status}}\t{{title}}\t{{artist}}\t{{album}}\t{{mpris:length}}\t{{position}}\t{{mpris:artUrl}}\t{{playerName}}" }) psi.ArgumentList.Add(a);
            try
            {
                using var p = Process.Start(psi)!;
                string? line;
                while ((line = await p.StandardOutput.ReadLineAsync()) != null)
                {
                    var f = line.Split('\t');
                    if (f.Length < 8 || f[0].Length == 0) { changed(new MediaState(false)); continue; }
                    byte[]? art = null;
                    if (f[6].StartsWith("file://")) try { art = await File.ReadAllBytesAsync(new Uri(f[6]).LocalPath); } catch (IOException) { }
                    changed(new MediaState(f[0] is "Playing" or "Paused", f[7], f[1], f[2], f[3], long.TryParse(f[4], out var len) ? len / 1000 : 0,
                        long.TryParse(f[5], out var pos) ? pos / 1000 : 0, f[0] == "Playing", MediaPlatforms.Thumb(art)));
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
        });
    }

    public Task CommandAsync(string action, long? positionMs)
    {
        if (!Has) return Task.CompletedTask;
        var args = action switch
        {
            "play" => new[] { "play" }, "pause" => new[] { "pause" }, "toggle" => new[] { "play-pause" }, "next" => new[] { "next" }, "previous" => new[] { "previous" },
            "seek" when positionMs is long ms => new[] { "position", (ms / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture) }, _ => Array.Empty<string>(),
        };
        if (args.Length == 0) return Task.CompletedTask;
        var psi = new ProcessStartInfo("playerctl") { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try { Process.Start(psi)?.Dispose(); } catch (System.ComponentModel.Win32Exception) { }
        return Task.CompletedTask;
    }

    public void ShowRemote(MediaState state, byte[]? art, Action<string, long?> button) { }
    public void ClearRemote() { }
}

#if WINDOWS
/// <summary>
/// Windows 10/11: lee la sesión multimedia actual del sistema (GSMTC) y publica lo que suena en el móvil en los
/// controles multimedia del sistema (SMTC) — aparece en el panel de volumen/multimedia y en la pantalla de bloqueo.
/// </summary>
public sealed class WindowsMedia : IMediaPlatform
{
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSession? _cur;
    private Action<MediaState>? _changed;
    private Windows.Media.Playback.MediaPlayer? _player;
    private Action<string, long?>? _button;
    public bool SystemIntegration => true;

    public void Start(Action<MediaState> changed)
    {
        _changed = changed;
        _ = Task.Run(async () =>
        {
            try
            {
                _mgr = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _mgr.CurrentSessionChanged += (_, _) => Attach(_mgr.GetCurrentSession());
                Attach(_mgr.GetCurrentSession());
            }
            catch (Exception e) { CrashLog.Write("media", e); }
        });
    }

    private static bool IsOwn(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId.Contains("Comunicate", StringComparison.OrdinalIgnoreCase);

    private void Attach(Windows.Media.Control.GlobalSystemMediaTransportControlsSession? s)
    {
        if (_cur != null) { _cur.MediaPropertiesChanged -= OnChange; _cur.PlaybackInfoChanged -= OnChange; _cur.TimelinePropertiesChanged -= OnChange; }
        _cur = s != null && !IsOwn(s) ? s : null;
        if (_cur != null) { _cur.MediaPropertiesChanged += OnChange; _cur.PlaybackInfoChanged += OnChange; _cur.TimelinePropertiesChanged += OnChange; }
        _ = PublishAsync();
    }

    private void OnChange<T>(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s, T args) => _ = PublishAsync();

    private string _lastSig = "";
    private async Task PublishAsync()
    {
        try
        {
            var s = _cur;
            if (s is null) { _changed?.Invoke(new MediaState(false)); return; }
            var props = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo();
            var tl = s.GetTimelineProperties();
            var playing = info.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var sig = $"{props.Title}|{props.Artist}|{playing}|{(long)tl.Position.TotalSeconds / 5}";
            if (sig == _lastSig) return;
            var artChanged = !_lastSig.StartsWith($"{props.Title}|{props.Artist}|");
            _lastSig = sig;
            string? art = null;
            if (artChanged && props.Thumbnail != null)
            {
                using var stream = await props.Thumbnail.OpenReadAsync();
                using var net = stream.AsStreamForRead();
                using var ms = new MemoryStream(); await net.CopyToAsync(ms);
                art = MediaPlatforms.Thumb(ms.ToArray());
            }
            var app = s.SourceAppUserModelId.Split('!')[0];
            app = Path.GetFileNameWithoutExtension(app.Contains('\\') ? app : app.Split('.').Last());
            _changed?.Invoke(new MediaState(true, app, props.Title ?? "", props.Artist ?? "", props.AlbumTitle ?? "", (long)(tl.EndTime - tl.StartTime).TotalMilliseconds,
                (long)tl.Position.TotalMilliseconds, playing, art));
        }
        catch (Exception e) { CrashLog.Write("media", e); }
    }

    public async Task CommandAsync(string action, long? positionMs)
    {
        var s = _cur; if (s is null) return;
        try
        {
            _ = action switch
            {
                "play" => await s.TryPlayAsync(), "pause" => await s.TryPauseAsync(), "toggle" => await s.TryTogglePlayPauseAsync(),
                "next" => await s.TrySkipNextAsync(), "previous" => await s.TrySkipPreviousAsync(),
                "seek" when positionMs is long ms => await s.TryChangePlaybackPositionAsync(ms * 10_000), _ => false,
            };
        }
        catch (Exception e) { CrashLog.Write("media", e); }
    }

    public void ShowRemote(MediaState state, byte[]? art, Action<string, long?> button)
    {
        try
        {
            _button = button;
            if (_player is null)
            {
                _player = new Windows.Media.Playback.MediaPlayer();
                _player.CommandManager.IsEnabled = false;
                var c = _player.SystemMediaTransportControls;
                c.IsPlayEnabled = c.IsPauseEnabled = c.IsNextEnabled = c.IsPreviousEnabled = true;
                c.ButtonPressed += (_, e) => _button?.Invoke(e.Button switch
                {
                    Windows.Media.SystemMediaTransportControlsButton.Play => "play", Windows.Media.SystemMediaTransportControlsButton.Pause => "pause",
                    Windows.Media.SystemMediaTransportControlsButton.Next => "next", Windows.Media.SystemMediaTransportControlsButton.Previous => "previous", _ => "toggle",
                }, null);
                c.PlaybackPositionChangeRequested += (_, e) => _button?.Invoke("seek", (long)e.RequestedPlaybackPosition.TotalMilliseconds);
            }
            var smtc = _player.SystemMediaTransportControls;
            smtc.IsEnabled = true;
            var d = smtc.DisplayUpdater;
            d.Type = Windows.Media.MediaPlaybackType.Music;
            d.MusicProperties.Title = state.Title;
            d.MusicProperties.Artist = state.Artist + (state.App.Length > 0 ? $" · {state.App} (móvil)" : " · móvil");
            d.MusicProperties.AlbumTitle = state.Album;
            if (art != null)
            {
                var ims = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var w = ims.AsStreamForWrite()) { w.Write(art); w.Flush(); }
                ims.Seek(0);
                d.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(ims);
            }
            d.Update();
            smtc.PlaybackStatus = state.Playing ? Windows.Media.MediaPlaybackStatus.Playing : Windows.Media.MediaPlaybackStatus.Paused;
            if (state.DurationMs > 0)
                smtc.UpdateTimelineProperties(new Windows.Media.SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero, EndTime = TimeSpan.FromMilliseconds(state.DurationMs), MinSeekTime = TimeSpan.Zero, MaxSeekTime = TimeSpan.FromMilliseconds(state.DurationMs),
                    Position = TimeSpan.FromMilliseconds(state.PositionMs),
                });
        }
        catch (Exception e) { CrashLog.Write("media", e); }
    }

    public void ClearRemote()
    {
        try { if (_player != null) { _player.SystemMediaTransportControls.DisplayUpdater.ClearAll(); _player.SystemMediaTransportControls.IsEnabled = false; } }
        catch (Exception e) { CrashLog.Write("media", e); }
    }
}
#endif
