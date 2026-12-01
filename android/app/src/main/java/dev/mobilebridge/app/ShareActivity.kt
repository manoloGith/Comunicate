package dev.mobilebridge.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.widget.Toast

/** Destino de «Compartir» de Android: envía texto, enlaces, imágenes y documentos al PC. */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Bridge.init(this)
        val peers = Bridge.connectedPeers.mapNotNull { fp -> Bridge.registry.get(fp)?.let { fp to it.name } }
        if (peers.isEmpty()) { toast(if (Bridge.running) "Ningún PC conectado" else "Comunicate está detenido"); finish(); return }
        if (peers.size == 1) { deliver(peers[0].first); return }
        AlertDialog.Builder(this).setTitle("Enviar a…").setItems(peers.map { it.second }.toTypedArray()) { _, i -> deliver(peers[i].first) }
            .setOnCancelListener { finish() }.show()
    }

    @Suppress("DEPRECATION")
    private fun deliver(fp: String) {
        // Menú de texto seleccionado («Enviar al PC»): va directamente al portapapeles del PC.
        if (intent.action == Intent.ACTION_PROCESS_TEXT) {
            val t = intent.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)?.toString()
            toast(when {
                t.isNullOrEmpty() -> "Nada seleccionado"
                Bridge.sendClipboard(t) > 0 -> { Bridge.history.add("portapapeles", "texto seleccionado enviado al PC"); "Copiado en el portapapeles del PC" }
                else -> Bridge.clipboardBlockReason()
            })
            finish(); return
        }
        val uris: List<Uri> = when (intent.action) {
            Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM) ?: emptyList()
            else -> listOfNotNull(intent.getParcelableExtra(Intent.EXTRA_STREAM))
        }
        if (uris.isNotEmpty()) {
            Thread { runCatching { Bridge.sendFiles(fp, uris.map { UriOutgoingFile.of(this, it) }) } }.start()
            toast("Enviando ${uris.size} archivo(s)")
        } else {
            val text = intent.getStringExtra(Intent.EXTRA_TEXT) ?: intent.getStringExtra(Intent.EXTRA_SUBJECT)
            if (text.isNullOrBlank()) toast("Nada que enviar")
            else toast(if (Bridge.shareText(fp, text)) "Enviado al PC" else "El PC no permite recibir texto de este móvil")
        }
        finish()
    }

    private fun toast(t: String) = Toast.makeText(this, t, Toast.LENGTH_SHORT).show()
}
