# Comunicate

Comunicación **local, cifrada y sin servidores** entre tu móvil Android y tu PC (Windows o Linux).
Pensada para funcionar cuando **el móvil es el punto de acceso Wi-Fi** y no hay otra red, y con
**Bluetooth** como alternativa cuando el Wi-Fi no sirve (por ejemplo, una VPN de empresa que bloquea
la red local). Sin cuenta, sin nube, sin root.

> **Estado: beta.** Funciona en el día a día, pero puede tener fallos y el protocolo aún puede
> cambiar. Descarga la última versión en [Releases](../../releases).

## Qué puedes hacer

| Función | Del móvil al PC | Del PC al móvil |
|---|---|---|
| **Notificaciones** | Avisos en el PC con icono de la app, sonido y miniaturas; historial por app y por conversación; responder, marcar como leído y abrir enlaces/imágenes | — |
| **Llamadas** | Aviso persistente con quién llama; **Silenciar** y **Rechazar** desde el PC | — |
| **Archivos y carpetas** | «Compartir → Enviar al PC» | Arrastrar a la ventana, «Enviar a» y menú contextual del Explorador |
| **Portapapeles** | Botón, mosaico de ajustes rápidos o «Enviar al PC» al seleccionar texto | Automático al copiar |
| **Texto y enlaces** | Compartir | Desde la ventana |
| **Multimedia** | Lo que suena en el móvil aparece en el PC (con carátula) y se controla | Lo que suena en el PC aparece en el control multimedia del móvil |
| **Control remoto** | Touchpad, teclado, atajos y presentación | — |
| **Otros** | Batería en el PC | Hacer sonar el móvil, comandos permitidos, explorar carpetas compartidas |

Además:
- **Conversaciones fijadas** (📌): no se borran aunque vacíes el historial; puedes escribir desde ellas.
- **Lista negra** de apps (en el PC, reversible): el móvil deja de enviar sus notificaciones.
- **Leído en el PC → leído en el móvil.**
- **Wi-Fi o Bluetooth, automático**: si el Wi-Fi no conecta usa Bluetooth y vuelve al Wi-Fi cuando
  funciona. Por Bluetooth las fotos se reducen (opcional) y se muestra el tiempo restante.
- App de Windows **portable**: un único `.exe`, sin instalar; guarda sus datos en
  `Comunicate-datos` junto al ejecutable.

## Instalación

1. **Móvil (Android 10 o superior):** instala `Comunicate-…​.apk` (permite «instalar apps
   desconocidas» si te lo pide). Ábrelo y concede notificaciones, «Dispositivos cercanos»
   (Bluetooth) y «contestar llamadas» (para Rechazar). Para ver sus notificaciones en el PC:
   *Inicio → Abrir ajustes de notificaciones* y activa Comunicate.
2. **PC:**
   - **Windows 11:** ejecuta `Comunicate.exe` (Windows puede avisar de que no está firmado:
     *Más información → Ejecutar de todas formas*). Windows 10 no es compatible (no tiene TLS 1.3).
   - **Linux x64 (X11):** `chmod +x Comunicate-linux-x64 && ./Comunicate-linux-x64`. El control
     remoto necesita `xdotool`. Bluetooth todavía no está disponible en Linux.

## Emparejar

1. Conecta el PC a la red del móvil (punto de acceso) **o** empareja el móvil en el Bluetooth de Windows.
2. En el PC: **＋ Emparejar móvil** → elige el móvil (por Wi-Fi o «Bluetooth») o escribe su IP.
3. Comprueba que el **código de 6 dígitos** es el mismo en el PC y en el móvil, y acepta en los dos.

Después se reconecta solo. Los permisos de cada lado se gestionan en las pestañas *Permisos*
(PC) y *PCs* (móvil); los sensibles (control remoto, comandos, carpetas) vienen desactivados.

## Seguridad y privacidad

- **Todo es local**: el móvil y el PC hablan directamente; no hay servidores ni cuentas.
- **TLS 1.3 con autenticación mutua** por Wi-Fi y también por Bluetooth; identidades fijadas por
  huella y emparejamiento por comparación de un código de 6 dígitos (resistente a intermediarios).
- **Todo lo que guarda el PC está cifrado** (AES-256-GCM): historial, imágenes, iconos,
  configuración, emparejamientos, comandos y registro de errores. La clave la protege Windows
  (DPAPI) o el llavero de Linux.
- Las claves del móvil están en AndroidKeyStore y no salen del dispositivo.
- Los registros de diagnóstico solo guardan metadatos (tipos de mensaje, tiempos), nunca contenido.

Detalles: [modelo de amenazas](docs/security/threat-model.md) · [protocolo v1](docs/protocol/v1.md).

## Limitaciones conocidas

- **Portapapeles del móvil al PC:** Android 10+ no deja leerlo en segundo plano; hace falta un
  toque (botón, mosaico o «Enviar al PC»).
- **Responder** a notificaciones y **Rechazar** llamadas de otras apps dependen de lo que ofrezca cada app.
- **Bluetooth:** solo Windows; más lento que el Wi-Fi (≈100–300 KB/s), archivos de uno en uno.
- El control remoto no actúa sobre ventanas de Windows ejecutadas como administrador, ni en
  Linux con Wayland.
- APK firmado con clave de depuración (beta).

Guía de pruebas completa: [docs/BETA-TESTING.md](docs/BETA-TESTING.md).

## Para desarrolladores

### Estructura

```
android/core          Núcleo de protocolo y servidor (Kotlin/JVM, sin dependencias de Android)
android/app           App Android (servicio en primer plano, interfaz, Bluetooth, notificaciones)
android/app-typecheck Verificación de tipos de app/ sin SDK (entornos restringidos)
desktop/shared        MobileBridge.Core (.NET 8): cliente, protocolo, historial cifrado
desktop/windows       App de escritorio (Avalonia, Windows/Linux) y mobile-bridge-probe (diagnóstico)
desktop/tests         Pruebas xUnit
tools/test-server     Servidor de PC que emula el móvil con el mismo núcleo
tests/interop         Interoperabilidad Kotlin ↔ .NET (Wi-Fi y Bluetooth simulado)
docs/                 Protocolo, seguridad, arquitectura, ADR e informes
```

### Compilar y probar

Requisitos: JDK 17+, .NET SDK 8; para el APK, el SDK de Android (API 35).

```bash
cd android && ./gradlew :core:test
```

```bash
cd desktop && dotnet test
```

```bash
tests/interop/run.sh
```

```bash
cd android && ./gradlew :app:assembleDebug
```

```bash
cd desktop && dotnet publish windows/MobileBridge.Desktop -c Release -f net8.0-windows10.0.19041.0 -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

El workflow [`.github/workflows/beta.yml`](.github/workflows/beta.yml) se lanza a mano: compila
las plataformas elegidas, ejecuta las pruebas y, si se marca *release*, publica una versión.

Documentación técnica: [protocolo v1](docs/protocol/v1.md) · [modelo de amenazas](docs/security/threat-model.md) ·
[complementos](docs/architecture/plugins.md) · [API de integración Android](docs/integration/android-api.md) ·
[restricciones de Android](docs/architecture/android-constraints.md) · [decisiones (ADR)](docs/adr/) ·
[contexto del proyecto](docs/CONTEXT.md).

## Licencia

Pendiente de decidir.
