package dev.mobilebridge.app

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothServerSocket
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import dev.mobilebridge.core.Transport
import java.io.IOException
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList

/**
 * Conexión por Bluetooth clásico (RFCOMM) para cuando el Wi-Fi/punto de acceso no sirve (p. ej. el PC
 * usa una VPN que bloquea la red local). El PC (emparejado por Bluetooth en Windows) abre la conexión;
 * aquí solo se escucha. Sobre el canal va exactamente el mismo TLS 1.3 con autenticación mutua y el
 * mismo protocolo que por Wi-Fi.
 *
 * Dos servicios porque RFCOMM admite una sola conexión por canal entre dos equipos: uno para la sesión
 * de control y otro para los canales de datos (archivos), que el PC usa de uno en uno.
 */
@SuppressLint("MissingPermission")
object BluetoothLink {
    val CONTROL: UUID = UUID.fromString("6f1f0c1e-7c3a-4e57-9a51-c0a1ab1e0001")
    val DATA: UUID = UUID.fromString("6f1f0c1e-7c3a-4e57-9a51-c0a1ab1e0002")

    @Volatile var state: String = "desactivado"; private set
    @Volatile private var running = false
    private val sockets = CopyOnWriteArrayList<BluetoothServerSocket>()
    private var receiver: BroadcastReceiver? = null

    fun permitted(ctx: Context): Boolean =
        if (Build.VERSION.SDK_INT >= 31) ctx.checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED else true

    private fun adapter(ctx: Context): BluetoothAdapter? = ctx.getSystemService(BluetoothManager::class.java)?.adapter

    @Synchronized fun start(ctx: Context) {
        if (running) return
        running = true
        val app = ctx.applicationContext
        // Escuchar solo con el Bluetooth encendido; reaccionar a que se encienda o apague (sin sondeo).
        receiver = object : BroadcastReceiver() {
            override fun onReceive(c: Context, i: Intent) {
                when (i.getIntExtra(BluetoothAdapter.EXTRA_STATE, -1)) {
                    BluetoothAdapter.STATE_ON -> Thread { listen(app) }.start()
                    BluetoothAdapter.STATE_TURNING_OFF, BluetoothAdapter.STATE_OFF -> { closeSockets(); state = "Bluetooth apagado"; Bridge.changed() }
                }
            }
        }.also { app.registerReceiver(it, IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED)) }
        Thread { listen(app) }.start()
    }

    @Synchronized fun stop(ctx: Context) {
        if (!running) return
        running = false
        receiver?.let { runCatching { ctx.applicationContext.unregisterReceiver(it) } }; receiver = null
        closeSockets()
        state = "desactivado"
    }

    /** Vuelve a escuchar (p. ej. tras conceder el permiso). */
    fun restart(ctx: Context) { stop(ctx); start(ctx) }

    @Synchronized private fun listen(ctx: Context) {
        if (!running) return
        closeSockets()
        val a = adapter(ctx)
        state = when {
            !permitted(ctx) -> "falta el permiso «Dispositivos cercanos»"
            a == null -> "este móvil no tiene Bluetooth"
            !a.isEnabled -> "Bluetooth apagado"
            else -> ""
        }
        if (state.isNotEmpty() || a == null) { Bridge.changed(); return }
        for ((uuid, name) in listOf(CONTROL to "Comunicate", DATA to "Comunicate (datos)")) {
            val ss = try { a.listenUsingRfcommWithServiceRecord(name, uuid) }
            catch (e: Exception) { Bridge.log?.event("bt_listen_failed", mapOf("err" to e.javaClass.simpleName)); continue }
            sockets += ss
            Thread({ acceptLoop(ss) }, "mb-bt-accept").apply { isDaemon = true; start() }
        }
        state = if (sockets.isEmpty()) "no se pudo activar" else "listo"
        Bridge.log?.event("bt_listening", mapOf("services" to sockets.size))
        Bridge.changed()
    }

    private fun acceptLoop(ss: BluetoothServerSocket) {
        while (running) {
            val s = try { ss.accept() } catch (e: IOException) { break }
            val srv = Bridge.server
            if (srv == null) { runCatching { s.close() }; continue }
            Bridge.log?.event("bt_accept", emptyMap())
            srv.acceptStream(s.inputStream, s.outputStream, { runCatching { s.close() } }, Transport.BLUETOOTH)
        }
    }

    private fun closeSockets() { sockets.forEach { runCatching { it.close() } }; sockets.clear() }
}
