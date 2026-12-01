package dev.mobilebridge.core

import kotlinx.serialization.KSerializer
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonObject

/** Protocolo v1. Ver docs/protocol/v1.md. */
object Protocol {
    const val VERSION = 1
    const val DEFAULT_TCP_PORT = 47100
    const val DEFAULT_UDP_DISCOVERY_PORT = 47101
    const val MAX_FRAME_BYTES = 64 * 1024
    const val MAX_NAME = 64
    const val DISCOVERY_PROBE = "MBDISCOVER1"
    const val SERVICE_TYPE_DNSSD = "_mobilebridge._tcp."
    val TLS_PROTOCOLS = arrayOf("TLSv1.3")

    val json: Json = Json {
        ignoreUnknownKeys = true
        explicitNulls = false
        encodeDefaults = true
    }

    fun <T> body(serializer: KSerializer<T>, value: T): JsonObject = json.encodeToJsonElement(serializer, value).jsonObject
    fun <T> parse(serializer: KSerializer<T>, body: JsonObject): T = try {
        json.decodeFromJsonElement(serializer, body)
    } catch (e: Exception) {
        throw ProtocolException(ErrorCode.BAD_MESSAGE, "invalid body: ${e.javaClass.simpleName}")
    }
}

object MsgType {
    const val HELLO = "hello"
    const val HELLO_ACK = "hello_ack"
    const val PING = "ping"
    const val PONG = "pong"
    const val BYE = "bye"
    const val ERROR = "error"
    const val PAIR_REQUEST = "pair_request"
    const val PAIR_CHALLENGE = "pair_challenge"
    const val PAIR_REVEAL = "pair_reveal"
    const val PAIR_CONFIRM = "pair_confirm"
    const val PAIR_RESULT = "pair_result"
    const val UNPAIR = "unpair"
    const val REVOKED = "revoked"
    const val PERMS = "perms"
    val CORE = setOf(HELLO, HELLO_ACK, PING, PONG, BYE, ERROR, PAIR_REQUEST, PAIR_CHALLENGE, PAIR_REVEAL,
        PAIR_CONFIRM, PAIR_RESULT, UNPAIR, REVOKED, PERMS)
}

object ErrorCode {
    const val BAD_FRAME = "bad_frame"
    const val BAD_MESSAGE = "bad_message"
    const val BAD_SEQUENCE = "bad_sequence"
    const val UNSUPPORTED_VERSION = "unsupported_version"
    const val NOT_READY = "not_ready"
    const val NOT_PAIRED = "not_paired"
    const val FORBIDDEN = "forbidden"
    const val UNKNOWN_TYPE = "unknown_type"
    const val BUSY = "busy"
    const val RATE_LIMITED = "rate_limited"
    const val PAIRING_REJECTED = "pairing_rejected"
    const val PAIRING_TIMEOUT = "pairing_timeout"
    const val BAD_KEY = "bad_key"
    const val NOT_FOUND = "not_found"
    const val INTERNAL = "internal"
}

/** Sobre común: {"v":1,"type":"...","id":n,"re":m,"body":{...}}. */
@Serializable
data class Message(
    val v: Int = Protocol.VERSION,
    val type: String,
    val id: Long,
    val re: Long? = null,
    val body: JsonObject = JsonObject(emptyMap()),
) {
    fun encode(): ByteArray = Protocol.json.encodeToString(serializer(), this).toByteArray(Charsets.UTF_8)
    fun <T> bodyAs(s: KSerializer<T>): T = Protocol.parse(s, body)
    fun str(key: String): String? = (body[key] as? JsonPrimitive)?.takeIf { it.isString }?.content

    fun validate() {
        if (id < 1) throw ProtocolException(ErrorCode.BAD_MESSAGE, "id must be >= 1")
        if (type.isEmpty() || type.length > 32 || !type.all { it in 'a'..'z' || it == '_' })
            throw ProtocolException(ErrorCode.BAD_MESSAGE, "invalid type")
    }

    companion object {
        fun decode(bytes: ByteArray): Message = try {
            Protocol.json.decodeFromString(serializer(), bytes.toString(Charsets.UTF_8))
        } catch (e: Exception) {
            throw ProtocolException(ErrorCode.BAD_MESSAGE, "unparseable message")
        }
    }
}

class ProtocolException(val code: String, message: String) : Exception(message)

// ---- Cuerpos de los mensajes del núcleo ----

@Serializable data class HelloBody(
    val name: String, val platform: String, val protoMin: Int, val protoMax: Int,
    val role: String = "control",           // "control" | "data"
    val heartbeatSec: Int? = null,          // preferencia del cliente (perfil energético)
    val grants: List<String> = emptyList(), // lo que el cliente permite hacer al servidor
    val data: DataChannelRequest? = null,
)

@Serializable data class DataChannelRequest(val tid: String, val index: Int, val offset: Long, val dir: String)

@Serializable data class HelloAckBody(
    val name: String, val platform: String, val proto: Int,
    val heartbeatSec: Int, val idleTimeoutSec: Int,
    val paired: Boolean,
    val grants: List<String> = emptyList(), // lo que el servidor permite hacer al cliente
    val profile: String = "immediate",
)

@Serializable data class ErrorBody(val code: String, val message: String? = null)
@Serializable data class PingBody(val ts: Long)
@Serializable data class ByeBody(val reason: String? = null)
@Serializable data class PairRequestBody(val commit: String)
@Serializable data class PairChallengeBody(val nonce: String)
@Serializable data class PairRevealBody(val nonce: String)
@Serializable data class PairConfirmBody(val accept: Boolean)
@Serializable data class PairResultBody(val ok: Boolean, val reason: String? = null, val grants: List<String> = emptyList())
@Serializable data class PermsBody(val grants: List<String>)

fun errorBody(code: String, message: String?) = buildJsonObject {
    put("code", JsonPrimitive(code)); message?.let { put("message", JsonPrimitive(it.take(256))) }
}
