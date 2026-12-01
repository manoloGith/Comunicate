package dev.mobilebridge.app

import android.app.Activity
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.text.InputType
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.Switch
import android.widget.TextView

/** Colores de sistema al estilo iOS, claros y oscuros. */
class Palette(dark: Boolean) {
    val bg = if (dark) Color.rgb(0, 0, 0) else Color.rgb(242, 242, 247)            // systemGroupedBackground
    val card = if (dark) Color.rgb(28, 28, 30) else Color.WHITE                       // secondarySystemGroupedBackground
    val fill = if (dark) Color.argb(61, 118, 118, 128) else Color.argb(31, 118, 118, 128) // tertiarySystemFill
    val label = if (dark) Color.WHITE else Color.BLACK
    val secondary = if (dark) Color.argb(153, 235, 235, 245) else Color.argb(153, 60, 60, 67)
    val tertiary = if (dark) Color.argb(76, 235, 235, 245) else Color.argb(76, 60, 60, 67)
    val separator = if (dark) Color.argb(153, 84, 84, 88) else Color.argb(74, 60, 60, 67)
    val accent = if (dark) Color.rgb(10, 132, 255) else Color.rgb(0, 122, 255)
    val green = if (dark) Color.rgb(48, 209, 88) else Color.rgb(52, 199, 89)
    val red = if (dark) Color.rgb(255, 69, 58) else Color.rgb(255, 59, 48)
    val orange = if (dark) Color.rgb(255, 159, 10) else Color.rgb(255, 149, 0)
    val tabBar = if (dark) Color.argb(240, 22, 22, 24) else Color.argb(245, 249, 249, 249)
}

/**
 * DSL de interfaz por código con aspecto iOS: título grande, listas agrupadas con esquinas
 * redondeadas, filas con subtítulo y chevron, interruptores, botones de píldora y control
 * segmentado. Sin recursos ni AndroidX.
 */
class Ui(val a: Activity) {
    val dp = a.resources.displayMetrics.density
    val dark = (a.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
    val c = Palette(dark)
    fun px(v: Int) = (v * dp).toInt()
    private fun rounded(color: Int, radius: Int) = GradientDrawable().apply { setColor(color); cornerRadius = px(radius).toFloat() }
    private fun ripple(content: Drawable?, radius: Int = 0) = RippleDrawable(ColorStateList.valueOf(c.fill), content, if (radius > 0) rounded(Color.WHITE, radius) else null)
    private val mp = ViewGroup.LayoutParams.MATCH_PARENT
    private val wc = ViewGroup.LayoutParams.WRAP_CONTENT

    /** Aplica el fondo y los colores de barras del sistema a la ventana. */
    fun styleWindow() {
        a.actionBar?.hide()
        a.window.decorView.setBackgroundColor(c.bg)
        @Suppress("DEPRECATION") run { a.window.statusBarColor = c.bg; a.window.navigationBarColor = c.tabBar }
        @Suppress("DEPRECATION")
        if (!dark) a.window.decorView.systemUiVisibility = View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR
    }

    fun text(t: CharSequence, size: Float = 17f, color: Int = c.label, bold: Boolean = false, weight: Int = 0) = TextView(a).apply {
        text = t; setTextSize(TypedValue.COMPLEX_UNIT_SP, size); setTextColor(color)
        typeface = if (bold) Typeface.create("sans-serif-medium", Typeface.BOLD) else if (weight == 500) Typeface.create("sans-serif-medium", Typeface.NORMAL) else Typeface.SANS_SERIF
        letterSpacing = if (size >= 28) -0.01f else 0f
    }

    fun column(padH: Int = 16, padV: Int = 0, block: LinearLayout.() -> Unit = {}) = LinearLayout(a).apply {
        orientation = LinearLayout.VERTICAL; setPadding(px(padH), px(padV), px(padH), px(padV)); block()
    }
    fun newRow(block: LinearLayout.() -> Unit = {}) = LinearLayout(a).apply { orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL; block() }
    fun ViewGroup.row(block: LinearLayout.() -> Unit) = newRow(block).also { addView(it, LinearLayout.LayoutParams(mp, wc)) }

    fun ViewGroup.largeTitle(t: String, subtitle: String? = null) {
        addView(text(t, 34f, bold = true).apply { setPadding(px(4), px(12), 0, px(2)) })
        subtitle?.let { addView(text(it, 15f, c.secondary).apply { setPadding(px(4), 0, 0, px(8)) }) }
    }

    /** Cabecera de sección en mayúsculas, gris (estilo iOS). */
    fun ViewGroup.section(t: String) = addView(text(t.uppercase(), 13f, c.secondary).apply { setPadding(px(20), px(22), px(16), px(6)) })
    fun ViewGroup.footer(t: String) = addView(text(t, 13f, c.secondary).apply { setPadding(px(20), px(6), px(16), 0) })

    /** Lista agrupada redondeada con separadores entre filas. */
    fun ViewGroup.group(block: Group.() -> Unit): LinearLayout {
        val box = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; background = rounded(c.card, 12); clipToOutline = true }
        Group(box).block()
        addView(box, LinearLayout.LayoutParams(mp, wc))
        return box
    }

