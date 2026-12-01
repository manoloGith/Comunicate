package dev.mobilebridge.core

import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.security.cert.X509Certificate
import java.util.Timer
import java.util.concurrent.TimeUnit
import java.util.concurrent.locks.ReentrantLock
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLEngineResult
import javax.net.ssl.SSLEngineResult.HandshakeStatus
import javax.net.ssl.SSLException
import javax.net.ssl.SSLSocket
import kotlin.concurrent.timerTask

/**
 * Conexión TLS 1.3 (mTLS) independiente del transporte: TCP por Wi-Fi o un flujo de bytes por Bluetooth.
 * La sesión del servidor solo ve flujos ya cifrados, el certificado del par y un tiempo de espera de lectura.
 */
interface Link {
    val input: InputStream
    val output: OutputStream
    /** Tiempo máximo de una lectura bloqueada (ms); 0 = sin límite. Al agotarse, la lectura lanza [SocketTimeoutException]. */
    var timeoutMs: Int
    val remote: String?
    /** "wifi" o "bluetooth". */
    val transport: String
    val isClosed: Boolean
    val protocol: String
    val cipher: String
    /** Hace el saludo TLS y devuelve el certificado del par (ya validado por clave; la huella la comprueba el llamante). */
    fun handshake(): X509Certificate
    fun close()
}

object Transport { const val WIFI = "wifi"; const val BLUETOOTH = "bluetooth" }

/** TLS sobre un socket TCP (Wi-Fi / punto de acceso). */
class SocketLink(private val s: SSLSocket) : Link {
    override val input: InputStream get() = s.inputStream
    override val output: OutputStream get() = s.outputStream
    override var timeoutMs: Int
        get() = s.soTimeout
        set(v) { s.soTimeout = v }
    override val remote: String? get() = s.inetAddress?.hostAddress
    override val transport = Transport.WIFI
    override val isClosed: Boolean get() = s.isClosed
    override val protocol: String get() = s.session.protocol
    override val cipher: String get() = s.session.cipherSuite
    override fun handshake(): X509Certificate {
        s.tcpNoDelay = true
        s.startHandshake()
        return s.session.peerCertificates[0] as X509Certificate
    }
    override fun close() { runCatching { s.close() } }
}

/**
 * TLS mediante [SSLEngine] sobre flujos crudos (p. ej. un socket RFCOMM de Bluetooth, que no es un
 * `java.net.Socket`). Lectura y escritura pueden usarse desde hilos distintos. Las escrituras se agrupan
 * hasta `flush()` (o 16 KiB) para no generar un registro TLS por cada trozo pequeño: importa en Bluetooth.
 * Los tiempos de espera se vigilan con un temporizador que cierra el flujo si una lectura se pasa del límite.
 */
