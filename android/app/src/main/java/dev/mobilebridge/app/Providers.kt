package dev.mobilebridge.app

import android.content.BroadcastReceiver
import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.ParcelFileDescriptor
import dev.mobilebridge.core.Fingerprint
import java.io.File

/**
 * API de integración (p. ej. DexDesktop). Protegida por el permiso peligroso
 * `dev.mobilebridge.permission.INTEGRATION`, que el usuario concede a la app integradora.
 *   query  content://dev.mobilebridge.integration/devices → fp_short, name, platform, connected, last_seen, battery(-1)
 *   query  content://dev.mobilebridge.integration/status  → running, profile, port, discoverable
 *   call   "share_text"   arg=texto   extras{fp_short?} → envía al PC (o al primero conectado)
 *   call   "ring_pc"? no existe: las acciones sensibles se hacen desde la propia app.
 * Comunicate funciona igual sin ninguna app integradora.
 */
class IntegrationProvider : ContentProvider() {
    override fun onCreate(): Boolean { Bridge.init(context!!); return true }

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor? = when (uri.lastPathSegment) {
        "devices" -> MatrixCursor(arrayOf("fp_short", "name", "platform", "connected", "last_seen")).apply {
            val online = Bridge.connectedPeers
            Bridge.registry.all().forEach { addRow(arrayOf(Fingerprint.short(it.fingerprint), it.name, it.platform, if (it.fingerprint in online) 1 else 0, it.lastSeen ?: 0)) }
        }
        "status" -> MatrixCursor(arrayOf("running", "profile", "port", "discoverable")).apply {
            addRow(arrayOf(if (Bridge.running) 1 else 0, Bridge.prefs.profile.id, Bridge.port, if (Bridge.discoverable) 1 else 0))
        }
        else -> null
    }

    override fun call(method: String, arg: String?, extras: Bundle?): Bundle {
        val out = Bundle()
        when (method) {
            "share_text" -> {
                val short = extras?.getString("fp_short")
                val fp = Bridge.connectedPeers.firstOrNull { short == null || it.startsWith(short) }
                out.putBoolean("ok", fp != null && arg != null && Bridge.shareText(fp, arg))
                if (out.getBoolean("ok")) Bridge.history.add("integración", "texto enviado por otra app (${callingPackage ?: "?"})")
            }
            else -> out.putBoolean("ok", false)
        }
        return out
    }

    override fun getType(uri: Uri): String? = null
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0
    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?) = 0
}

/** Sirve (solo lectura) el registro exportado en cache/export para compartirlo. */
class ExportProvider : ContentProvider() {
    override fun onCreate() = true
    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        val name = uri.lastPathSegment ?: throw java.io.FileNotFoundException()
        val f = File(File(context!!.cacheDir, "export"), name)
        if (f.parentFile?.canonicalPath != File(context!!.cacheDir, "export").canonicalPath || !f.exists()) throw java.io.FileNotFoundException()
        return ParcelFileDescriptor.open(f, ParcelFileDescriptor.MODE_READ_ONLY)
    }
    override fun getType(uri: Uri) = "text/plain"
    override fun query(uri: Uri, p: Array<out String>?, s: String?, a: Array<out String>?, o: String?): Cursor? =
        MatrixCursor(arrayOf(android.provider.OpenableColumns.DISPLAY_NAME, android.provider.OpenableColumns.SIZE)).apply {
            val f = File(File(context!!.cacheDir, "export"), uri.lastPathSegment ?: ""); addRow(arrayOf(f.name, f.length()))
        }
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, s: String?, a: Array<out String>?) = 0
    override fun update(uri: Uri, v: ContentValues?, s: String?, a: Array<out String>?) = 0
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return
        Bridge.init(context)
        if (Bridge.prefs.autostart) runCatching { BridgeService.start(context) }
    }
}
