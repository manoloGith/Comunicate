package dev.mobilebridge.app

import java.io.File

/** Historial de actividad local (lo ve el usuario). Sin contenidos: tipos, nombres y resultados. */
class History(private val file: File, private val enabled: () -> Boolean) {
    data class Entry(val time: Long, val kind: String, val text: String)

    @Synchronized fun add(kind: String, text: String) {
        if (!enabled()) return
        file.parentFile?.mkdirs()
        file.appendText("${System.currentTimeMillis()}\t$kind\t${text.replace('\n', ' ').replace('\t', ' ').take(200)}\n")
        if (file.length() > 512 * 1024) { val keep = file.readLines().takeLast(1000); file.writeText(keep.joinToString("\n", postfix = "\n")) }
    }

    @Synchronized fun recent(n: Int = 100): List<Entry> = runCatching {
        file.readLines().takeLast(n).mapNotNull { l -> l.split('\t').takeIf { it.size == 3 }?.let { Entry(it[0].toLong(), it[1], it[2]) } }.asReversed()
    }.getOrElse { emptyList() }

    @Synchronized fun clear() { file.delete() }
}