    inner class Group(val box: LinearLayout) {
        private fun add(v: View) {
            if (box.childCount > 0) box.addView(View(a).apply { setBackgroundColor(c.separator) }, LinearLayout.LayoutParams(mp, maxOf(1, (0.5f * dp).toInt())).apply { marginStart = px(16) })
            box.addView(v, LinearLayout.LayoutParams(mp, wc))
        }
        private fun cell(minH: Int = 44) = newRow().apply { minimumHeight = px(minH); setPadding(px(16), px(10), px(14), px(10)) }

        /** Fila con título, subtítulo, valor a la derecha, punto de estado y chevron opcional. */
        fun item(title: String, subtitle: String? = null, value: String? = null, dot: Int? = null, titleColor: Int = c.label, chevron: Boolean = false, onClick: (() -> Unit)? = null) {
            val r = cell()
            dot?.let { r.addView(View(a).apply { background = GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(it) } }, LinearLayout.LayoutParams(px(10), px(10)).apply { marginEnd = px(12) }) }
            val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            col.addView(text(title, 17f, titleColor))
            subtitle?.let { col.addView(text(it, 13f, c.secondary).apply { setPadding(0, px(2), 0, 0) }) }
            r.addView(col, LinearLayout.LayoutParams(0, wc, 1f))
            value?.let { r.addView(text(it, 17f, c.secondary).apply { setPadding(px(8), 0, 0, 0) }) }
            if (chevron) r.addView(text("›", 22f, c.tertiary).apply { setPadding(px(8), 0, 0, px(2)) })
            if (onClick != null) { r.background = ripple(null); r.setOnClickListener { onClick() } }
            add(r)
        }

