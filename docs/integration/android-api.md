# API de integración Android (para DexDesktop u otras apps)

Permiso requerido (el usuario debe concederlo a la app integradora):

```xml
<uses-permission android:name="dev.mobilebridge.permission.INTEGRATION" />
```

## Consultas

```kotlin
val devices = contentResolver.query(Uri.parse("content://dev.mobilebridge.integration/devices"), null, null, null, null)
// columnas: fp_short (16 hex), name, platform, connected (0/1), last_seen (ms epoch)

val status = contentResolver.query(Uri.parse("content://dev.mobilebridge.integration/status"), null, null, null, null)
// columnas: running (0/1), profile (immediate|saver), port, discoverable (0/1)
```

## Acciones

```kotlin
val r = contentResolver.call(Uri.parse("content://dev.mobilebridge.integration"), "share_text", "Hola PC",
    bundleOf("fp_short" to "3f2a9c0b11d4e7a8")) // fp_short opcional: primer PC conectado
r?.getBoolean("ok")
```

Archivos: `Intent(ACTION_SEND)` con `EXTRA_STREAM` y `setPackage("dev.mobilebridge.app")`.

## Garantías

- Solo lectura de estado y envío de texto: las acciones sensibles (permisos, revocación,
  control remoto) solo se hacen desde la propia app.
- Cada uso queda en el historial («integración»).
- Pendiente (Fase 7): notificaciones de cambio de estado (`ContentObserver`), acceso a carpetas
  compartidas del PC, notificaciones del PC.
