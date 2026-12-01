package dev.mobilebridge.app

import dev.mobilebridge.core.EventLog
import java.io.File
import java.text.SimpleDateFormat
import java.util.ArrayDeque
import java.util.Date
import java.util.Locale
import java.util.TimeZone

/**
 * Registro de eventos en almacenamiento privado de la app (filesDir/logs/events.log),
 * con rotación simple. Solo metadatos (tipos, tiempos, motivos): nunca claves ni contenido.
 * Formato: `ISO8601 elapsedRealtimeMs evento clave=valor ...` para poder correlacionar con
 * las mediciones de batería.
 */
class FileEventLog(dir: File, private val maxBytes: Long = 2L * 1024 * 1024) : EventLog {
    private val file = File(dir, "events.log").also { dir.mkdirs() }
    private val iso = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }
    private val recent = ArrayDeque<String>()
    val path: String get() = file.absolutePath

    @Synchronized
    override fun event(name: String, fields: Map<String, Any?>) {
        val line = buildString {
            append(iso.format(Date())).append(' ').append(android.os.SystemClock.elapsedRealtime()).append(' ').append(name)
            fields.forEach { (k, v) -> append(' ').append(k).append('=').append(v.toString().replace(' ', '_')) }
        }
        if (file.length() > maxBytes) file.renameTo(File(file.parentFile, "events.1.log"))
        runCatching { file.appendText(line + "\n") }
        recent.addLast(line)
        while (recent.size > 60) recent.removeFirst()
        Bridge.changed()
    }

    @Synchronized
    fun recentLines(): List<String> = recent.toList()
}
