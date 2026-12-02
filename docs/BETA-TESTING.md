# Comunicate — Guía de pruebas de la beta

> Beta para pruebas. **No** es una versión estable: el protocolo v1 puede cambiar.
> Requisitos: Android 10 o superior · Windows 11 (o Linux x64 con X11). Windows 10 **no** es
> compatible (no tiene TLS 1.3 en el sistema).

## 1. Descargar

> **Coste de compilar.** El workflow **beta** solo se ejecuta a mano. Antes de pulsar
> *Run workflow*, comprueba que no hay coste:
> - Repositorio **público**: los ejecutores estándar de GitHub son gratuitos sin límite.
> - Repositorio **privado** (plan Free): incluye 2.000 min/mes (los trabajos de Windows cuentan ×2)
>   y 500 MB de almacenamiento de artefactos. Con el límite de gasto/presupuesto de Actions en
>   **0 $** (o sin método de pago), GitHub **bloquea** las ejecuciones al agotarse en lugar de cobrar.
>   Compruébalo en github.com/settings/billing (*Usage* y *Budgets and alerts* / *Spending limits*).
> Los artefactos se borran a los 7 días para no ocupar almacenamiento.
> Al lanzar *Run workflow* se eligen qué partes compilar (Android, Windows, Linux, pruebas): solo
> se compila lo que ha cambiado.

Desde GitHub → Actions → workflow **beta** → última ejecución verde → *Artifacts*:

| Artefacto | Contenido |
|---|---|
| `comunicate-beta-android` | `comunicate-beta.apk` |
| `comunicate-beta-windows-x64` | `Comunicate.exe` |
| `comunicate-beta-linux-x64` | `Comunicate` |

La beta **no es compatible con la app de la Fase 1** (protocolo v1). Desinstala la app de
prueba anterior si Android se queja de la firma.

## 2. Instalar y emparejar

1. Instala el APK, abre **Comunicate** y concede notificaciones. El servicio arranca solo.
2. Activa el **punto de acceso** del móvil y conecta el PC a esa red.
3. En el PC abre `Comunicate.exe` (Windows puede avisar de que es una app no firmada:
   *Más información → Ejecutar de todas formas*). Queda también en la bandeja del sistema.
4. Pulsa **＋ Buscar y emparejar**, elige el móvil (o escribe su IP).
5. Aparece un **código de 6 dígitos** en el PC y en el móvil (notificación o pantalla
   *Estado*). Si coinciden, acepta en los dos. Si no coinciden, rechaza.
6. En el móvil, para ver notificaciones en el PC: *Estado → Abrir ajustes de notificaciones*
   y activa «Comunicate: notificaciones al PC».

## 3. Lista de pruebas

Marca cada punto (✔ funciona / ✘ falla / – no probado) y anota el dispositivo.

### Núcleo, seguridad y sesiones (Fase 2)
- [ ] S1 Emparejamiento: el código es el mismo en ambos lados.
- [ ] S2 Rechazar en el móvil → el PC informa «Rechazado en el móvil» y no queda emparejado.
- [ ] S3 Pulsar «No coincide» en el PC → no queda emparejado en ninguno.
- [ ] S4 Cerrar y abrir la app del PC → reconecta sola sin volver a emparejar.
- [ ] S5 Reiniciar el móvil (o detener/iniciar el servicio) → el PC reconecta solo.
- [ ] S6 *Dispositivos → Revocar* en el móvil → el PC pasa a «Pausado: el móvil ha revocado…».
- [ ] S7 *Permisos → Desemparejar* en el PC → el móvil deja de listar el PC.
- [ ] S8 Quitar en el móvil un permiso al PC (p. ej. archivos) → el PC no puede enviar archivos.

### Energía y descubrimiento (Fase 3)
- [ ] E1 Perfil **Inmediato**: pantalla apagada 30 min, el PC sigue conectado.
- [ ] E2 Perfil **Ahorro** (Ajustes en el móvil y en el PC): sigue conectado; el móvil deja de ser
      visible a los 3 min; «Hacer visible» lo vuelve a anunciar.
- [ ] E3 Desactivar y reactivar el hotspot → el PC reconecta (puede tardar hasta 1 min).
- [ ] E4 Suspender el PC y reanudar → reconecta.
- [ ] E5 (Opcional, deuda F1) Mediciones de batería E0–E3: ver
      [phase1-device-test-plan.md](test-reports/phase1-device-test-plan.md) §2. *Diagnóstico →
      Registrar marcador* y *Exportar registro* en el móvil.

