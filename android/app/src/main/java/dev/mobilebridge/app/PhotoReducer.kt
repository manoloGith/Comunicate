package dev.mobilebridge.app

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.media.ExifInterface
import dev.mobilebridge.core.features.LocalOutgoingFile
import dev.mobilebridge.core.features.OutgoingFile
import java.io.File

/**
 * Reduce fotos antes de enviarlas por Bluetooth: lado mayor ≤ 2560 px, JPEG calidad 85, respetando la
 * orientación EXIF. Los demás archivos (y las fotos ya pequeñas) se envían sin tocar. La copia reducida
 * va a la caché privada y se borra en el siguiente envío.
 */
object PhotoReducer {
    private val IMAGE = Regex(".*\\.(jpe?g|png|heic|heif|webp)$", RegexOption.IGNORE_CASE)
    private const val MIN_BYTES = 700_000L
    private const val MAX_SIDE = 2560

    fun reduce(ctx: Context, f: OutgoingFile): OutgoingFile {
        if (!IMAGE.matches(f.path) || f.size < MIN_BYTES) return f
        return runCatching {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            f.open(0).use { BitmapFactory.decodeStream(it, null, bounds) }
            if (bounds.outWidth <= 0) return f
            var sample = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= MAX_SIDE) sample *= 2
            val decoded = f.open(0).use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) } ?: return f
            val rotation = runCatching { f.open(0).use { ExifInterface(it) }.getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL) }
                .getOrDefault(ExifInterface.ORIENTATION_NORMAL)
            val scale = minOf(1f, MAX_SIDE.toFloat() / maxOf(decoded.width, decoded.height))
            val m = Matrix().apply {
                postScale(scale, scale)
                when (rotation) { ExifInterface.ORIENTATION_ROTATE_90 -> postRotate(90f); ExifInterface.ORIENTATION_ROTATE_180 -> postRotate(180f); ExifInterface.ORIENTATION_ROTATE_270 -> postRotate(270f) }
            }
            val out = Bitmap.createBitmap(decoded, 0, 0, decoded.width, decoded.height, m, true)
            val dir = File(ctx.cacheDir, "reducidas").apply { mkdirs(); listFiles()?.filter { System.currentTimeMillis() - it.lastModified() > 3_600_000 }?.forEach { it.delete() } }
            val name = f.path.substringAfterLast('/').substringBeforeLast('.') + ".jpg"
            val file = File(dir, "${System.nanoTime()}-$name")
            file.outputStream().use { out.compress(Bitmap.CompressFormat.JPEG, 85, it) }
            if (file.length() >= f.size) { file.delete(); return f } // no compensa
            Bridge.log?.event("photo_reduced", mapOf("from_kb" to f.size / 1024, "to_kb" to file.length() / 1024))
            LocalOutgoingFile(file, f.path.substringBeforeLast('/', "").let { if (it.isEmpty()) name else "$it/$name" })
        }.getOrDefault(f)
    }
}
