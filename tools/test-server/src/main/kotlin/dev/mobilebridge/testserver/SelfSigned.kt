package dev.mobilebridge.testserver

import org.bouncycastle.asn1.x500.X500Name
import org.bouncycastle.cert.jcajce.JcaX509CertificateConverter
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder
import java.io.File
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.SecureRandom
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.net.ssl.KeyManagerFactory

/**
 * Identidad de prueba (EC P-256 autofirmada) para el servidor de PC. Se guarda en
 * un PKCS#12 local para que la huella sea estable entre ejecuciones (necesario para
 * probar el pinning). El archivo NO debe subirse a Git.
 */
object SelfSigned {
    private val PASS = "mobilebridge-test".toCharArray() // solo identidad de pruebas, sin valor

    fun loadOrCreate(file: File, cn: String): KeyStore {
        val ks = KeyStore.getInstance("PKCS12")
        if (file.exists()) {
            file.inputStream().use { ks.load(it, PASS) }
            return ks
        }
        val kpg = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1"), SecureRandom()) }
        val kp = kpg.generateKeyPair()
        val now = System.currentTimeMillis()
        val name = X500Name("CN=$cn")
        val builder = JcaX509v3CertificateBuilder(
            name, BigInteger(64, SecureRandom()), Date(now - 3600_000), Date(now + 10L * 365 * 86400_000), name, kp.public
        )
        val cert = JcaX509CertificateConverter().getCertificate(
            builder.build(JcaContentSignerBuilder("SHA256withECDSA").build(kp.private))
        )
        ks.load(null, null)
        ks.setKeyEntry("identity", kp.private, PASS, arrayOf(cert))
        file.parentFile?.mkdirs()
        file.outputStream().use { ks.store(it, PASS) }
        return ks
    }

    fun keyManagers(ks: KeyStore): Array<javax.net.ssl.KeyManager> =
        KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(ks, PASS) }.keyManagers
}
