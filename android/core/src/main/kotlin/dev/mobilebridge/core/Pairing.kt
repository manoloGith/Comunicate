package dev.mobilebridge.core

import java.security.MessageDigest
import java.security.SecureRandom

/**
 * Comparación numérica con compromiso (esquema tipo «numeric comparison» de Bluetooth
 * Secure Simple Pairing / ZRTP), sobre un canal TLS 1.3 con autenticación mutua:
 *
 *   C → S  pair_request{commit = SHA256("MB-COMMIT-v1" ‖ Nc)}
 *   S → C  pair_challenge{Ns}
 *   C → S  pair_reveal{Nc}           (S comprueba el compromiso)
 *   Ambos: SAS = SHA256("MB-SAS-v1" ‖ fpS ‖ fpC ‖ Nc ‖ Ns) → 6 dígitos
 *
 * Un intermediario tiene huellas distintas en cada tramo y, por el compromiso, no puede
 * elegir nonces que igualen los dos códigos salvo con probabilidad 10⁻⁶ por intento.
 * Ver docs/security/threat-model.md.
 */
object Sas {
    const val NONCE_BYTES = 32
    private val rng = SecureRandom()

    fun nonce(): ByteArray = ByteArray(NONCE_BYTES).also { rng.nextBytes(it) }

    fun commit(nonce: ByteArray): String = Hex.of(sha256("MB-COMMIT-v1".toByteArray(), nonce))

    fun code(fpServer: String, fpClient: String, nonceClient: ByteArray, nonceServer: ByteArray): String {
        val h = sha256("MB-SAS-v1".toByteArray(), Hex.parse(fpServer), Hex.parse(fpClient), nonceClient, nonceServer)
        val v = ((h[0].toLong() and 0xff) shl 24) or ((h[1].toLong() and 0xff) shl 16) or ((h[2].toLong() and 0xff) shl 8) or (h[3].toLong() and 0xff)
        return "%06d".format(v % 1_000_000)
    }

    private fun sha256(vararg parts: ByteArray): ByteArray =
        MessageDigest.getInstance("SHA-256").apply { parts.forEach { update(it) } }.digest()
}
