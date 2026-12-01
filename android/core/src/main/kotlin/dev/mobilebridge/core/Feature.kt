package dev.mobilebridge.core

import kotlinx.serialization.json.JsonObject
import java.io.InputStream
import java.io.OutputStream

/** Vista de una sesión autenticada y emparejada que se entrega a los complementos. */
interface PeerSession {
    val sessionId: Long
    val peerFingerprint: String
    val peerName: String
    val peerPlatform: String
    /** Lo que el par me permite hacer (anunciado por el par). */
    val peerGrants: Set<String>
    /** Lo que yo permito al par (registro local). */
    val localGrants: Set<String>
    val isOpen: Boolean
    /** Transporte de la sesión: "wifi" o "bluetooth" (para aligerar lo que se envía por Bluetooth). */
    val transport: String get() = Transport.WIFI
    fun send(type: String, body: JsonObject = JsonObject(emptyMap())): Long
    fun reply(to: Message, type: String, body: JsonObject = JsonObject(emptyMap()))
    fun error(to: Message?, code: String, message: String? = null)
}

/**
 * Complemento. Declara los tipos de mensaje que recibe y, para cada uno, el permiso local
 * que el par necesita (o null si es la respuesta a algo que yo inicié). El núcleo hace la
 * comprobación de permisos antes de llamar a [onMessage].
 */
interface Feature {
    val id: String
    val types: Set<String>
    fun requiredGrant(type: String): String? = id
    fun onMessage(session: PeerSession, msg: Message)
    fun onSessionReady(session: PeerSession) {}
    fun onSessionClosed(session: PeerSession) {}
}

/** Canal de datos (flujo binario separado del control), p. ej. para archivos. */
interface DataChannelHandler {
    /** Devuelve true si aceptó y procesó el canal. */
    fun onDataChannel(peerFingerprint: String, req: DataChannelRequest, input: InputStream, output: OutputStream): Boolean
}

class EchoFeature : Feature {
    override val id = Perm.ECHO
    override val types = setOf("echo", "echo_reply")
    override fun requiredGrant(type: String) = if (type == "echo") Perm.ECHO else null
    override fun onMessage(session: PeerSession, msg: Message) {
        if (msg.type == "echo") {
            val text = msg.str("text") ?: return session.error(msg, ErrorCode.BAD_MESSAGE, "missing text")
            if (text.length > 4096) return session.error(msg, ErrorCode.BAD_MESSAGE, "text too long")
            session.reply(msg, "echo_reply", msg.body)
        }
    }
}
