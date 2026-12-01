package dev.mobilebridge.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.ComponentName
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSession
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import dev.mobilebridge.core.Message
import dev.mobilebridge.core.Perm
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.long

/**
 * Multimedia «como un cast», en los dos sentidos:
 *  - Móvil → PC: lee la sesión multimedia activa del móvil (requiere acceso a notificaciones) y envía `media_state`.
 *  - PC → móvil: publica lo que suena en el PC como una MediaSession propia con notificación MediaStyle, de modo que
 *    aparece en el control multimedia de Android; sus botones envían `media_command` al PC.
 */
object MediaBridge {
    private val main = Handler(Looper.getMainLooper())
    private var manager: MediaSessionManager? = null
    private var controller: MediaController? = null
    private var lastSentSig = ""
    private var lastArtSig = ""
    private var remoteSession: MediaSession? = null
    private var remoteFp: String? = null
    private const val CH = "media_pc"
    private const val NOTIF = 40

    // ------------------- móvil → PC -------------------

    private val sessionsListener = MediaSessionManager.OnActiveSessionsChangedListener { list -> main.post { pick(list ?: emptyList()) } }

    private val callback = object : MediaController.Callback() {
        override fun onMetadataChanged(metadata: MediaMetadata?) = sendState()
        override fun onPlaybackStateChanged(state: PlaybackState?) = sendState()
        override fun onSessionDestroyed() { main.post { controller = null; sendState() } }
    }

    fun start(ctx: Context) = main.post {
        if (manager != null || !NotificationForwarder.connected) return@post
        runCatching {
            val m = ctx.getSystemService(MediaSessionManager::class.java)
            val cn = ComponentName(ctx, NotificationForwarder::class.java)
            m.addOnActiveSessionsChangedListener(sessionsListener, cn, main)
            manager = m
            pick(m.getActiveSessions(cn))
        }.onFailure { Bridge.log?.event("media_watch_failed", mapOf("err" to it.javaClass.simpleName)) }
    }

    fun stop(ctx: Context) = main.post {
        runCatching { manager?.removeOnActiveSessionsChangedListener(sessionsListener) }
        manager = null; controller?.unregisterCallback(callback); controller = null
        clearRemote(ctx)
    }

    /** Elige la sesión que está sonando (o la primera), ignorando la propia (la del PC reflejada aquí). */
    private fun pick(list: List<MediaController>) {
        val own = Bridge.app.packageName
        val candidates = list.filter { it.packageName != own }
        val chosen = candidates.firstOrNull { it.playbackState?.state == PlaybackState.STATE_PLAYING } ?: candidates.firstOrNull()
        if (chosen?.sessionToken == controller?.sessionToken) return
        controller?.unregisterCallback(callback)
        controller = chosen
        chosen?.registerCallback(callback, main)
        sendState()
    }

    /** Vuelve a enviar el estado (p. ej. al conectarse un PC). */
    fun resend() = main.post { lastSentSig = ""; lastArtSig = ""; sendState() }

