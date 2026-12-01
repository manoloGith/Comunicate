package dev.mobilebridge.app

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.view.KeyEvent
import dev.mobilebridge.core.BridgeServer
import dev.mobilebridge.core.DiscoveryReply
import dev.mobilebridge.core.DiscoveryResponder
import dev.mobilebridge.core.EchoFeature
import dev.mobilebridge.core.EnergyProfile
import dev.mobilebridge.core.FileDeviceRegistry
import dev.mobilebridge.core.Fingerprint
import dev.mobilebridge.core.Message
import dev.mobilebridge.core.PairedDevice
import dev.mobilebridge.core.PairingConfirmer
import dev.mobilebridge.core.PairingPrompt
import dev.mobilebridge.core.PeerSession
import dev.mobilebridge.core.Perm
import dev.mobilebridge.core.Protocol
import dev.mobilebridge.core.ServerConfig
import dev.mobilebridge.core.ServerListener
import dev.mobilebridge.core.Tls
import dev.mobilebridge.core.Transport
import dev.mobilebridge.core.features.ClipboardFeature
import dev.mobilebridge.core.features.FileOffer
import dev.mobilebridge.core.features.FilesFeature
import dev.mobilebridge.core.features.OutgoingFile
import dev.mobilebridge.core.features.SimpleFeature
import dev.mobilebridge.core.features.TransferInfo
import dev.mobilebridge.core.features.TransferListener
import dev.mobilebridge.core.features.TransferState
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.io.File
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.TimeUnit

/**
 * Controlador de la app: aloja el servidor y los complementos. Vive mientras vive el
 * servicio en primer plano; la interfaz solo lee su estado y llama a sus acciones.
 */
object Bridge {
    data class CommandInfo(val id: String, val name: String, val confirm: Boolean)

    lateinit var app: Context; private set
    lateinit var prefs: Prefs; private set
    lateinit var history: History; private set
    lateinit var registry: FileDeviceRegistry; private set
    var log: FileEventLog? = null; private set

    @Volatile var running = false; private set
    @Volatile var status = "detenido"
    @Volatile var port = -1; private set
    @Volatile var fingerprint: String? = null; private set
    @Volatile var keyStorage: String? = null; private set
    @Volatile var addresses: List<String> = emptyList()
    @Volatile var pendingPairing: PairingPrompt? = null; private set
    @Volatile var visibleUntil = 0L

    var server: BridgeServer? = null; private set
    var files: FilesFeature? = null; private set
    var clipboard: ClipboardFeature? = null; private set
    private var discovery: DiscoveryResponder? = null
    private var pairingFuture: CompletableFuture<Boolean>? = null
    val transfers = ConcurrentHashMap<String, TransferInfo>()
    val commands = ConcurrentHashMap<String, List<CommandInfo>>()
    private val pendingReplies = ConcurrentHashMap<Long, (Message) -> Unit>()

    private val main = Handler(Looper.getMainLooper())
    /**
     * Todos los envíos de red iniciados desde el móvil pasan por este hilo: Android prohíbe la red en
     * el hilo principal (NetworkOnMainThreadException) y un único hilo conserva el orden de los mensajes.
     */
    private val io = java.util.concurrent.Executors.newSingleThreadExecutor { r -> Thread(r, "mb-send").apply { isDaemon = true } }
    fun async(block: () -> Unit) { io.execute { runCatching(block).onFailure { log?.event("send_failed", mapOf("err" to it.javaClass.simpleName)) } } }
    private val listeners = CopyOnWriteArraySet<() -> Unit>()
    /** Notificaciones del servicio (pairing, archivos, timbre) que dependen del contexto del servicio. */
    var serviceHooks: ServiceHooks? = null

    interface ServiceHooks {
        fun showPairing(p: PairingPrompt)
        fun clearPairing()
        fun transferFinished(t: TransferInfo)
        fun ring(on: Boolean)
        fun sharedText(from: String, text: String)
        fun onPeersChanged()
    }

