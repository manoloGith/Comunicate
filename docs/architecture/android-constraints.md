# APIs Android y restricciones relevantes (hotspot y segundo plano)

> Recopilado a partir de la documentación de plataforma conocida (hasta Android 15/16).
> **Nada de esto sustituye la evidencia en dispositivos**: cada punto marcado
> «validar» debe confirmarse y anotarse en el informe de compatibilidad.

## 1. Hotspot

| Tema | Situación | Consecuencia para Mobile Bridge |
|---|---|---|
| Activar el hotspot desde una app | `WifiManager.setWifiApEnabled` es oculta/obsoleta; `TetheringManager` requiere permisos de sistema. | El usuario activa el hotspot manualmente. |
| `LocalOnlyHotspot` (API 26+) | Una app puede crear un AP sin Internet, con SSID/contraseña aleatorios, mientras la app esté activa. | Alternativa futura si el hotspot normal falla; requiere permisos de ubicación/`NEARBY_WIFI_DEVICES`. No se usa en F1. |
| Saber si el hotspot está activo | No hay API pública. La difusión `android.net.wifi.WIFI_AP_STATE_CHANGED` existe pero no está documentada para apps. | Se registra si llega; se listan interfaces (`ap0`, `swlan0`, `wlan1`…) como dato. **Validar.** |
| Subred del hotspot | Históricamente `192.168.43.0/24`; desde Android 11 la subred puede ser aleatoria en cada activación. | No se fija ninguna IP; el servidor escucha en `0.0.0.0`. El cliente usa la puerta de enlace como **candidato**, no como verdad. |
| Aislamiento de clientes / filtrado multicast | Depende del fabricante. Algunos AP filtran multicast/difusión. | Tres métodos de descubrimiento independientes + conexión manual por IP. **Validar por fabricante.** |
| Conexiones entrantes al móvil | Por defecto Android no filtra conexiones entrantes a apps en interfaces locales, pero algunos fabricantes/ROMs aplican cortafuegos. | **Validar** (H1). |

## 2. Segundo plano

| Tema | Situación | Consecuencia |
|---|---|---|
| Servicio en primer plano (FGS) | Necesario para mantener el socket a la escucha con la app cerrada. Notificación obligatoria. | `BridgeService` es FGS. |
| Tipo de FGS (API 34+) | Obligatorio declarar tipo. `connectedDevice` requiere `FOREGROUND_SERVICE_CONNECTED_DEVICE` y uno de varios permisos de conectividad (se usa `CHANGE_WIFI_MULTICAST_STATE`). | Elegido `connectedDevice` (ADR-0004). `dataSync` tiene límite de 6 h/24 h en Android 15. |
| Inicio de FGS desde segundo plano (API 31+) | Prohibido salvo excepciones. | El servicio se inicia desde la Activity. Tras matar el proceso, `START_STICKY` lo relanza (registrado como `restarted=true`). **Validar** si el reinicio está permitido en cada fabricante. |
| Doze / App Standby | En Doze, la red queda restringida para apps sin exención; los FGS tienen exención parcial de red. | Se registran `doze` y `screen` para correlacionar cortes. Medir con y sin exención de optimización. |
| Ahorro de batería de fabricantes | Xiaomi, Huawei, Samsung, OnePlus, etc. pueden matar FGS o cortar red. | Documentar por modelo (ver dontkillmyapp.com como referencia, no como evidencia). |
| WakeLock | No se usa. Mantener la CPU despierta va contra los objetivos de consumo. | Si el proceso se congela, las conexiones nuevas pueden no atenderse: es un resultado a medir, no a eludir. |
| `MulticastLock` | Necesario para recibir multicast/difusión en Wi-Fi cliente; coste energético. En la interfaz AP su efecto es incierto. | Opcional en la UI (desactivado por defecto) para medir su impacto. **Validar** si es necesario en modo hotspot. |
| NSD (`NsdManager`) | El demonio mDNS lo gestiona el sistema; no requiere MulticastLock. En Android 14+ las sondas mDNS se pueden filtrar por interfaz. | Se registra el éxito/fallo (`nsd_registered` / `nsd_failed`). **Validar** que se anuncia en la interfaz del AP. |
| Notificaciones (API 33+) | `POST_NOTIFICATIONS` en tiempo de ejecución. Si se deniega, el FGS funciona pero la notificación no se muestra. | Se solicita en la Activity. |

## 3. Seguridad / almacén de claves

| Tema | Situación |
|---|---|
| TLS 1.3 de plataforma | Android 10+ (Conscrypt). Por eso `minSdk 29`. |
| AndroidKeyStore EC P-256 | Disponible; TEE en la mayoría de dispositivos, StrongBox en algunos (`securityLevel` se registra en API 31+). |
| Clave de AndroidKeyStore como clave de servidor TLS | Funciona vía `KeyManagerFactory` sobre el `KeyStore` "AndroidKeyStore". **Validar (H5)** en varios fabricantes. |
| Copias de seguridad | `allowBackup=false` y reglas de extracción que excluyen todo: la identidad no debe migrar a otro dispositivo. |

## 4. Windows

| Tema | Situación |
|---|---|
| TLS 1.3 en SChannel | Solo Windows 11 / Server 2022 o posterior. **Windows 10 no tiene TLS 1.3** en SChannel: el cliente fallará en `stage=Tls`. Decisión pendiente: aceptar Win11+ o usar otra pila TLS (ver informe). |
| Cortafuegos | El cliente solo hace conexiones salientes (TCP) y recibe respuestas UDP a su propio puerto efímero: no requiere reglas entrantes. Las respuestas mDNS/UDP podrían bloquearse si la red se clasifica como «Pública». **Validar.** |
| Perfil de red del hotspot | Windows suele clasificar una red nueva como Pública; afecta a la recepción UDP. **Validar.** |
