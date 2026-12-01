package dev.mobilebridge.core.features

import dev.mobilebridge.core.DataChannelHandler
import dev.mobilebridge.core.DataChannelRequest
import dev.mobilebridge.core.ErrorCode
import dev.mobilebridge.core.EventLog
import dev.mobilebridge.core.Feature
import dev.mobilebridge.core.Hex
import dev.mobilebridge.core.Message
import dev.mobilebridge.core.PeerSession
import dev.mobilebridge.core.Perm
import dev.mobilebridge.core.Protocol
import dev.mobilebridge.core.ProtocolException
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonObject
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.concurrent.ConcurrentHashMap

@Serializable data class FileEntry(val path: String, val size: Long, val sha256: String)
@Serializable data class FileOffer(val tid: String, val files: List<FileEntry>)
@Serializable data class FileAccept(val tid: String, val offsets: List<Long>)
@Serializable data class FileReject(val tid: String, val reason: String)
@Serializable data class FileDone(val tid: String, val index: Int, val ok: Boolean, val error: String? = null)
@Serializable data class FileCancel(val tid: String)

object FileMsg {
    const val OFFER = "file_offer"; const val ACCEPT = "file_accept"; const val REJECT = "file_reject"
    const val DONE = "file_done"; const val CANCEL = "file_cancel"
}

/** Validación de rutas relativas recibidas: sin «..», absolutas, unidades ni caracteres de control. */
object PathSafety {
    private val bad = Regex("[\\u0000-\\u001f<>:\"|?*\\\\]")
    fun sanitize(rel: String): String? {
        if (rel.isEmpty() || rel.length > 1024) return null
        val parts = rel.split('/')
        if (parts.any { it.isEmpty() || it == "." || it == ".." || it.length > 255 || bad.containsMatchIn(it) || it.endsWith(" ") || it.endsWith(".") }) return null
        return parts.joinToString("/")
    }
}

object Hashing {
    fun sha256(input: InputStream): String {
        val md = MessageDigest.getInstance("SHA-256"); val buf = ByteArray(64 * 1024)
        input.use { while (true) { val n = it.read(buf); if (n < 0) break; md.update(buf, 0, n) } }
        return Hex.of(md.digest())
    }
    fun sha256(f: File) = sha256(f.inputStream())
}

/** Archivo a enviar. [open] debe posicionarse en [offset]. */
interface OutgoingFile {
    val path: String
    val size: Long
    fun open(offset: Long): InputStream
    fun sha256(): String = Hashing.sha256(open(0))
}

class LocalOutgoingFile(private val file: File, override val path: String) : OutgoingFile {
    override val size: Long get() = file.length()
    override fun open(offset: Long): InputStream = file.inputStream().also { s -> var left = offset; while (left > 0) { val k = s.skip(left); if (k <= 0) break; left -= k } }
}

/** Almacenamiento de recepción: archivos parciales en [workDir] y entrega final según plataforma. */
interface IncomingStorage {
    val workDir: File
    /** Mueve el archivo completo y verificado a su destino; devuelve la ubicación para mostrar. */
    fun finalize(peerName: String, relPath: String, part: File): String
    fun freeBytes(): Long { workDir.mkdirs(); return workDir.usableSpace }
}

class DirectoryIncomingStorage(private val dest: File, override val workDir: File = File(dest, ".mobilebridge-partial")) : IncomingStorage {
    override fun finalize(peerName: String, relPath: String, part: File): String {
        var target = File(dest, relPath)
        target.parentFile?.mkdirs()
        if (target.exists()) {
            val base = target.nameWithoutExtension; val ext = target.extension.let { if (it.isEmpty()) "" else ".$it" }
            var i = 1
            while (target.exists()) { target = File(target.parentFile, "$base ($i)$ext"); i++ }
        }
        if (!part.renameTo(target)) { part.copyTo(target); part.delete() }
        return target.absolutePath
    }
}

enum class Direction { INCOMING, OUTGOING }
enum class TransferState { OFFERED, ACTIVE, DONE, FAILED, CANCELLED, REJECTED }

data class TransferInfo(
    val tid: String, val peerFingerprint: String, val peerName: String, val direction: Direction,
    val files: List<FileEntry>, val transferred: Long, val state: TransferState, val error: String? = null,
    val locations: List<String> = emptyList(),
) { val total: Long get() = files.sumOf { it.size } }