    fun init(ctx: Context) {
        if (::app.isInitialized) return
        app = ctx.applicationContext
        prefs = Prefs(app)
        history = History(File(app.filesDir, "history.tsv")) { prefs.historyEnabled }
        registry = FileDeviceRegistry(File(app.filesDir, "devices.json"))
        log = FileEventLog(File(app.filesDir, "logs"))
    }

    val ready: Boolean get() = ::app.isInitialized

    fun addListener(l: () -> Unit) { listeners += l }
    fun removeListener(l: () -> Unit) { listeners -= l }
    fun changed() { main.post { listeners.forEach { it() } } }

    val connectedPeers: Set<String> get() = server?.connectedPeers() ?: emptySet()
    /** Sesión de control más reciente del par (la única viva tras la sustitución de sesiones). */
    fun session(fp: String): PeerSession? = server?.sessionsOf(fp)?.maxByOrNull { it.sessionId }

    // ---------------- ciclo de vida ----------------

    /** Arranca servidor y complementos. Llamar desde un hilo de trabajo (genera claves). */
    @Synchronized fun start() {
        if (running) return
        val log = log!!
        val t0 = System.nanoTime()
        val id = AndroidIdentity.load()
        val fp = Fingerprint.of(id.certificate)
        log.event("identity_loaded", mapOf("created" to id.created, "storage" to id.hardwareBacked, "fp_short" to Fingerprint.short(fp), "ms" to (System.nanoTime() - t0) / 1_000_000))
        val name = deviceName()
        val srv = BridgeServer(Tls.context(id.keyManagers), fp, ServerConfig(name = name, platform = "android"), registry, confirmer, log, serverListener)
        srv.profile = prefs.profile
        val f = FilesFeature(AndroidIncomingStorage(app), transferListener, log)
        val clip = ClipboardFeature { text -> if (prefs.applyRemoteClipboard) main.post { setClipboard(text) } }
        listOf(EchoFeature(), f, clip, miscFeature()).forEach(srv::register)
        srv.setDataHandler(f)
        srv.onPeerError = ::reply
        srv.start()
        server = srv; files = f; clipboard = clip
        fingerprint = fp; keyStorage = id.hardwareBacked; port = srv.localPort
        running = true; status = "escuchando"
        addresses = NetUtil.ipv4Interfaces()
        log.event("interfaces", mapOf("list" to addresses.joinToString(";")))
        startDiscovery()
        if (prefs.bluetooth) BluetoothLink.start(app)
        history.add("servicio", "iniciado (${prefs.profile.id})")
        changed()
    }

    @Synchronized fun stop() {
        if (!running) return
        discovery?.stop(); discovery = null
        BluetoothLink.stop(app)
        server?.let { srv -> Thread({ srv.stop() }, "mb-stop").start() } // cerrar sockets TLS también es E/S de red
        server = null
        files = null; clipboard = null
        pairingFuture?.complete(false)
        running = false; status = "detenido"; port = -1
        history.add("servicio", "detenido")
        changed()
    }

    /** Descubrimiento UDP: siempre en «Inmediato»; en «Ahorro», solo durante una ventana tras un evento. */
    fun startDiscovery() {
        val srv = server ?: return
        if (discovery != null) return
        val d = DiscoveryResponder(DiscoveryReply(port = srv.localPort, fp = Fingerprint.short(fingerprint!!), name = deviceName()), log = log!!)
        runCatching { d.start(); discovery = d }.onFailure { log?.event("discovery_failed", mapOf("err" to it.javaClass.simpleName)) }
        if (prefs.profile == EnergyProfile.SAVER) {
            visibleUntil = System.currentTimeMillis() + SAVER_DISCOVERY_WINDOW_MS
            main.postDelayed({ if (prefs.profile == EnergyProfile.SAVER && System.currentTimeMillis() >= visibleUntil) stopDiscovery() }, SAVER_DISCOVERY_WINDOW_MS + 500)
        } else visibleUntil = Long.MAX_VALUE
        changed()
    }

    fun stopDiscovery() { discovery?.stop(); discovery = null; visibleUntil = 0; changed() }
    val discoverable: Boolean get() = discovery != null

