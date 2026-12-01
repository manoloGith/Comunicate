package dev.mobilebridge.app

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.net.ssl.KeyManagerFactory
import javax.security.auth.x500.X500Principal

/**
 * Identidad de la instalación: par EC P-256 generado dentro de AndroidKeyStore (la clave
 * privada no sale del almacén; respaldada por TEE/StrongBox cuando el dispositivo lo ofrece).
 * AndroidKeyStore crea automáticamente un certificado autofirmado para la clave.
 *
 * Hipótesis a validar en dispositivos reales: que Conscrypt pueda usar la clave del
 * almacén como clave de servidor TLS 1.3 en todos los fabricantes. Se registra el resultado.
 */
object AndroidIdentity {
    private const val ALIAS = "mobile_bridge_identity_v0"

    class Loaded(val keyManagers: Array<javax.net.ssl.KeyManager>, val certificate: X509Certificate, val created: Boolean, val hardwareBacked: String)

    fun load(): Loaded {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        var created = false
        if (!ks.containsAlias(ALIAS)) { generate(); created = true }
        val cert = ks.getCertificate(ALIAS) as X509Certificate
        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(ks, null) }
        return Loaded(kmf.keyManagers, cert, created, securityLevel(ks))
    }

    /** Borra la identidad (equivale a "olvidar todos los emparejamientos" en la Fase 1). */
    fun reset() {
        KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.deleteEntry(ALIAS)
    }

    private fun generate() {
        val now = System.currentTimeMillis()
        val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
            .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
            // NONE se incluye porque Conscrypt puede firmar el hash ya calculado en TLS.
            .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512, KeyProperties.DIGEST_NONE)
            .setCertificateSubject(X500Principal("CN=Comunicate"))
            .setCertificateSerialNumber(BigInteger(63, SecureRandom()))
            .setCertificateNotBefore(Date(now - 86_400_000L))
            .setCertificateNotAfter(Date(now + 20L * 365 * 86_400_000L))
            .build()
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").apply {
            initialize(spec)
            generateKeyPair()
        }
    }

    private fun securityLevel(ks: KeyStore): String = runCatching {
        val key = ks.getKey(ALIAS, null) as java.security.PrivateKey
        val info = java.security.KeyFactory.getInstance(key.algorithm, "AndroidKeyStore")
            .getKeySpec(key, android.security.keystore.KeyInfo::class.java)
        if (android.os.Build.VERSION.SDK_INT >= 31) {
            when (info.securityLevel) {
                KeyProperties.SECURITY_LEVEL_STRONGBOX -> "strongbox"
                KeyProperties.SECURITY_LEVEL_TRUSTED_ENVIRONMENT -> "tee"
                KeyProperties.SECURITY_LEVEL_SOFTWARE -> "software"
                else -> "unknown"
            }
        } else {
            @Suppress("DEPRECATION")
            if (info.isInsideSecureHardware) "secure_hardware" else "software"
        }
    }.getOrElse { "unknown" }
}
