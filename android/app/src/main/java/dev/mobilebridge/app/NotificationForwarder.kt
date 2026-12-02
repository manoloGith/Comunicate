package dev.mobilebridge.app

import android.app.Notification
import android.app.RemoteInput
import android.content.Intent
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import dev.mobilebridge.core.Perm
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * Reenvío de notificaciones al PC (requiere que el usuario active el acceso a notificaciones).
 * Solo se reenvían si el PC lo permite (permiso «notifications» del PC) y la app no está excluida.
 * Las respuestas solo funcionan cuando la notificación ofrece RemoteInput.
 */
class NotificationForwarder : NotificationListenerService() {
    override fun onListenerConnected() { instance = this; Bridge.log?.event("notif_listener", mapOf("connected" to true)); if (Bridge.ready && Bridge.running) MediaBridge.start(this) }
    override fun onListenerDisconnected() { instance = null; Bridge.log?.event("notif_listener", mapOf("connected" to false)) }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (!Bridge.ready || !Bridge.running || !Bridge.prefs.forwardNotifications) return
        if (sbn.packageName == packageName || sbn.packageName in Bridge.prefs.excludedApps) return
        if (Bridge.blockedByAllPcs(sbn.packageName)) return // lista negra del PC
        val n = sbn.notification
        if (n.category == Notification.CATEGORY_CALL) { onCall(sbn); return }
        // Tras rechazar una llamada desde el PC, no reenviar el aviso de «llamada perdida/rechazada» del teléfono.
        if (System.currentTimeMillis() < suppressCallNoticesUntil &&
            (n.category == "missed_call" || sbn.packageName == suppressCallNoticesFrom || sbn.packageName in DIALERS)) return
        if (sbn.isOngoing || n.flags and Notification.FLAG_GROUP_SUMMARY != 0) return
        if (n.visibility == Notification.VISIBILITY_SECRET) return
        val extras = n.extras
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString()?.take(200)
        val text = (extras.getCharSequence(Notification.EXTRA_BIG_TEXT) ?: extras.getCharSequence(Notification.EXTRA_TEXT))?.toString()?.take(1000)
        if (title.isNullOrBlank() && text.isNullOrBlank()) return
        val appName = runCatching { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString() }.getOrDefault(sbn.packageName)
        val actions = (n.actions ?: emptyArray()).mapIndexedNotNull { i, a ->
            a.title?.let { buildJsonObject { put("id", JsonPrimitive(i.toString())); put("title", JsonPrimitive(it.toString().take(40))); put("reply", JsonPrimitive(a.remoteInputs?.isNotEmpty() == true))
                // Acción semántica (p. ej. 2 = marcar como leído) para no depender del idioma del botón.
                if (a.semanticAction != Notification.Action.SEMANTIC_ACTION_NONE) put("semantic", JsonPrimitive(a.semanticAction)) } }
        }.take(4)
        // Apps de mensajería (MessagingStyle): conversación, remitente y últimos mensajes, para agrupar en el PC.
        val conversation = extras.getCharSequence(Notification.EXTRA_CONVERSATION_TITLE)?.toString()?.take(120)
        val isGroup = extras.getBoolean(Notification.EXTRA_IS_GROUP_CONVERSATION)
        @Suppress("DEPRECATION")
        val messages = (extras.getParcelableArray(Notification.EXTRA_MESSAGES) ?: emptyArray()).mapNotNull { it as? Bundle }.takeLast(10).mapNotNull { b ->
            val t = b.getCharSequence("text")?.toString()?.take(1000) ?: return@mapNotNull null
            @Suppress("DEPRECATION")
            val sender = b.getCharSequence("sender")?.toString() ?: (b.getParcelable("sender_person") as? android.app.Person)?.name?.toString()
            buildJsonObject { put("text", JsonPrimitive(t)); put("time", JsonPrimitive(b.getLong("time"))); sender?.let { put("sender", JsonPrimitive(it.take(80))) } }
        }
        recent[sbn.key] = sbn
        if (recent.size > 200) recent.keys.firstOrNull()?.let { recent.remove(it) }
        Bridge.sendAppIcon(sbn.packageName)
        sendImages(sbn, extras)
        // Guardar la última notificación con «Responder» de cada chat: permite escribir desde el PC
        // en una conversación fijada aunque la notificación ya se haya quitado del móvil.
        if (actions.any { it["reply"]?.jsonPrimitive?.booleanOrNull == true }) {
            replyable[sbn.key] = sbn
            if (replyable.size > 100) replyable.keys.firstOrNull()?.let { replyable.remove(it) }
        }
        Bridge.broadcastApp(sbn.packageName, "notif_posted", buildJsonObject {
            put("key", JsonPrimitive(sbn.key)); put("app", JsonPrimitive(sbn.packageName)); put("appName", JsonPrimitive(appName.take(64)))
            title?.let { put("title", JsonPrimitive(it)) }; text?.let { put("text", JsonPrimitive(it)) }
            put("time", JsonPrimitive(sbn.postTime)); put("actions", JsonArray(actions))
            conversation?.let { put("conversation", JsonPrimitive(it)) }
            // Identificador estable del chat (acceso directo de conversación o clave de la notificación).
            put("conversationId", JsonPrimitive((n.shortcutId ?: sbn.key).take(200)))
            extras.getCharSequence(Notification.EXTRA_SELF_DISPLAY_NAME)?.let { put("selfName", JsonPrimitive(it.toString().take(80))) }
            if (isGroup) put("isGroup", JsonPrimitive(true))
            if (messages.isNotEmpty()) put("messages", JsonArray(messages))
        }, Perm.NOTIFICATIONS)
    }

    /**
     * Llamadas (teléfono, WhatsApp, Telegram…): se detectan por la notificación de categoría CALL, sin
     * permisos de teléfono. Sonando = notificación con pantalla completa (fullScreenIntent); si la misma
     * notificación pierde la pantalla completa, la llamada se ha contestado.
     */
    private fun onCall(sbn: StatusBarNotification) {
        if (!Bridge.running || !Bridge.prefs.forwardNotifications) return
        val n = sbn.notification
        val ringing = n.fullScreenIntent != null
        if (!ringing) { endRingingLike(sbn, "answered"); return }
        if (ringingCalls.containsKey(sbn.key)) return
        ringingCalls[sbn.key] = sbn
        recent[sbn.key] = sbn
        val extras = n.extras
        val caller = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString()?.take(120) ?: "Llamada"
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()?.take(200)
        val appName = runCatching { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString() }.getOrDefault(sbn.packageName)
        val actions = (n.actions ?: emptyArray()).mapIndexedNotNull { i, a -> a.title?.let { buildJsonObject { put("id", JsonPrimitive(i.toString())); put("title", JsonPrimitive(it.toString().take(30))) } } }.take(3)
        Bridge.log?.event("call_incoming", mapOf("app" to sbn.packageName))
        Bridge.sendAppIcon(sbn.packageName)
        Bridge.broadcast("call_incoming", buildJsonObject {
            put("key", JsonPrimitive(sbn.key)); put("app", JsonPrimitive(sbn.packageName)); put("appName", JsonPrimitive(appName.take(64)))
            put("caller", JsonPrimitive(caller)); text?.let { put("text", JsonPrimitive(it)) }; put("time", JsonPrimitive(sbn.postTime)); put("actions", JsonArray(actions))
        }, Perm.NOTIFICATIONS)
    }

    /**
     * Imágenes de la notificación: vista previa grande (BigPictureStyle) o imágenes de mensajes de chat
     * (MessagingStyle con «uri»). Se reducen a JPEG ≤ 34 KB y se envían aparte (una vez por imagen).
     * Algunas apps protegen la URI de la imagen: entonces no se puede leer y se omite.
     */
    private fun sendImages(sbn: StatusBarNotification, extras: Bundle) {
        val images = mutableListOf<Pair<Long, () -> android.graphics.Bitmap?>>()
        @Suppress("DEPRECATION")
        (extras.getParcelable(Notification.EXTRA_PICTURE) as? android.graphics.Bitmap)?.let { bmp -> images += sbn.postTime to { bmp } }
        @Suppress("DEPRECATION")
        (extras.getParcelableArray(Notification.EXTRA_MESSAGES) ?: emptyArray()).mapNotNull { it as? Bundle }.takeLast(5).forEach { b ->
            val type = b.getString("type") ?: return@forEach
            @Suppress("DEPRECATION") val uri = b.getParcelable("uri") as? android.net.Uri ?: return@forEach
            if (!type.startsWith("image/")) return@forEach
            images += b.getLong("time") to { runCatching { contentResolver.openInputStream(uri)?.use { android.graphics.BitmapFactory.decodeStream(it) } }.getOrNull() }
        }
        for ((time, load) in images) {
            val id = "${sbn.key}|$time"
            if (!imagesSent.add(id)) continue
            if (imagesSent.size > 500) imagesSent.clear()
            Bridge.async {
                val jpeg = load()?.let { compress(it) } ?: run { Bridge.log?.event("notif_image_unreadable", mapOf("app" to sbn.packageName)); return@async }
                Bridge.broadcast("notif_image", buildJsonObject {
                    put("key", JsonPrimitive(sbn.key)); put("app", JsonPrimitive(sbn.packageName)); put("time", JsonPrimitive(time))
                    put("jpeg", JsonPrimitive(android.util.Base64.encodeToString(jpeg, android.util.Base64.NO_WRAP)))
                }, Perm.NOTIFICATIONS)
            }
        }
    }

    private fun compress(src: android.graphics.Bitmap): ByteArray? {
        var side = 720
        while (side >= 240) {
            val scale = minOf(1f, side.toFloat() / maxOf(src.width, src.height))
            val bmp = if (scale < 1f) android.graphics.Bitmap.createScaledBitmap(src, (src.width * scale).toInt().coerceAtLeast(1), (src.height * scale).toInt().coerceAtLeast(1), true) else src
            for (q in intArrayOf(80, 65, 50)) {
                val out = java.io.ByteArrayOutputStream()
                bmp.compress(android.graphics.Bitmap.CompressFormat.JPEG, q, out)
                if (out.size() <= (if (Bridge.overBluetooth()) 14_000 else 34_000)) return out.toByteArray() // más ligera por Bluetooth
            }
            side -= 160
        }
        return null
    }

    /**
     * La llamada que sonaba ya no suena (contestada en el móvil o colgada). Algunos marcadores (p. ej. Samsung)
     * publican otra notificación al descolgar en vez de actualizar la misma: se cierran también las llamadas que
     * sonaban en esa app o en el marcador del sistema.
     */
    private fun endRingingLike(sbn: StatusBarNotification, reason: String) {
        val same = ringingCalls.filter { (k, s) -> k == sbn.key || s.packageName == sbn.packageName || (s.packageName in DIALERS && sbn.packageName in DIALERS) }.keys
        for (k in same) if (ringingCalls.remove(k) != null && Bridge.ready && Bridge.running) Bridge.callEnded(k, reason)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification, rankingMap: RankingMap?, reason: Int) {
        if (ringingCalls.remove(sbn.key) != null && Bridge.ready && Bridge.running) Bridge.callEnded(sbn.key, "ended")
        if (sbn.notification.category == Notification.CATEGORY_CALL && Bridge.ready) CallSilencer.restore(this)
        if (recent.remove(sbn.key) == null || !Bridge.ready || !Bridge.running) return
        // Motivo: el PC borra su copia solo si la quitaste en el móvil (abrirla, deslizarla o leerla en la app).
        val why = when (reason) {
            REASON_CLICK -> "click"; REASON_CANCEL, REASON_CANCEL_ALL -> "cancel"; REASON_APP_CANCEL, REASON_APP_CANCEL_ALL -> "app_cancel"
            REASON_GROUP_SUMMARY_CANCELED -> "group"; REASON_LISTENER_CANCEL, REASON_LISTENER_CANCEL_ALL -> "listener"; REASON_TIMEOUT -> "timeout"; else -> "other"
        }
        Bridge.broadcast("notif_removed", buildJsonObject { put("key", JsonPrimitive(sbn.key)); put("reason", JsonPrimitive(why)) }, Perm.NOTIFICATIONS)
    }

    companion object {
        @Volatile private var instance: NotificationForwarder? = null
        private val recent = java.util.concurrent.ConcurrentHashMap<String, StatusBarNotification>()
        private val replyable = java.util.concurrent.ConcurrentHashMap<String, StatusBarNotification>()
        private val ringingCalls = java.util.concurrent.ConcurrentHashMap<String, StatusBarNotification>()
        private val imagesSent = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
        val listener: NotificationListenerService? get() = instance
        @Volatile private var suppressCallNoticesUntil = 0L
        @Volatile private var suppressCallNoticesFrom: String? = null
        private val DIALERS = setOf("com.samsung.android.dialer", "com.samsung.android.incallui", "com.google.android.dialer", "com.android.dialer", "com.android.server.telecom")

        /** Rechaza la llamada con la acción de la app y silencia durante 60 s sus avisos posteriores. */
        fun rejectCall(key: String, actionId: String) {
            val sbn = ringingCalls[key] ?: recent[key]
            suppressCallNoticesUntil = System.currentTimeMillis() + 60_000
            suppressCallNoticesFrom = sbn?.packageName
            val ctx = instance ?: Bridge.app
            val telecom = ctx.getSystemService(android.telecom.TelecomManager::class.java)
            val isPhoneCall = sbn != null && (sbn.packageName in DIALERS || sbn.packageName == runCatching { telecom?.defaultDialerPackage }.getOrNull())
            var how = "action"
            // Llamada de teléfono: colgar con la API del sistema (los marcadores, p. ej. el de Samsung, pueden ignorar
            // el botón «Rechazar» pulsado desde otra app). Necesita el permiso «contestar llamadas».
            if (isPhoneCall && ctx.checkSelfPermission(android.Manifest.permission.ANSWER_PHONE_CALLS) == android.content.pm.PackageManager.PERMISSION_GRANTED) {
                @Suppress("DEPRECATION")
                val ended = runCatching { telecom?.endCall() == true }.getOrDefault(false)
                how = if (ended) "end_call" else "action"
            }
            // WhatsApp, Telegram… (o sin permiso): el botón «Rechazar» de la notificación de la app.
            if (how == "action") action(key, actionId, null)
            ringingCalls.remove(key)
            Bridge.log?.event("call_rejected_from_pc", mapOf("app" to (sbn?.packageName ?: "?"), "how" to how))
        }
        val connected: Boolean get() = instance != null

        fun dismiss(key: String) { instance?.let { runCatching { it.cancelNotification(key) } } }

        fun action(key: String, actionId: String, text: String?) {
            val svc = instance ?: return
            val sbn = recent[key] ?: replyable[key] ?: return
            val a = sbn.notification.actions?.getOrNull(actionId.toIntOrNull() ?: -1) ?: return
            runCatching {
                val inputs = a.remoteInputs
                if (inputs != null && inputs.isNotEmpty() && text != null) {
                    val intent = Intent(); val results = Bundle()
                    inputs.forEach { results.putCharSequence(it.resultKey, text.take(1000)) }
                    RemoteInput.addResultsToIntent(inputs, intent, results)
                    a.actionIntent.send(svc, 0, intent)
                } else a.actionIntent.send()
                Bridge.history.add("notificaciones", "acción desde el PC en ${sbn.packageName}")
            }.onFailure { Bridge.log?.event("notif_action_failed", mapOf("err" to it.javaClass.simpleName)) }
        }
    }
}