    private fun sendState() {
        if (!Bridge.running || !Bridge.prefs.shareMediaToPc) return
        val c = controller
        val md = c?.metadata; val st = c?.playbackState
        val active = c != null && md != null && st != null && st.state != PlaybackState.STATE_NONE && st.state != PlaybackState.STATE_STOPPED
        val title = md?.getString(MediaMetadata.METADATA_KEY_TITLE) ?: md?.getString(MediaMetadata.METADATA_KEY_DISPLAY_TITLE)
        val artist = md?.getString(MediaMetadata.METADATA_KEY_ARTIST) ?: md?.getString(MediaMetadata.METADATA_KEY_DISPLAY_SUBTITLE)
        val playing = st?.state == PlaybackState.STATE_PLAYING
        val sig = "$active|$title|$artist|$playing|${st?.position?.div(5000)}"
        if (sig == lastSentSig) return
        lastSentSig = sig
        val appName = c?.packageName?.let { runCatching { Bridge.app.packageManager.getApplicationLabel(Bridge.app.packageManager.getApplicationInfo(it, 0)).toString() }.getOrNull() } ?: ""
        val artBmp = md?.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART) ?: md?.getBitmap(MediaMetadata.METADATA_KEY_ART) ?: md?.getBitmap(MediaMetadata.METADATA_KEY_DISPLAY_ICON)
        val artSig = "$title|$artist|${artBmp?.width}"
        val sendArt = artBmp != null && artSig != lastArtSig
        Bridge.async {
            val art = if (sendArt) artBmp?.let { jpeg(it) } else null
            if (sendArt && art != null) lastArtSig = artSig
            // Posición extrapolada al momento del envío (el receptor sigue contando si está sonando).
            val pos = st?.let { s -> if (s.state == PlaybackState.STATE_PLAYING) s.position + ((SystemClock.elapsedRealtime() - s.lastPositionUpdateTime) * s.playbackSpeed).toLong() else s.position } ?: 0
            Bridge.broadcast("media_state", buildJsonObject {
                put("active", JsonPrimitive(active)); put("app", JsonPrimitive(appName.take(64)))
                put("title", JsonPrimitive((title ?: "").take(200))); put("artist", JsonPrimitive((artist ?: "").take(200)))
                put("album", JsonPrimitive((md?.getString(MediaMetadata.METADATA_KEY_ALBUM) ?: "").take(200)))
                put("durationMs", JsonPrimitive(md?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: 0)); put("positionMs", JsonPrimitive(pos.coerceAtLeast(0)))
                put("playing", JsonPrimitive(playing))
                art?.let { put("art", JsonPrimitive(it)) }
            }, Perm.MEDIA)
        }
    }

    /** Órdenes del PC sobre la música del móvil. */
    fun command(m: Message) = main.post {
        val tc = controller?.transportControls ?: return@post
        when (m.str("action")) {
            "play" -> tc.play(); "pause" -> tc.pause(); "next" -> tc.skipToNext(); "previous" -> tc.skipToPrevious()
            "toggle" -> if (controller?.playbackState?.state == PlaybackState.STATE_PLAYING) tc.pause() else tc.play()
            "seek" -> m.body["positionMs"]?.jsonPrimitive?.long?.let { tc.seekTo(it) }
        }
    }

    // ------------------- PC → móvil -------------------

    /** Estado multimedia del PC: se muestra en el control multimedia de Android como si sonara aquí. */
    fun remoteState(ctx: Context, fp: String, body: JsonObject) = main.post {
        if (!Bridge.prefs.showPcMedia) { clearRemote(ctx); return@post }
        val active = body["active"]?.jsonPrimitive?.boolean == true
        if (!active) { clearRemote(ctx); return@post }
        val s = remoteSession ?: MediaSession(ctx, "Comunicate-PC").also { remoteSession = it }
        remoteFp = fp
        s.setCallback(object : MediaSession.Callback() {
            override fun onPlay() = sendCommand("play")
            override fun onPause() = sendCommand("pause")
            override fun onSkipToNext() = sendCommand("next")
            override fun onSkipToPrevious() = sendCommand("previous")
            override fun onSeekTo(pos: Long) = sendCommand("seek", pos)
            override fun onStop() = sendCommand("pause")
        })
        fun str(k: String) = body[k]?.jsonPrimitive?.content ?: ""
        val md = MediaMetadata.Builder()
            .putString(MediaMetadata.METADATA_KEY_TITLE, str("title").ifEmpty { "Reproduciendo en el PC" })
            .putString(MediaMetadata.METADATA_KEY_ARTIST, str("artist"))
            .putString(MediaMetadata.METADATA_KEY_ALBUM, str("album"))
            .putLong(MediaMetadata.METADATA_KEY_DURATION, body["durationMs"]?.jsonPrimitive?.long ?: 0)
        body["art"]?.jsonPrimitive?.content?.let { b64 ->
            runCatching { val bytes = android.util.Base64.decode(b64, android.util.Base64.DEFAULT); BitmapFactory.decodeByteArray(bytes, 0, bytes.size) }.getOrNull()?.let {
                md.putBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART, it); lastRemoteArt = it }
        } ?: lastRemoteArt?.let { md.putBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART, it) }
        s.setMetadata(md.build())
        val playing = body["playing"]?.jsonPrimitive?.boolean == true
        s.setPlaybackState(PlaybackState.Builder()
            .setActions(PlaybackState.ACTION_PLAY or PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE or PlaybackState.ACTION_SKIP_TO_NEXT or
                PlaybackState.ACTION_SKIP_TO_PREVIOUS or PlaybackState.ACTION_SEEK_TO)
            .setState(if (playing) PlaybackState.STATE_PLAYING else PlaybackState.STATE_PAUSED, body["positionMs"]?.jsonPrimitive?.long ?: 0, if (playing) 1f else 0f, SystemClock.elapsedRealtime())
            .build())
        s.isActive = true
        val nm = ctx.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH, "Música del PC", NotificationManager.IMPORTANCE_LOW))
        val pcName = Bridge.registry.get(fp)?.name ?: "PC"
        nm.notify(NOTIF, Notification.Builder(ctx, CH).setSmallIcon(R.drawable.ic_stat_comunicate)
            .setContentTitle(str("title").ifEmpty { "Reproduciendo en el PC" }).setContentText(listOf(str("artist"), "en $pcName").filter { it.isNotEmpty() }.joinToString(" · "))
            .setLargeIcon(lastRemoteArt).setStyle(Notification.MediaStyle().setMediaSession(s.sessionToken)).setOngoing(playing).setCategory(Notification.CATEGORY_TRANSPORT)
            .setVisibility(Notification.VISIBILITY_PUBLIC).build())
    }

    private var lastRemoteArt: Bitmap? = null

    private fun sendCommand(action: String, pos: Long? = null) {
        val fp = remoteFp ?: return
        Bridge.send(fp, "media_command", buildJsonObject { put("action", JsonPrimitive(action)); pos?.let { put("positionMs", JsonPrimitive(it)) } }, Perm.MEDIA)
    }

    fun clearRemote(ctx: Context) {
        remoteSession?.run { isActive = false; release() }
        remoteSession = null; remoteFp = null; lastRemoteArt = null
        ctx.getSystemService(NotificationManager::class.java).cancel(NOTIF)
    }

    private fun jpeg(src: Bitmap): String? {
        val bt = Bridge.overBluetooth() // por Bluetooth, carátula más pequeña
        val scale = minOf(1f, (if (bt) 200f else 300f) / maxOf(src.width, src.height))
        val b = if (scale < 1f) Bitmap.createScaledBitmap(src, (src.width * scale).toInt().coerceAtLeast(1), (src.height * scale).toInt().coerceAtLeast(1), true) else src
        for (q in intArrayOf(80, 60, 45)) {
            val out = java.io.ByteArrayOutputStream(); b.compress(Bitmap.CompressFormat.JPEG, q, out)
            if (out.size() <= (if (bt) 12_000 else 30_000)) return android.util.Base64.encodeToString(out.toByteArray(), android.util.Base64.NO_WRAP)
        }
        return null
    }
}