### Funciones esenciales (Fase 4)
- [ ] F1 PC → móvil: arrastrar un archivo grande (> 500 MB) a la ventana. Llega a
      *Descargas/Comunicate* y el PC muestra «Archivos enviados».
- [ ] F2 PC → móvil: enviar una **carpeta** con subcarpetas → se mantiene la estructura.
- [ ] F3 Móvil → PC: *Compartir* una foto desde la Galería → «Enviar al PC». Llega a
      *Descargas\Comunicate* del PC.
- [ ] F4 Reanudación: durante un envío grande, desconectar el Wi-Fi del PC unos segundos y
      reconectar → la transferencia continúa (no empieza de cero).
- [ ] F5 Cancelar una transferencia desde el PC y desde el móvil.
- [ ] F6 Portapapeles PC → móvil: copiar texto en el PC → pegar en el móvil.
- [ ] F7 Portapapeles móvil → PC: botón *Portapapeles → PC* (o mosaico de Ajustes rápidos) →
      pegar en el PC. Comprobar que no hay rebote infinito.
- [ ] F8 Compartir un enlace desde el navegador del móvil → aviso en el PC y enlace en el portapapeles.
- [ ] F9 Escribir texto en *Estado → Compartir* del PC → notificación en el móvil con «Copiar».
- [ ] F10 Notificación de una app de mensajería → aparece en el PC; *Descartar* la quita del móvil;
      *Responder* (si la app lo permite) envía la respuesta.
- [ ] F10b Aviso en el PC con el icono de la app, sonido y duración de 10 s (no se cierra con el ratón encima); al pulsarlo abre la conversación.
- [ ] F10c WhatsApp/Telegram: en *Notificaciones* aparecen pestañas por app y los mensajes agrupados por conversación (con remitente en grupos); sin duplicados.
- [ ] F10d Icono 🗑 en la pestaña de una app → borra todo lo de esa app (pide confirmación) salvo las conversaciones fijadas, que se conservan con sus mensajes. El archivo `notifications.mbe` no se puede leer en claro.
- [ ] F10i Leer o deslizar una notificación en el móvil → desaparece también en el PC (si la conversación está fijada, se queda, marcada como leída). Leerla desde el PC no la borra del PC.
- [ ] F10j Contestar en el móvil una llamada que suena en el PC → el aviso de llamada del PC se cierra solo.
- [ ] F10f Conversaciones: filas iguales con hasta 4 líneas e iconos redondos de chincheta y 🗑. Una fijada sale arriba; 🗑 en una fijada solo la vacía, en una sin fijar la borra.
- [ ] F10g Escribir desde una conversación fijada después de que la notificación desapareciera del móvil (funciona mientras la app no se reinicie).
- [ ] F10h Icono ⃠ en la pestaña de una app → lista negra: dejan de llegar sus notificaciones (y llamadas); el icono queda en rojo y al pulsarlo se desbloquea (también en *Ajustes › Apps bloqueadas*).
- [ ] F10e Llamada entrante (teléfono y WhatsApp): aviso grande con la persona, que no se cierra solo; *Silenciar* pone el móvil en vibración (o silencio total si diste acceso a «No molestar» en el móvil); *Rechazar* cuelga (llamadas de teléfono: requiere el permiso «contestar llamadas», que la app pide al abrirla o en *Ajustes › Llamadas*; WhatsApp y otras: con el botón de la propia app).
- [ ] F11 Excluir esa app (Ajustes del móvil) → ya no llegan sus notificaciones.
- [ ] F12 Batería del móvil visible en el PC y actualizada al cambiar.
- [ ] F13 Historial en ambos lados.

