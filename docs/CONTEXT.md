# Mobile Bridge --- Contexto del proyecto

## 1. Propósito

Mobile Bridge es el nombre provisional de una plataforma de comunicación
local entre dispositivos Android y ordenadores. Su objetivo es ofrecer
funciones similares a KDE Connect y Samsung Flow, con especial atención
al uso del móvil Android como punto de acceso Wi-Fi cuando no existe una
red Wi-Fi externa.

Debe ser un proyecto independiente, utilizable sin DexDesktop, pero con
una API que permita integrarlo posteriormente.

## 2. Objetivos principales

-   Comunicación directa entre Android y PC, sin servidores externos ni
    cuenta obligatoria.
-   Funcionamiento cuando Android actúa como hotspot y el PC se conecta
    a él.
-   Emparejamiento seguro y persistente entre dispositivos.
-   Consumo energético reducido cuando no hay actividad.
-   Transferencia de archivos, portapapeles, notificaciones y control
    remoto.
-   Arquitectura modular para añadir funciones sin modificar el núcleo.
-   Diseño multiplataforma, inicialmente Android y Windows; Linux y
    macOS en fases posteriores.
-   No exigir root ni Shizuku para las funciones básicas.

## 3. Plataformas y tecnologías propuestas

### Android

-   Kotlin.
-   APIs nativas de Android.
-   Servicio en segundo plano y mecanismos compatibles con las
    restricciones de Android.
-   Android Keystore para proteger claves cuando sea posible.

### Escritorio

-   C# y .NET.
-   Avalonia como opción para compartir interfaz entre Windows y Linux.
-   Adaptadores específicos para funciones propias de cada sistema
    operativo.
-   Windows como primera plataforma de escritorio.

### Núcleo compartido

Rust es una opción para implementar posteriormente el transporte y la
lógica común si aporta ventajas reales. No debe introducirse por
obligación en el primer prototipo. Primero se validará el protocolo y la
viabilidad con Kotlin y C#.

### Protocolos

-   TCP para la comunicación fiable.
-   TLS 1.3 para cifrado en tránsito.
-   UDP/mDNS para descubrimiento cuando la red lo permita.
-   JSON o CBOR para mensajes de control; elegir tras evaluar
    simplicidad, tamaño y evolución del protocolo.
-   Transferencia de archivos mediante un canal o flujo separado, con
    integridad verificable.

## 4. Arquitectura conceptual

Separar el sistema en capas:

1.  **Interfaz:** aplicaciones Android y escritorio.
2.  **Complementos:** archivos, portapapeles, notificaciones,
    multimedia, control remoto, etc.
3.  **Núcleo de comunicación:** sesiones, mensajes, colas, reconexión y
    gestión de errores.
4.  **Seguridad:** identidad, emparejamiento, autorización, certificados
    y revocación.
5.  **Red/transporte:** descubrimiento, sockets y negociación de
    conexiones.

La interfaz no debe contener lógica de transporte. Los complementos
deben utilizar APIs internas estables.

## 5. Conexión mediante hotspot Android

Escenario prioritario:

1.  El usuario activa el punto de acceso Wi-Fi en Android.
2.  El PC se conecta a esa red.
3.  El PC localiza el servicio del móvil.
4.  Se negocia una conexión TLS.
5.  Se verifica la identidad y el emparejamiento.
6.  Se establece una sesión y se habilitan las funciones autorizadas.

No se debe depender exclusivamente de mDNS/multicast: algunos hotspots
Android pueden restringir tráfico multicast o la comunicación entre
clientes.

Se estudiará un mecanismo alternativo específico para hotspot. Una
hipótesis es que el PC obtenga la puerta de enlace de la red y pruebe el
servicio en una dirección/puerto conocidos. Esta solución debe validarse
en dispositivos reales; no se debe asumir que la puerta de enlace
siempre es la dirección del servicio ni que todos los fabricantes
permiten conexiones entrantes al móvil.

## 6. Modelo de conexión y ahorro energético

Estados conceptuales:

-   **Desconectado:** no existe sesión TCP; se conserva el
    emparejamiento.
-   **Descubrimiento:** búsqueda temporal o desencadenada por eventos.
-   **Conectado en reposo:** sesión segura disponible, con tráfico
    mínimo de mantenimiento.
