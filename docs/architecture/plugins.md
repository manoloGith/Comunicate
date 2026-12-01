# Complementos (API interna)

## Android / Kotlin (`android/core`)

```kotlin
interface Feature {
    val id: String                       // también es el permiso por defecto
    val types: Set<String>               // tipos de mensaje que recibe (no puede usar tipos del núcleo)
    fun requiredGrant(type: String): String? = id   // null = respuesta a algo que inicié yo
    fun onMessage(session: PeerSession, msg: Message)
    fun onSessionReady(session: PeerSession) {}
    fun onSessionClosed(session: PeerSession) {}
}
server.register(MyFeature())
```

El núcleo garantiza antes de `onMessage`: sesión TLS mutua, par emparejado, `id` creciente y
permiso local concedido. `PeerSession.send/reply/error` son seguros entre hilos. Para flujos
binarios, implementar `DataChannelHandler` (ver `FilesFeature`). Para mensajes simples, usar
`SimpleFeature(id, mapOf(type to (perm to handler)))`.

## .NET (`MobileBridge.Core`)

`DeviceConnection.DispatchAsync` enruta por tipo y comprueba `Perm` antes de llamar a cada
función; las funciones nativas del SO se inyectan como adaptadores (`IInputAdapter`,
`setClipboard`). Añadir un complemento = nuevo tipo en `FeatureMsg`, caso en `DispatchAsync`
con su permiso y, si procede, método público en `DeviceConnection`.

## Reglas

1. Validar tamaños y formatos de todo cuerpo recibido.
2. No registrar contenido de usuario en los registros.
3. Las funciones sensibles se añaden a `Perm.SENSITIVE` (desactivadas por defecto).
4. Documentar el tipo en `docs/protocol/v1.md` y añadir un ejemplo en `protocol/examples/`.
