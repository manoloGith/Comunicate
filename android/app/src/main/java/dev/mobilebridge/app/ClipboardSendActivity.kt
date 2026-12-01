package dev.mobilebridge.app

import android.app.Activity
import android.content.ClipboardManager
import android.os.Bundle
import android.service.quicksettings.TileService
import android.widget.Toast

/**
 * Android 10+ solo permite leer el portapapeles a la app en primer plano. Esta actividad
 * transparente lo lee al obtener el foco, lo envía al PC y se cierra. La usan el botón
 * de la app y el mosaico de Ajustes rápidos.
 */
class ClipboardSendActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) { super.onCreate(savedInstanceState); Bridge.init(this) }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus) return
        val clip = getSystemService(ClipboardManager::class.java).primaryClip
        val desc = clip?.description
        val sensitive = desc?.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true
        val text = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString()
        Bridge.log?.event("clip_read", mapOf("ok" to !text.isNullOrEmpty(), "sensitive" to sensitive, "from" to "tile"))
        val msg = when {
            !Bridge.running -> "Comunicate está detenido"
            sensitive -> "El contenido está marcado como sensible: no se envía"
            text.isNullOrEmpty() -> "El portapapeles está vacío"
            else -> { val n = Bridge.sendClipboard(text); if (n > 0) { Bridge.history.add("portapapeles", "enviado al PC"); "Portapapeles enviado" } else Bridge.clipboardBlockReason() }
        }
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show()
        finish()
    }
}

class ClipboardTileService : TileService() {
    @Suppress("DEPRECATION")
    override fun onClick() {
        val i = android.content.Intent(this, ClipboardSendActivity::class.java).addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK)
        if (android.os.Build.VERSION.SDK_INT >= 34)
            startActivityAndCollapse(android.app.PendingIntent.getActivity(this, 0, i, android.app.PendingIntent.FLAG_IMMUTABLE))
        else startActivityAndCollapse(i)
    }
}