-   **Activo:** transferencia de datos o ejecución de funciones.

Perfiles previstos:

-   **Inmediato:** prioriza disponibilidad rápida y mantiene la sesión
    mientras Android lo permita.
-   **Ahorro:** reduce descubrimiento y actividad de red; acepta mayor
    latencia de reconexión.

No se debe prometer consumo cero ni despertar instantáneo de Android
desde una conexión de red si el proceso está suspendido. Las
restricciones de Doze, ahorro de batería, fabricantes y servicios en
primer plano deben medirse y documentarse.

Cuando el PC se desconecta, se cierra la sesión TCP y se conserva la
identidad/emparejamiento. El descubrimiento se pausa o se limita según
el perfil y los eventos disponibles. No mantener CPU despierta
continuamente.

## 7. Seguridad

-   TLS 1.3 para proteger los datos en tránsito.
-   Identidad criptográfica por dispositivo.
-   Emparejamiento explícito con confirmación en ambos extremos.
-   Verificación de identidad/certificado en reconexiones (pinning o
    mecanismo equivalente bien diseñado).
-   Claves privadas protegidas por almacenes seguros del sistema cuando
    estén disponibles.
-   Revocación individual de dispositivos.
-   Permisos por dispositivo y por función.
-   Confirmación adicional para acciones sensibles.
-   Protección contra repetición de mensajes, abuso de recursos y
    transferencias excesivas.
-   Registro configurable de conexiones y acciones.

No asumir que el cifrado de transporte protege los archivos almacenados.
El almacenamiento local necesitaría una decisión independiente.

## 8. Funciones previstas

### Esenciales

1.  Transferencia de archivos en ambas direcciones.
    -   Varios archivos y carpetas.
    -   Arrastrar y soltar en escritorio.
    -   Progreso, cancelación e historial.
    -   Reanudación de transferencias interrumpidas.
    -   Verificación de integridad.
2.  Portapapeles compartido.
    -   Ambas direcciones.
    -   Evitar bucles de sincronización.
    -   Controles de privacidad y exclusiones.
3.  Notificaciones Android en PC.
    -   Filtro por aplicación.
    -   Descartar notificaciones.
    -   Respuestas solo cuando Android y la aplicación lo permitan.
4.  Compartir texto, enlaces, imágenes y documentos.
5.  Estado de batería y carga.
6.  Historial de actividad y dispositivos.

### Avanzadas

7.  Control remoto del PC desde Android: touchpad, teclado, clics,
    desplazamiento y atajos.
8.  Control multimedia bidireccional.
9.  Modo presentación.
10. Comandos remotos previamente configurados y autorizados.
11. Explorador remoto de carpetas compartidas.
12. Localizar/hacer sonar el móvil, si las APIs y permisos lo permiten.

### Opcionales / posteriores

-   SMS y llamadas, sujetos a permisos, roles y restricciones Android.
-   Sincronización de carpetas.
-   Copia automática de fotos con autorización.
-   Duplicación de pantalla.
-   Acceso/control de pantalla Android desde PC.
-   Integración con otros clientes y complementos.

Las funciones opcionales no deben retrasar la validación del núcleo.

## 9. Relación con DexDesktop

DexDesktop es un proyecto independiente de launcher Android para modo
escritorio. Mobile Bridge no debe depender de él.

Se prevé una API de integración para que DexDesktop pueda: - Consultar
dispositivos conectados. - Mostrar estado de conexión y batería. -
Facilitar acceso a carpetas compartidas. - Mostrar notificaciones del
PC. - Invocar acciones autorizadas.

La integración se desarrollará después de estabilizar el protocolo y las
funciones básicas.

## 10. Criterios de éxito

-   Conexión directa Android-PC a través del hotspot en varios modelos
    Android.
-   Emparejamiento y reconexión seguros.
-   Funcionamiento sin Internet.
-   Sin necesidad de root/Shizuku para funciones esenciales.
-   Consumo medido y razonable en reposo.
-   Transferencias robustas y reanudables.
-   Desconexiones sin pérdida del emparejamiento.
-   Separación clara entre núcleo, complementos e interfaz.
-   Documentación de limitaciones por versión y fabricante Android.
