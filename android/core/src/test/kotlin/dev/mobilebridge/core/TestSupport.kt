package dev.mobilebridge.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import org.bouncycastle.asn1.x500.X500Name
import org.bouncycastle.cert.jcajce.JcaX509CertificateConverter
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder
import java.math.BigInteger
import java.net.InetAddress
import java.net.InetSocketAddress
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.net.ssl.KeyManager
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLSocket

class TestIdentity(cn: String = "test") {
    val cert: X509Certificate
    val keyManagers: Array<KeyManager>
    init {
        val kp = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1")) }.generateKeyPair()
        val n = X500Name("CN=$cn"); val now = System.currentTimeMillis()
        cert = JcaX509CertificateConverter().getCertificate(
            JcaX509v3CertificateBuilder(n, BigInteger.ONE, Date(now - 60_000), Date(now + 86_400_000), n, kp.public)
                .build(JcaContentSignerBuilder("SHA256withECDSA").build(kp.private)))
        val ks = KeyStore.getInstance("PKCS12").apply { load(null, null); setKeyEntry("k", kp.private, CharArray(0), arrayOf(cert)) }
        keyManagers = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(ks, CharArray(0)) }.keyManagers
    }
    val fingerprint: String get() = Fingerprint.of(cert)
    val context get() = Tls.context(keyManagers)
}

/** Cliente mínimo de pruebas (el cliente real es el de .NET). */
class TestClient(val id: TestIdentity, private val serverPort: Int, private val expectedServerFp: String, layered: Boolean = false) : AutoCloseable {
    /** layered = TLS sobre un socket TCP en claro que el servidor recibe como flujo crudo (simula Bluetooth RFCOMM). */
    val socket: SSLSocket = (if (layered) {
        val plain = java.net.Socket().apply { connect(InetSocketAddress(InetAddress.getLoopbackAddress(), serverPort), 2000) }
        (id.context.socketFactory.createSocket(plain, "mobilebridge", serverPort, true) as SSLSocket).apply { useClientMode = true }
    } else id.context.socketFactory.createSocket() as SSLSocket).apply {
        if (!layered) connect(InetSocketAddress(InetAddress.getLoopbackAddress(), serverPort), 2000)
        soTimeout = 5000; startHandshake()
        check(Fingerprint.of(session.peerCertificates[0]) == expectedServerFp) { "pin mismatch" }
    }
    private val r = FrameReader(socket.inputStream)
    private val w = FrameWriter(socket.outputStream)
    var nextId = 1L
    fun send(type: String, body: JsonObject = JsonObject(emptyMap()), id: Long = nextId++) = w.writeMessage(Message(type = type, id = id, body = body))
    fun read(): Message? = r.readMessage()
    fun readType(type: String): Message { while (true) { val m = read() ?: error("eof waiting $type"); if (m.type == type || m.type == MsgType.ERROR) return m } }
    fun hello(grants: List<String> = Perm.ALL, role: String = "control", data: DataChannelRequest? = null): HelloAckBody {
        send(MsgType.HELLO, Protocol.body(HelloBody.serializer(), HelloBody("pc", "test", 1, 1, role, null, grants, data)))
        val m = readType(MsgType.HELLO_ACK)
        check(m.type == MsgType.HELLO_ACK) { "hello failed: ${m.body}" }
        return m.bodyAs(HelloAckBody.serializer())
    }
    /** Devuelve (resultado, código SAS calculado por el cliente). */
    fun pair(accept: Boolean = true, tamperReveal: Boolean = false): Pair<PairResultBody, String?> {
        val nc = Sas.nonce()
        send(MsgType.PAIR_REQUEST, Protocol.body(PairRequestBody.serializer(), PairRequestBody(Sas.commit(nc))))
        val ch = readType(MsgType.PAIR_CHALLENGE)
        if (ch.type == MsgType.ERROR) return PairResultBody(false, ch.str("code")) to null
        val ns = Hex.parse(ch.bodyAs(PairChallengeBody.serializer()).nonce)
        val revealed = if (tamperReveal) Sas.nonce() else nc
        send(MsgType.PAIR_REVEAL, Protocol.body(PairRevealBody.serializer(), PairRevealBody(Hex.of(revealed))))
        val code = Sas.code(expectedServerFp, id.fingerprint, nc, ns)
        if (!tamperReveal) send(MsgType.PAIR_CONFIRM, Protocol.body(PairConfirmBody.serializer(), PairConfirmBody(accept)))
        val res = readType(MsgType.PAIR_RESULT)
        return res.bodyAs(PairResultBody.serializer()) to code
    }
    fun text(t: String) = buildJsonObject { put("text", JsonPrimitive(t)) }
    override fun close() { runCatching { socket.close() } }
}

class RecordingConfirmer(var answer: Boolean = true) : PairingConfirmer {
    val prompts = java.util.concurrent.CopyOnWriteArrayList<PairingPrompt>()
    override fun confirm(prompt: PairingPrompt, timeoutMs: Long): Boolean { prompts += prompt; return answer }
}

fun waitFor(timeoutMs: Long = 3000, what: String = "condition", cond: () -> Boolean) {
    val end = System.currentTimeMillis() + timeoutMs
    while (System.currentTimeMillis() < end) { if (cond()) return; Thread.sleep(20) }
    check(cond()) { "$what not met in time" }
}
