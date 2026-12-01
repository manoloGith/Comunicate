# Informe — Beta (Fases 2–7), validación automatizada (2026-11-29)

## Qué se ha implementado

| Fase | Contenido | Estado |
|---|---|---|
| 2 | Protocolo v1 versionado, TLS 1.3 mutuo, identidad por instalación (AndroidKeyStore / almacén de Windows), emparejamiento con código de 6 dígitos y compromiso, permisos por dispositivo y función, revocación inmediata, `id` creciente, heartbeat y timeouts, backoff con jitter y espera a eventos de red, modelo de amenazas | Implementado y probado (automático) |
| 3 | Perfiles Inmediato/Ahorro, anuncio UDP por ventanas en Ahorro, reconexión por eventos de red, sin WakeLock | Implementado; **consumo sin medir** |
| 4 | Archivos en ambos sentidos (carpetas, SHA-256, reanudación, cancelación), portapapeles bidireccional sin bucles, compartir texto/enlaces, notificaciones (filtro por app, descartar, responder), batería, historial y gestión de dispositivos | Implementado; archivos/portapapeles/compartir/batería/notificaciones probados en interop |
| 5 | Control remoto (touchpad, teclado, atajos), multimedia ↔, presentación, comandos permitidos con confirmación, explorador de carpetas de solo lectura, hacer sonar el móvil | Implementado; mensajes y permisos probados en interop; inyección real de entrada **no probada** en Windows/Linux reales |
| 6 | App Android con pestañas, app de escritorio Avalonia con bandeja, avisos, arrastrar y soltar, diagnóstico | Implementado; escritorio arrancado en X virtual contra el servidor de pruebas (conexión, batería y recepción de archivo verificadas) |
| 7 | Cliente Linux (misma app), API de complementos documentada, API de integración Android (DexDesktop), protocolo documentado para terceros | Implementado; macOS no evaluado |

## Pruebas ejecutadas

| Bloque | Resultado |
|---|---|
| Núcleo Kotlin (`./gradlew :core:test`) | 32/32 |
| Núcleo .NET (`dotnet test`, Linux y Windows en CI) | 25/25 |
| Interoperabilidad Kotlin ↔ .NET (`tests/interop/run.sh`) | 37/37 |
| App Android: compilación con AGP real (CI) | ✔ APK generado |
| App de escritorio: compilación Windows x64 y Linux x64 (CI) | ✔ |
| Arranque de la app de escritorio (Linux, Xvfb) contra servidor de pruebas | ✔ conecta, muestra batería, recibe archivo |

Destacado de la interoperabilidad: mismo código SAS en ambos lados; TLS 1.3 mutuo; 15
reconexiones; envío de un archivo de 3 MB y una carpeta con subcarpetas y archivo vacío con
integridad byte a byte; portapapeles, compartir, timbre y multimedia hacia el móvil;
notificación, batería, portapapeles y archivo desde el móvil; entrada bloqueada por defecto y
permitida al conceder; comando permitido con confirmación; explorador de carpetas; otro PC sin
emparejar no obtiene acceso; reinicio del servidor conserva el emparejamiento; desemparejar.

## No probado (requiere tus dispositivos)

Todo lo de la app Android en un móvil real (interfaz, notificaciones reales, MediaStore,
timbre, compartir), la inyección de entrada en Windows, el almacén de certificados de Windows en
un equipo real, Doze, perfiles energéticos y consumo. Ver [BETA-TESTING.md](../BETA-TESTING.md).
