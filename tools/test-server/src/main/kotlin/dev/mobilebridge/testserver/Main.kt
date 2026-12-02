package dev.mobilebridge.testserver

import dev.mobilebridge.core.BridgeServer
import dev.mobilebridge.core.DiscoveryReply
import dev.mobilebridge.core.DiscoveryResponder
import dev.mobilebridge.core.EchoFeature
import dev.mobilebridge.core.EnergyProfile
import dev.mobilebridge.core.FileDeviceRegistry
import dev.mobilebridge.core.Fingerprint
import dev.mobilebridge.core.PairedDevice
import dev.mobilebridge.core.PairingConfirmer
import dev.mobilebridge.core.Perm
import dev.mobilebridge.core.PeerSession
import dev.mobilebridge.core.Protocol
import dev.mobilebridge.core.ServerConfig
import dev.mobilebridge.core.ServerListener
import dev.mobilebridge.core.StdoutEventLog
import dev.mobilebridge.core.Tls
import dev.mobilebridge.core.features.ClipboardFeature
import dev.mobilebridge.core.features.DirectoryIncomingStorage
import dev.mobilebridge.core.features.FilesFeature
import dev.mobilebridge.core.features.LocalOutgoingFile
import dev.mobilebridge.core.features.SimpleFeature
import dev.mobilebridge.core.features.TransferInfo
import dev.mobilebridge.core.features.TransferListener
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import java.io.File

/**
 * Emula el servicio Android en un PC (mismo núcleo) para pruebas de interoperabilidad.
 * Opciones: --port N --udp-port N(-1 desactiva) --identity F.p12 --registry F.json --incoming DIR
 *           --pairing accept|reject|ask --profile immediate|saver --offer-on-connect FICHERO
 *           --notify-on-connect (envía batería y una notificación de prueba al conectar)
 */