        /** Fila con interruptor (UISwitch). */
        fun toggle(title: String, subtitle: String? = null, checked: Boolean, enabled: Boolean = true, onChange: (Boolean) -> Unit) {
            val r = cell()
            val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            col.addView(text(title, 17f, if (enabled) c.label else c.tertiary))
            subtitle?.let { col.addView(text(it, 13f, c.secondary).apply { setPadding(0, px(2), px(8), 0) }) }
            r.addView(col, LinearLayout.LayoutParams(0, wc, 1f))
            val sw = Switch(a).apply {
                isChecked = checked; isEnabled = enabled
                thumbTintList = ColorStateList.valueOf(Color.WHITE)
                trackTintList = ColorStateList(arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf()), intArrayOf(c.green, c.fill))
                setOnCheckedChangeListener { _, v -> onChange(v) }
            }
            r.addView(sw)
            r.setOnClickListener { if (sw.isEnabled) sw.toggle() }
            add(r)
        }

        /** Acción en forma de fila de texto (azul o roja), como en los ajustes de iOS. */
        fun action(title: String, destructive: Boolean = false, onClick: () -> Unit) = item(title, titleColor = if (destructive) c.red else c.accent, onClick = onClick)

        fun view(v: View, padH: Int = 16, padV: Int = 12) { add(FrameLayout(a).apply { setPadding(px(padH), px(padV), px(padH), px(padV)); addView(v) }) }

        fun field(hint: String, multi: Boolean = false): EditText {
            val e = EditText(a).apply {
                this.hint = hint; setHintTextColor(c.tertiary); setTextColor(c.label); background = null; setTextSize(TypedValue.COMPLEX_UNIT_SP, 17f)
                if (!multi) setSingleLine() else { inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE; minLines = 3; gravity = Gravity.TOP }
                setPadding(0, 0, 0, 0)
            }
            view(e, 16, 12); return e
        }

        fun progress(value: Long, max: Long, subtitle: String) {
            val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL }
            col.addView(ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply {
                this.max = 1000; progress = if (max <= 0) 1000 else (value * 1000 / max).toInt()
                progressTintList = ColorStateList.valueOf(c.accent); progressBackgroundTintList = ColorStateList.valueOf(c.fill)
            }, LinearLayout.LayoutParams(mp, px(6)))
            col.addView(text(subtitle, 13f, c.secondary).apply { setPadding(0, px(6), 0, 0) })
            view(col, 16, 4)
        }
    }

    /** Botón principal en píldora (relleno de acento). */
    fun ViewGroup.primary(t: String, weight: Float = 0f, onClick: () -> Unit) = pill(t, c.accent, Color.WHITE, weight, onClick)
    /** Botón secundario tintado (fondo de acento suave). */
    fun ViewGroup.tinted(t: String, weight: Float = 0f, color: Int = c.accent, onClick: () -> Unit) =
        pill(t, Color.argb(if (dark) 46 else 30, Color.red(color), Color.green(color), Color.blue(color)), color, weight, onClick)

    private fun ViewGroup.pill(t: String, bgColor: Int, fg: Int, weight: Float, onClick: () -> Unit): TextView {
        val b = text(t, 17f, fg, weight = 500).apply {
            gravity = Gravity.CENTER; setPadding(px(16), px(12), px(16), px(12)); background = ripple(rounded(bgColor, 14), 14)
            isClickable = true; setOnClickListener { onClick() }
        }
        val lp = if (weight > 0) LinearLayout.LayoutParams(0, wc, weight) else LinearLayout.LayoutParams(mp, wc)
        lp.setMargins(px(4), px(5), px(4), px(5))
        addView(b, lp); return b
    }

    fun ViewGroup.space(h: Int = 8) = View(a).also { addView(it, LinearLayout.LayoutParams(1, px(h))) }
    fun ViewGroup.mono(t: String) = addView(text(t, 11f, c.secondary).apply { typeface = Typeface.MONOSPACE; setTextIsSelectable(true); setPadding(px(4), px(8), px(4), px(8)) })

    /** Control segmentado (UISegmentedControl). */
    fun segmented(options: List<Pair<String, String>>, selected: String, onSelect: (String) -> Unit) = LinearLayout(a).apply {
        orientation = LinearLayout.HORIZONTAL; background = rounded(c.fill, 9); setPadding(px(2), px(2), px(2), px(2))
        options.forEach { (id, label) ->
            val sel = id == selected
            addView(text(label, 13f, c.label, weight = if (sel) 500 else 0).apply {
                gravity = Gravity.CENTER; setPadding(px(10), px(6), px(10), px(6)); maxLines = 1
                if (sel) { background = rounded(if (dark) Color.rgb(99, 99, 102) else Color.WHITE, 7); elevation = px(1).toFloat() }
                setOnClickListener { onSelect(id) }
            }, LinearLayout.LayoutParams(wc, wc).apply { setMargins(px(1), 0, px(1), 0) })
        }
    }

    /** Barra de pestañas inferior con iconos dibujados (estilo iOS). */
    fun tabBar(tabs: List<Triple<String, String, TabIcon.Kind>>, selected: String, onSelect: (String) -> Unit) = LinearLayout(a).apply {
        orientation = LinearLayout.HORIZONTAL; setBackgroundColor(c.tabBar); setPadding(0, px(6), 0, px(4))
        tabs.forEach { (id, label, kind) ->
            val color = if (id == selected) c.accent else c.secondary
            val item = LinearLayout(a).apply {
                orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL
                addView(ImageView(a).apply { setImageDrawable(TabIcon(kind, color, dp)) }, LinearLayout.LayoutParams(px(26), px(26)))
                addView(text(label, 10f, color, weight = 500).apply { gravity = Gravity.CENTER; setPadding(0, px(2), 0, 0) })
                background = ripple(null); setOnClickListener { onSelect(id) }
            }
            addView(item, LinearLayout.LayoutParams(0, wc, 1f))
        }
    }

    /** Separador fino superior para la barra de pestañas. */
    fun hairline() = View(a).apply { setBackgroundColor(c.separator) }

    companion object {
        fun bytes(n: Long): String = when { n < 1024 -> "$n B"; n < 1 shl 20 -> "%.1f KB".format(n / 1024.0); n < 1 shl 30 -> "%.1f MB".format(n / 1048576.0); else -> "%.2f GB".format(n / 1073741824.0) }
        fun ago(t: Long?): String { if (t == null) return "nunca"; val s = (System.currentTimeMillis() - t) / 1000
            return when { s < 60 -> "hace un momento"; s < 3600 -> "hace ${s / 60} min"; s < 86400 -> "hace ${s / 3600} h"; else -> "hace ${s / 86400} d" } }
        val PERM_LABELS = linkedMapOf(
            "files" to "Enviarme archivos", "clipboard" to "Escribir en el portapapeles", "share" to "Enviarme texto y enlaces",
            "notifications" to "Ver y responder notificaciones", "battery" to "Recibir el estado de la batería", "media" to "Controlar la música",
            "ring" to "Hacer sonar el móvil", "echo" to "Diagnóstico (eco)")
    }
}

