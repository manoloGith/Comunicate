package dev.mobilebridge.core.features

import dev.mobilebridge.core.Feature
import dev.mobilebridge.core.Hex
import dev.mobilebridge.core.Message
import dev.mobilebridge.core.PeerSession
import dev.mobilebridge.core.Perm
import dev.mobilebridge.core.Protocol
import dev.mobilebridge.core.ProtocolException
import dev.mobilebridge.core.ErrorCode
import kotlinx.serialization.Serializable
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

@Serializable data class ClipBody(val text: String, val hash: String)

/** Portapapeles bidireccional con prevención de bucles por hash del contenido. */
class ClipboardFeature(private val apply: (String) -> Unit) : Feature {
    companion object { const val TYPE = "clip_set"; const val MAX_CHARS = 30_000
        fun hash(text: String) = Hex.of(MessageDigest.getInstance("SHA-256").digest(text.toByteArray()))
    }
    override val id = Perm.CLIPBOARD
    override val types = setOf(TYPE)
    @Volatile private var lastRemote: String? = null
    @Volatile private var lastSent: String? = null
    private val sessions = ConcurrentHashMap<Long, PeerSession>()

    override fun onSessionReady(session: PeerSession) { sessions[session.sessionId] = session }
    override fun onSessionClosed(session: PeerSession) { sessions.remove(session.sessionId) }

    override fun onMessage(session: PeerSession, msg: Message) {
        val c = msg.bodyAs(ClipBody.serializer())
        if (c.text.length > MAX_CHARS) throw ProtocolException(ErrorCode.BAD_MESSAGE, "clip too long")
        val h = hash(c.text)
        if (h == lastRemote || h == lastSent) return
        lastRemote = h
        apply(c.text)
    }

    /** Olvida el último valor enviado (envío manual explícito del usuario). */
    fun forget() { lastSent = null; lastRemote = null }

    /** Llamar cuando cambia el portapapeles local. Devuelve el número de pares a los que se envió. */
    fun localChanged(text: String): Int {
        if (text.isEmpty() || text.length > MAX_CHARS) return 0
        val h = hash(text)
        if (h == lastRemote || h == lastSent) return 0
        lastSent = h
        val body = Protocol.body(ClipBody.serializer(), ClipBody(text, h))
        return sessions.values.filter { Perm.CLIPBOARD in it.peerGrants }.count { runCatching { it.send(TYPE, body) }.isSuccess }
    }
}

/** Complemento genérico para mensajes simples: tipo → (permiso requerido, manejador). */
class SimpleFeature(
    override val id: String,
    private val handlers: Map<String, Pair<String?, (PeerSession, Message) -> Unit>>,
    private val onReady: (PeerSession) -> Unit = {},
    private val onClosed: (PeerSession) -> Unit = {},
) : Feature {
    override val types = handlers.keys
    override fun requiredGrant(type: String) = handlers[type]?.first
    override fun onMessage(session: PeerSession, msg: Message) { handlers[msg.type]?.second?.invoke(session, msg) }
    override fun onSessionReady(session: PeerSession) = onReady(session)
    override fun onSessionClosed(session: PeerSession) = onClosed(session)
}
