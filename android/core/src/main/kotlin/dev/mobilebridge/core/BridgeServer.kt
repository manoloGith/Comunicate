package dev.mobilebridge.core

import kotlinx.serialization.json.JsonObject
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketException
import java.net.SocketTimeoutException
import java.security.cert.X509Certificate
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

/** Perfiles energéticos (Fase 3): solo cambian temporizadores y descubrimiento, nunca la seguridad. */
enum class EnergyProfile(val id: String, val heartbeatSec: Int, val idleTimeoutSec: Int) {
    IMMEDIATE("immediate", 30, 90),
    SAVER("saver", 120, 360);
    companion object { fun of(id: String?) = entries.firstOrNull { it.id == id } ?: IMMEDIATE }
}

data class ServerConfig(
    val name: String,
    val platform: String,
    val bindAddress: InetAddress? = null,
    val port: Int = Protocol.DEFAULT_TCP_PORT,
    val handshakeTimeoutMs: Int = 10_000,
    val pairingTimeoutMs: Long = 60_000,
    val maxConnections: Int = 8,
    val maxPairingAttemptsPerMinute: Int = 5,
)

data class PairingPrompt(val peerFingerprint: String, val peerName: String, val peerPlatform: String, val code: String, val peerAddress: String?)

/** Pide confirmación al usuario local. Bloquea hasta decidir o agotar [timeoutMs]. */
fun interface PairingConfirmer { fun confirm(prompt: PairingPrompt, timeoutMs: Long): Boolean }

interface ServerListener {
    fun onSessionCountChanged(count: Int) {}
    fun onPeerReady(device: PairedDevice) {}
    fun onPeerGone(fingerprint: String) {}
    fun onPaired(device: PairedDevice) {}
    fun onPeerGrantsChanged(fingerprint: String, grants: Set<String>) {}
}

/**
 * Servidor TLS 1.3 con autenticación mutua (v1). Un hilo por conexión, bloqueado en E/S
 * (sin sondeo ni WakeLock). Autoriza por huella del certificado del cliente contra el
 * registro de emparejamientos; los no emparejados solo pueden emparejarse.
 */
