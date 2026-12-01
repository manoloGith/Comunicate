# Informe — Fase 1, validación en contenedor (2026-11-28)

## Resumen

Se ha implementado el prototipo de la Fase 1 (servicio Android, núcleo de protocolo,
cliente Windows de consola) y se ha validado **todo lo que es posible validar sin
hardware**: protocolo, TLS 1.3, pinning, límites, reconexión e interoperabilidad
Kotlin ↔ .NET sobre loopback.

**Nada de lo siguiente se ha probado todavía:** hotspot real, descubrimiento en la red del
hotspot, comportamiento con pantalla apagada/Doze, fabricantes, Windows real, consumo de
batería. La Fase 1 **no está terminada**: faltan las pruebas de
[`phase1-device-test-plan.md`](phase1-device-test-plan.md).

## Entorno

- Linux x86_64 (contenedor), OpenJDK 21 (bytecode objetivo 17), Gradle 8.14.3, Kotlin 2.0.21, .NET SDK 8.0.
- Sin acceso a `dl.google.com`: **no hay SDK de Android ni Android Gradle Plugin**, por lo que
  **no se ha generado el APK** aquí. El workflow de CI `phase1` lo genera en GitHub Actions:
  el primer intento falló por `android-actions/setup-android@v3` (paquete obsoleto `tools`);
  corregido usando el SDK preinstalado del runner, el segundo intento compiló el APK.
  El APK **no se ha instalado aún en ningún dispositivo**.

## Resultados

| Bloque | Cómo se ejecuta | Resultado |
|---|---|---|
| Pruebas unitarias/integración del núcleo Kotlin | `cd android && ./gradlew :core:test` | 21/21 ✔ |
| Pruebas .NET | `cd desktop && dotnet test` | 21/21 ✔ |
| Interoperabilidad servidor Kotlin ↔ cliente .NET | `tests/interop/run.sh` | 13/13 ✔ |
| Verificación de tipos de la app Android contra API 34 | `./gradlew :app-typecheck:compileKotlin` | Compila sin errores ni avisos ✔ (no valida manifiesto/recursos) |
| Cliente Windows (win-x64, single-file) | `dotnet publish … -r win-x64` | Se genera `mobile-bridge-probe.exe` ✔ (no ejecutado en Windows) |
| APK | `./gradlew :app:assembleDebug` | ✘ No ejecutable en el contenedor (SDK/AGP bloqueados); ✔ generado en CI (run 2 de `phase1`) |
| Pruebas .NET en Windows (CI, `windows-latest`) | `dotnet test` | ✔ (run 2 de `phase1`) |

### Cobertura de las pruebas

Núcleo Kotlin (`BridgeServerTest`, `FramingTest`):
- hello → ping → echo (UTF-8) → bye; motivo de cierre registrado.
- Cliente con pin incorrecto rechaza el handshake.
- Un cliente TLS 1.2 es rechazado por el servidor.
- Mensaje antes de `hello` → `not_ready`; rango de versión no soportado → `unsupported_version`.
- Trama > 64 KiB → `bad_frame` y cierre, sin leer la carga.
- Timeout de inactividad cierra la sesión.
- Límite de conexiones → `busy`.
- 5 cierres abruptos seguidos sin fugas de sesiones; reconexión posterior correcta.
- Respondedor UDP responde a la sonda.
- Los ejemplos de `protocol/examples/` son válidos.

.NET (`CoreTests`): enmarcado y validación, compatibilidad byte a byte de la serialización
con Kotlin, difusión por subred, análisis de respuestas UDP, consulta mDNS, análisis de
respuestas mDNS con compresión de nombres, protección contra bucles de compresión y
paquetes truncados, almacén de pines.

Interoperabilidad (`tests/interop/run.sh`): conexión con huella, pin incorrecto
(`stage=Pin`), TOFU y reconexión con pin guardado, 5 pings, 20 ciclos de reconexión,
soak con heartbeat (0 cortes), soak con heartbeat más lento que el timeout (el servidor
corta, el cliente detecta y reconecta), descubrimiento UDP, `auto`, y reinicio del
servidor con la misma identidad (el pin sigue valiendo).

## Limitaciones conocidas (hasta ahora)

1. **Windows 10 no soporta TLS 1.3 en SChannel.** Con el requisito «TLS 1.3» el cliente solo
   funcionará en Windows 11 / Server 2022+. Opciones: (a) aceptar Windows 11+ como mínimo,
   (b) permitir TLS 1.2 con suites ECDHE-AEAD solo en Windows 10, (c) otra pila TLS
   (p. ej. BouncyCastle) en el cliente. Requiere decisión.
2. El servidor **no autentica al cliente** (diseño intencionado de F1; se resuelve en F2).
3. mDNS en PC es una implementación mínima propia; solo probada con paquetes sintéticos.
4. La clave de servidor en AndroidKeyStore usada por Conscrypt para TLS 1.3 es una hipótesis
   (H5) sin verificar en dispositivos.
5. Sin hardware no hay datos de hotspot, Doze ni consumo.

## Decisión solicitada

La Fase 1 **no** puede cerrarse aún. Se solicita:

1. Ejecutar el plan de pruebas en al menos un móvil Android 10+ y un PC Windows 11 (y,
   si es posible, un Windows 10 para confirmar la limitación 1).
2. Decidir la política para Windows 10 (limitación 1).
3. Con los resultados, decidir **continuar / modificar arquitectura / detener** antes de
   empezar la Fase 2.
