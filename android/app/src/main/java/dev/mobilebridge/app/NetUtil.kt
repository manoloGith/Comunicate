package dev.mobilebridge.app

import java.net.Inet4Address
import java.net.NetworkInterface

object NetUtil {
    /**
     * Interfaces IPv4 activas (p. ej. `ap0`, `swlan0`, `wlan1` para el punto de acceso,
     * `wlan0` para Wi-Fi cliente, `rmnet*` para datos móviles). Android no ofrece una API
     * pública para saber cuál es la del hotspot; se muestran todas y se registran sus nombres
     * como dato de compatibilidad por fabricante.
     */
    fun ipv4Interfaces(): List<String> = runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { it.isUp && !it.isLoopback }
            .flatMap { ni ->
                ni.interfaceAddresses.filter { it.address is Inet4Address }
                    .map { "${ni.name} ${it.address.hostAddress}/${it.networkPrefixLength}" }
            }
    }.getOrElse { emptyList() }
}