fun main(args: Array<String>) {
    val opts = HashMap<String, String>()
    var i = 0
    while (i < args.size) { val k = args[i]; val v = args.getOrNull(i + 1); if (v != null && !v.startsWith("--")) { opts[k] = v; i += 2 } else { opts[k] = "true"; i++ } }
    val port = opts["--port"]?.toInt() ?: Protocol.DEFAULT_TCP_PORT
    val udpPort = opts["--udp-port"]?.toInt() ?: Protocol.DEFAULT_UDP_DISCOVERY_PORT
    val ks = SelfSigned.loadOrCreate(File(opts["--identity"] ?: "build/test-identity.p12"), "mobile-bridge-test-server")
    val fp = Fingerprint.of(ks.getCertificate("identity"))
    val registry = FileDeviceRegistry(File(opts["--registry"] ?: "build/test-registry.json"))
    val mode = opts["--pairing"] ?: "ask"
    val confirmer = PairingConfirmer { p, _ ->
        println("PAIRING_CODE ${p.code} peer=${p.peerName}"); System.out.flush()
        when (mode) { "accept" -> true; "reject" -> false; else -> { print("¿Aceptar? [s/N] "); System.out.flush(); readLine()?.trim()?.lowercase() in setOf("s", "si", "y") } }
    }
    lateinit var server: BridgeServer
    val clipboard = ClipboardFeature { println("CLIPBOARD ${it.take(80)}"); System.out.flush() }
    val files = FilesFeature(DirectoryIncomingStorage(File(opts["--incoming"] ?: "build/incoming")), object : TransferListener {
        override fun onUpdate(info: TransferInfo) { if (info.state.name == "DONE") { println("TRANSFER_DONE ${info.direction} ${info.tid} ${info.locations.joinToString(";")}"); System.out.flush() } }
    }, StdoutEventLog)
    val misc = SimpleFeature("misc", mapOf(
        "share_text" to (Perm.SHARE to { _: PeerSession, m -> println("SHARE ${m.str("text")}"); System.out.flush() }),
        "ring" to (Perm.RING to { _: PeerSession, m -> println("RING ${m.body["on"]}"); System.out.flush() }),
        "media_key" to (Perm.MEDIA to { _: PeerSession, m -> println("MEDIA ${m.str("key")}"); System.out.flush() }),
        "notif_dismiss" to (Perm.NOTIFICATIONS to { _: PeerSession, m -> println("NOTIF_DISMISS ${m.str("key")}"); System.out.flush() }),
        "notif_action" to (Perm.NOTIFICATIONS to { _: PeerSession, m -> println("NOTIF_ACTION ${m.str("key")} ${m.str("actionId")} ${m.str("text")}"); System.out.flush() }),
        "media_command" to (Perm.MEDIA to { _: PeerSession, m -> println("MEDIA_COMMAND ${m.str("action")}"); System.out.flush() }),
        "media_state" to (Perm.MEDIA to { _: PeerSession, m -> println("PC_MEDIA ${m.str("title")}"); System.out.flush() }),
        "call_reject" to (Perm.NOTIFICATIONS to { _: PeerSession, m -> println("CALL_REJECT ${m.str("key")} ${m.str("actionId")}"); System.out.flush() }),
        "call_silence" to (Perm.NOTIFICATIONS to { ses: PeerSession, m -> println("CALL_SILENCE ${m.str("key")}"); System.out.flush()
            ses.send("call_silenced", buildJsonObject { put("mode", JsonPrimitive("vibrate")) }); Unit }),
        "commands_list" to (null to { _: PeerSession, m -> println("COMMANDS ${m.body}"); System.out.flush() }),
        "command_result" to (null to { _: PeerSession, m -> println("COMMAND_RESULT ${m.body}"); System.out.flush() }),
        "fs_roots_result" to (null to { _: PeerSession, m -> println("FS_ROOTS ${m.body}"); System.out.flush() }),
        "fs_list_result" to (null to { _: PeerSession, m -> println("FS_LIST ${m.body}"); System.out.flush() }),
    ), onReady = { s ->
        if (opts.containsKey("--notify-on-connect")) Thread {
            Thread.sleep(300)
            if (Perm.BATTERY in s.peerGrants) s.send("battery", buildJsonObject { put("level", JsonPrimitive(77)); put("charging", JsonPrimitive(false)) })
            if (Perm.NOTIFICATIONS in s.peerGrants) s.send("notif_posted", buildJsonObject {
                put("key", JsonPrimitive("k1")); put("app", JsonPrimitive("com.example.chat")); put("appName", JsonPrimitive("Chat"))
                put("title", JsonPrimitive("Hola")); put("text", JsonPrimitive("Mensaje de prueba")); put("time", JsonPrimitive(System.currentTimeMillis()))
            })
            if (Perm.NOTIFICATIONS in s.peerGrants) {
                val now = System.currentTimeMillis()
                fun icon(r: Int, g: Int, b: Int): String {
                    val img = java.awt.image.BufferedImage(96, 96, java.awt.image.BufferedImage.TYPE_INT_ARGB)
                    val gr = img.createGraphics(); gr.setRenderingHint(java.awt.RenderingHints.KEY_ANTIALIASING, java.awt.RenderingHints.VALUE_ANTIALIAS_ON)
                    gr.color = java.awt.Color(r, g, b); gr.fillRoundRect(0, 0, 96, 96, 40, 40); gr.color = java.awt.Color.WHITE; gr.fillOval(24, 24, 48, 48); gr.dispose()
                    val out = java.io.ByteArrayOutputStream(); javax.imageio.ImageIO.write(img, "png", out)
                    return java.util.Base64.getEncoder().encodeToString(out.toByteArray())
                }
                s.send("app_icon", buildJsonObject { put("app", JsonPrimitive("com.whatsapp")); put("png", JsonPrimitive(icon(37, 211, 102))) })
                s.send("app_icon", buildJsonObject { put("app", JsonPrimitive("org.telegram.messenger")); put("png", JsonPrimitive(icon(42, 171, 238))) })
                fun msg(t: String, time: Long, sender: String) = buildJsonObject { put("text", JsonPrimitive(t)); put("time", JsonPrimitive(time)); put("sender", JsonPrimitive(sender)) }
                s.send("notif_posted", buildJsonObject {
                    put("key", JsonPrimitive("wa1")); put("app", JsonPrimitive("com.whatsapp")); put("appName", JsonPrimitive("WhatsApp"))
                    put("title", JsonPrimitive("Ana")); put("text", JsonPrimitive("¿Comemos juntos?")); put("time", JsonPrimitive(now))
                    put("actions", kotlinx.serialization.json.JsonArray(listOf(buildJsonObject { put("id", JsonPrimitive("0")); put("title", JsonPrimitive("Responder")); put("reply", JsonPrimitive(true)) })))
                    put("messages", kotlinx.serialization.json.JsonArray(listOf(msg("Hola!", now - 60_000, "Ana"), msg("Mira el sitio: https://example.org/menu/hoy", now - 30_000, "Ana"), msg("¿Comemos juntos?", now, "Ana"))))
                })
                // Imagen de prueba asociada al último mensaje.
                run {
                    val img = java.awt.image.BufferedImage(480, 320, java.awt.image.BufferedImage.TYPE_INT_RGB)
                    val g = img.createGraphics(); g.paint = java.awt.GradientPaint(0f, 0f, java.awt.Color(255, 160, 80), 480f, 320f, java.awt.Color(120, 60, 200)); g.fillRect(0, 0, 480, 320)
                    g.color = java.awt.Color.WHITE; g.font = java.awt.Font("SansSerif", java.awt.Font.BOLD, 40); g.drawString("Foto de prueba", 90, 175); g.dispose()
                    val out = java.io.ByteArrayOutputStream(); javax.imageio.ImageIO.write(img, "jpg", out)
                    s.send("notif_image", buildJsonObject { put("key", JsonPrimitive("wa1")); put("app", JsonPrimitive("com.whatsapp")); put("time", JsonPrimitive(now))
                        put("jpeg", JsonPrimitive(java.util.Base64.getEncoder().encodeToString(out.toByteArray()))) })
                }
                s.send("notif_posted", buildJsonObject {
                    put("key", JsonPrimitive("tg1")); put("app", JsonPrimitive("org.telegram.messenger")); put("appName", JsonPrimitive("Telegram"))
                    put("title", JsonPrimitive("Familia")); put("text", JsonPrimitive("x")); put("time", JsonPrimitive(now)); put("conversation", JsonPrimitive("Familia")); put("isGroup", JsonPrimitive(true))
                    put("messages", kotlinx.serialization.json.JsonArray(listOf(msg("¿A qué hora llegáis?", now - 30_000, "Mamá"), msg("Sobre las 8", now, "Luis"))))
                })
                if (opts.containsKey("--call-on-connect")) s.send("call_incoming", buildJsonObject {
                    put("key", JsonPrimitive("call1")); put("app", JsonPrimitive("com.whatsapp")); put("appName", JsonPrimitive("WhatsApp")); put("caller", JsonPrimitive("Ana García"))
                    put("text", JsonPrimitive("Llamada de voz entrante")); put("time", JsonPrimitive(now))
                    put("actions", kotlinx.serialization.json.JsonArray(listOf(buildJsonObject { put("id", JsonPrimitive("0")); put("title", JsonPrimitive("Rechazar")) }, buildJsonObject { put("id", JsonPrimitive("1")); put("title", JsonPrimitive("Responder")) })))
                })
                // Simula que el usuario contesta la llamada y lee el chat de Telegram en el móvil.
                if (opts.containsKey("--call-on-connect")) Thread {
                    Thread.sleep(2000)
                    runCatching {
                        s.send("call_ended", buildJsonObject { put("key", JsonPrimitive("call1")); put("reason", JsonPrimitive("answered")) })
                        s.send("notif_removed", buildJsonObject { put("key", JsonPrimitive("tg1")); put("reason", JsonPrimitive("app_cancel")) })
                    }
                }.start()
            }
            if (Perm.MEDIA in s.peerGrants) {
                val img = java.awt.image.BufferedImage(160, 160, java.awt.image.BufferedImage.TYPE_INT_RGB)
                val g = img.createGraphics(); g.paint = java.awt.GradientPaint(0f, 0f, java.awt.Color(230, 60, 90), 160f, 160f, java.awt.Color(40, 40, 160)); g.fillRect(0, 0, 160, 160)
                g.color = java.awt.Color.WHITE; g.font = java.awt.Font("SansSerif", java.awt.Font.BOLD, 70); g.drawString("♪", 52, 105); g.dispose()
                val out = java.io.ByteArrayOutputStream(); javax.imageio.ImageIO.write(img, "jpg", out)
                s.send("media_state", buildJsonObject {
                    put("active", JsonPrimitive(true)); put("app", JsonPrimitive("Spotify")); put("title", JsonPrimitive("Canción de prueba")); put("artist", JsonPrimitive("Artista Ejemplo"))
                    put("album", JsonPrimitive("Álbum")); put("durationMs", JsonPrimitive(215_000)); put("positionMs", JsonPrimitive(42_000)); put("playing", JsonPrimitive(true))
                    put("art", JsonPrimitive(java.util.Base64.getEncoder().encodeToString(out.toByteArray())))
                })
            }
            if (Perm.CLIPBOARD in s.peerGrants) clipboard.localChanged("texto desde el móvil de prueba " + System.nanoTime())
            if (Perm.INPUT in s.peerGrants) s.send("input_move", buildJsonObject { put("dx", JsonPrimitive(5)); put("dy", JsonPrimitive(-5)) })
            if (Perm.COMMANDS in s.peerGrants) s.send("command_run", buildJsonObject { put("id", JsonPrimitive("echo")) })
            if (Perm.BROWSE in s.peerGrants) { s.send("fs_roots"); s.send("fs_list", buildJsonObject { put("root", JsonPrimitive("docs")); put("path", JsonPrimitive("")) }) }
        }.start()
        opts["--notif-flood"]?.toIntOrNull()?.let { n ->
            // Ráfaga concurrente de notificaciones (varios hilos, chats y re-publicaciones) para pruebas de robustez.
            repeat(4) { t -> Thread {
                Thread.sleep(1500)
                repeat(n) { i ->
                    val now = System.currentTimeMillis()
                    val chat = listOf("Ana", "Luis", "Trabajo", "Familia 👨‍👩‍👧", "Grupo con nombre muy largo para ver cómo se recorta en la interfaz")[i % 5]
                    runCatching { s.send("notif_posted", buildJsonObject {
                        put("key", JsonPrimitive("flood-$t-${i % 7}")); put("app", JsonPrimitive(if (i % 3 == 0) "org.telegram.messenger" else "com.whatsapp"))
                        put("appName", JsonPrimitive(if (i % 3 == 0) "Telegram" else "WhatsApp")); put("title", JsonPrimitive(chat)); put("text", JsonPrimitive("Mensaje $t-$i 😀 " + "x".repeat(i % 50)))
                        put("time", JsonPrimitive(now)); put("conversation", JsonPrimitive(chat)); put("isGroup", JsonPrimitive(i % 2 == 0))
                        put("messages", kotlinx.serialization.json.JsonArray(listOf(buildJsonObject { put("text", JsonPrimitive("Mensaje $t-$i 😀")); put("time", JsonPrimitive(now)); put("sender", JsonPrimitive("Persona ${i % 4}")) })))
                    }) }
                    if (i % 5 == 0) runCatching { s.send("notif_removed", buildJsonObject { put("key", JsonPrimitive("flood-$t-${(i + 3) % 7}")) }) }
                    Thread.sleep(5)
                }
            }.start() }
        }
        opts["--offer-on-connect"]?.let { path -> Thread { Thread.sleep(500); files.offer(s.peerFingerprint, s.peerName, listOf(LocalOutgoingFile(File(path), File(path).name))) }.start() }
    })
    server = BridgeServer(Tls.context(SelfSigned.keyManagers(ks)), fp, ServerConfig("test-server", "jvm", port = port), registry, confirmer, StdoutEventLog,
        object : ServerListener { override fun onPaired(device: PairedDevice) { println("PAIRED ${device.name}"); System.out.flush() } })
    server.profile = EnergyProfile.of(opts["--profile"])
    if (opts.containsKey("--grant-all")) server.localGrantsForNewDevices = Perm.ALL.toSet()
    listOf(EchoFeature(), clipboard, files, misc).forEach(server::register)
    server.setDataHandler(files)
    server.start()
    val disco = DiscoveryResponder(DiscoveryReply(port = server.localPort, fp = Fingerprint.short(fp), name = "test-server"), udpPort)
    if (udpPort >= 0) disco.start()
    // «Bluetooth» simulado: puertos TCP en claro cuyas conexiones van por el mismo camino que RFCOMM en el móvil
    // (TLS sobre flujo crudo). --bt-ports control,datos
    opts["--bt-ports"]?.split(",")?.map { it.toInt() }?.forEach { p ->
        val ss = java.net.ServerSocket(p, 8, java.net.InetAddress.getLoopbackAddress())
        Thread { while (true) { val s = runCatching { ss.accept() }.getOrNull() ?: break
            server.acceptStream(s.getInputStream(), s.getOutputStream(), { runCatching { s.close() } }, dev.mobilebridge.core.Transport.BLUETOOTH) } }.apply { isDaemon = true; start() }
        println("BT_LISTENING $p")
    }
    println("FINGERPRINT $fp")
    println("LISTENING ${server.localPort}")
    System.out.flush()
    Runtime.getRuntime().addShutdownHook(Thread { disco.stop(); server.stop() })
    Thread.currentThread().join()
}
