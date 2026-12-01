package dev.mobilebridge.core

import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.Certificate
import java.security.cert.X509Certificate
import java.security.interfaces.ECPublicKey
import java.security.interfaces.RSAPublicKey
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

/** Huella de identidad: SHA-256 del SubjectPublicKeyInfo (DER) del certificado. */
object Fingerprint {
    fun ofSpki(spkiDer: ByteArray): String = Hex.of(MessageDigest.getInstance("SHA-256").digest(spkiDer))
    fun of(cert: Certificate): String = ofSpki(cert.publicKey.encoded)
    fun short(fp: String): String = fp.take(16)
    fun pretty(fp: String): String = fp.chunked(4).joinToString(" ")
    fun equalsConstantTime(a: String, b: String): Boolean = MessageDigest.isEqual(a.toByteArray(), b.toByteArray())
}

object Hex {
    fun of(b: ByteArray): String = b.joinToString("") { "%02x".format(it) }
    fun parse(s: String): ByteArray {
        require(s.length % 2 == 0 && s.all { it in '0'..'9' || it in 'a'..'f' }) { "bad hex" }
        return ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
    }
}

/** Claves aceptadas para identidades de pares: EC ≥ 256 bits o RSA ≥ 2048 bits. */
object KeyPolicy {
    fun acceptable(cert: X509Certificate): Boolean = when (val k = cert.publicKey) {
        is ECPublicKey -> k.params.curve.field.fieldSize >= 256
        is RSAPublicKey -> k.modulus.bitLength() >= 2048
        else -> false
    }
}

/**
 * Las identidades son autofirmadas: la confianza no la da una CA sino el registro de
 * dispositivos emparejados (huella SPKI). Este TrustManager acepta cualquier certificado
 * con una clave aceptable; TLS sigue verificando que el par posee la clave privada
 * (CertificateVerify). La autorización se hace después, en la capa de sesión.
 */
class PeerIdentityTrustManager : X509TrustManager {
    override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) = check(chain)
    override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) = check(chain)
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    private fun check(chain: Array<X509Certificate>) {
        if (chain.isEmpty() || !KeyPolicy.acceptable(chain[0])) throw java.security.cert.CertificateException("unacceptable peer key")
    }
}

object Tls {
    fun context(keyManagers: Array<KeyManager>): SSLContext =
        SSLContext.getInstance("TLSv1.3").apply { init(keyManagers, arrayOf<TrustManager>(PeerIdentityTrustManager()), SecureRandom()) }
}