/** Iconos de línea sencillos dibujados con Path (sin recursos). */
class TabIcon(private val kind: Kind, color: Int, private val dp: Float) : Drawable() {
    enum class Kind { STATUS, DEVICES, FILES, REMOTE, SETTINGS, MORE }
    private val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { this.color = color; style = Paint.Style.STROKE; strokeWidth = 1.8f * dp; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }
    override fun getIntrinsicWidth() = (26 * dp).toInt()
    override fun getIntrinsicHeight() = (26 * dp).toInt()
    override fun draw(cv: Canvas) {
        val w = bounds.width().toFloat(); val h = bounds.height().toFloat(); val u = w / 24f
        cv.save(); cv.translate(bounds.left.toFloat(), bounds.top.toFloat())
        when (kind) {
            Kind.STATUS -> { // antena con ondas
                cv.drawCircle(12 * u, 12 * u, 2.2f * u, p)
                cv.drawArc(RectF(6 * u, 6 * u, 18 * u, 18 * u), -45f, 90f, false, p); cv.drawArc(RectF(6 * u, 6 * u, 18 * u, 18 * u), 135f, 90f, false, p)
                cv.drawArc(RectF(2 * u, 2 * u, 22 * u, 22 * u), -45f, 90f, false, p); cv.drawArc(RectF(2 * u, 2 * u, 22 * u, 22 * u), 135f, 90f, false, p)
            }
            Kind.DEVICES -> { // portátil
                cv.drawRoundRect(RectF(4 * u, 5 * u, 20 * u, 16 * u), 1.5f * u, 1.5f * u, p)
                cv.drawLine(2 * u, 19 * u, 22 * u, 19 * u, p)
            }
            Kind.FILES -> { // carpeta
                val path = Path().apply { moveTo(3 * u, 7 * u); lineTo(3 * u, 19 * u); lineTo(21 * u, 19 * u); lineTo(21 * u, 9 * u); lineTo(11 * u, 9 * u); lineTo(9 * u, 6 * u); lineTo(4 * u, 6 * u); close() }
                cv.drawPath(path, p)
            }
            Kind.REMOTE -> { // touchpad
                cv.drawRoundRect(RectF(4 * u, 3 * u, 20 * u, 21 * u), 3 * u, 3 * u, p)
                cv.drawLine(4 * u, 15 * u, 20 * u, 15 * u, p); cv.drawLine(12 * u, 15 * u, 12 * u, 21 * u, p)
            }
            Kind.SETTINGS -> { // reguladores
                listOf(7f, 12f, 17f).forEachIndexed { i, y ->
                    cv.drawLine(3 * u, y * u, 21 * u, y * u, p)
                    val x = listOf(15f, 8f, 13f)[i]
                    cv.drawCircle(x * u, y * u, 2f * u, Paint(p).apply { style = Paint.Style.FILL })
                }
            }
            Kind.MORE -> { listOf(6f, 12f, 18f).forEach { x -> cv.drawCircle(x * u, 12 * u, 1.6f * u, Paint(p).apply { style = Paint.Style.FILL }) } }
        }
        cv.restore()
        if (h < 0) Unit
    }
    override fun setAlpha(alpha: Int) { p.alpha = alpha }
    override fun setColorFilter(cf: ColorFilter?) { p.colorFilter = cf }
    @Deprecated("Drawable API") override fun getOpacity() = PixelFormat.TRANSLUCENT
}