    fun setProfile(p: EnergyProfile) {
        prefs.profile = p
        server?.profile = p
        if (p == EnergyProfile.SAVER) { stopDiscovery(); startDiscovery() } else if (discovery == null) startDiscovery()
        log?.event("profile", mapOf("id" to p.id))
        history.add("ajustes", "perfil ${p.id}")
        changed()
    }

    private const val SAVER_DISCOVERY_WINDOW_MS = 3 * 60_000L

    fun deviceName() = "${Build.MANUFACTURER} ${Build.MODEL}".take(64)

    // ---------------- emparejamiento ----------------

    private val confirmer = PairingConfirmer { prompt, timeoutMs ->
        val fut = CompletableFuture<Boolean>()
        pairingFuture = fut; pendingPairing = prompt
        serviceHooks?.showPairing(prompt); changed()
        try { fut.get(timeoutMs, TimeUnit.MILLISECONDS) } catch (e: Exception) { false } finally {
            pendingPairing = null; pairingFuture = null; serviceHooks?.clearPairing(); changed()
        }
    }

    fun answerPairing(accept: Boolean) { pairingFuture?.complete(accept) }

    private val serverListener = object : ServerListener {
        override fun onSessionCountChanged(count: Int) = changed()
        override fun onPeerReady(device: PairedDevice) {
            iconsSent.clear()
            history.add("conexión", "${device.name} conectado")
            sendBatteryTo(device.fingerprint)
            MediaBridge.start(app); MediaBridge.resend()
            serviceHooks?.onPeersChanged(); changed()
        }
        override fun onPeerGone(fingerprint: String) {
            history.add("conexión", "${registry.get(fingerprint)?.name ?: Fingerprint.short(fingerprint)} desconectado")
            commands.remove(fingerprint)
            if (connectedPeers.isEmpty()) MediaBridge.clearRemote(app)
            serviceHooks?.onPeersChanged(); changed()
        }
        override fun onPaired(device: PairedDevice) { history.add("emparejamiento", "${device.name} emparejado"); changed() }
        override fun onPeerGrantsChanged(fingerprint: String, grants: Set<String>) = changed()
    }

    fun revoke(fp: String) {
        val n = registry.get(fp)?.name
        val srv = server
        if (srv != null) async { srv.revoke(fp); changed() } else registry.remove(fp)
        history.add("emparejamiento", "$n revocado"); changed()
    }
    fun setGrant(fp: String, perm: String, on: Boolean) {
        val d = registry.get(fp) ?: return
        val g = if (on) d.grants + perm else d.grants - perm
        registry.put(d.copy(grants = g))
        server?.let { srv -> async { srv.updateGrants(fp, g) } }
        history.add("permisos", "${d.name}: $perm ${if (on) "permitido" else "denegado"}")
        changed()
    }

    // ---------------- transferencias ----------------

    private val transferListener = object : TransferListener {
        override fun decide(offer: FileOffer, peerName: String): Boolean {
            return prefs.autoAcceptFiles
        }
        override fun onUpdate(info: TransferInfo) {
            transfers[info.tid] = info
            if (info.state in setOf(TransferState.DONE, TransferState.FAILED, TransferState.REJECTED, TransferState.CANCELLED)) {
                history.add("archivos", "${if (info.direction.name == "INCOMING") "recibido de" else "enviado a"} ${info.peerName}: ${info.files.size} archivo(s), ${info.state.name.lowercase()}")
                serviceHooks?.transferFinished(info)
            }
            changed()
        }
    }

    fun sendFiles(fp: String, list: List<OutgoingFile>) {
        val f = files ?: throw IllegalStateException("servicio detenido")
        val d = registry.get(fp) ?: throw IllegalStateException("no emparejado")
        io.execute({ runCatching {
            // Por Bluetooth (lento), las fotos grandes se reducen antes de enviarlas si está activado.
            val toSend = if (prefs.reducePhotosBt && session(fp)?.transport == Transport.BLUETOOTH) list.map { PhotoReducer.reduce(app, it) } else list
            f.offer(fp, d.name, toSend)
        }.onFailure { log?.event("offer_failed", mapOf("err" to it.javaClass.simpleName)) } })
    }

