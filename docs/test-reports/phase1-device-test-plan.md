# Fase 1 — Plan de pruebas en dispositivos reales

> Estas pruebas **no se han ejecutado todavía**: requieren un móvil Android y un PC
> Windows físicos. Este documento define cómo ejecutarlas y cómo registrar los resultados
> para que sean reproducibles. Al publicar resultados, **no incluyas datos identificativos**
> del móvil (número de serie, IMEI, nombre personal, SSID, MAC): usa un alias (`dispositivo-A`).

## 0. Preparación

1. Obtener los binarios desde CI (workflow `phase1`) o compilarlos:
   - APK: `cd android && ./gradlew :app:assembleDebug` (requiere SDK de Android).
   - Cliente Windows: `cd desktop && dotnet publish windows/MobileBridge.Probe -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish`.
2. Instalar el APK (`adb install app-debug.apk`) y abrir «Mobile Bridge (F1)». Conceder notificaciones.
3. Activar el hotspot en Android; conectar el PC a esa red.
4. Pulsar **Iniciar servicio**. Anotar la huella y las interfaces mostradas.
5. En el PC (PowerShell):
   ```
   .\mobile-bridge-probe.exe netinfo
   .\mobile-bridge-probe.exe discover --timeout 5
   .\mobile-bridge-probe.exe connect --host <IP> --tofu movil-A
   ```
   Comparar la huella mostrada con la del móvil antes de responder `s`.
6. Recuperar el registro del móvil al terminar:
   `adb shell run-as dev.mobilebridge.app cat files/logs/events.log > eventos-A.log`

## 1. Conectividad (obligatorias, IMPLEMENTATION.md §3)

| ID | Escenario | Procedimiento | Criterio de éxito |
|---|---|---|---|
| C1 | Hotspot activo, PC conectado | `probe auto --pin movil-A` | `session_ready` con `tls=Tls13` |
| C2 | PC se desconecta y reconecta al hotspot | `probe soak --pin movil-A --duration 900 --csv c2.csv`; durante la prueba desconectar y reconectar el Wi-Fi del PC | El soak registra `session_lost` y vuelve a `connected` sin intervención |
| C3 | Sin datos móviles | Desactivar datos móviles; repetir C1 y `reconnect --cycles 50` | 50/50 |
| C4 | Pantalla del móvil apagada | Apagar pantalla; `soak --duration 1800 --csv c4.csv` | Sin `session_lost`; o documentar cuándo ocurre y si coincide con `doze` |
| C5 | App en segundo plano | Pulsar Inicio / quitar de recientes; `soak` 30 min | Igual que C4. Anotar si el servicio reinició (`restarted=true`) |
| C6 | Varios fabricantes/versiones | C1–C5 en cada dispositivo disponible | Tabla §4 completa |
| C7 | Firewall de Windows activado | Perfil «Pública» y «Privada»; `discover` y `connect` | Anotar qué métodos de descubrimiento fallan por perfil |
| C8 | Pérdida temporal de señal | Alejar el PC hasta perder la señal ~30 s y volver | Reconexión automática en `soak`; anotar tiempo |
| C9 | Hotspot off/on | Durante `soak`, desactivar y reactivar el hotspot | Reconexión; anotar si la subred/IP cambió (`interfaces` en el registro) |
| C10 | PC suspendido/reanudado | Suspender el PC 5 min durante `soak` | Reconexión tras reanudar |
| C11 | Multicast lock | Repetir `discover` con el bloqueo activado y desactivado | Anotar si `udp_broadcast`/`mdns` cambian |
| C12 | Windows 10 | `connect` desde un Windows 10 | Se espera fallo `stage=Tls` (sin TLS 1.3 en SChannel). Confirmar |

Ciclos de reconexión: `probe reconnect --pin movil-A --cycles 100 --pause 2 --csv rc.csv`.

## 2. Medición energética

No atribuir todo el consumo a Mobile Bridge: el hotspot tiene coste propio. Se comparan cuatro
estados con **las mismas condiciones** (brillo, pantalla apagada, sin otras apps, misma
temperatura ambiente, batería entre 90 % y 40 %, sin cargar).

| ID | Estado | Duración mínima |
|---|---|---|
| E0 | Hotspot activo, PC conectado al hotspot, Mobile Bridge detenido | 60 min |
| E1 | Hotspot activo, servicio iniciado, PC **desconectado** | 60 min |
| E2 | Hotspot activo, servicio iniciado, PC conectado, sesión en reposo (`soak`, heartbeat 30 s) | 60 min |
| E3 | Sesión activa: `ping --count 3600 --interval 1` (tráfico continuo pequeño) | 60 min |
| E2b | Como E2 con heartbeat 120 s (`--heartbeat 120`, requiere idle-timeout ≥ 360 s en una build de prueba) | 60 min |

Procedimiento:
1. Antes de cada estado pulsar **Registrar marcador** con la etiqueta (`E1-inicio`), y al final (`E1-fin`).
2. El registro guarda eventos `battery` (nivel, `charge_uah`, `current_ua`, temperatura).
3. Si hay `adb` por Wi-Fi no es válido (añade tráfico). Usar `adb` por USB **solo** para leer
   resultados al final, nunca durante la medición (USB carga el móvil).
4. Opcional y más preciso: `adb shell dumpsys batterystats --reset` antes y
   `adb shell dumpsys batterystats dev.mobilebridge.app` después de cada estado.
5. Calcular: `consumo_mAh = (charge_uah_inicio − charge_uah_fin)/1000` y mAh/h.
   El coste atribuible a Mobile Bridge en reposo ≈ E2 − E0 (y E1 − E0 sin PC).

Plantilla de resultados (una fila por ejecución):

| Dispositivo | Android | Estado | Duración | Batería inicio→fin (%) | Δ carga (mAh) | mAh/h | Temp. media | Ahorro de batería | Exención optimización | Notas |
|---|---|---|---|---|---|---|---|---|---|---|

## 3. Datos de descubrimiento a registrar

| Dispositivo | Android | Interfaz AP | Subred | Gateway = móvil (H2) | mDNS (H3) | UDP sin lock | UDP con lock (H4) | Notas |
|---|---|---|---|---|---|---|---|---|

## 4. Informe de compatibilidad por dispositivo

| Alias | Fabricante | Android/API | Capa | AndroidKeyStore (`storage`) | H1 TCP entrante | H5 TLS con clave KS | C4 pantalla off | C5 segundo plano | C9 hotspot off/on | Limitaciones |
|---|---|---|---|---|---|---|---|---|---|---|

## 5. Qué traer de vuelta

- `events.log` del móvil (revisar y anonimizar antes de compartir).
- Salidas de `probe` y los CSV.
- Tablas §2–§4 completas.
Con eso se redacta el informe final de Fase 1 y la decisión continuar / modificar / detener.
