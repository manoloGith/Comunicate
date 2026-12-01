package dev.mobilebridge.core

/**
 * Registro de eventos estructurado. Nunca debe recibir claves, secretos ni
 * contenido de usuario: solo tipos de evento, tiempos y metadatos de conexión.
 */
fun interface EventLog {
    fun event(name: String, fields: Map<String, Any?>)
}

object StdoutEventLog : EventLog {
    override fun event(name: String, fields: Map<String, Any?>) {
        val f = fields.entries.joinToString(" ") { "${it.key}=${it.value}" }
        println("${System.currentTimeMillis()} $name $f")
    }
}