interface TransferListener {
    /** Decide si se acepta una oferta entrante (ya validada). Por defecto, aceptar. */
    fun decide(offer: FileOffer, peerName: String): Boolean = true
    fun onUpdate(info: TransferInfo) {}
}

/**
 * Transferencia de archivos (Fase 4): oferta/aceptación por el canal de control y bytes por
 * un canal de datos TLS separado que siempre abre el cliente (PC). Integridad por SHA-256
 * por archivo; reanudación a partir del tamaño del parcial guardado.
 */
class FilesFeature(
    private val storage: IncomingStorage,
    private val listener: TransferListener,
    private val log: EventLog,
    private val maxTotalBytes: Long = 64L shl 30,
    private val maxFiles: Int = 10_000,
) : Feature, DataChannelHandler {
    override val id = Perm.FILES
    override val types = setOf(FileMsg.OFFER, FileMsg.ACCEPT, FileMsg.REJECT, FileMsg.DONE, FileMsg.CANCEL)
    override fun requiredGrant(type: String) = if (type == FileMsg.OFFER) Perm.FILES else null

    private class Incoming(val peerFp: String, val peerName: String, val offer: FileOffer, val done: BooleanArray, val locations: Array<String?>)
    private class Outgoing(val peerFp: String, var peerName: String, val offer: FileOffer, val sources: List<OutgoingFile>, val done: BooleanArray,
                           @Volatile var sent: LongArray, @Volatile var state: TransferState = TransferState.OFFERED)

    private val incoming = ConcurrentHashMap<String, Incoming>()
    private val outgoing = ConcurrentHashMap<String, Outgoing>()
    private val sessions = ConcurrentHashMap<String, PeerSession>()

    override fun onSessionReady(session: PeerSession) {
        sessions[session.peerFingerprint] = session
        // Reanudar envíos pendientes hacia este par.
        outgoing.values.filter { it.peerFp == session.peerFingerprint && it.state in setOf(TransferState.OFFERED, TransferState.ACTIVE) }
            .forEach { o -> runCatching { session.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), o.offer)) } }
    }
    override fun onSessionClosed(session: PeerSession) { sessions.remove(session.peerFingerprint, session) }

    fun transfers(): List<TransferInfo> = incoming.values.map { info(it) } + outgoing.values.map { info(it) }

    /** Ofrece archivos a un par. Calcula los hashes (lee los archivos completos). */
    fun offer(peerFp: String, peerName: String, files: List<OutgoingFile>): String {
        require(files.isNotEmpty())
        val entries = files.map { f -> FileEntry(PathSafety.sanitize(f.path) ?: throw IllegalArgumentException("bad path ${f.path}"), f.size, f.sha256()) }
        val tid = Hex.of(ByteArray(12).also { SecureRandom().nextBytes(it) })
        val o = Outgoing(peerFp, peerName, FileOffer(tid, entries), files, BooleanArray(files.size), LongArray(files.size))
        outgoing[tid] = o
        sessions[peerFp]?.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), o.offer))
        log.event("transfer_offered", mapOf("tid" to tid, "files" to entries.size, "bytes" to entries.sumOf { it.size }))
        listener.onUpdate(info(o))
        return tid
    }

    fun cancel(tid: String) {
        val peer = incoming.remove(tid)?.peerFp ?: outgoing.remove(tid)?.peerFp ?: return
        sessions[peer]?.let { runCatching { it.send(FileMsg.CANCEL, Protocol.body(FileCancel.serializer(), FileCancel(tid))) } }
        File(storage.workDir, tid).deleteRecursively()
        log.event("transfer_cancelled", mapOf("tid" to tid, "by" to "local"))
    }

    override fun onMessage(session: PeerSession, msg: Message) {
        when (msg.type) {
            FileMsg.OFFER -> onOffer(session, msg)
            FileMsg.ACCEPT -> {
                val a = msg.bodyAs(FileAccept.serializer())
                val o = outgoing[a.tid]?.takeIf { it.peerFp == session.peerFingerprint } ?: return session.error(msg, ErrorCode.NOT_FOUND, "tid")
                if (a.offsets.size != o.sources.size || a.offsets.withIndex().any { (i, v) -> v < 0 || v > o.sources[i].size }) return session.error(msg, ErrorCode.BAD_MESSAGE, "offsets")
                o.sent = a.offsets.toLongArray(); o.state = TransferState.ACTIVE
                listener.onUpdate(info(o))
            }
            FileMsg.REJECT -> {
                val r = msg.bodyAs(FileReject.serializer())
                outgoing.remove(r.tid)?.takeIf { it.peerFp == session.peerFingerprint }?.let { it.state = TransferState.REJECTED; listener.onUpdate(info(it, r.reason)) }
            }
            FileMsg.DONE -> {
                val d = msg.bodyAs(FileDone.serializer())
                val o = outgoing[d.tid]?.takeIf { it.peerFp == session.peerFingerprint } ?: return
                if (d.index !in o.done.indices) return
                if (d.ok) { o.done[d.index] = true; o.sent[d.index] = o.sources[d.index].size } else o.sent[d.index] = 0
                if (o.done.all { it }) { o.state = TransferState.DONE; outgoing.remove(d.tid); log.event("transfer_done", mapOf("tid" to d.tid, "dir" to "out")) }
                listener.onUpdate(info(o, d.error))
            }
            FileMsg.CANCEL -> {
                val c = msg.bodyAs(FileCancel.serializer())
                incoming.remove(c.tid)?.let { listener.onUpdate(info(it).copy(state = TransferState.CANCELLED)); File(storage.workDir, c.tid).deleteRecursively() }
                outgoing.remove(c.tid)?.let { it.state = TransferState.CANCELLED; listener.onUpdate(info(it)) }
                log.event("transfer_cancelled", mapOf("tid" to c.tid, "by" to "peer"))
            }
        }
    }

    private fun onOffer(session: PeerSession, msg: Message) {
        val offer = msg.bodyAs(FileOffer.serializer())
        fun reject(reason: String) { session.send(FileMsg.REJECT, Protocol.body(FileReject.serializer(), FileReject(offer.tid, reason))) }
        if (!offer.tid.matches(Regex("[0-9a-f]{8,64}"))) return session.error(msg, ErrorCode.BAD_MESSAGE, "tid")
        if (offer.files.isEmpty() || offer.files.size > maxFiles) return reject("too_many_files")
        if (offer.files.any { it.size < 0 || !it.sha256.matches(Regex("[0-9a-f]{64}")) || PathSafety.sanitize(it.path) != it.path }) return reject("bad_entry")
        val total = offer.files.sumOf { it.size }
        if (total > maxTotalBytes) return reject("too_large")
        val existing = incoming[offer.tid]
        if (existing != null && (existing.peerFp != session.peerFingerprint || existing.offer != offer)) return reject("tid_conflict")
        if (existing == null) {
            if (total > storage.freeBytes()) return reject("no_space")
            if (!listener.decide(offer, session.peerName)) return reject("declined")
        }
        val inc = existing ?: Incoming(session.peerFingerprint, session.peerName, offer, BooleanArray(offer.files.size), arrayOfNulls(offer.files.size))
        incoming[offer.tid] = inc
        val dir = File(storage.workDir, offer.tid).apply { mkdirs() }
        val offsets = offer.files.mapIndexed { i, f ->
            if (inc.done[i]) f.size else {
                val part = File(dir, "$i.part")
                if (part.length() > f.size) part.delete()
                part.length()
            }
        }
        session.send(FileMsg.ACCEPT, Protocol.body(FileAccept.serializer(), FileAccept(offer.tid, offsets)))
        log.event("transfer_accepted", mapOf("tid" to offer.tid, "files" to offer.files.size, "bytes" to total, "resume_bytes" to offsets.sum()))
        listener.onUpdate(info(inc))
        // Archivos vacíos: no necesitan canal de datos.
        offer.files.forEachIndexed { i, f -> if (f.size == 0L && !inc.done[i]) completeIncoming(inc, i, File(dir, "$i.part").apply { createNewFile() }) }
    }

    override fun onDataChannel(peerFingerprint: String, req: DataChannelRequest, input: InputStream, output: OutputStream): Boolean = when (req.dir) {
        "push" -> receive(peerFingerprint, req, input)
        "pull" -> sendData(peerFingerprint, req, output)
        else -> false
    }

    private fun receive(peerFp: String, req: DataChannelRequest, input: InputStream): Boolean {
        val inc = incoming[req.tid]?.takeIf { it.peerFp == peerFp } ?: return false
        if (req.index !in inc.offer.files.indices || inc.done[req.index]) return false
        val entry = inc.offer.files[req.index]
        val part = File(File(storage.workDir, req.tid).apply { mkdirs() }, "${req.index}.part")
        if (req.offset != part.length() || req.offset > entry.size) return false
        var remaining = entry.size - req.offset
        val buf = ByteArray(64 * 1024)
        var lastReport = 0L
        RandomAccessFile(part, "rw").use { raf ->
            raf.seek(req.offset)
            while (remaining > 0) {
                val n = input.read(buf, 0, minOf(buf.size.toLong(), remaining).toInt())
                if (n < 0) break
                raf.write(buf, 0, n); remaining -= n
                val now = System.currentTimeMillis()
                if (now - lastReport > 500) { lastReport = now; listener.onUpdate(info(inc)) }
            }
        }
        if (remaining > 0) { log.event("transfer_interrupted", mapOf("tid" to req.tid, "index" to req.index, "have" to part.length())); listener.onUpdate(info(inc)); return true }
        completeIncoming(inc, req.index, part)
        return true
    }

    private fun completeIncoming(inc: Incoming, index: Int, part: File) {
        val entry = inc.offer.files[index]
        val ok = Hashing.sha256(part) == entry.sha256
        if (ok) {
            inc.locations[index] = storage.finalize(inc.peerName, entry.path, part)
            inc.done[index] = true
        } else part.delete()
        sessions[inc.peerFp]?.let { runCatching { it.send(FileMsg.DONE, Protocol.body(FileDone.serializer(), FileDone(inc.offer.tid, index, ok, if (ok) null else "hash_mismatch"))) } }
        log.event(if (ok) "file_received" else "file_hash_mismatch", mapOf("tid" to inc.offer.tid, "index" to index, "bytes" to entry.size))
        if (inc.done.all { it }) { incoming.remove(inc.offer.tid); File(storage.workDir, inc.offer.tid).deleteRecursively(); log.event("transfer_done", mapOf("tid" to inc.offer.tid, "dir" to "in")) }
        listener.onUpdate(info(inc, if (ok) null else "hash_mismatch"))
    }

    private fun sendData(peerFp: String, req: DataChannelRequest, output: OutputStream): Boolean {
        val o = outgoing[req.tid]?.takeIf { it.peerFp == peerFp } ?: return false
        if (req.index !in o.sources.indices) return false
        val src = o.sources[req.index]
        if (req.offset < 0 || req.offset > src.size) return false
        o.state = TransferState.ACTIVE
        val buf = ByteArray(64 * 1024)
        var sent = req.offset; var lastReport = 0L
        src.open(req.offset).use { inp ->
            var remaining = src.size - req.offset
            while (remaining > 0) {
                val n = inp.read(buf, 0, minOf(buf.size.toLong(), remaining).toInt())
                if (n < 0) throw ProtocolException(ErrorCode.INTERNAL, "source shrank")
                output.write(buf, 0, n); remaining -= n; sent += n
                o.sent[req.index] = sent
                val now = System.currentTimeMillis()
                if (now - lastReport > 500) { lastReport = now; listener.onUpdate(info(o)) }
            }
        }
        output.flush()
        return true
    }

    private fun info(i: Incoming, err: String? = null): TransferInfo {
        val dir = File(storage.workDir, i.offer.tid)
        val transferred = i.offer.files.indices.sumOf { if (i.done[it]) i.offer.files[it].size else File(dir, "$it.part").length() }
        val state = if (i.done.all { it }) TransferState.DONE else TransferState.ACTIVE
        return TransferInfo(i.offer.tid, i.peerFp, i.peerName, Direction.INCOMING, i.offer.files, transferred, state, err, i.locations.filterNotNull())
    }

    private fun info(o: Outgoing, err: String? = null) =
        TransferInfo(o.offer.tid, o.peerFp, o.peerName, Direction.OUTGOING, o.offer.files, o.sent.sum(), o.state, err)
}

