package dev.mobilebridge.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.net.Uri
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import dev.mobilebridge.core.Fingerprint
import dev.mobilebridge.core.PairingPrompt
import dev.mobilebridge.core.Protocol
import dev.mobilebridge.core.features.Direction
import dev.mobilebridge.core.features.TransferInfo
import dev.mobilebridge.core.features.TransferState

/**
 * Servicio en primer plano (connectedDevice) que mantiene vivo [Bridge]. Sin WakeLock: los
 * hilos quedan bloqueados en E/S. Registra pantalla/Doze/batería para las mediciones y
 * muestra las notificaciones de emparejamiento, archivos, texto compartido y localización.
 */
class BridgeService : Service(), Bridge.ServiceHooks {
    private var nsd: NsdManager? = null
    private var nsdListener: NsdManager.RegistrationListener? = null
    private var multicastLock: WifiManager.MulticastLock? = null
    private var lastBatteryLevel = -1
    private var lastPlugged = -1
    private val nm by lazy { getSystemService(NotificationManager::class.java) }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        Bridge.init(this)
        Bridge.serviceHooks = this
        createChannels()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val log = Bridge.log!!
        when (intent?.action) {
            ACTION_STOP -> { stopSelf(); return START_NOT_STICKY }
            ACTION_MARK -> { log.event("marker", mapOf("label" to (intent.getStringExtra(EXTRA_LABEL) ?: "-").take(64))); return START_STICKY }
            ACTION_PAIR_ACCEPT -> { Bridge.answerPairing(true); return START_STICKY }
            ACTION_PAIR_REJECT -> { Bridge.answerPairing(false); return START_STICKY }
            ACTION_STOP_RING -> { Ringer.stop(this); nm.cancel(NOTIF_RING); return START_STICKY }
            ACTION_VISIBLE -> { Bridge.stopDiscovery(); Bridge.startDiscovery(); return START_STICKY }
            ACTION_COPY_SHARED -> {
                intent.getStringExtra(EXTRA_TEXT)?.let { getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Comunicate", it)) }
                nm.cancel(NOTIF_SHARED); return START_STICKY
            }
        }
        startForeground(NOTIF_ID, buildStatus("iniciando…"), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        if (Bridge.running) return START_STICKY
        log.event("service_start", mapOf("sdk" to Build.VERSION.SDK_INT, "manufacturer" to Build.MANUFACTURER, "restarted" to (intent == null), "proto" to Protocol.VERSION))
        Bridge.status = "iniciando"; Bridge.changed()
        Thread({
            try {
                Bridge.start()
                if (Bridge.prefs.multicastLock) acquireMulticastLock()
                registerNsd()
                updateStatus()
            } catch (e: Exception) {
                log.event("start_failed", mapOf("err" to e.javaClass.name, "msg" to (e.message ?: "").take(120)))
                Bridge.status = "error: ${e.javaClass.simpleName}"; Bridge.changed()
            }
        }, "mb-start").start()
        registerSystemReceivers()
        return START_STICKY
    }

    override fun onDestroy() {
        runCatching { unregisterReceiver(systemReceiver) }
        MediaBridge.stop(this)
        nsdListener?.let { l -> runCatching { nsd?.unregisterService(l) } }
        nsdListener = null
        multicastLock?.let { if (it.isHeld) it.release() }; multicastLock = null
        Bridge.stop()
        Ringer.stop(this)
        Bridge.log?.event("service_stop", emptyMap())
        Bridge.serviceHooks = null
        super.onDestroy()
    }

    private fun acquireMulticastLock() {
        val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
        multicastLock = wm.createMulticastLock("mobilebridge").apply { setReferenceCounted(false); acquire() }
        Bridge.log?.event("multicast_lock", mapOf("held" to true))
    }

    private fun registerNsd() {
        val fpShort = Fingerprint.short(Bridge.fingerprint ?: return)
        val mgr = getSystemService(Context.NSD_SERVICE) as NsdManager
        val info = NsdServiceInfo().apply {
            serviceName = "MobileBridge-${fpShort.take(4)}"; serviceType = Protocol.SERVICE_TYPE_DNSSD; port = Bridge.port
            setAttribute("v", Protocol.VERSION.toString()); setAttribute("fp", fpShort)
        }
        val log = Bridge.log!!
        val l = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(s: NsdServiceInfo) = log.event("nsd_registered", mapOf("name" to s.serviceName))
            override fun onRegistrationFailed(s: NsdServiceInfo, code: Int) = log.event("nsd_failed", mapOf("code" to code))
            override fun onServiceUnregistered(s: NsdServiceInfo) = log.event("nsd_unregistered", emptyMap())
            override fun onUnregistrationFailed(s: NsdServiceInfo, code: Int) = log.event("nsd_unregister_failed", mapOf("code" to code))
        }
        runCatching { mgr.registerService(info, NsdManager.PROTOCOL_DNS_SD, l) }.onSuccess { nsd = mgr; nsdListener = l }
            .onFailure { log.event("nsd_failed", mapOf("err" to it.javaClass.simpleName)) }
    }

