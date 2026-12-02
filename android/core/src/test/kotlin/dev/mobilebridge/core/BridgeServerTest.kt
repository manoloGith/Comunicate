package dev.mobilebridge.core

import dev.mobilebridge.core.features.ClipBody
import dev.mobilebridge.core.features.ClipboardFeature
import dev.mobilebridge.core.features.DirectoryIncomingStorage
import dev.mobilebridge.core.features.FileAccept
import dev.mobilebridge.core.features.FileDone
import dev.mobilebridge.core.features.FileEntry
import dev.mobilebridge.core.features.FileMsg
import dev.mobilebridge.core.features.FileOffer
import dev.mobilebridge.core.features.FilesFeature
import dev.mobilebridge.core.features.Hashing
import dev.mobilebridge.core.features.LocalOutgoingFile
import dev.mobilebridge.core.features.TransferListener
import java.io.File
import java.net.InetAddress
import kotlin.io.path.createTempDirectory
import kotlin.test.AfterTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class BridgeServerTest {
    private val serverId = TestIdentity("server")
    private val clientId = TestIdentity("client")
    private val registry = MemoryDeviceRegistry()
    private val confirmer = RecordingConfirmer()
    private val events = java.util.concurrent.CopyOnWriteArrayList<Pair<String, Map<String, Any?>>>()
    private val log = EventLog { n, f -> events += n to f }
    private val tmp = createTempDirectory("mbtest").toFile()
    private val clips = java.util.concurrent.CopyOnWriteArrayList<String>()
    val clipboard = ClipboardFeature { clips += it }
    val files = FilesFeature(DirectoryIncomingStorage(File(tmp, "in")), object : TransferListener {}, log)
    private val server = BridgeServer(serverId.context, serverId.fingerprint,
        ServerConfig("srv", "jvm", bindAddress = InetAddress.getLoopbackAddress(), port = 0, pairingTimeoutMs = 2000), registry, confirmer, log).apply {
        register(EchoFeature()); register(clipboard); register(files); setDataHandler(files); start()
    }

    @AfterTest fun tearDown() { runCatching { rawListener.close() }; server.stop(); tmp.deleteRecursively(); if (System.getenv("MB_DEBUG") != null) events.forEach { println(it) } }

    private fun client(id: TestIdentity = clientId) = TestClient(id, server.localPort, serverId.fingerprint)
    private fun paired(): TestClient = client().also { c -> c.hello(); assertTrue(c.pair().first.ok) }

    @Test fun unpairedCanOnlyPair() {
        client().use { c ->
            val ack = c.hello()
            assertFalse(ack.paired)
            c.send("echo", c.text("x"))
            assertEquals(ErrorCode.NOT_PAIRED, c.readType("echo_reply").str("code"))
        }
    }

    @Test fun pairingShowsSameCodeOnBothSidesAndPersists() {
        client().use { c ->
            c.hello()
            val (res, code) = c.pair()
            assertTrue(res.ok)
            assertEquals(code, confirmer.prompts.single().code)
            assertEquals(clientId.fingerprint, confirmer.prompts.single().peerFingerprint)
            assertTrue(Perm.ECHO in res.grants && Perm.INPUT !in res.grants)
            c.send("echo", c.text("hola")); assertEquals("hola", c.readType("echo_reply").str("text"))
        }
        assertNotNull(registry.get(clientId.fingerprint))
        client().use { c -> assertTrue(c.hello().paired) } // reconexión ya emparejado
    }

    @Test fun alreadyPairedPcCanPairAgain() {
        // El PC olvidó el móvil pero el móvil no: volver a emparejar debe funcionar (y conservar permisos).
        paired().close()
        server.updateGrants(clientId.fingerprint, Perm.DEFAULT + Perm.INPUT)
        client().use { c ->
            assertTrue(c.hello().paired)
            val (res, code) = c.pair()
            assertTrue(res.ok, "re-pair: ${res.reason}")
            assertNotNull(code)
            c.send("echo", c.text("de nuevo"))
            assertEquals("de nuevo", c.readType("echo_reply").str("text"))
        }
        assertTrue(Perm.INPUT in registry.get(clientId.fingerprint)!!.grants)
    }

    @Test fun pairingRejectedLocally() {
        confirmer.answer = false
        client().use { c -> c.hello(); val (r, _) = c.pair(); assertFalse(r.ok); assertEquals("rejected_by_peer", r.reason) }
        assertNull(registry.get(clientId.fingerprint))
    }

    @Test fun pairingRejectedRemotely() {
        client().use { c -> c.hello(); val (r, _) = c.pair(accept = false); assertFalse(r.ok) }
        assertNull(registry.get(clientId.fingerprint))
    }

    @Test fun badCommitmentFails() {
        client().use { c -> c.hello(); val (r, _) = c.pair(tamperReveal = true); assertEquals("bad_commit", r.reason) }
        assertTrue(confirmer.prompts.isEmpty()); assertNull(registry.get(clientId.fingerprint))
    }

    @Test fun pairingRateLimited() {
        confirmer.answer = false
        val results = (1..7).map { client(TestIdentity("c$it")).use { c -> c.hello(); c.pair().first } }
        assertTrue(results.any { it.reason == ErrorCode.RATE_LIMITED })
    }

    @Test fun differentClientKeyIsNotPaired() {
        paired().close()
        client(TestIdentity("other")).use { assertFalse(it.hello().paired) }
    }

    @Test fun revokeClosesSessionImmediately() {
        paired().use { c ->
            server.revoke(clientId.fingerprint)
            assertEquals(MsgType.REVOKED, c.read()!!.type)
            assertNull(c.read())
        }
        client().use { assertFalse(it.hello().paired) }
    }

    @Test fun permissionsAreEnforcedAndPushed() {
        paired().use { c ->
            server.updateGrants(clientId.fingerprint, setOf(Perm.FILES))
            assertEquals(listOf(Perm.FILES), c.readType(MsgType.PERMS).bodyAs(PermsBody.serializer()).grants)
            c.send("echo", c.text("x"))
            val e = c.readType("echo_reply"); assertEquals(ErrorCode.FORBIDDEN, e.str("code"))
        }
    }

    @Test fun sequenceMustIncrease() {
        paired().use { c ->
            c.send(MsgType.PING, c.text("x"), id = 1)
            assertEquals(ErrorCode.BAD_SEQUENCE, c.readType("x").str("code"))
        }
    }

    @Test fun unpairByPeer() {
        paired().use { c -> c.send(MsgType.UNPAIR); assertEquals("unpaired", c.readType(MsgType.PAIR_RESULT).bodyAs(PairResultBody.serializer()).reason) }
        waitFor { registry.get(clientId.fingerprint) == null }
    }

    @Test fun unknownTypeReported() {
        paired().use { c -> c.send("teleport"); assertEquals(ErrorCode.UNKNOWN_TYPE, c.readType("x").str("code")) }
    }

    @Test fun clipboardLoopPrevention() {
        paired().use { c ->
            waitFor { server.connectedPeers().isNotEmpty() }
            c.send(ClipboardFeature.TYPE, Protocol.body(ClipBody.serializer(), ClipBody("desde pc", ClipboardFeature.hash("desde pc"))))
            waitFor { clips == listOf("desde pc") }
            assertEquals(0, clipboard.localChanged("desde pc")) // el eco local no vuelve al PC
            assertEquals(1, clipboard.localChanged("nuevo en móvil"))
            assertEquals("nuevo en móvil", c.readType(ClipboardFeature.TYPE).bodyAs(ClipBody.serializer()).text)
        }
    }

    @Test fun fileTransferPushWithResumeAndIntegrity() {
        val data = ByteArray(300_000) { (it * 31).toByte() }
        val src = File(tmp, "src.bin").apply { writeBytes(data) }
        val entry = FileEntry("carpeta/datos.bin", data.size.toLong(), Hashing.sha256(src))
        paired().use { c ->
            c.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), FileOffer("abcdef0123", listOf(entry))))
            assertEquals(listOf(0L), c.readType(FileMsg.ACCEPT).bodyAs(FileAccept.serializer()).offsets)
            // Primer canal de datos: se corta a mitad.
            client().use { d ->
                d.hello(role = "data", data = DataChannelRequest("abcdef0123", 0, 0, "push"))
                d.socket.outputStream.write(data, 0, 100_000); d.socket.outputStream.flush()
            }
            waitFor(what = "partial") { File(tmp, "in/.mobilebridge-partial/abcdef0123/0.part").length() == 100_000L }
            // Re-oferta: el receptor indica dónde reanudar.
            c.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), FileOffer("abcdef0123", listOf(entry))))
            assertEquals(listOf(100_000L), c.readType(FileMsg.ACCEPT).bodyAs(FileAccept.serializer()).offsets)
            client().use { d ->
                d.hello(role = "data", data = DataChannelRequest("abcdef0123", 0, 100_000, "push"))
                d.socket.outputStream.write(data, 100_000, data.size - 100_000); d.socket.outputStream.flush()
                val done = c.readType(FileMsg.DONE).bodyAs(FileDone.serializer())
                assertTrue(done.ok)
            }
        }
        assertTrue(File(tmp, "in/carpeta/datos.bin").readBytes().contentEquals(data))
    }

    // ---- Mismo protocolo sobre un flujo crudo (lo que llega por Bluetooth RFCOMM) ----

    /** Puerto TCP en claro cuyas conexiones se entregan al servidor como flujos crudos ([BridgeServer.acceptStream]). */
    private val rawListener = java.net.ServerSocket(0, 8, InetAddress.getLoopbackAddress()).also { ss ->
        Thread { while (!ss.isClosed) { val s = runCatching { ss.accept() }.getOrNull() ?: break
            server.acceptStream(s.getInputStream(), s.getOutputStream(), { s.close() }, Transport.BLUETOOTH) } }.apply { isDaemon = true; start() }
    }
    private fun streamClient() = TestClient(clientId, rawListener.localPort, serverId.fingerprint, layered = true)

    @Test fun pairingAndMessagesOverRawStream() {
        streamClient().use { c ->
            assertFalse(c.hello().paired)
            assertTrue(c.pair().first.ok)
            c.send("echo", c.text("hola por bluetooth"))
            assertEquals("hola por bluetooth", c.readType("echo_reply").str("text"))
            waitFor(what = "transport") { server.sessionsOf(clientId.fingerprint).any { it.transport == Transport.BLUETOOTH } }
        }
        rawListener.close()
    }

    @Test fun fileTransferOverRawStream() {
        val data = ByteArray(200_000) { (it * 7).toByte() }
        val src = File(tmp, "bt.bin").apply { writeBytes(data) }
        val entry = FileEntry("bt.bin", data.size.toLong(), Hashing.sha256(src))
        streamClient().use { c ->
            c.hello(); assertTrue(c.pair().first.ok)
            c.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), FileOffer("b7000001ab", listOf(entry))))
            assertEquals(listOf(0L), c.readType(FileMsg.ACCEPT).bodyAs(FileAccept.serializer()).offsets)
            streamClient().use { d ->
                d.hello(role = "data", data = DataChannelRequest("b7000001ab", 0, 0, "push"))
                d.socket.outputStream.write(data); d.socket.outputStream.flush()
                assertTrue(c.readType(FileMsg.DONE).bodyAs(FileDone.serializer()).ok)
            }
        }
        assertTrue(File(tmp, "in/bt.bin").readBytes().contentEquals(data))
        rawListener.close()
    }

    @Test fun silentRawStreamTimesOut() {
        val quick = BridgeServer(serverId.context, serverId.fingerprint,
            ServerConfig("srv", "jvm", bindAddress = InetAddress.getLoopbackAddress(), port = 0, handshakeTimeoutMs = 1000), registry, confirmer, log).apply { start() }
        java.net.ServerSocket(0, 8, InetAddress.getLoopbackAddress()).use { ss ->
            java.net.Socket(InetAddress.getLoopbackAddress(), ss.localPort).use { plain ->
                val s = ss.accept()
                quick.acceptStream(s.getInputStream(), s.getOutputStream(), { s.close() }, Transport.BLUETOOTH)
                plain.soTimeout = 5000
                val t0 = System.currentTimeMillis()
                assertEquals(-1, runCatching { plain.getInputStream().read() }.getOrDefault(-1)) // el servidor corta al agotar el plazo
                assertTrue(System.currentTimeMillis() - t0 < 4000)
            }
        }
        waitFor(what = "timeout event") { events.any { it.first == "session_closed" && it.second["reason"] == "timeout" } }
        quick.stop(); rawListener.close()
    }

    @Test fun fileHashMismatchDetected() {
        val entry = FileEntry("x.bin", 4, "00".repeat(32))
        paired().use { c ->
            c.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), FileOffer("abcdef0124", listOf(entry))))
            c.readType(FileMsg.ACCEPT)
            client().use { d -> d.hello(role = "data", data = DataChannelRequest("abcdef0124", 0, 0, "push")); d.socket.outputStream.write(byteArrayOf(1, 2, 3, 4)); d.socket.outputStream.flush()
                val done = c.readType(FileMsg.DONE).bodyAs(FileDone.serializer()); assertFalse(done.ok); assertEquals("hash_mismatch", done.error) }
        }
        assertFalse(File(tmp, "in/x.bin").exists())
    }

    @Test fun fileTransferPullFromServer() {
        val data = ByteArray(150_000) { it.toByte() }
        val src = File(tmp, "out.bin").apply { writeBytes(data) }
        paired().use { c ->
            waitFor { server.connectedPeers().isNotEmpty() }
            val tid = files.offer(clientId.fingerprint, "pc", listOf(LocalOutgoingFile(src, "out.bin")))
            val offer = c.readType(FileMsg.OFFER).bodyAs(FileOffer.serializer())
            assertEquals(tid, offer.tid)
            c.send(FileMsg.ACCEPT, Protocol.body(FileAccept.serializer(), FileAccept(tid, listOf(50_000))))
            client().use { d ->
                d.hello(role = "data", data = DataChannelRequest(tid, 0, 50_000, "pull"))
                val got = d.socket.inputStream.readBytes()
                assertTrue(got.contentEquals(data.copyOfRange(50_000, data.size)))
            }
            c.send(FileMsg.DONE, Protocol.body(FileDone.serializer(), FileDone(tid, 0, true)))
            waitFor { files.transfers().none { it.tid == tid } }
        }
    }

    @Test fun maliciousPathRejected() {
        paired().use { c ->
            c.send(FileMsg.OFFER, Protocol.body(FileOffer.serializer(), FileOffer("abcdef0125", listOf(FileEntry("../../evil", 1, "00".repeat(32))))))
            assertEquals("bad_entry", c.readType(FileMsg.REJECT).str("reason"))
        }
    }

    @Test fun dataChannelRequiresPairing() {
        client().use { d ->
            d.send(MsgType.HELLO, Protocol.body(HelloBody.serializer(), HelloBody("pc", "t", 1, 1, "data", null, emptyList(), DataChannelRequest("abcdef0126", 0, 0, "push"))))
            assertEquals(ErrorCode.NOT_PAIRED, d.readType(MsgType.HELLO_ACK).str("code"))
        }
    }

    @Test fun newSessionSupersedesOldOne() {
        paired().use { first ->
            waitFor { server.sessionsOf(clientId.fingerprint).size == 1 }
            client().use { second ->
                assertTrue(second.hello().paired)
                val bye = first.readType(MsgType.BYE)
                assertEquals("superseded", bye.str("reason"))
                waitFor { server.sessionsOf(clientId.fingerprint).size == 1 }
                second.send("echo", second.text("sigo")); assertEquals("sigo", second.readType("echo_reply").str("text"))
            }
        }
    }

    @Test fun concurrentSendsKeepIdsInOrder() {
        paired().use { c ->
            waitFor { server.connectedPeers().isNotEmpty() }
            val threads = (1..8).map { t -> Thread { repeat(50) { server.sendTo(clientId.fingerprint, "perms", Protocol.body(PermsBody.serializer(), PermsBody(listOf("echo")))) } } }
            threads.forEach { it.start() }; threads.forEach { it.join() }
            var last = 0L
            repeat(400) { val m = c.read()!!; assertTrue(m.id > last, "ids out of order: ${m.id} after $last"); last = m.id }
        }
    }

    @Test fun profileSaverChangesTimers() {
        server.profile = EnergyProfile.SAVER
        paired().use { c -> c.close() }
        client().use { val a = it.hello(); assertEquals(120, a.heartbeatSec); assertEquals(360, a.idleTimeoutSec); assertEquals("saver", a.profile) }
    }
}
