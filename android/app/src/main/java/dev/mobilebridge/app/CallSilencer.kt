package dev.mobilebridge.app

import android.app.NotificationManager
import android.content.Context
import android.media.AudioManager
import android.service.notification.NotificationListenerService

/**
 * «Silenciar el móvil» desde el PC durante una llamada entrante. Sin permisos especiales Android solo
 * permite pasar el timbre a **vibración**; con acceso a «No molestar» se silencia por completo. El modo
 * anterior se restaura cuando termina la llamada (o como mucho a los 2 minutos).
 */
object CallSilencer {
    @Volatile private var previousMode: Int? = null
    private val main = android.os.Handler(android.os.Looper.getMainLooper())

    /** Devuelve el resultado aplicado: "silent", "vibrate" o "failed". */
    fun silence(ctx: Context): String {
        val am = ctx.getSystemService(AudioManager::class.java)
        val nm = ctx.getSystemService(NotificationManager::class.java)
        if (previousMode == null) previousMode = am.ringerMode
        val result = runCatching {
            if (nm.isNotificationPolicyAccessGranted) { am.ringerMode = AudioManager.RINGER_MODE_SILENT; "silent" }
            else { am.ringerMode = AudioManager.RINGER_MODE_VIBRATE; "vibrate" }
        }.recoverCatching {
            // Último recurso: el oyente de notificaciones puede pedir «No molestar» total.
            NotificationForwarder.listener?.requestInterruptionFilter(NotificationListenerService.INTERRUPTION_FILTER_NONE)
                ?: throw it
            "silent"
        }.getOrDefault("failed")
        main.postDelayed({ restore(ctx) }, 120_000)
        Bridge.log?.event("call_silenced", mapOf("mode" to result))
        Bridge.history.add("llamadas", "silenciada desde el PC ($result)")
        return result
    }

    fun restore(ctx: Context) {
        val prev = previousMode ?: return
        previousMode = null
        runCatching { ctx.getSystemService(AudioManager::class.java).ringerMode = prev }
        runCatching { NotificationForwarder.listener?.requestInterruptionFilter(NotificationListenerService.INTERRUPTION_FILTER_ALL) }
        Bridge.log?.event("call_ringer_restored", mapOf("mode" to prev))
    }
}
