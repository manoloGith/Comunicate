package dev.mobilebridge.core

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketException
import kotlinx.serialization.Serializable

@Serializable
data class DiscoveryReply(
    val svc: String = "mobilebridge",
    val v: Int = Protocol.VERSION,
    val port: Int,
    val fp: String,
    val name: String,
)

/**
 * Responde a sondas UDP de difusión (`MBDISCOVER0`) con un JSON unicast.
 * Bloqueado en receive(): no consume CPU mientras no llegan paquetes.
 * Limitación: algunos hotspots filtran la difusión entre clientes y el AP; por
 * eso es solo uno de los tres mecanismos evaluados.
 */
class DiscoveryResponder(
    private val reply: DiscoveryReply,
    private val udpPort: Int = Protocol.DEFAULT_UDP_DISCOVERY_PORT,
    private val log: EventLog = StdoutEventLog,
    private val maxRepliesPerSecond: Int = 20,
) {
    @Volatile private var socket: DatagramSocket? = null
    private var thread: Thread? = null

    val localPort: Int get() = socket?.localPort ?: -1

    @Synchronized
    fun start() {
        check(socket == null)
        val s = DatagramSocket(null).apply {
            reuseAddress = true
            broadcast = true
            bind(InetSocketAddress(udpPort))
        }
        socket = s
        log.event("discovery_started", mapOf("udp_port" to s.localPort))
        thread = Thread({ loop(s) }, "mb-discovery").apply { isDaemon = true; start() }
    }

    @Synchronized
    fun stop() {
        val s = socket ?: return
        socket = null
        s.close()
        thread?.join(2000)
        thread = null
        log.event("discovery_stopped", emptyMap())
    }

    private fun loop(s: DatagramSocket) {
        val buf = ByteArray(64)
        val payload = Protocol.json.encodeToString(DiscoveryReply.serializer(), reply).toByteArray()
        var windowStart = System.currentTimeMillis()
        var count = 0
        while (!s.isClosed) {
            val p = DatagramPacket(buf, buf.size)
            try {
                s.receive(p)
            } catch (e: SocketException) {
                break
            }
            val text = String(p.data, p.offset, p.length, Charsets.US_ASCII)
            if (text != Protocol.DISCOVERY_PROBE) continue
            val now = System.currentTimeMillis()
            if (now - windowStart >= 1000) { windowStart = now; count = 0 }
            if (++count > maxRepliesPerSecond) continue // límite anti-abuso
            runCatching { s.send(DatagramPacket(payload, payload.size, p.socketAddress)) }
            log.event("discovery_probe", mapOf("from" to p.address.hostAddress))
        }
    }
}
