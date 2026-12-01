package dev.mobilebridge.app

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.view.Gravity
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Toast
import dev.mobilebridge.core.EnergyProfile
import dev.mobilebridge.core.Fingerprint
import dev.mobilebridge.core.features.Direction
import dev.mobilebridge.core.features.TransferState
import java.text.DateFormat
import java.util.Date

/** Pantalla principal con barra de pestañas inferior (estilo iOS). */
class MainActivity : Activity() {
    private lateinit var ui: Ui
    private lateinit var content: LinearLayout
    private lateinit var scroll: ScrollView
    private lateinit var tabHost: FrameLayout
    private var tab = "inicio"
    private var pickFor: String? = null
    private val listener: () -> Unit = { render() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Bridge.init(this)
        ui = Ui(this)
        ui.styleWindow()
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true; setBackgroundColor(ui.c.bg) }
        content = ui.column(16, 0)
        scroll = ScrollView(this).apply { addView(content); isVerticalScrollBarEnabled = false; clipToPadding = false; setPadding(0, 0, 0, ui.px(24)) }
        root.addView(scroll, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        root.addView(ui.hairline(), LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, maxOf(1, (0.5f * ui.dp).toInt())))
        tabHost = FrameLayout(this)
        root.addView(tabHost, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        setContentView(root)
        val needed = mutableListOf<String>()
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) needed += Manifest.permission.POST_NOTIFICATIONS
        if (Build.VERSION.SDK_INT >= 31 && Bridge.prefs.bluetooth && !BluetoothLink.permitted(this)) {
            needed += Manifest.permission.BLUETOOTH_CONNECT
            getSharedPreferences("settings", MODE_PRIVATE).edit().putBoolean("bt_perm_asked", true).apply()
        }
        if (checkSelfPermission(Manifest.permission.ANSWER_PHONE_CALLS) != PackageManager.PERMISSION_GRANTED &&
            !getSharedPreferences("settings", MODE_PRIVATE).getBoolean("calls_perm_asked", false)) {
            needed += Manifest.permission.ANSWER_PHONE_CALLS
            getSharedPreferences("settings", MODE_PRIVATE).edit().putBoolean("calls_perm_asked", true).apply()
        }
        if (needed.isNotEmpty()) requestPermissions(needed.toTypedArray(), 1)
        if (!Bridge.running) BridgeService.start(this)
    }

    override fun onStart() { super.onStart(); Bridge.addListener(listener); render() }

    /**
     * Pide «Dispositivos cercanos». Si Android ya no muestra el diálogo (rechazado antes), abre los permisos de la app.
     */
    private fun askBluetoothPermission() {
        if (Build.VERSION.SDK_INT < 31 || BluetoothLink.permitted(this)) { BluetoothLink.restart(this); render(); return }
        val prefs = getSharedPreferences("settings", MODE_PRIVATE)
        val askedBefore = prefs.getBoolean("bt_perm_asked", false)
        if (askedBefore && !shouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_CONNECT)) {
            toast("Activa «Dispositivos cercanos» en Permisos")
            startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.fromParts("package", packageName, null)))
            return
        }
        prefs.edit().putBoolean("bt_perm_asked", true).apply()
        requestPermissions(arrayOf(Manifest.permission.BLUETOOTH_CONNECT), 2)
    }

    override fun onResume() {
        super.onResume()
        // Al volver de los ajustes del sistema con el permiso concedido, empezar a escuchar por Bluetooth.
        if (Bridge.running && Bridge.prefs.bluetooth && BluetoothLink.permitted(this) && BluetoothLink.state.startsWith("falta")) BluetoothLink.restart(this)
        render()
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (Manifest.permission.BLUETOOTH_CONNECT in permissions && Bridge.running && Bridge.prefs.bluetooth) BluetoothLink.restart(this)
        render()
    }
    override fun onStop() { Bridge.removeListener(listener); super.onStop() }

    private fun select(t: String) { tab = t; scroll.scrollTo(0, 0); render() }

    private fun render() {
        content.removeAllViews()
        tabHost.removeAllViews()
        tabHost.addView(ui.tabBar(listOf(
            Triple("inicio", "Inicio", TabIcon.Kind.STATUS), Triple("dispositivos", "PCs", TabIcon.Kind.DEVICES),
            Triple("archivos", "Archivos", TabIcon.Kind.FILES), Triple("ajustes", "Ajustes", TabIcon.Kind.SETTINGS),
            Triple("mas", "Más", TabIcon.Kind.MORE)), tab) { select(it) })
        when (tab) { "inicio" -> home(); "dispositivos" -> devices(); "archivos" -> transfers(); "ajustes" -> settings(); else -> more() }
    }

    private fun home() = with(ui) {
        val b = Bridge
        val peers = b.connectedPeers.mapNotNull { fp -> b.registry.get(fp)?.let { fp to it } }
        content.largeTitle("Comunicate", when {
            !b.running -> "Servicio detenido"
            peers.isNotEmpty() -> "Conectado a ${peers.joinToString { it.second.name }}"
            else -> "Esperando a un PC"
        })
        b.pendingPairing?.let { p ->
            content.section("Solicitud de emparejamiento")
            content.group {
                item(p.peerName, "Quiere emparejarse (${p.peerPlatform}). Acepta solo si el PC muestra el mismo código.")
                view(text("${p.code.take(3)}  ${p.code.drop(3)}", 44f, c.label, bold = true).apply { gravity = Gravity.CENTER; letterSpacing = 0.12f }, 16, 18)
            }
            content.row { tinted("Rechazar", 1f, c.red) { b.answerPairing(false) }; primary("Aceptar", 1f) { b.answerPairing(true) } }
        }
        // Bluetooth activado pero sin permiso: aviso visible con botón (no depender solo del diálogo al abrir).
        if (b.prefs.bluetooth && !BluetoothLink.permitted(this@MainActivity)) {
            content.section("Bluetooth")
            content.group {
                item("Falta el permiso «Dispositivos cercanos»", "Sin él, el PC no puede conectar por Bluetooth cuando el Wi-Fi no funciona (p. ej. con VPN).", dot = c.orange)
                action("Conceder permiso") { askBluetoothPermission() }
            }
        }
        content.section("Estado")
        content.group {
            item("Servicio", value = if (b.running) b.status.replaceFirstChar { it.uppercase() } else "Detenido", dot = if (b.running) c.green else c.tertiary)
            if (b.running) {
                item("Perfil energético", value = if (b.prefs.profile == EnergyProfile.SAVER) "Ahorro" else "Inmediato")
                item("Visible en la red", value = if (b.discoverable) "Sí" else "No")
                peers.forEach { (fp, d) -> item(d.name, "Conectado por ${if (Bridge.transportOf(fp) == dev.mobilebridge.core.Transport.BLUETOOTH) "Bluetooth" else "Wi-Fi"} · ${d.platform}", dot = c.green) }
            }
        }
        if (b.running && !b.discoverable) content.footer("En perfil Ahorro el móvil solo se anuncia unos minutos. Pulsa «Hacer visible» para emparejar un PC nuevo.")
        content.row {
            if (b.running) tinted("Detener", 1f, c.red) { BridgeService.action(this@MainActivity, BridgeService.ACTION_STOP) }
            else primary("Iniciar servicio", 1f) { BridgeService.start(this@MainActivity) }
            if (b.running && !b.discoverable) tinted("Hacer visible", 1f) { BridgeService.action(this@MainActivity, BridgeService.ACTION_VISIBLE) }
        }
        if (b.running && peers.isNotEmpty()) {
            val fp = peers.first().first
            content.section("Acciones")
            content.group {
                item("Enviar archivos", "Fotos, documentos o cualquier archivo", chevron = true) { pickFiles(fp) }
                item("Enviar portapapeles", "Lo que hayas copiado en el móvil", chevron = true) { sendClipboardNow() }
                item("Control remoto", "Touchpad, teclado, música, presentación…", chevron = true) {
                    startActivity(Intent(this@MainActivity, RemoteActivity::class.java).putExtra("fp", fp)) }
            }
            content.footer("Consejo: selecciona texto en cualquier app y elige «Enviar al PC».")
        }
        if (!NotificationForwarder.connected) {
            content.section("Notificaciones")
            content.group { item("Mostrar notificaciones en el PC", "Requiere permitir el acceso a notificaciones", chevron = true) {
                startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) } }
        }
        if (b.registry.all().isEmpty()) {
            content.section("Primeros pasos")
            content.group {
                item("1. Activa el punto de acceso", "Y conecta el PC a esa red Wi-Fi")
                item("2. Abre Comunicate en el PC", "Pulsa «Emparejar móvil»")
                item("3. Compara el código", "Si es el mismo en ambas pantallas, acepta")
            }
        }
        b.fingerprint?.let { content.footer("Huella de este móvil: ${Fingerprint.pretty(it).take(39)}…") }
    }

    private fun devices() = with(ui) {
        val b = Bridge
        content.largeTitle("PCs", "Emparejados con este móvil")
        val all = b.registry.all()
        if (all.isEmpty()) { content.space(8); content.group { item("Ningún PC emparejado", "Empareja desde la app del PC") }; return }
        all.forEach { d ->
            val online = d.fingerprint in b.connectedPeers
            content.section(d.name)
            content.group {
                item(if (online) "Conectado" else "Sin conexión", if (online) d.platform else "Visto ${Ui.ago(d.lastSeen)}", dot = if (online) c.green else c.tertiary)
                if (online) {
                    item("Enviar archivos", chevron = true) { pickFiles(d.fingerprint) }
                    item("Control remoto", chevron = true) { startActivity(Intent(this@MainActivity, RemoteActivity::class.java).putExtra("fp", d.fingerprint)) }
                }
            }
            content.section("Lo que permito a ${d.name}")
            content.group { Ui.PERM_LABELS.forEach { (perm, label) -> toggle(label, checked = perm in d.grants) { on -> b.setGrant(d.fingerprint, perm, on) } } }
            content.space(8)
            content.group {
                action("Revocar emparejamiento", destructive = true) {
                    AlertDialog.Builder(this@MainActivity).setTitle("¿Revocar ${d.name}?").setMessage("El PC perderá el acceso al instante. Para volver a usarlo habrá que emparejar de nuevo.")
                        .setPositiveButton("Revocar") { _, _ -> b.revoke(d.fingerprint) }.setNegativeButton("Cancelar", null).show()
                }
            }
            content.footer("Huella ${Fingerprint.pretty(d.fingerprint).take(29)}…")
        }
    }

    private fun transfers() = with(ui) {
        content.largeTitle("Archivos", "Recibidos en Descargas › Comunicate")
        val list = Bridge.transfers.values.sortedByDescending { it.tid }
        if (list.isEmpty()) { content.space(8); content.group { item("Sin transferencias", "Envía desde el PC arrastrando archivos, o desde aquí con «Compartir»") } }
        list.forEach { t ->
            val inc = t.direction == Direction.INCOMING
            content.space(10)
            content.group {
                val state = when (t.state) { TransferState.DONE -> "Completado"; TransferState.ACTIVE -> "En curso"; TransferState.OFFERED -> "Esperando";
                    TransferState.FAILED -> "Error"; TransferState.CANCELLED -> "Cancelado"; TransferState.REJECTED -> "Rechazado" }
                item(t.files.firstOrNull()?.path?.substringAfterLast('/')?.let { if (t.files.size > 1) "$it y ${t.files.size - 1} más" else it } ?: "",
                    "${if (inc) "De" else "A"} ${t.peerName} · $state${t.error?.let { " · $it" } ?: ""}",
                    dot = when (t.state) { TransferState.DONE -> c.green; TransferState.FAILED, TransferState.REJECTED -> c.red; else -> c.accent })
                if (t.state != TransferState.DONE) progress(t.transferred, t.total, "${Ui.bytes(t.transferred)} de ${Ui.bytes(t.total)}")
                else item("Tamaño", value = Ui.bytes(t.total))
                if (t.state in setOf(TransferState.OFFERED, TransferState.ACTIVE))
                    action("Cancelar", destructive = true) { Bridge.files?.let { f -> Bridge.async { f.cancel(t.tid) } }; Bridge.transfers.remove(t.tid); render() }
                if (inc && t.state == TransferState.DONE) action("Abrir Descargas") { startActivity(Intent(android.app.DownloadManager.ACTION_VIEW_DOWNLOADS)) }
            }
        }
    }

    private fun settings() = with(ui) {
        val p = Bridge.prefs
        content.largeTitle("Ajustes")
        content.section("Energía")
        content.group {
            toggle("Modo Ahorro", "Latido cada 120 s y visible solo unos minutos. Reconecta más despacio.", p.profile == EnergyProfile.SAVER) { on ->
                Bridge.setProfile(if (on) EnergyProfile.SAVER else EnergyProfile.IMMEDIATE) }
            val pm = getSystemService(PowerManager::class.java)
            item("Optimización de batería", if (pm.isIgnoringBatteryOptimizations(packageName)) "Exento: la conexión aguanta mejor en reposo" else "Activa: Android puede cortar la conexión en reposo", chevron = true) {
                startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) }
        }
        content.section("Funciones")
        content.group {
            toggle("Aceptar archivos automáticamente", checked = p.autoAcceptFiles) { p.autoAcceptFiles = it }
            toggle("Recibir el portapapeles del PC", checked = p.applyRemoteClipboard) { p.applyRemoteClipboard = it }
            toggle("Enviar notificaciones al PC", checked = p.forwardNotifications) { p.forwardNotifications = it }
            toggle("Mostrar en el PC la música del móvil", "Aparece en el control multimedia del PC", p.shareMediaToPc) { p.shareMediaToPc = it; MediaBridge.resend() }
            toggle("Mostrar aquí la música del PC", "Como al enviar a una tele: control en el panel multimedia", p.showPcMedia) { p.showPcMedia = it; if (!it) MediaBridge.clearRemote(this@MainActivity) }
            toggle("Guardar historial", checked = p.historyEnabled) { p.historyEnabled = it }
            toggle("Iniciar al encender el móvil", checked = p.autostart) { p.autostart = it }
        }
        content.section("Bluetooth")
        content.group {
            toggle("Conectar también por Bluetooth", "Si el Wi-Fi no sirve (p. ej. el PC tiene una VPN). Empareja antes el móvil en el Bluetooth del PC. Estado: " +
                (if (p.bluetooth) BluetoothLink.state else "desactivado"), p.bluetooth) { on ->
                p.bluetooth = on
                if (on && !BluetoothLink.permitted(this@MainActivity) && Build.VERSION.SDK_INT >= 31) askBluetoothPermission()
                else if (on && Bridge.running) BluetoothLink.start(this@MainActivity) else BluetoothLink.stop(this@MainActivity)
                render()
            }
            toggle("Reducir fotos al enviar por Bluetooth", "Unas 10 veces más rápido. Por Wi-Fi siempre van en tamaño original", p.reducePhotosBt) { p.reducePhotosBt = it }
        }
        content.section("Llamadas")
        content.group {
            val nm = getSystemService(android.app.NotificationManager::class.java)
            item("Silenciar por completo desde el PC", if (nm.isNotificationPolicyAccessGranted) "Permitido: el móvil se silenciará del todo"
                else "Sin este permiso solo se pasa a vibración", value = if (nm.isNotificationPolicyAccessGranted) "Sí" else "No", chevron = true) {
                startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS)) }
            val canEnd = checkSelfPermission(Manifest.permission.ANSWER_PHONE_CALLS) == PackageManager.PERMISSION_GRANTED
            item("Rechazar llamadas de teléfono desde el PC", if (canEnd) "Permitido: «Rechazar» cuelga la llamada" else "Sin este permiso, algunos móviles ignoran «Rechazar»",
                value = if (canEnd) "Sí" else "No", chevron = !canEnd) { if (!canEnd) requestPermissions(arrayOf(Manifest.permission.ANSWER_PHONE_CALLS), 3) }
        }
        content.footer("Las llamadas entrantes (teléfono, WhatsApp, Telegram…) aparecen en el PC si está activo «Enviar notificaciones al PC».")
        content.section("Apps excluidas de las notificaciones")
        val box = content.group { }
        val field = ui.Group(box).field("com.ejemplo.banco (una por línea)", multi = true).apply { setText(p.excludedApps.sorted().joinToString("\n")) }
        content.row { tinted("Guardar exclusiones") { p.excludedApps = field.text.lines().map { it.trim() }.filter { it.isNotEmpty() }.toSet(); toast("Guardado") } }
        content.section("Avanzado")
        content.group {
            toggle("Bloqueo multicast", "Solo para diagnóstico; consume más. Se aplica al reiniciar el servicio.", p.multicastLock) { p.multicastLock = it }
            action("Restablecer identidad", destructive = true) {
                AlertDialog.Builder(this@MainActivity).setTitle("¿Restablecer identidad?").setMessage("Se generará una clave nueva y se olvidarán todos los PCs emparejados.")
                    .setPositiveButton("Restablecer") { _, _ ->
                        BridgeService.action(this@MainActivity, BridgeService.ACTION_STOP)
                        Bridge.registry.all().forEach { Bridge.registry.remove(it.fingerprint) }
                        AndroidIdentity.reset(); Bridge.history.add("identidad", "restablecida"); toast("Identidad restablecida. Inicia el servicio de nuevo.")
                    }.setNegativeButton("Cancelar", null).show()
            }
        }
        content.footer("Comunicate ${packageManager.getPackageInfo(packageName, 0).versionName} · Android ${Build.VERSION.RELEASE}")
    }

    private fun more() = with(ui) {
        content.largeTitle("Más")
        content.section("Historial")
        val df = DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT)
        val hist = Bridge.history.recent(60)
        content.group {
            if (hist.isEmpty()) item("Sin actividad todavía")
            hist.forEach { e -> item(e.text.replaceFirstChar { it.uppercase() }, "${e.kind} · ${df.format(Date(e.time))}") }
        }
        content.row { tinted("Borrar historial", color = c.red) { Bridge.history.clear(); render() } }
        content.section("Diagnóstico")
        content.group {
            item("Dispositivo", value = "${Build.MANUFACTURER} ${Build.MODEL}")
            item("Clave de identidad", value = Bridge.keyStorage?.uppercase() ?: "—")
            item("Puerto", value = if (Bridge.port > 0) Bridge.port.toString() else "—")
            Bridge.addresses.forEach { item(it.substringBefore(' '), value = it.substringAfter(' ')) }
        }
        val marker = content.group { }
        val markField = ui.Group(marker).field("Etiqueta de marcador (p. ej. E1-inicio)")
        content.row {
            tinted("Registrar marcador", 1f) { BridgeService.action(this@MainActivity, BridgeService.ACTION_MARK, markField.text.toString().ifBlank { "mark" }) }
            tinted("Exportar registro", 1f) { exportLog() }
        }
        content.mono(Bridge.log?.recentLines()?.asReversed()?.take(40)?.joinToString("\n") ?: "")
    }

    private fun exportLog() {
        val log = Bridge.log ?: return
        val f = java.io.File(log.path)
        val out = java.io.File(cacheDir, "export").apply { mkdirs() }.let { java.io.File(it, "mobile-bridge-events.log") }
        f.copyTo(out, overwrite = true)
        val uri = Uri.parse("content://${packageName}.export/mobile-bridge-events.log")
        startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_STREAM, uri)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), "Exportar registro"))
    }

    fun pickFiles(fp: String) {
        pickFor = fp
        startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true), REQ_PICK)
    }

    @Deprecated("Activity API")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode != REQ_PICK || resultCode != RESULT_OK || data == null) return
        val uris = data.clipData?.let { c -> (0 until c.itemCount).map { c.getItemAt(it).uri } } ?: listOfNotNull(data.data)
        val fp = pickFor ?: return
        Thread { runCatching { Bridge.sendFiles(fp, uris.map { UriOutgoingFile.of(this, it) }) }.onFailure { runOnUiThread { toast("No se pudo enviar: ${it.message}") } } }.start()
        toast("Enviando ${uris.size} archivo(s)…"); select("archivos")
    }

    /** Esta actividad tiene el foco, así que Android permite leer el portapapeles aquí. */
    private fun sendClipboardNow() {
        val clip = getSystemService(android.content.ClipboardManager::class.java).primaryClip
        val sensitive = clip?.description?.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true
        val text = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString()
        Bridge.log?.event("clip_read", mapOf("ok" to !text.isNullOrEmpty(), "sensitive" to sensitive, "from" to "main"))
        toast(when {
            sensitive -> "El contenido está marcado como sensible: no se envía"
            text.isNullOrEmpty() -> "El portapapeles está vacío (o Android no permitió leerlo)"
            Bridge.sendClipboard(text) > 0 -> { Bridge.history.add("portapapeles", "enviado al PC"); "Portapapeles enviado al PC" }
            else -> Bridge.clipboardBlockReason()
        })
    }

    private fun toast(t: String) = Toast.makeText(this, t, Toast.LENGTH_SHORT).show()

    companion object { private const val REQ_PICK = 10 }
}