### Bluetooth (cuando el Wi-Fi no sirve, p. ej. VPN)
Antes: empareja el móvil en *Configuración › Bluetooth y dispositivos* de Windows. En el móvil, *Ajustes › Bluetooth*
activado y permiso «Dispositivos cercanos» concedido (estado «listo»).
- [ ] B0 Primer emparejamiento sin Wi-Fi: *＋ Emparejar móvil* lista el móvil como «Bluetooth»; *Emparejar* muestra el mismo código de 6 dígitos en el PC y en el móvil.
- [ ] B1 Con la VPN activa (o el Wi-Fi apagado), el PC conecta solo por Bluetooth: *Resumen* indica «por Bluetooth».
- [ ] B2 Notificaciones, respuestas, llamadas, portapapeles, multimedia y control remoto funcionan igual.
- [ ] B2b Enviar un archivo del móvil al PC por Bluetooth: termina (no se queda al final).
- [ ] B3 Enviar una foto grande del PC al móvil: llega reducida (≤ 2560 px) y la pestaña *Archivos* muestra velocidad y tiempo restante. Desactivar «Reducir fotos…» → llega en tamaño original.
- [ ] B4 Compartir una foto del móvil al PC por Bluetooth: llega reducida (si está activado en el móvil).
- [ ] B5 Desconectar la VPN: en ≤ 2 min el PC vuelve solo al Wi-Fi (deja de decir «por Bluetooth»).
- [ ] B6 Apagar el Bluetooth del móvil y volver a encenderlo: el estado en *Ajustes › Bluetooth* pasa a «Bluetooth apagado» y vuelve a «listo».

### Datos cifrados en el PC
- [ ] C1 En `Comunicate-datos` no queda ningún `.json` ni `.log` legible: todo son archivos `.mbe` (y `vault.key`, la clave protegida por Windows).
- [ ] C2 *Ajustes › Editar comandos…* abre el editor dentro de la app; un JSON incorrecto muestra el error y no se guarda.
- [ ] C3 *Ajustes › Informe de errores › Copiar* copia el informe descifrado.

### Funciones avanzadas (Fase 5)
Antes: en el PC, *Permisos* → activar ⚠ «Controlar mi ratón y teclado», ⚠ «Ejecutar mis
comandos» y ⚠ «Explorar mis carpetas»; en *Ajustes* añadir una carpeta compartida.
- [ ] A1 *Control remoto → Touchpad*: mover, clic, clic derecho (dos dedos), desplazamiento (dos dedos).
- [ ] A2 *Teclado*: escribir texto con acentos y ñ; flechas; Ctrl+C / Ctrl+V; Alt+Tab.
- [ ] A3 *Multimedia*: reproducir/pausar y volumen del PC. Y desde el PC, controlar la música del móvil.
- [ ] A4 *Presentación*: siguiente/anterior (también con las teclas de volumen).
- [ ] A5 *Comandos*: ejecutar «Bloquear sesión» (sin confirmación) y «Abrir Bloc de notas»;
      editar `commands.json` para uno con `"confirm": true` → el PC pide confirmación.
- [ ] A6 *Explorador*: navegar la carpeta compartida y descargar un archivo al móvil.
- [ ] A7 Desde el PC: **Hacer sonar el móvil** (suena aunque esté en silencio) y *Detener*.
- [ ] A8 Quitar el permiso ⚠ en el PC → el móvil recibe «El PC no permite…».

### Interfaz e integración (Fases 6–7)
- [ ] U1 Cerrar la ventana del PC → sigue en la bandeja; menú *Enviar portapapeles al móvil*.
- [ ] U2 Avisos discretos en la esquina inferior derecha.
- [ ] U3 Linux: app en X11; control remoto con `xdotool` instalado.
- [ ] U4 (Desarrolladores) API de integración Android: [integration/android-api.md](integration/android-api.md).

## 4. Qué enviar si algo falla

- Móvil: *Diagnóstico → Exportar registro* (solo metadatos, sin contenido).
- PC: pestaña *Diagnóstico → Copiar registro*.
- Modelo y versión de Android/One UI, versión de Windows, perfil energético y la prueba (ID).
- Antes de compartir, revisa que no haya datos personales.

## 5. Limitaciones conocidas de la beta

- Windows 10 no compatible (sin TLS 1.3). macOS no disponible.
- Bluetooth: solo en Windows (en Linux todavía no) y bastante más lento que el Wi-Fi (≈100–300 KB/s); los archivos
  por Bluetooth van de uno en uno. Probado solo con un simulador, no con un móvil y un PC reales.
- Android: el portapapeles móvil → PC requiere una acción (botón o mosaico): Android 10+ no
  permite leerlo en segundo plano. Las respuestas a notificaciones dependen de cada app.
- El control remoto no funciona sobre ventanas de Windows ejecutadas como administrador, ni en
  Linux/Wayland.
- mDNS puede no funcionar en algunos móviles; por eso se usan también difusión UDP y la puerta de enlace.
- Consumo de batería **sin medir** todavía.
- Probado en dispositivos reales: solo con un único móvil y PC. Buena parte de lo
  demás está probado únicamente con el servidor de pruebas en PC y las pruebas automáticas.
- APK firmado con clave de depuración (solo para pruebas).
