package dev.mobilebridge.app

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.os.Bundle
import android.os.SystemClock
import android.view.MotionEvent
import android.view.View
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Toast
import dev.mobilebridge.core.Message
import dev.mobilebridge.core.Perm
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.long

/** Control remoto del PC: touchpad, teclado, multimedia, presentación, comandos y explorador. */
class RemoteActivity : Activity() {
    private lateinit var ui: Ui
    private lateinit var fp: String
    private lateinit var content: LinearLayout
    private lateinit var segHost: android.widget.FrameLayout
    private var mode = "touchpad"
    private var fsRoot: String? = null
    private var fsPath = ""

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Bridge.init(this)
        ui = Ui(this); ui.styleWindow()
        fp = intent.getStringExtra("fp") ?: Bridge.connectedPeers.firstOrNull() ?: run { finish(); return }
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true; setBackgroundColor(ui.c.bg) }
        val header = ui.column(16, 0)
        with(ui) { header.largeTitle("Control remoto", Bridge.registry.get(fp)?.name ?: "PC") }
        root.addView(header)
        segHost = android.widget.FrameLayout(this).apply { setPadding(ui.px(16), ui.px(4), ui.px(16), ui.px(10)) }
        root.addView(android.widget.HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false; addView(segHost) })
        content = ui.column(16, 0)
        root.addView(content, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
        setContentView(root)
        render()
    }

    private var lastAllowed: Set<String> = emptySet()
    override fun onStart() { super.onStart(); Bridge.addListener(grantWatcher) }
    override fun onStop() { Bridge.removeListener(grantWatcher); super.onStop() }
    /** Vuelve a dibujar si el PC cambia los permisos. */
    private val grantWatcher: () -> Unit = {
        val now = Bridge.session(fp)?.peerGrants ?: emptySet()
        if (now != lastAllowed) { lastAllowed = now; render() }
    }

    private fun send(type: String, body: kotlinx.serialization.json.JsonObject = buildJsonObject { }, needs: String, onReply: ((Message) -> Unit)? = null): Boolean {
        val ok = Bridge.send(fp, type, body, needs, onReply)
        if (!ok) toast(if (fp !in Bridge.connectedPeers) "El PC no está conectado" else "El PC no permite esta función (actívala en el PC › Permisos)")
        return ok
    }

    private fun key(k: String, vararg mods: String) = send("input_key", buildJsonObject { put("key", JsonPrimitive(k)); put("mods", JsonArray(mods.map { JsonPrimitive(it) })) }, Perm.INPUT)
    private fun media(k: String) = send("media_key", buildJsonObject { put("key", JsonPrimitive(k)) }, Perm.MEDIA)

    private fun render() {
        segHost.removeAllViews()
        segHost.addView(ui.segmented(listOf("touchpad" to "Touchpad", "teclado" to "Teclado", "multimedia" to "Música", "presentacion" to "Presentación",
            "comandos" to "Comandos", "explorador" to "Archivos"), mode) { mode = it; render() })
        content.removeAllViews()
        with(ui) {
            if (fp !in Bridge.connectedPeers) { content.group { item("El PC no está conectado", "Vuelve cuando aparezca como conectado", dot = c.tertiary) }; return }
            val need = mapOf("touchpad" to Perm.INPUT, "teclado" to Perm.INPUT, "presentacion" to Perm.INPUT, "multimedia" to Perm.MEDIA,
                "comandos" to Perm.COMMANDS, "explorador" to Perm.BROWSE)[mode]
            if (need != null && !Bridge.peerAllows(fp, need)) {
                content.group {
                    item("Permiso necesario en el PC", "Abre Comunicate en el PC › Permisos y activa «${mapOf(Perm.INPUT to "Controlar ratón y teclado", Perm.MEDIA to "Controlar la música",
                        Perm.COMMANDS to "Ejecutar comandos permitidos", Perm.BROWSE to "Explorar carpetas compartidas")[need]}».", dot = c.orange)
                }
                content.space(10)
            }
            when (mode) {
                "touchpad" -> {
                    val pad = TouchpadView(this@RemoteActivity)
                    content.addView(pad, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
                    content.row { tinted("Clic", 1f) { click("left") }; tinted("Centro", 1f) { click("middle") }; tinted("Clic derecho", 1f) { click("right") } }
                    content.footer("Un dedo mueve · toque = clic · dos dedos desplazan · toque con dos dedos = clic derecho")
                    content.space(8)
                }
                "teclado" -> {
                    val g = content.group { }
                    val ed = ui.Group(g).field("Escribe aquí el texto para el PC", multi = true)
                    content.row { primary("Escribir en el PC", 1f) { if (send("input_text", buildJsonObject { put("text", JsonPrimitive(ed.text.toString().take(1000))) }, Perm.INPUT)) ed.setText("") }
                        tinted("Intro", color = c.label) { key("enter") } }
                    content.section("Teclas")
                    content.row { listOf("esc" to "Esc", "tab" to "Tab", "backspace" to "⌫", "delete" to "Supr").forEach { (k, l) -> tinted(l, 1f, c.label) { key(k) } } }
                    content.row { listOf("left" to "←", "up" to "↑", "down" to "↓", "right" to "→").forEach { (k, l) -> tinted(l, 1f, c.label) { key(k) } } }
                    content.row { listOf("home" to "Inicio", "end" to "Fin", "pageup" to "RePág", "pagedown" to "AvPág").forEach { (k, l) -> tinted(l, 1f, c.label) { key(k) } } }
                    content.section("Atajos")
                    content.group {
                        item("Copiar", value = "Ctrl+C") { key("c", "ctrl") }
                        item("Pegar", value = "Ctrl+V") { key("v", "ctrl") }
                        item("Deshacer", value = "Ctrl+Z") { key("z", "ctrl") }
                        item("Cambiar de ventana", value = "Alt+Tab") { key("tab", "alt") }
                        item("Menú Inicio", value = "Win") { key("win") }
                        item("Cerrar ventana", value = "Alt+F4") { key("f4", "alt") }
                    }
                }
                "multimedia" -> {
                    content.section("Reproducción en el PC")
                    content.row { tinted("⏮", 1f, c.label) { media("previous") }; primary("⏯", 1f) { media("play_pause") }; tinted("⏭", 1f, c.label) { media("next") } }
                    content.section("Volumen del PC")
                    content.row { tinted("−", 1f, c.label) { media("volume_down") }; tinted("Silencio", 1f, c.label) { media("mute") }; tinted("+", 1f, c.label) { media("volume_up") } }
                    content.footer("Desde el PC también puedes controlar la música de este móvil y hacerlo sonar para encontrarlo.")
                }
                "presentacion" -> {
                    content.space(8)
                    content.row { tinted("‹ Anterior", 1f, c.label) { key("left") }; primary("Siguiente ›", 1f) { key("right") } }
                    content.section("Presentación")
                    content.group {
                        item("Empezar", value = "F5") { key("f5") }
                        item("Pantalla en negro", value = "B") { key("b") }
                        item("Salir", value = "Esc") { key("esc") }
                    }
                    content.footer("También puedes usar los botones de volumen: subir = siguiente, bajar = anterior.")
                }
                "comandos" -> {
                    val list = Bridge.commandsOf(fp)
                    content.section("Comandos del PC")
                    content.group {
                        if (list.isEmpty()) item("Sin comandos", "Configúralos en la app del PC › Ajustes")
                        list.forEach { cmd -> item(cmd.name, if (cmd.confirm) "Pedirá confirmación en el PC" else null, chevron = true) {
                            send("command_run", buildJsonObject { put("id", JsonPrimitive(cmd.id)) }, Perm.COMMANDS) { r ->
                                val ok = r.body["ok"]?.jsonPrimitive?.boolean == true
                                toast(if (ok) "Ejecutado: ${cmd.name}" else "No ejecutado (${r.str("error") ?: r.str("code") ?: "error"})")
                            }
                        } }
                    }
                }
                else -> explorer()
            }
        }
    }

    private fun explorer() { with(ui) {
        val sv = ScrollView(this@RemoteActivity); val col = column(0); sv.addView(col)
        content.addView(sv, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
        val root = fsRoot
        if (root == null) {
            col.section("Carpetas compartidas por el PC")
            val g = col.group { }
            send("fs_roots", needs = Perm.BROWSE) { r ->
                val grp = ui.Group(g)
                if (r.type == "error") { grp.item("No disponible", r.str("code")); return@send }
                val roots = r.body["roots"]?.jsonArray ?: return@send
                if (roots.isEmpty()) grp.item("El PC no comparte carpetas", "Añádelas en la app del PC › Ajustes")
                roots.forEach { e -> val o = e.jsonObject
                    grp.item("📁  " + o["name"]!!.jsonPrimitive.content, chevron = true) { fsRoot = o["id"]!!.jsonPrimitive.content; fsPath = ""; render() } }
            }
            return
        }
        col.section(if (fsPath.isEmpty()) "Inicio" else fsPath.substringAfterLast('/'))
        val g = col.group { item("‹ Atrás", titleColor = c.accent) { if (fsPath.isEmpty()) fsRoot = null else fsPath = fsPath.substringBeforeLast('/', ""); render() } }
        send("fs_list", buildJsonObject { put("root", JsonPrimitive(root)); put("path", JsonPrimitive(fsPath)) }, Perm.BROWSE) { r ->
            val grp = ui.Group(g)
            if (r.type == "error") { grp.item("No disponible", r.str("code")); return@send }
            r.body["entries"]?.jsonArray?.forEach { e -> val o = e.jsonObject
                val n = o["name"]!!.jsonPrimitive.content; val dir = o["dir"]!!.jsonPrimitive.boolean
                val rel = if (fsPath.isEmpty()) n else "$fsPath/$n"
                if (dir) grp.item("📁  $n", chevron = true) { fsPath = rel; render() }
                else grp.item("📄  $n", value = Ui.bytes(o["size"]!!.jsonPrimitive.long)) {
                    AlertDialog.Builder(this@RemoteActivity).setTitle(n).setMessage("¿Descargar al móvil?")
                        .setPositiveButton("Descargar") { _, _ -> if (send("fs_get", buildJsonObject { put("root", JsonPrimitive(root)); put("path", JsonPrimitive(rel)) }, Perm.BROWSE)) toast("Solicitado: aparecerá en Archivos") }
                        .setNegativeButton("Cancelar", null).show()
                }
            }
        }
    } }

    private fun click(b: String, dbl: Boolean = false) = send("input_click", buildJsonObject { put("button", JsonPrimitive(b)); put("double", JsonPrimitive(dbl)) }, Perm.INPUT)

    override fun dispatchKeyEvent(event: android.view.KeyEvent): Boolean {
        if (mode == "presentacion" && event.action == android.view.KeyEvent.ACTION_DOWN) when (event.keyCode) {
            android.view.KeyEvent.KEYCODE_VOLUME_UP -> { key("right"); return true }
            android.view.KeyEvent.KEYCODE_VOLUME_DOWN -> { key("left"); return true }
        }
        return super.dispatchKeyEvent(event)
    }

    private fun toast(t: String) = Toast.makeText(this, t, Toast.LENGTH_SHORT).show()

    /** Touchpad: agrega movimientos a ~60 Hz para no saturar la red. */
    inner class TouchpadView(ctx: Context) : View(ctx) {
        private var lastX = 0f; private var lastY = 0f; private var accX = 0f; private var accY = 0f
        private var downAt = 0L; private var moved = 0f; private var maxPointers = 0; private var lastSend = 0L
        private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = ui.c.card }
        private val hint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = ui.c.tertiary; textAlign = Paint.Align.CENTER; textSize = 15 * ui.dp }
        private val sensitivity = 1.6f

        override fun onDraw(c: Canvas) {
            val r = 18 * ui.dp
            c.drawRoundRect(0f, 0f, width.toFloat(), height.toFloat(), r, r, paint)
            c.drawText("Touchpad", width / 2f, height / 2f, hint)
        }

        override fun onTouchEvent(e: MotionEvent): Boolean {
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { lastX = e.x; lastY = e.y; downAt = SystemClock.uptimeMillis(); moved = 0f; maxPointers = 1 }
                MotionEvent.ACTION_POINTER_DOWN -> { maxPointers = maxOf(maxPointers, e.pointerCount); lastX = e.x; lastY = e.y }
                MotionEvent.ACTION_MOVE -> {
                    val dx = (e.x - lastX) * sensitivity; val dy = (e.y - lastY) * sensitivity
                    lastX = e.x; lastY = e.y; moved += kotlin.math.abs(dx) + kotlin.math.abs(dy)
                    accX += dx; accY += dy
                    val now = SystemClock.uptimeMillis()
                    if (now - lastSend >= 16) {
                        lastSend = now
                        if (e.pointerCount >= 2) { val sy = (accY / 20).toInt(); if (sy != 0) { send("input_scroll", buildJsonObject { put("dx", JsonPrimitive(0)); put("dy", JsonPrimitive(-sy)) }, Perm.INPUT); accY = 0f; accX = 0f } }
                        else if (accX.toInt() != 0 || accY.toInt() != 0) { send("input_move", buildJsonObject { put("dx", JsonPrimitive(accX.toInt())); put("dy", JsonPrimitive(accY.toInt())) }, Perm.INPUT); accX -= accX.toInt(); accY -= accY.toInt() }
                    }
                }
                MotionEvent.ACTION_UP -> {
                    if (SystemClock.uptimeMillis() - downAt < 250 && moved < 20) click(if (maxPointers >= 2) "right" else "left")
                }
            }
            return true
        }
    }
}
