# Diseño técnico — Fase 1 (prueba de viabilidad)

## 1. Alcance confirmado

Objetivo único: demostrar que un PC conectado al **hotspot de un Android** puede
encontrar y hablar de forma **segura, repetible y medida** con un servicio de la
app Android, sin Internet, sin root/Shizuku y sin servidores externos.

| Incluido en F1 | Excluido (fases posteriores) |
|---|---|
| Servidor TCP + TLS 1.3 en Android | Emparejamiento con confirmación mutua (F2) |
| Identidad del servidor en AndroidKeyStore | Autenticación del cliente / TLS mutuo (F2) |
| Pinning SPKI en el cliente (TOFU o huella manual) | Revocación, permisos por función (F2) |
| Mensajes de prueba: hello, ping, echo, bye | Transferencia de archivos y demás funciones (F4+) |
| Descubrimiento: mDNS, difusión UDP, sonda a puerta de enlace | Perfiles Inmediato/Ahorro (F3) |
| Registro de eventos, batería, pantalla, Doze | Interfaz definitiva, bandeja del sistema (F6) |
| Cliente de consola .NET para Windows | Linux/macOS como objetivo (F7; el cliente ya corre en Linux para pruebas) |

## 2. Tecnologías (y por qué)

| Pieza | Elección | Justificación |
|---|---|---|
| Android | Kotlin, APIs de plataforma, minSdk 29 | TLS 1.3 de plataforma desde Android 10. Sin AndroidX: la app de prueba no lo necesita. |
| Núcleo de protocolo | Módulo Kotlin/JVM puro (`android/core`) | Se prueba en JVM sin emulador y lo reutiliza el servidor de PC de pruebas. |
| JSON (Kotlin) | `kotlinx-serialization-json` | Mantenido por JetBrains, sin reflexión, funciona igual en JVM y Android. Única dependencia de ejecución. |
| Escritorio | .NET 8, C#, `SslStream`, `System.Text.Json` | Todo en la BCL: sin paquetes NuGet de ejecución. |
| mDNS en PC | Cliente mínimo propio (consulta PTR, ~150 líneas) | Evita depender de Bonjour/paquetes de terceros para una única consulta; probado con paquetes sintéticos. |
| Pruebas Kotlin | kotlin-test + BouncyCastle (solo test) | BouncyCastle solo genera certificados de prueba en JVM; en Android no se usa. |
| Pruebas .NET | xUnit | Estándar en .NET. |
| Rust | **No** | Sin necesidad demostrada (regla 6 de IMPLEMENTATION.md). |

## 3. Componentes

```
android/
  core/            Protocolo v0 (Message, Framing), BridgeServer (TLS 1.3), DiscoveryResponder (UDP), Fingerprint
  app/             BridgeService (FGS connectedDevice), AndroidIdentity (AndroidKeyStore), MainActivity, FileEventLog
  app-typecheck/   Solo verificación de tipos de app/ sin SDK (Robolectric android-all). No genera APK.
tools/test-server  Emula el servicio Android en un PC con el mismo núcleo (para interoperabilidad).
desktop/
  shared/MobileBridge.Core     Protocolo, BridgeClient (TLS 1.3 + pin), PinStore, NetworkInfo, Mdns, UDP, GatewayProbe
  windows/MobileBridge.Probe   CLI: netinfo, discover, auto, connect, ping, soak, reconnect
  tests/                       xUnit
tests/interop/run.sh           Servidor Kotlin ↔ cliente .NET
```

Capas respetadas: la interfaz Android (`MainActivity`) solo lee `BridgeState` y
envía intents; toda la lógica de transporte está en `core`. El cliente de
consola solo orquesta `MobileBridge.Core`.

## 4. Flujo

1. El usuario inicia el servicio en Android → se crea/carga la clave EC P-256 en
   AndroidKeyStore → servidor TLS en `0.0.0.0:47100` (todas las interfaces, así
   sobrevive a que el hotspot cambie de subred al reactivarse).
2. Se anuncia por DNS-SD (`NsdManager`) y se escucha la sonda UDP en `47101`.
3. En el PC, `probe auto` lanza en paralelo los tres descubrimientos y prueba
   cada candidato. `probe connect --tofu <etiqueta>` muestra la huella para
   compararla con la pantalla del móvil y la guarda; desde entonces se usa
   `--pin <etiqueta>`.
4. `hello`/`hello_ack` negocian versión y temporizadores; `ping` como heartbeat.

## 5. Decisiones de seguridad de la Fase 1

- TLS 1.3 forzado en ambos extremos (servidor: `enabledProtocols = TLSv1.3`;
  cliente: `SslProtocols.Tls13` y comprobación posterior del protocolo negociado).
- Confianza = pin del hash SPKI; nunca se usa la validación por CA.
- Comparación de huellas en tiempo constante.
- Límites: trama ≤ 64 KiB, 4 conexiones, 10 s para TLS+hello, 90 s de
  inactividad, 20 respuestas UDP/s.
- Los registros contienen solo metadatos; el texto de `echo` no se registra.
- **Limitación conocida y aceptada en F1:** el servidor no autentica al cliente;
  cualquier equipo conectado al hotspot puede abrir sesión y hacer ping/echo. No
  hay ninguna función sensible expuesta. La F2 debe cerrar esto antes de añadir
  funciones reales.

## 6. Hipótesis a validar en dispositivos reales

| # | Hipótesis | Cómo se valida |
|---|---|---|
| H1 | El PC puede abrir TCP hacia el móvil-hotspot | `probe connect` / `reconnect` |
| H2 | La puerta de enlace del PC es la IP del móvil | `probe discover` → método `gateway` |
| H3 | mDNS funciona en la red del hotspot | `probe discover` → método `mdns` |
| H4 | La difusión UDP llega al móvil (con y sin multicast lock) | `probe discover` → método `udp_broadcast` |
| H5 | AndroidKeyStore sirve como clave de servidor TLS 1.3 | Evento `identity_loaded` + `tls_ok` |
| H6 | La sesión sobrevive con pantalla apagada / Doze | `probe soak` + eventos `screen`/`doze` |
| H7 | Consumo en reposo razonable | Protocolo de medición en `docs/test-reports/phase1-device-test-plan.md` |
| H8 | Windows 10 no puede usar TLS 1.3 con SChannel | `probe connect` en Windows 10 (se espera fallo `stage=Tls`) |