class BridgeServer(
    private val sslContext: SSLContext,
    private val localFingerprint: String,
    private val config: ServerConfig,
    private val registry: DeviceRegistry,
    private val confirmer: PairingConfirmer,
    private val log: EventLog = StdoutEventLog,
    private val listener: ServerListener = object : ServerListener {},
) {
    @Volatile var profile: EnergyProfile = EnergyProfile.IMMEDIATE
    @Volatile var localGrantsForNewDevices: Set<String> = Perm.DEFAULT
    /** Errores enviados por el par (p. ej. respuesta a una petición nuestra). */
    @Volatile var onPeerError: ((PeerSession, Message) -> Unit)? = null

    private val features = CopyOnWriteArrayList<Feature>()
    private val typeIndex = ConcurrentHashMap<String, Feature>()
    @Volatile private var dataHandler: DataChannelHandler? = null

    @Volatile private var serverSocket: SSLServerSocket? = null
    private var acceptThread: Thread? = null
    private val sessions = ConcurrentHashMap<Long, ServerSession>()
    private val sessionSeq = AtomicLong(0)
    private val pairingBusy = AtomicBoolean(false)
    private val pairingAttempts = ArrayDeque<Long>()

    val localPort: Int get() = serverSocket?.localPort ?: -1
    val sessionCount: Int get() = sessions.size

    fun register(f: Feature) {
        f.types.forEach { t ->
            require(t !in MsgType.CORE) { "type $t is reserved" }
            require(typeIndex.putIfAbsent(t, f) == null) { "type $t already registered" }
        }
        features += f
    }

    fun setDataHandler(h: DataChannelHandler) { dataHandler = h }

    /** Sesiones de control activas de un par. */
    fun sessionsOf(fp: String): List<PeerSession> = sessions.values.filter { it.peerFingerprint == fp && it.ready && !it.isData }
    fun connectedPeers(): Set<String> = sessions.values.filter { it.ready && !it.isData }.map { it.peerFingerprint }.toSet()

    /** Envía a todas las sesiones de control de un par. Devuelve el número de envíos. */
    fun sendTo(fp: String, type: String, body: JsonObject = JsonObject(emptyMap())): Int =
        sessionsOf(fp).count { runCatching { it.send(type, body) }.isSuccess }

    /** Envía a todas las sesiones de control listas; [skip] excluye pares por huella (p. ej. su lista negra). */
    fun broadcast(type: String, body: JsonObject, requiredPeerGrant: String? = null, skip: (String) -> Boolean = { false }): Int =
        sessions.values.filter { it.ready && !it.isData && (requiredPeerGrant == null || requiredPeerGrant in it.peerGrants) && !skip(it.peerFingerprint) }
            .count { runCatching { it.send(type, body) }.isSuccess }

    /** Revocación inmediata: borra el emparejamiento y cierra sus sesiones. */
    fun revoke(fp: String) {
        registry.remove(fp)
        sessions.values.filter { it.peerFingerprint == fp }.forEach { s ->
            runCatching { s.sendRaw(MsgType.REVOKED, JsonObject(emptyMap())) }
            s.close()
        }
        log.event("device_revoked", mapOf("fp_short" to Fingerprint.short(fp)))
    }

    fun updateGrants(fp: String, grants: Set<String>) {
        val d = registry.get(fp) ?: return
        registry.put(d.copy(grants = grants))
        sendTo(fp, MsgType.PERMS, Protocol.body(PermsBody.serializer(), PermsBody(grants.sorted())))
        log.event("grants_changed", mapOf("fp_short" to Fingerprint.short(fp), "grants" to grants.sorted().joinToString(",")))
    }

    @Synchronized
    fun start() {
        check(serverSocket == null) { "already started" }
        val ss = sslContext.serverSocketFactory.createServerSocket() as SSLServerSocket
        ss.reuseAddress = true
        ss.enabledProtocols = Protocol.TLS_PROTOCOLS
        ss.needClientAuth = true
        ss.bind(InetSocketAddress(config.bindAddress, config.port), 16)
        serverSocket = ss
        log.event("server_started", mapOf("port" to ss.localPort, "proto" to Protocol.VERSION))
        acceptThread = Thread({ acceptLoop(ss) }, "mb-accept").apply { isDaemon = true; start() }
    }

    @Synchronized
    fun stop() {
        val ss = serverSocket ?: return
        serverSocket = null
        runCatching { ss.close() }
        sessions.values.forEach { it.close() }
        sessions.clear()
        acceptThread?.join(2000)
        acceptThread = null
        log.event("server_stopped", emptyMap())
    }

    private fun acceptLoop(ss: SSLServerSocket) {
        while (!ss.isClosed) {
            val s = try { ss.accept() as SSLSocket } catch (e: IOException) {
                if (!ss.isClosed) log.event("accept_error", mapOf("err" to e.javaClass.simpleName)); continue
            }
            acceptLink(SocketLink(s))
        }
    }

    /**
     * Conexión entrante por otro transporte (Bluetooth RFCOMM): flujos crudos sobre los que se hace el mismo
     * TLS 1.3 con autenticación mutua que por Wi-Fi. A partir de ahí la sesión es idéntica (emparejamiento,
     * permisos, mensajes y canales de datos).
     */
    fun acceptStream(rawIn: java.io.InputStream, rawOut: java.io.OutputStream, closer: () -> Unit, transport: String) {
        if (serverSocket == null) { runCatching { closer() }; return }
        val engine = sslContext.createSSLEngine().apply {
            useClientMode = false; needClientAuth = true; enabledProtocols = Protocol.TLS_PROTOCOLS
        }
        acceptLink(StreamTlsLink(engine, rawIn, rawOut, closer, remote = transport, transport = transport))
    }

    private fun acceptLink(link: Link) {
        val sid = sessionSeq.incrementAndGet()
        if (sessions.size >= config.maxConnections) {
            log.event("conn_rejected_busy", mapOf("sid" to sid, "transport" to link.transport))
            Thread({ runCatching { link.timeoutMs = config.handshakeTimeoutMs; link.handshake()
                FrameWriter(link.output).writeMessage(Message(type = MsgType.ERROR, id = 1, body = errorBody(ErrorCode.BUSY, "too many connections"))) }
                link.close() }, "mb-reject").apply { isDaemon = true; start() }
            return
        }
        val sess = ServerSession(sid, link)
        sessions[sid] = sess
        listener.onSessionCountChanged(sessions.size)
        Thread({ sess.run() }, "mb-session-$sid").apply { isDaemon = true; start() }
    }

    private fun allowPairingAttempt(): Boolean = synchronized(pairingAttempts) {
        val now = System.currentTimeMillis()
        while (pairingAttempts.isNotEmpty() && now - pairingAttempts.first() > 60_000) pairingAttempts.removeFirst()
        if (pairingAttempts.size >= config.maxPairingAttemptsPerMinute) return false
        pairingAttempts.addLast(now); true
    }

    private inner class ServerSession(override val sessionId: Long, private val socket: Link) : PeerSession {
        private val writer by lazy { FrameWriter(socket.output) }
        override val transport: String get() = socket.transport
        private val outId = AtomicLong(0)
        private var lastInId = 0L
        @Volatile var ready = false
        @Volatile var isData = false
        override var peerFingerprint: String = ""; private set
        override var peerName: String = "?"; private set
        override var peerPlatform: String = "?"; private set
        @Volatile override var peerGrants: Set<String> = emptySet(); private set
        override val localGrants: Set<String> get() = registry.get(peerFingerprint)?.grants ?: emptySet()
        override val isOpen: Boolean get() = !socket.isClosed

        /** Asigna el id y escribe bajo el mismo cerrojo: los ids salen siempre en orden aunque envíen varios hilos. */
        fun sendRaw(type: String, body: JsonObject, re: Long? = null): Long = synchronized(writer) {
            val id = outId.incrementAndGet()
            writer.writeMessage(Message(type = type, id = id, re = re, body = body)); id
        }
        override fun send(type: String, body: JsonObject): Long = sendRaw(type, body)
        override fun reply(to: Message, type: String, body: JsonObject) { sendRaw(type, body, to.id) }
        override fun error(to: Message?, code: String, message: String?) { runCatching { sendRaw(MsgType.ERROR, errorBody(code, message), to?.id) } }
        fun close() = socket.close()

        private fun next(reader: FrameReader): Message? {
            val m = reader.readMessage() ?: return null
            if (m.id <= lastInId) throw ProtocolException(ErrorCode.BAD_SEQUENCE, "non-increasing id")
            lastInId = m.id
            return m
        }

        fun run() {
            val t0 = System.nanoTime()
            val peer = socket.remote
            var reason = "closed"
            var device: PairedDevice? = null
            try {
                socket.timeoutMs = config.handshakeTimeoutMs
                val cert = socket.handshake()
                if (!KeyPolicy.acceptable(cert)) { reason = "bad_key"; return }
                peerFingerprint = Fingerprint.of(cert)
                log.event("tls_ok", mapOf("sid" to sessionId, "peer" to peer, "transport" to socket.transport, "proto" to socket.protocol,
                    "cipher" to socket.cipher, "client_fp" to Fingerprint.short(peerFingerprint), "ms" to ms(t0)))
                val reader = FrameReader(socket.input)

                val hello = next(reader) ?: run { reason = "eof_before_hello"; return }
                if (hello.type != MsgType.HELLO) { error(hello, ErrorCode.NOT_READY, "hello required first"); reason = "not_ready"; return }
                val hb = hello.bodyAs(HelloBody.serializer())
                if (Protocol.VERSION !in hb.protoMin..hb.protoMax) { error(hello, ErrorCode.UNSUPPORTED_VERSION, "server speaks v${Protocol.VERSION}"); reason = "unsupported_version"; return }
                peerName = hb.name.take(Protocol.MAX_NAME); peerPlatform = hb.platform.take(32)
                peerGrants = hb.grants.filter { it in Perm.ALL }.toSet()
                device = registry.get(peerFingerprint)

                if (hb.role == "data") {
                    isData = true
                    val req = hb.data
                    val h = dataHandler
                    if (device == null) { error(hello, ErrorCode.NOT_PAIRED); reason = "data_not_paired"; return }
                    if (req == null || h == null) { error(hello, ErrorCode.BAD_MESSAGE, "no data handler"); reason = "data_bad"; return }
                    socket.timeoutMs = 60_000
                    reply(hello, MsgType.HELLO_ACK, ack(true, device))
                    reason = if (h.onDataChannel(peerFingerprint, req, socket.input, socket.output)) "data_done" else "data_refused"
                    runCatching { socket.output.flush() }
                    // Bluetooth: cerrar un socket RFCOMM en Android descarta lo que aún no ha salido. Tras enviar (pull),
                    // esperar a que el PC cierre (ha leído todo) antes de cerrar nosotros; máximo 30 s.
                    if (socket.transport != Transport.WIFI && req.dir == "pull") {
                        socket.timeoutMs = 30_000
                        runCatching { val b = ByteArray(512); while (socket.input.read(b) >= 0) Unit }
                    }
                    return
                }

                val p = profile
                val heartbeat = (hb.heartbeatSec ?: p.heartbeatSec).coerceIn(10, p.idleTimeoutSec / 3)
                reply(hello, MsgType.HELLO_ACK, ack(device != null, device, heartbeat))
                socket.timeoutMs = p.idleTimeoutSec * 1000
                if (device != null) becomeReady(device, peer)
                log.event("session_ready", mapOf("sid" to sessionId, "paired" to (device != null), "client_platform" to peerPlatform, "ms" to ms(t0)))

                while (true) {
                    val m = next(reader) ?: run { reason = "eof"; return }
                    when (m.type) {
                        MsgType.PING -> reply(m, MsgType.PONG, m.body)
                        MsgType.PONG -> Unit
                        MsgType.ERROR -> runCatching { onPeerError?.invoke(this, m) }
                        MsgType.BYE -> { reason = "bye:" + (m.str("reason") ?: "").take(32); return }
                        MsgType.PAIR_REQUEST -> {
                            // También si ya estaba emparejado: el PC pudo olvidar el móvil (desvincular, otra carpeta de
                            // datos…) mientras el móvil lo recuerda. Se repite el emparejamiento completo (mismo código).
                            val again = pair(m, reader, peer)
                            if (again != null) { val wasReady = device != null; device = again; if (!wasReady) becomeReady(again, peer) }
                        }
                        MsgType.UNPAIR -> {
                            if (device == null) { error(m, ErrorCode.NOT_PAIRED); continue }
                            registry.remove(peerFingerprint)
                            log.event("device_unpaired_by_peer", mapOf("fp_short" to Fingerprint.short(peerFingerprint)))
                            reply(m, MsgType.PAIR_RESULT, Protocol.body(PairResultBody.serializer(), PairResultBody(false, "unpaired")))
                            reason = "unpaired"; return
                        }
                        MsgType.PERMS -> {
                            if (device == null) { error(m, ErrorCode.NOT_PAIRED); continue }
                            peerGrants = m.bodyAs(PermsBody.serializer()).grants.filter { it in Perm.ALL }.toSet()
                            listener.onPeerGrantsChanged(peerFingerprint, peerGrants)
                        }
                        else -> dispatch(m, device)
                    }
                }
            } catch (e: SocketTimeoutException) { reason = "timeout"
            } catch (e: ProtocolException) { reason = "protocol:" + e.code; error(null, e.code, e.message)
            } catch (e: javax.net.ssl.SSLException) { reason = "tls:" + e.javaClass.simpleName
            } catch (e: SocketException) { reason = "socket"
            } catch (e: IOException) { reason = "io:" + e.javaClass.simpleName
            } catch (e: Exception) { reason = "internal:" + e.javaClass.simpleName
            } finally {
                close()
                sessions.remove(sessionId)
                if (ready) {
                    features.forEach { f -> runCatching { f.onSessionClosed(this) } }
                    if (sessionsOf(peerFingerprint).isEmpty()) listener.onPeerGone(peerFingerprint)
                }
                log.event("session_closed", mapOf("sid" to sessionId, "reason" to reason, "data" to isData, "duration_ms" to ms(t0)))
                listener.onSessionCountChanged(sessions.size)
            }
        }

        private fun ack(paired: Boolean, device: PairedDevice?, heartbeat: Int = profile.heartbeatSec) = Protocol.body(HelloAckBody.serializer(),
            HelloAckBody(config.name, config.platform, Protocol.VERSION, heartbeat, profile.idleTimeoutSec, paired,
                device?.grants?.sorted() ?: emptyList(), profile.id))

        private fun becomeReady(d: PairedDevice, peer: String?) {
            // Una sola sesión de control por identidad de PC: la nueva sustituye a las anteriores
            // (sockets muertos tras un cambio de red, u otra instancia de la app con la misma identidad).
            sessions.values.filter { it !== this && it.ready && !it.isData && it.peerFingerprint == peerFingerprint }.forEach { old ->
                runCatching { old.sendRaw(MsgType.BYE, Protocol.body(ByeBody.serializer(), ByeBody("superseded"))) }
                old.close()
                log.event("session_superseded", mapOf("old_sid" to old.sessionId, "new_sid" to sessionId))
            }
            val updated = d.copy(name = peerName, platform = peerPlatform, lastSeen = System.currentTimeMillis(), lastAddress = if (socket.transport == Transport.WIFI) peer else d.lastAddress)
            registry.put(updated)
            ready = true
            listener.onPeerReady(updated)
            features.forEach { f -> runCatching { f.onSessionReady(this) }.onFailure { log.event("feature_error", mapOf("feature" to f.id, "err" to it.javaClass.simpleName)) } }
        }

        private fun dispatch(m: Message, device: PairedDevice?) {
            val f = typeIndex[m.type] ?: return error(m, ErrorCode.UNKNOWN_TYPE, m.type)
            if (device == null || !ready) return error(m, ErrorCode.NOT_PAIRED)
            val need = f.requiredGrant(m.type)
            if (need != null && need !in localGrants) return error(m, ErrorCode.FORBIDDEN, need)
            try { f.onMessage(this, m) } catch (e: ProtocolException) { error(m, e.code, e.message) }
            catch (e: Exception) { log.event("feature_error", mapOf("feature" to f.id, "err" to e.javaClass.simpleName)); error(m, ErrorCode.INTERNAL) }
        }

        private fun pairResult(m: Message, ok: Boolean, reason: String?, grants: List<String> = emptyList()) =
            reply(m, MsgType.PAIR_RESULT, Protocol.body(PairResultBody.serializer(), PairResultBody(ok, reason, grants)))

        /** Flujo de emparejamiento (ver [Sas]). Devuelve el dispositivo emparejado o null. */
        private fun pair(req: Message, reader: FrameReader, peer: String?): PairedDevice? {
            if (!allowPairingAttempt()) { error(req, ErrorCode.RATE_LIMITED, "too many pairing attempts"); return null }
            if (!pairingBusy.compareAndSet(false, true)) { error(req, ErrorCode.BUSY, "another pairing in progress"); return null }
            val prevTimeout = socket.timeoutMs
            try {
                socket.timeoutMs = (config.pairingTimeoutMs + 15_000).toInt()
                val commit = req.bodyAs(PairRequestBody.serializer()).commit
                val ns = Sas.nonce()
                reply(req, MsgType.PAIR_CHALLENGE, Protocol.body(PairChallengeBody.serializer(), PairChallengeBody(Hex.of(ns))))
                val reveal = nextSkippingPings(reader) ?: return null
                if (reveal.type != MsgType.PAIR_REVEAL) { error(reveal, ErrorCode.BAD_MESSAGE, "expected pair_reveal"); return null }
                val nc = runCatching { Hex.parse(reveal.bodyAs(PairRevealBody.serializer()).nonce) }.getOrNull()
                if (nc == null || nc.size != Sas.NONCE_BYTES || !Fingerprint.equalsConstantTime(Sas.commit(nc), commit)) {
                    log.event("pairing_failed", mapOf("why" to "bad_commit")); pairResult(reveal, false, "bad_commit"); return null
                }
                val code = Sas.code(localFingerprint, peerFingerprint, nc, ns)
                log.event("pairing_prompt", mapOf("client_fp" to Fingerprint.short(peerFingerprint)))
                val localOk = runCatching { confirmer.confirm(PairingPrompt(peerFingerprint, peerName, peerPlatform, code, peer), config.pairingTimeoutMs) }.getOrDefault(false)
                if (!localOk) { pairResult(reveal, false, "rejected_by_peer"); log.event("pairing_rejected", mapOf("by" to "local")); return null }
                val confirm = nextSkippingPings(reader) ?: return null
                if (confirm.type != MsgType.PAIR_CONFIRM) { error(confirm, ErrorCode.BAD_MESSAGE, "expected pair_confirm"); return null }
                if (!confirm.bodyAs(PairConfirmBody.serializer()).accept) { pairResult(confirm, false, "rejected_by_you"); log.event("pairing_rejected", mapOf("by" to "remote")); return null }
                // Re-emparejar conserva los permisos que ya tenía ese PC.
                val d = PairedDevice(peerFingerprint, peerName, peerPlatform, System.currentTimeMillis(), registry.get(peerFingerprint)?.grants ?: localGrantsForNewDevices)
                registry.put(d)
                pairResult(confirm, true, null, d.grants.sorted())
                log.event("paired", mapOf("client_fp" to Fingerprint.short(peerFingerprint), "platform" to peerPlatform))
                listener.onPaired(d)
                return d
            } finally {
                pairingBusy.set(false)
                if (!socket.isClosed) socket.timeoutMs = prevTimeout
            }
        }

        private fun nextSkippingPings(reader: FrameReader): Message? {
            while (true) {
                val m = next(reader) ?: return null
                if (m.type == MsgType.PING) { reply(m, MsgType.PONG, m.body); continue }
                return m
            }
        }
    }

    private fun ms(t0: Long) = (System.nanoTime() - t0) / 1_000_000
}
