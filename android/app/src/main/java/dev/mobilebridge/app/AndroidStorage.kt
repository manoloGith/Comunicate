package dev.mobilebridge.app

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import dev.mobilebridge.core.features.IncomingStorage
import dev.mobilebridge.core.features.OutgoingFile
import java.io.File
import java.io.InputStream

/**
 * Recepción: parciales en almacenamiento privado; al verificar el hash se copian a
 * Descargas/Comunicate/… mediante MediaStore (sin permisos de almacenamiento, API 29+).
 */
class AndroidIncomingStorage(private val ctx: Context) : IncomingStorage {
    override val workDir: File = File(ctx.filesDir, "partial")

    override fun finalize(peerName: String, relPath: String, part: File): String {
        val name = relPath.substringAfterLast('/')
        val sub = relPath.substringBeforeLast('/', "")
        val rel = Environment.DIRECTORY_DOWNLOADS + "/Comunicate" + (if (sub.isEmpty()) "" else "/$sub")
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, name)
            put(MediaStore.MediaColumns.RELATIVE_PATH, rel)
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        val resolver = ctx.contentResolver
        val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: throw java.io.IOException("MediaStore insert failed")
        try {
            resolver.openOutputStream(uri)!!.use { out -> part.inputStream().use { it.copyTo(out, 64 * 1024) } }
            resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
        } catch (e: Exception) { resolver.delete(uri, null, null); throw e }
        part.delete()
        val shown = "$rel/$name"
        lastUris[shown] = uri
        if (lastUris.size > 50) lastUris.keys.firstOrNull()?.let { lastUris.remove(it) }
        return shown
    }

    companion object {
        /** Ubicación mostrada → Uri de MediaStore (para instalar un APK recién recibido). */
        val lastUris = java.util.concurrent.ConcurrentHashMap<String, Uri>()
    }
}

/** Archivo elegido por el usuario (Uri de SAF o de «Compartir»). */
class UriOutgoingFile(private val ctx: Context, private val uri: Uri, override val path: String, override val size: Long) : OutgoingFile {
    override fun open(offset: Long): InputStream {
        val s = ctx.contentResolver.openInputStream(uri) ?: throw java.io.IOException("cannot open")
        var left = offset
        while (left > 0) { val k = s.skip(left); if (k <= 0) break; left -= k }
        return s
    }

    companion object {
        fun of(ctx: Context, uri: Uri): UriOutgoingFile {
            var name = "archivo"; var size = -1L
            ctx.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) { name = c.getString(0) ?: name; if (!c.isNull(1)) size = c.getLong(1) }
            }
            if (size < 0) size = ctx.contentResolver.openInputStream(uri)?.use { s -> var n = 0L; val b = ByteArray(65536); while (true) { val r = s.read(b); if (r < 0) break; n += r }; n } ?: 0
            val safe = name.replace(Regex("[\\\\/:*?\"<>|\\u0000-\\u001f]"), "_").trim().trimEnd('.').ifEmpty { "archivo" }.take(200)
            return UriOutgoingFile(ctx, uri, safe, size)
        }
    }
}