class StreamTlsLink(
    private val engine: SSLEngine,
    rawIn: InputStream,
    private val rawOut: OutputStream,
    private val closer: () -> Unit,
    override val remote: String?,
    override val transport: String,
) : Link {
    @Volatile private var closed = false
    @Volatile private var inboundDone = false
    @Volatile override var timeoutMs: Int = 0
    @Volatile private var readDeadline = Long.MAX_VALUE
    @Volatile private var timedOut = false

    private val raw = TimedInput(rawIn)
    private var netIn: ByteBuffer = ByteBuffer.allocate(engine.session.packetBufferSize)                 // modo escritura
    private var app: ByteBuffer = ByteBuffer.allocate(engine.session.applicationBufferSize).apply { flip() } // modo lectura
    private var netOut: ByteBuffer = ByteBuffer.allocate(engine.session.packetBufferSize)
    private val readLock = Any()
    private val writeLock = ReentrantLock()
    private val watchdog = Timer("mb-link-watchdog", true).apply {
        schedule(timerTask { if (System.currentTimeMillis() > readDeadline) { timedOut = true; close() } }, 1000, 1000)
    }

    override val input: InputStream = TlsIn()
    override val output: OutputStream = TlsOut()
    override val isClosed: Boolean get() = closed
    override val protocol: String get() = engine.session.protocol
    override val cipher: String get() = engine.session.cipherSuite

    override fun handshake(): X509Certificate {
        engine.beginHandshake()
        while (true) {
            when (engine.handshakeStatus) {
                HandshakeStatus.NEED_WRAP -> wrapAndSend(EMPTY)
                HandshakeStatus.NEED_UNWRAP, HandshakeStatus.NEED_UNWRAP_AGAIN -> if (!unwrapOnce()) throw EOFException("closed during handshake")
                HandshakeStatus.NEED_TASK -> runTasks()
                else -> return engine.session.peerCertificates[0] as X509Certificate
            }
        }
    }

    override fun close() {
        if (closed) return
        closed = true
        watchdog.cancel()
        // close_notify, sin bloquear si otro hilo está atascado escribiendo.
        if (!timedOut && writeLock.tryLock(200, TimeUnit.MILLISECONDS)) {
            try { runCatching { engine.closeOutbound(); wrapLocked(EMPTY) } } finally { writeLock.unlock() }
        }
        runCatching { closer() }
    }

    // ---- interno ----

    private fun runTasks() { while (true) (engine.delegatedTask ?: return).run() }

    /** Descifra un registro. Devuelve false si el par cerró. */
    private fun unwrapOnce(): Boolean {
        while (true) {
            netIn.flip(); app.compact()
            val r: SSLEngineResult = try { engine.unwrap(netIn, app) } finally { netIn.compact(); app.flip() }
            when (r.status) {
                SSLEngineResult.Status.OK -> { if (r.handshakeStatus == HandshakeStatus.NEED_TASK) runTasks(); return true }
                SSLEngineResult.Status.BUFFER_UNDERFLOW -> {
                    if (!netIn.hasRemaining()) netIn = ByteBuffer.allocate(netIn.capacity() + engine.session.packetBufferSize).also { netIn.flip(); it.put(netIn) }
                    val n = raw.read(netIn.array(), netIn.arrayOffset() + netIn.position(), netIn.remaining())
                    if (n < 0) return false
                    netIn.position(netIn.position() + n)
                }
                SSLEngineResult.Status.BUFFER_OVERFLOW ->
                    app = ByteBuffer.allocate(app.capacity() + engine.session.applicationBufferSize).also { it.put(app); it.flip() }
                SSLEngineResult.Status.CLOSED -> {
                    inboundDone = true
                    if (engine.handshakeStatus == HandshakeStatus.NEED_WRAP) runCatching { wrapAndSend(EMPTY) }
                    return false
                }
                else -> throw SSLException("unexpected unwrap status ${r.status}")
            }
        }
    }

    private fun wrapAndSend(src: ByteBuffer) {
        writeLock.lock()
        try { wrapLocked(src) } finally { writeLock.unlock() }
    }

    private fun wrapLocked(src: ByteBuffer) {
        do {
            netOut.clear()
            val r = engine.wrap(src, netOut)
            when (r.status) {
                SSLEngineResult.Status.OK, SSLEngineResult.Status.CLOSED -> {
                    netOut.flip()
                    if (netOut.hasRemaining()) rawOut.write(netOut.array(), netOut.arrayOffset(), netOut.limit())
                    if (r.handshakeStatus == HandshakeStatus.NEED_TASK) runTasks()
                    if (r.status == SSLEngineResult.Status.CLOSED) { rawOut.flush(); if (src.hasRemaining()) throw SSLException("connection closed"); return }
                }
                SSLEngineResult.Status.BUFFER_OVERFLOW -> netOut = ByteBuffer.allocate(netOut.capacity() * 2)
                else -> throw SSLException("unexpected wrap status ${r.status}")
            }
        } while (src.hasRemaining())
        rawOut.flush()
    }

    private inner class TlsIn : InputStream() {
        override fun read(): Int { val b = ByteArray(1); return if (read(b, 0, 1) <= 0) -1 else b[0].toInt() and 0xff }
        override fun read(b: ByteArray, off: Int, len: Int): Int = synchronized(readLock) {
            if (len == 0) return 0
            while (!app.hasRemaining()) {
                if (inboundDone || closed) return -1
                if (!unwrapOnce()) return -1
                when (engine.handshakeStatus) {
                    HandshakeStatus.NEED_WRAP -> wrapAndSend(EMPTY)   // p. ej. respuesta a KeyUpdate
                    HandshakeStatus.NEED_TASK -> runTasks()
                    else -> Unit
                }
            }
            val n = minOf(len, app.remaining())
            app.get(b, off, n)
            n
        }
        override fun available(): Int = app.remaining()
        override fun close() = this@StreamTlsLink.close()
    }

    private inner class TlsOut : OutputStream() {
        private val buf = ByteArrayOutputStream()
        override fun write(b: Int) = write(byteArrayOf(b.toByte()), 0, 1)
        @Synchronized override fun write(b: ByteArray, off: Int, len: Int) {
            if (closed) throw IOException("closed")
            buf.write(b, off, len)
            if (buf.size() >= 16_384) drain()
        }
        @Synchronized override fun flush() = drain()
        private fun drain() {
            if (buf.size() == 0) return
            val bb = ByteBuffer.wrap(buf.toByteArray()); buf.reset()
            wrapAndSend(bb)
        }
        override fun close() = this@StreamTlsLink.close()
    }

    /** Lecturas del flujo crudo con plazo: si se pasa, el vigilante cierra el enlace y aquí se lanza timeout. */
    private inner class TimedInput(private val inner: InputStream) : InputStream() {
        override fun read(): Int { val b = ByteArray(1); return if (read(b, 0, 1) <= 0) -1 else b[0].toInt() and 0xff }
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            val t = timeoutMs
            readDeadline = if (t > 0) System.currentTimeMillis() + t else Long.MAX_VALUE
            try {
                val n = inner.read(b, off, len)
                if (n < 0 && timedOut) throw SocketTimeoutException("read timeout")
                return n
            } catch (e: IOException) {
                if (timedOut) throw SocketTimeoutException("read timeout")
                throw e
            } finally { readDeadline = Long.MAX_VALUE }
        }
    }

    private companion object { val EMPTY: ByteBuffer = ByteBuffer.allocate(0) }
}
