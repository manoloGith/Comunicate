# Modelo de amenazas (v1, beta)

## Activos

1. Acceso a funciones del PC (entrada, comandos, carpetas) y del móvil (notificaciones,
   portapapeles, archivos).
2. Contenido en tránsito: archivos, portapapeles, notificaciones, texto.
3. Claves privadas de identidad (móvil y PC).
4. Registro de emparejamientos y permisos.

## Supuestos

- La red local (hotspot o Wi-Fi) **no es de confianza**: puede haber otros clientes.
- El sistema operativo de cada extremo no está comprometido (si lo está, queda fuera de alcance).
- El usuario compara el código de 6 dígitos antes de aceptar.

## Atacantes y mitigaciones

| # | Amenaza | Mitigación | Riesgo residual |
|---|---|---|---|
| T1 | Escucha en la red | TLS 1.3 obligatorio (AEAD, PFS) | Metadatos (tamaños, tiempos, IPs) |
| T2 | Intermediario (MITM) durante el emparejamiento | mTLS + comparación numérica con compromiso (§5 de v1.md). El MITM tiene huellas distintas en cada tramo; por el compromiso no puede ajustar nonces: éxito ≤ 10⁻⁶ por intento, y cada intento requiere que el usuario acepte | Usuario que acepta sin comparar |
| T3 | Suplantación tras emparejar | Pin de huella SPKI en ambos sentidos; la discrepancia en el PC detiene los reintentos (estado *Pausado*) | Robo de la clave privada (ver T7) |
| T4 | Dispositivo no emparejado en la red | Sin emparejar solo puede intentar emparejar; 5 intentos/min y uno simultáneo; requiere aceptación en el móvil | Molestia (peticiones de emparejamiento) |
| T5 | Par emparejado que abusa | Permisos por función; sensibles (`input`, `commands`, `browse`) desactivados por defecto; comandos solo de lista permitida, sin shell, con confirmación opcional; carpetas de solo lectura sin seguir enlaces; revocación inmediata | Un par con `input` concedido controla el PC |
| T6 | Repetición/reordenación de mensajes | TLS (números de secuencia) + `id` estrictamente creciente por conexión; sin 0-RTT | — |
| T7 | Robo de claves | Android: AndroidKeyStore (no exportable, TEE/StrongBox si existe), excluido de copias. Windows: almacén CurrentUser (CNG/DPAPI), no exportable. Linux: archivo 0600 (**más débil**) | Linux sin almacén del sistema |
| T8 | Agotamiento de recursos | Tramas ≤ 64 KiB, 8 conexiones, timeouts de handshake/inactividad, límite de respuestas UDP, límites de tamaño/archivos por oferta, comprobación de espacio libre | Un par emparejado puede llenar el disco hasta el límite configurado |
| T9 | Archivos maliciosos (rutas) | Validación estricta de rutas relativas; sin sobrescritura (renombra); parciales en directorio privado | El contenido del archivo no se analiza |
| T10 | Fuga por notificaciones/portapapeles | Requieren permiso; exclusión de apps (autenticadores por defecto); el portapapeles marcado como sensible no se envía; el móvil solo lee el portapapeles con acción del usuario | El usuario decide qué apps reenviar |
| T10b | Datos guardados en el PC | **Todo** lo que se guarda en la carpeta de datos está cifrado en reposo con AES-256-GCM (autenticado: detecta manipulación): historial, iconos, imágenes, configuración (`settings.mbe`), emparejamientos (`devices.mbe`), comandos (`commands.mbe`), carpetas compartidas, informe de errores (`errores.mbe`) y peticiones entre instancias. Clave aleatoria protegida por DPAPI (Windows) o el llavero del sistema (Linux; si no hay, archivo 0600). Identidad: DPAPI en Windows, cifrada con la bóveda en Linux. Los JSON antiguos en claro se cifran al arrancar y el original se sobrescribe y borra. Un archivo que no se puede descifrar se aparta (`.ilegible`) | Linux sin llavero: la clave queda en un archivo legible solo por el usuario. Los archivos recibidos (Descargas) no se cifran: son del usuario |
| T14 | Conexión por Bluetooth | Solo RFCOMM seguro (enlace emparejado y cifrado por el sistema) **y además** el mismo TLS 1.3 mutuo con pin de huella que por Wi-Fi: un equipo emparejado por Bluetooth pero no con Comunicate no pasa del emparejamiento de Comunicate. El PC solo prueba con teléfonos ya emparejados en Windows; el móvil no busca ni se anuncia más allá del registro SDP | Metadatos de Bluetooth (presencia, nombre del dispositivo) |
| T11 | Registros con datos privados | Los registros guardan metadatos (tipos, tiempos, huellas cortas), no contenido ni claves | El historial local incluye nombres de dispositivos |
| T12 | Descubrimiento revela presencia | La respuesta UDP/mDNS incluye nombre y 16 hex de huella; en perfil Ahorro solo se anuncia 3 min tras un evento | Visible en la red mientras se anuncia |
| T13 | App integradora maliciosa (Android) | Proveedor de integración protegido por permiso `dangerous` que el usuario concede; solo lectura de estado y envío de texto | — |

## Fuera de alcance (beta)

- Cifrado de archivos en reposo (decisión pendiente, ver CONTEXT.md §7).
- Auditoría externa de seguridad.
- Protección frente a malware local con privilegios.
