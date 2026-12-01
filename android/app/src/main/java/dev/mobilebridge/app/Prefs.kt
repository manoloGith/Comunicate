package dev.mobilebridge.app

import android.content.Context
import dev.mobilebridge.core.EnergyProfile

/** Ajustes del usuario (SharedPreferences; sin secretos). */
class Prefs(ctx: Context) {
    private val p = ctx.getSharedPreferences("settings", Context.MODE_PRIVATE)
    var profile: EnergyProfile
        get() = EnergyProfile.of(p.getString("profile", EnergyProfile.IMMEDIATE.id))
        set(v) = p.edit().putString("profile", v.id).apply()
    var autoAcceptFiles: Boolean
        get() = p.getBoolean("auto_accept_files", true); set(v) = p.edit().putBoolean("auto_accept_files", v).apply()
    var applyRemoteClipboard: Boolean
        get() = p.getBoolean("apply_remote_clip", true); set(v) = p.edit().putBoolean("apply_remote_clip", v).apply()
    var forwardNotifications: Boolean
        get() = p.getBoolean("forward_notifications", true); set(v) = p.edit().putBoolean("forward_notifications", v).apply()
    var excludedApps: Set<String>
        get() = p.getStringSet("excluded_apps", DEFAULT_EXCLUDED) ?: DEFAULT_EXCLUDED
        set(v) = p.edit().putStringSet("excluded_apps", v).apply()
    var multicastLock: Boolean
        get() = p.getBoolean("multicast_lock", false); set(v) = p.edit().putBoolean("multicast_lock", v).apply()
    var historyEnabled: Boolean
        get() = p.getBoolean("history", true); set(v) = p.edit().putBoolean("history", v).apply()
    var shareMediaToPc: Boolean
        get() = p.getBoolean("share_media", true); set(v) = p.edit().putBoolean("share_media", v).apply()
    var showPcMedia: Boolean
        get() = p.getBoolean("show_pc_media", true); set(v) = p.edit().putBoolean("show_pc_media", v).apply()
    /** Aceptar conexiones del PC por Bluetooth (si el Wi-Fi no sirve). */
    var bluetooth: Boolean
        get() = p.getBoolean("bluetooth", true); set(v) = p.edit().putBoolean("bluetooth", v).apply()
    /** Al enviar fotos por Bluetooth, reducirlas (mucho más rápido). */
    var reducePhotosBt: Boolean
        get() = p.getBoolean("reduce_photos_bt", true); set(v) = p.edit().putBoolean("reduce_photos_bt", v).apply()
    var autostart: Boolean
        get() = p.getBoolean("autostart", false); set(v) = p.edit().putBoolean("autostart", v).apply()

    companion object {
        /** Por privacidad, por defecto no se reenvían notificaciones de apps sensibles conocidas. */
        val DEFAULT_EXCLUDED = setOf("com.google.android.apps.authenticator2", "com.azure.authenticator", "com.android.systemui")
    }
}