    /** true si algún PC está conectado por Bluetooth: entonces se envían imágenes más ligeras. */
    fun overBluetooth(): Boolean = server?.let { s -> s.connectedPeers().any { fp -> s.sessionsOf(fp).any { it.transport == Transport.BLUETOOTH } } } == true
    /** Transporte actual con un PC ("wifi", "bluetooth") o null si no está conectado. */
    fun transportOf(fp: String): String? = session(fp)?.transport

    // ---------------- envío de mensajes al PC ----------------

    /** Envía al PC si el PC nos lo permite. Devuelve false si no hay sesión o permiso. */
    /** Comprueba sesión y permiso del PC al momento y envía en el hilo de red. Devuelve false si no se puede enviar. */
    fun send(fp: String, type: String, body: JsonObject = JsonObject(emptyMap()), needs: String? = null, onReply: ((Message) -> Unit)? = null): Boolean {
        val s = session(fp) ?: run { log?.event("send_blocked", mapOf("type" to type, "why" to "no_session")); return false }
        if (needs != null && needs !in s.peerGrants) { log?.event("send_blocked", mapOf("type" to type, "why" to "pc_denies_$needs", "sid" to s.sessionId)); return false }
        io.execute {
            // Enviar y registrar la espera bajo el mismo cerrojo que usa reply(): la respuesta no puede adelantarse.
            runCatching { synchronized(pendingReplies) { val id = s.send(type, body); if (onReply != null) pendingReplies[id] = onReply } }
                .onFailure { log?.event("send_failed", mapOf("type" to type, "err" to it.javaClass.simpleName)) }
        }
        return true
    }

    fun broadcast(type: String, body: JsonObject, needs: String) { val srv = server ?: return; async { srv.broadcast(type, body, needs) } }

    // ---- Lista negra de cada PC (apps cuyas notificaciones no quiere). El PC la envía al conectar y al cambiarla. ----
    private val pcBlocked = java.util.concurrent.ConcurrentHashMap<String, Set<String>>()
    /** true si todos los PCs conectados han bloqueado la app: no hace falta ni procesar la notificación. */
    fun blockedByAllPcs(pkg: String): Boolean {
        val peers = server?.connectedPeers().orEmpty()
        return peers.isNotEmpty() && peers.all { pkg in pcBlocked[it].orEmpty() }
    }
    /** Como [broadcast], pero sin enviar a los PCs que han bloqueado [pkg]. */
    fun broadcastApp(pkg: String, type: String, body: JsonObject, needs: String) {
        val srv = server ?: return
        async { srv.broadcast(type, body, needs) { fp -> pkg in pcBlocked[fp].orEmpty() } }
    }

    fun peerAllows(fp: String, perm: String) = session(fp)?.peerGrants?.contains(perm) == true

    /** Envía el portapapeles a los PCs que lo permiten. [force] reenvía aunque sea el mismo texto. */
    fun sendClipboard(text: String, force: Boolean = true): Int {
        val c = clipboard ?: return 0
        val eligible = connectedPeers.count { peerAllows(it, Perm.CLIPBOARD) }
        log?.event("clip_send", mapOf("chars" to text.length, "eligible" to eligible, "connected" to connectedPeers.size))
        if (eligible == 0) return 0
        async {
            if (force) c.forget()
            val n = c.localChanged(text)
            log?.event("clip_sent", mapOf("peers" to n))
        }
        return eligible
    }

    /** Motivo legible si el portapapeles no se pudo enviar. */
    fun clipboardBlockReason(): String = when {
        !running -> "Comunicate está detenido"
        connectedPeers.isEmpty() -> "Ningún PC conectado"
        connectedPeers.none { peerAllows(it, Perm.CLIPBOARD) } -> "El PC no permite recibir el portapapeles (actívalo en el PC: Permisos)"
        else -> "No se pudo enviar"
    }

