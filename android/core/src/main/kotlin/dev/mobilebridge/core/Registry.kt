package dev.mobilebridge.core

import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import java.io.File

/**
 * Funciones (permisos) que un par puede ejercer sobre este dispositivo. Cada lado decide
 * por sí mismo qué permite a cada par emparejado; los permisos sensibles empiezan desactivados.
 */
object Perm {
    const val ECHO = "echo"
    const val FILES = "files"            // el par puede enviarme archivos
    const val CLIPBOARD = "clipboard"    // el par puede escribir en mi portapapeles
    const val SHARE = "share"            // el par puede enviarme texto/enlaces
    const val NOTIFICATIONS = "notifications" // el par puede mostrarme sus notificaciones / actuar sobre las mías
    const val BATTERY = "battery"        // el par puede enviarme su estado de batería
    const val MEDIA = "media"            // el par puede enviarme teclas multimedia
    const val INPUT = "input"            // el par puede controlar mi ratón/teclado (sensible)
    const val COMMANDS = "commands"      // el par puede ejecutar mis comandos permitidos (sensible)
    const val BROWSE = "browse"          // el par puede explorar mis carpetas compartidas (sensible)
    const val RING = "ring"              // el par puede hacerme sonar

    val ALL = listOf(ECHO, FILES, CLIPBOARD, SHARE, NOTIFICATIONS, BATTERY, MEDIA, INPUT, COMMANDS, BROWSE, RING)
    val SENSITIVE = setOf(INPUT, COMMANDS, BROWSE)
    val DEFAULT = ALL.filterNot { it in SENSITIVE }.toSet()
}

@Serializable
data class PairedDevice(
    val fingerprint: String,
    val name: String,
    val platform: String,
    val pairedAt: Long,
    val grants: Set<String> = Perm.DEFAULT,
    val lastSeen: Long? = null,
    val lastAddress: String? = null,
)

interface DeviceRegistry {
    fun get(fp: String): PairedDevice?
    fun put(d: PairedDevice)
    fun remove(fp: String): Boolean
    fun all(): List<PairedDevice>
}

class MemoryDeviceRegistry : DeviceRegistry {
    private val m = java.util.concurrent.ConcurrentHashMap<String, PairedDevice>()
    override fun get(fp: String) = m[fp]
    override fun put(d: PairedDevice) { m[d.fingerprint] = d }
    override fun remove(fp: String) = m.remove(fp) != null
    override fun all() = m.values.sortedBy { it.name }
}

/** Registro en un JSON local (solo claves públicas y metadatos), con escritura atómica. */
class FileDeviceRegistry(private val file: File) : DeviceRegistry {
    private val ser = ListSerializer(PairedDevice.serializer())
    private var cache: MutableMap<String, PairedDevice> = load()

    private fun load(): MutableMap<String, PairedDevice> = runCatching {
        Protocol.json.decodeFromString(ser, file.readText()).associateBy { it.fingerprint }.toMutableMap()
    }.getOrElse { mutableMapOf() }

    @Synchronized private fun save() {
        file.parentFile?.mkdirs()
        val tmp = File(file.parentFile, file.name + ".tmp")
        tmp.writeText(Protocol.json.encodeToString(ser, cache.values.toList()))
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
    }

    @Synchronized override fun get(fp: String) = cache[fp]
    @Synchronized override fun put(d: PairedDevice) { cache[d.fingerprint] = d; save() }
    @Synchronized override fun remove(fp: String) = (cache.remove(fp) != null).also { if (it) save() }
    @Synchronized override fun all() = cache.values.sortedBy { it.name }
}