    private val systemReceiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            val log = Bridge.log ?: return
            val pm = getSystemService(PowerManager::class.java)
            when (i.action) {
                Intent.ACTION_SCREEN_ON, Intent.ACTION_SCREEN_OFF -> log.event("screen", mapOf("on" to (i.action == Intent.ACTION_SCREEN_ON)))
                PowerManager.ACTION_DEVICE_IDLE_MODE_CHANGED -> log.event("doze", mapOf("idle" to pm.isDeviceIdleMode))
                PowerManager.ACTION_POWER_SAVE_MODE_CHANGED -> log.event("power_save", mapOf("on" to pm.isPowerSaveMode))
                Intent.ACTION_BATTERY_CHANGED -> onBattery(i)
                WIFI_AP_STATE_CHANGED -> {
                    log.event("hotspot_state", mapOf("state" to i.getIntExtra("wifi_state", -1)))
                    Bridge.addresses = NetUtil.ipv4Interfaces()
                    log.event("interfaces", mapOf("list" to Bridge.addresses.joinToString(";")))
                    if (Bridge.running) { Bridge.stopDiscovery(); Bridge.startDiscovery() } // evento → ventana de descubrimiento
                    Bridge.changed()
                }
            }
        }
    }

    private fun onBattery(i: Intent) {
        val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val plugged = i.getIntExtra(BatteryManager.EXTRA_PLUGGED, -1)
        if (level == lastBatteryLevel && plugged == lastPlugged) return
        lastBatteryLevel = level; lastPlugged = plugged
        val bm = getSystemService(BatteryManager::class.java)
        Bridge.log?.event("battery", mapOf("level" to level, "plugged" to plugged, "temp_c" to i.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) / 10.0,
            "voltage_mv" to i.getIntExtra(BatteryManager.EXTRA_VOLTAGE, -1), "charge_uah" to bm.getLongProperty(BatteryManager.BATTERY_PROPERTY_CHARGE_COUNTER),
            "current_ua" to bm.getLongProperty(BatteryManager.BATTERY_PROPERTY_CURRENT_NOW)))
        if (Bridge.running) Bridge.sendBatteryTo(null)
    }

    private fun registerSystemReceivers() {
        val f = IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_ON); addAction(Intent.ACTION_SCREEN_OFF)
            addAction(PowerManager.ACTION_DEVICE_IDLE_MODE_CHANGED); addAction(PowerManager.ACTION_POWER_SAVE_MODE_CHANGED)
            addAction(Intent.ACTION_BATTERY_CHANGED); addAction(WIFI_AP_STATE_CHANGED)
        }
        runCatching { unregisterReceiver(systemReceiver) }
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(systemReceiver, f, Context.RECEIVER_NOT_EXPORTED) else registerReceiver(systemReceiver, f)
    }

    // ---------------- notificaciones ----------------

    private fun createChannels() {
        nm.createNotificationChannel(NotificationChannel(CH_STATUS, "Servicio", NotificationManager.IMPORTANCE_LOW))
        nm.createNotificationChannel(NotificationChannel(CH_ALERTS, "Emparejamiento y avisos", NotificationManager.IMPORTANCE_HIGH))
        nm.createNotificationChannel(NotificationChannel(CH_FILES, "Archivos", NotificationManager.IMPORTANCE_DEFAULT))
    }

    private fun pi(action: String, req: Int, extra: Pair<String, String>? = null) = PendingIntent.getService(this, req,
        Intent(this, BridgeService::class.java).setAction(action).apply { extra?.let { putExtra(it.first, it.second) } }, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
    private val openApp get() = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)

    private fun buildStatus(text: String): Notification = Notification.Builder(this, CH_STATUS)
        .setSmallIcon(R.drawable.ic_stat_comunicate).setContentTitle("Comunicate").setContentText(text)
        .setContentIntent(openApp).addAction(Notification.Action.Builder(null, "Detener", pi(ACTION_STOP, 1)).build()).setOngoing(true).build()

    private fun updateStatus() {
        val peers = Bridge.connectedPeers.mapNotNull { Bridge.registry.get(it)?.name }
        val text = if (!Bridge.running) Bridge.status else if (peers.isEmpty()) "Esperando conexión · ${Bridge.prefs.profile.id}" else "Conectado: ${peers.joinToString()}"
        nm.notify(NOTIF_ID, buildStatus(text))
    }

    override fun onPeersChanged() = updateStatus()

    override fun showPairing(p: PairingPrompt) {
        val code = "${p.code.take(3)} ${p.code.drop(3)}"
        nm.notify(NOTIF_PAIR, Notification.Builder(this, CH_ALERTS).setSmallIcon(R.drawable.ic_stat_comunicate)
            .setContentTitle("Emparejar con ${p.peerName}").setContentText("Código: $code — compruébalo en el PC")
            .setStyle(Notification.BigTextStyle().bigText("Código: $code\nAcepta solo si el PC muestra exactamente el mismo código.\nHuella del PC: ${Fingerprint.pretty(p.peerFingerprint).take(39)}…"))
            .setContentIntent(openApp).setCategory(Notification.CATEGORY_CALL)
            .addAction(Notification.Action.Builder(null, "Rechazar", pi(ACTION_PAIR_REJECT, 2)).build())
            .addAction(Notification.Action.Builder(null, "Aceptar", pi(ACTION_PAIR_ACCEPT, 3)).build()).build())
    }

    override fun clearPairing() = nm.cancel(NOTIF_PAIR)

    override fun transferFinished(t: TransferInfo) {
        val title = when {
            t.state == TransferState.DONE && t.direction == Direction.INCOMING -> "Recibido de ${t.peerName}"
            t.state == TransferState.DONE -> "Enviado a ${t.peerName}"
            else -> "Transferencia ${t.state.name.lowercase()} (${t.peerName})"
        }
        val text = if (t.direction == Direction.INCOMING && t.state == TransferState.DONE) "${t.files.size} archivo(s) en Descargas/Comunicate" else "${t.files.size} archivo(s)${t.error?.let { " · $it" } ?: ""}"
        val open = if (t.direction == Direction.INCOMING) PendingIntent.getActivity(this, 5, Intent(android.app.DownloadManager.ACTION_VIEW_DOWNLOADS), PendingIntent.FLAG_IMMUTABLE) else openApp
        nm.notify(t.tid.hashCode(), Notification.Builder(this, CH_FILES).setSmallIcon(R.drawable.ic_stat_comunicate)
            .setContentTitle(title).setContentText(text).setContentIntent(open).setAutoCancel(true).build())
    }

    override fun ring(on: Boolean) {
        if (!on) { Ringer.stop(this); nm.cancel(NOTIF_RING); return }
        Ringer.start(this)
        nm.notify(NOTIF_RING, Notification.Builder(this, CH_ALERTS).setSmallIcon(R.drawable.ic_stat_comunicate)
            .setContentTitle("El PC está buscando este móvil").setContentText("Pulsa para detener").setContentIntent(pi(ACTION_STOP_RING, 4))
            .addAction(Notification.Action.Builder(null, "Detener", pi(ACTION_STOP_RING, 4)).build()).setAutoCancel(true).build())
    }

    override fun sharedText(from: String, text: String) {
        val b = Notification.Builder(this, CH_ALERTS).setSmallIcon(R.drawable.ic_stat_comunicate)
            .setContentTitle("Compartido desde $from").setContentText(text.take(120)).setStyle(Notification.BigTextStyle().bigText(text.take(1000)))
            .addAction(Notification.Action.Builder(null, "Copiar", pi(ACTION_COPY_SHARED, 6, EXTRA_TEXT to text.take(30_000))).build()).setAutoCancel(true)
        val url = text.trim().takeIf { it.startsWith("https://") || it.startsWith("http://") }
        if (url != null) b.setContentIntent(PendingIntent.getActivity(this, 7, Intent(Intent.ACTION_VIEW, Uri.parse(url)), PendingIntent.FLAG_IMMUTABLE))
        nm.notify(NOTIF_SHARED, b.build())
    }

    companion object {
        const val ACTION_STOP = "dev.mobilebridge.app.STOP"
        const val ACTION_MARK = "dev.mobilebridge.app.MARK"
        const val ACTION_PAIR_ACCEPT = "dev.mobilebridge.app.PAIR_ACCEPT"
        const val ACTION_PAIR_REJECT = "dev.mobilebridge.app.PAIR_REJECT"
        const val ACTION_STOP_RING = "dev.mobilebridge.app.STOP_RING"
        const val ACTION_VISIBLE = "dev.mobilebridge.app.VISIBLE"
        const val ACTION_COPY_SHARED = "dev.mobilebridge.app.COPY_SHARED"
        const val EXTRA_LABEL = "label"
        const val EXTRA_TEXT = "text"
        private const val CH_STATUS = "bridge"; private const val CH_ALERTS = "alerts"; private const val CH_FILES = "files"
        private const val NOTIF_ID = 1; private const val NOTIF_PAIR = 2; private const val NOTIF_RING = 3; private const val NOTIF_SHARED = 4
        private const val WIFI_AP_STATE_CHANGED = "android.net.wifi.WIFI_AP_STATE_CHANGED"

        fun start(ctx: Context) = ctx.startForegroundService(Intent(ctx, BridgeService::class.java))
        fun action(ctx: Context, action: String, label: String? = null) =
            ctx.startService(Intent(ctx, BridgeService::class.java).setAction(action).apply { label?.let { putExtra(EXTRA_LABEL, it) } })
    }
}