    fun shareText(fp: String, text: String): Boolean {
        val url = text.trim().takeIf { it.startsWith("http://") || it.startsWith("https://") }
        return send(fp, "share_text", buildJsonObject { put("text", JsonPrimitive(text.take(30_000))); url?.let { put("url", JsonPrimitive(it)) } }, Perm.SHARE)
    }

    private val iconsSent = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()

    /** Icono de una app a un PC concreto (pestaña Aplicaciones). */
    fun sendAppIconTo(fp: String, pkg: String) {
        async {
            val png = iconPng(pkg) ?: return@async
            session(fp)?.send("app_icon", buildJsonObject { put("app", JsonPrimitive(pkg)); put("png", JsonPrimitive(png)) })
        }
    }

    private fun iconPng(pkg: String): String? = runCatching {
        val d = app.packageManager.getApplicationIcon(pkg)
        val bmp = android.graphics.Bitmap.createBitmap(96, 96, android.graphics.Bitmap.Config.ARGB_8888)
        val cv = android.graphics.Canvas(bmp); d.setBounds(0, 0, 96, 96); d.draw(cv)
        val out = java.io.ByteArrayOutputStream(); bmp.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, out)
        android.util.Base64.encodeToString(out.toByteArray(), android.util.Base64.NO_WRAP)
    }.getOrNull()?.takeIf { it.length <= 48_000 }

    /** Envía una vez por sesión el icono de la app (PNG 96 px) para que el PC muestre avisos con el icono real. */
    fun sendAppIcon(pkg: String) {
        if (!iconsSent.add(pkg)) return
        async {
            val png = runCatching {
                val d = app.packageManager.getApplicationIcon(pkg)
                val bmp = android.graphics.Bitmap.createBitmap(96, 96, android.graphics.Bitmap.Config.ARGB_8888)
                val cv = android.graphics.Canvas(bmp); d.setBounds(0, 0, 96, 96); d.draw(cv)
                val out = java.io.ByteArrayOutputStream(); bmp.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, out)
                android.util.Base64.encodeToString(out.toByteArray(), android.util.Base64.NO_WRAP)
            }.getOrNull() ?: return@async
            if (png.length > 48_000) return@async
            server?.broadcast("app_icon", buildJsonObject { put("app", JsonPrimitive(pkg)); put("png", JsonPrimitive(png)) }, Perm.NOTIFICATIONS)
        }
    }

    fun callEnded(key: String, reason: String) {
        broadcast("call_ended", buildJsonObject { put("key", JsonPrimitive(key)); put("reason", JsonPrimitive(reason)) }, Perm.NOTIFICATIONS)
    }

    fun sendBatteryTo(fp: String?) {
        val bm = app.getSystemService(Context.BATTERY_SERVICE) as android.os.BatteryManager
        val body = buildJsonObject { put("level", JsonPrimitive(bm.getIntProperty(android.os.BatteryManager.BATTERY_PROPERTY_CAPACITY))); put("charging", JsonPrimitive(bm.isCharging)) }
        if (fp == null) broadcast("battery", body, Perm.BATTERY) else send(fp, "battery", body, Perm.BATTERY)
    }

    // ---------------- mensajes recibidos del PC ----------------

    private fun miscFeature() = SimpleFeature("misc", mapOf(
        "share_text" to (Perm.SHARE to { s: PeerSession, m: Message -> m.str("text")?.take(30_000)?.let { serviceHooks?.sharedText(s.peerName, it); history.add("compartir", "texto de ${s.peerName}") }; Unit }),
        "ring" to (Perm.RING to { s: PeerSession, m: Message -> val on = m.body["on"]?.jsonPrimitive?.boolean ?: true; serviceHooks?.ring(on); if (on) history.add("localizar", "${s.peerName} hizo sonar el móvil"); Unit }),
        "media_key" to (Perm.MEDIA to { _: PeerSession, m: Message -> m.str("key")?.let(::mediaKey); Unit }),
        "media_state" to (Perm.MEDIA to { s: PeerSession, m: Message -> MediaBridge.remoteState(app, s.peerFingerprint, m.body); Unit }),
        "media_command" to (Perm.MEDIA to { _: PeerSession, m: Message -> MediaBridge.command(m); Unit }),
        "notif_blocklist" to (Perm.NOTIFICATIONS to { s: PeerSession, m: Message ->
            val apps = runCatching { m.body["apps"]!!.jsonArray.map { it.jsonPrimitive.content }.take(500).toSet() }.getOrDefault(emptySet())
            pcBlocked[s.peerFingerprint] = apps
            log?.event("notif_blocklist", mapOf("count" to apps.size)); Unit }),
        "notif_dismiss" to (Perm.NOTIFICATIONS to { _: PeerSession, m: Message -> m.str("key")?.let { NotificationForwarder.dismiss(it) }; Unit }),
        "call_reject" to (Perm.NOTIFICATIONS to { _: PeerSession, m: Message -> NotificationForwarder.rejectCall(m.str("key") ?: "", m.str("actionId") ?: ""); Unit }),
        "call_silence" to (Perm.NOTIFICATIONS to { s: PeerSession, _: Message -> val r = CallSilencer.silence(app)
            send(s.peerFingerprint, "call_silenced", buildJsonObject { put("mode", JsonPrimitive(r)) }); Unit }),
        "notif_action" to (Perm.NOTIFICATIONS to { _: PeerSession, m: Message -> NotificationForwarder.action(m.str("key") ?: "", m.str("actionId") ?: "", m.str("text")); Unit }),
        "commands_list" to (null to { s: PeerSession, m: Message ->
            commands[s.peerFingerprint] = runCatching { m.body["commands"]!!.jsonArray.map { val o = it.jsonObject
                CommandInfo(o["id"]!!.jsonPrimitive.content, o["name"]!!.jsonPrimitive.content.take(64), o["confirm"]?.jsonPrimitive?.boolean ?: true) }.take(100) }.getOrDefault(emptyList())
            changed() }),
        "command_result" to (null to ::reply),
        "fs_roots_result" to (null to ::reply),
        "fs_list_result" to (null to ::reply),
    ))

    @Volatile private var lastInputWarn = 0L
    private fun reply(s: PeerSession, m: Message) {
        // El PC no pudo aplicar una pulsación (Windows la bloqueó): avisar en el móvil, sin repetir constantemente.
        if (m.str("code") == "input_blocked" && System.currentTimeMillis() - lastInputWarn > 10_000) {
            lastInputWarn = System.currentTimeMillis()
            val why = m.str("message") ?: "El PC rechazó la pulsación"
            main.post { android.widget.Toast.makeText(app, "No se pudo escribir en el PC: $why", android.widget.Toast.LENGTH_LONG).show() }
        }
        m.re?.let { re -> synchronized(pendingReplies) { pendingReplies.remove(re) } }?.let { cb -> main.post { cb(m) } }
    }

    private fun setClipboard(text: String) {
        val cm = app.getSystemService(ClipboardManager::class.java)
        cm.setPrimaryClip(ClipData.newPlainText("Comunicate", text))
        history.add("portapapeles", "recibido del PC")
    }

    private fun mediaKey(key: String) {
        val am = app.getSystemService(AudioManager::class.java)
        when (key) {
            "volume_up" -> am.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_RAISE, AudioManager.FLAG_SHOW_UI)
            "volume_down" -> am.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_LOWER, AudioManager.FLAG_SHOW_UI)
            "mute" -> am.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_TOGGLE_MUTE, AudioManager.FLAG_SHOW_UI)
            else -> {
                val code = when (key) { "play_pause" -> KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE; "next" -> KeyEvent.KEYCODE_MEDIA_NEXT
                    "previous" -> KeyEvent.KEYCODE_MEDIA_PREVIOUS; "stop" -> KeyEvent.KEYCODE_MEDIA_STOP; else -> return }
                am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, code)); am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_UP, code))
            }
        }
    }

    // Ayudas para la interfaz
    fun commandsOf(fp: String) = commands[fp] ?: emptyList()
}
