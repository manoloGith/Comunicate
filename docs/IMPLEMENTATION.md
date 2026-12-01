# Mobile Bridge --- Instrucciones para implementación futura

## 1. Directriz general

Implementar Mobile Bridge por fases, validando cada hipótesis técnica
antes de ampliar el alcance. No empezar desarrollando todas las
funciones ni una interfaz completa.

La prioridad absoluta es demostrar que un PC puede comunicarse de forma
segura y fiable con un servicio Android cuando el móvil es el punto de
acceso Wi-Fi, y medir el consumo energético real.

No afirmar que una función está terminada hasta que exista código,
pruebas reproducibles y documentación de resultados.

## 2. Reglas de arquitectura

1.  Mantener Android, escritorio y protocolo desacoplados.
2.  Definir primero una especificación de protocolo versionada.
3.  Separar mensajes de control de los flujos de transferencia de
    archivos.
4.  Diseñar los complementos contra interfaces internas estables.
5.  Evitar dependencias innecesarias y justificar cada tecnología.
6.  No introducir Rust en el primer prototipo salvo que exista una
    necesidad demostrada.
7.  No depender de servicios cloud, cuentas ni servidores externos.
8.  No exigir root o Shizuku para el funcionamiento básico.
9.  Tratar las funciones de Android sujetas a permisos como capacidades
    opcionales.
10. Documentar las diferencias entre versiones Android y fabricantes.

## 3. Fase 1 --- Prueba de viabilidad (MVP técnico)

### Objetivo

Validar conexión directa, seguridad, reconexión y consumo en el
escenario hotspot Android → PC.

### Android

-   Crear una aplicación mínima en Kotlin.
-   Mostrar estado del servicio y dirección/puerto de escucha cuando sea
    posible.
-   Implementar un servidor TCP local.
-   Negociar TLS 1.3 con identidad de prueba.
-   Recibir y responder mensajes pequeños.
-   Registrar eventos, desconexiones y tiempos.
-   Probar el comportamiento con pantalla apagada y políticas de batería
    normales.

### Windows

-   Crear un cliente mínimo en C#/.NET.
-   Detectar la red actual y obtener información de puerta de
    enlace/interfaz.
-   Probar descubrimiento mDNS/UDP cuando esté disponible.
-   Probar el mecanismo alternativo de hotspot, sin asumir que la puerta
    de enlace es siempre el endpoint Android.
-   Conectarse por TCP/TLS y verificar la identidad del servidor.
-   Enviar y recibir mensajes de prueba.

### Pruebas obligatorias

-   Android hotspot activo; PC conectado.
-   Android hotspot activo; PC desconectado y reconectado.
-   Internet móvil desactivado: la comunicación local debe seguir
    funcionando.
-   Pantalla Android apagada.
-   Aplicación en segundo plano.
-   Diferentes fabricantes/modelos y versiones Android disponibles.
-   Firewall de Windows activado.
-   Cambio de red y pérdida temporal de señal.
-   Hotspot desactivado y reactivado.
-   PC suspendido/reanudado cuando proceda.

### Medición energética

Medir y comparar: - Hotspot activo sin Mobile Bridge. - Hotspot activo
con servicio iniciado pero sin PC. - Hotspot activo con PC conectado y
sesión en reposo. - Sesión activa transfiriendo datos.

Registrar duración, porcentaje de batería, condiciones de prueba,
temperatura si es posible, versión Android y configuración de ahorro. No
atribuir todo el consumo al servicio: el hotspot tiene un coste
energético propio.

### Entregables de fase 1

-   APK de prueba.
-   Cliente Windows de prueba.
-   Informe de compatibilidad por dispositivo.
-   Resultados de conexión y reconexión.
-   Mediciones de batería.
-   Lista de limitaciones y decisiones recomendadas.
-   Decisión explícita: continuar, modificar arquitectura o detener.

**Criterio para avanzar:** conexión local segura y repetible a través
del hotspot en los dispositivos objetivo, con limitaciones conocidas y
consumo medido.

## 4. Fase 2 --- Protocolo, identidad y sesiones

-   Especificar formato de mensajes y versionado.
-   Definir identidad criptográfica por instalación.
-   Diseñar emparejamiento con confirmación explícita.
-   Verificar identidades en reconexiones.
-   Implementar revocación de dispositivos.
-   Definir permisos por dispositivo y función.
-   Implementar gestión de sesiones, heartbeat configurable y timeouts.
-   Definir reintentos con backoff y límites.
-   Evitar bucles de reconexión y descubrimiento.
-   Documentar el modelo de amenazas.

No inventar criptografía propia. Utilizar bibliotecas y APIs
criptográficas mantenidas y revisadas.

## 5. Fase 3 --- Gestión energética y descubrimiento robusto

-   Usar mDNS/UDP como mecanismo de descubrimiento cuando funcione.
-   Mantener un método alternativo para redes hotspot que restrinjan
    multicast.
-   Activar descubrimiento por eventos de conectividad cuando sea
    posible.
-   Limitar la búsqueda periódica cuando no haya dispositivos.
-   Cerrar sesiones al detectar desconexión real.
-   Conservar emparejamientos sin conservar sockets muertos.
-   Implementar perfiles Inmediato y Ahorro.
-   Evitar mantener CPU despierta de forma continua.
-   Utilizar los mecanismos Android adecuados para tareas persistentes,
    respetando las políticas del sistema.
-   Explicar al usuario cuándo una función necesita un servicio en
    primer plano o una excepción de batería.

No intentar eludir restricciones de Android. Si una función no puede
garantizarse en segundo plano, mostrar esa limitación claramente.

## 6. Fase 4 --- Transferencia y funciones esenciales

Implementar en este orden:

1.  Transferencia de archivos en ambas direcciones.
2.  Integridad mediante hash y detección de archivos incompletos.
3.  Reanudación de transferencias.
4.  Transferencia de carpetas y varios elementos.
5.  Portapapeles bidireccional con prevención de bucles.
6.  Compartir texto y enlaces.
7.  Notificaciones con filtros y permisos explícitos.
8.  Estado de batería.
9.  Historial y gestión de dispositivos.

Cada función debe poder activarse/desactivarse y disponer de permisos
independientes.

## 7. Fase 5 --- Funciones avanzadas

-   Control remoto PC: touchpad, teclado y atajos.
-   Multimedia.
-   Presentaciones.
-   Comandos configurables y autorizados.
-   Explorador remoto de carpetas.
-   Localización del móvil.

Los comandos remotos deben usar una lista permitida y confirmaciones
para acciones sensibles. No implementar una shell remota abierta por
defecto.

## 8. Fase 6 --- Interfaz y experiencia de usuario

### Android

-   Estado de conexión claro.
-   Dispositivos emparejados.
-   Controles de permisos.
-   Perfil energético.
-   Transferencias e historial.
-   Diagnóstico de conexión.

### Windows

-   Aplicación de escritorio.
-   Icono en bandeja del sistema.
-   Avisos discretos.
-   Transferencia mediante arrastrar y soltar.
-   Configuración de carpetas y permisos.
-   Diagnóstico y registros.

La interfaz debe reflejar con precisión si el dispositivo está
emparejado, descubierto, conectado o desconectado. No confundir
emparejamiento con conexión activa.

## 9. Fase 7 --- Multiplataforma e integración

-   Adaptar cliente a Linux.
-   Evaluar macOS.
-   Estabilizar API pública para complementos.
-   Crear API de integración para DexDesktop.
-   Mantener Mobile Bridge plenamente funcional sin DexDesktop.
-   Documentar protocolo para clientes de terceros.

Avalonia/.NET es una opción para compartir interfaz de escritorio, pero
las integraciones nativas deben encapsularse en adaptadores.

## 10. Requisitos de seguridad

-   TLS 1.3.
-   Identidad criptográfica por dispositivo.
-   Verificación de identidad en reconexiones.
-   Claves privadas protegidas por el almacén del sistema cuando sea
    posible.
-   Revocación inmediata de dispositivos.
-   Permisos granulares.
-   Protección contra repetición de mensajes.
-   Validación estricta de tamaños y formatos.
-   Límites de conexiones y transferencias.
-   Confirmación para acciones sensibles.
-   Registros sin secretos, claves ni contenido privado.

No guardar claves privadas, tokens ni contenido sensible en logs.

## 11. Pruebas y calidad

Cada fase debe incluir: - Pruebas unitarias. - Pruebas de integración. -
Pruebas de desconexión y recuperación. - Pruebas con firewall activo. -
Pruebas de permisos y segundo plano Android. - Pruebas de seguridad
adecuadas al alcance. - Pruebas de consumo cuando haya cambios en
red/servicios. - Documentación para reproducir los resultados.

Mantener un registro de decisiones técnicas (ADR), versiones del
protocolo y compatibilidad.

## 12. Organización sugerida del repositorio

``` text
mobile-bridge/
├── docs/
│   ├── CONTEXT.md
│   ├── IMPLEMENTATION.md
│   ├── protocol/
│   ├── architecture/
│   ├── adr/
│   └── test-reports/
├── android/
│   ├── app/
│   └── core/
├── desktop/
│   ├── windows/
│   └── shared/
├── protocol/
│   ├── schema/
│   └── examples/
├── shared-core/          # Solo si Rust se justifica
├── tools/
└── tests/
```

## 13. Reglas de trabajo para futuras sesiones

-   Antes de modificar código, revisar el estado real del repositorio y
    sus instrucciones.
-   No sobrescribir trabajo existente sin inspeccionarlo.
-   Trabajar por fases pequeñas y compilables.
-   Ejecutar pruebas después de cada cambio significativo.
-   No declarar una fase completada si quedan errores críticos.
-   No publicar datos identificativos del móvil de pruebas.
-   No incluir claves, certificados privados, tokens ni datos personales
    en Git.
-   Mantener ejemplos de configuración sin secretos.
-   Documentar qué se ha cambiado, qué se ha probado y qué queda
    pendiente.
-   Si una limitación depende del fabricante Android, aportar evidencia
    de los dispositivos probados.
-   No sustituir pruebas reales por suposiciones.

## 14. Primer encargo al retomar el proyecto

Leer `CONTEXT.md` e `IMPLEMENTATION.md`. A continuación:

1.  Confirmar el alcance y las tecnologías.
2.  Preparar un diseño técnico breve de la Fase 1.
3.  Identificar APIs Android necesarias y restricciones actuales de
    hotspot/segundo plano.
4.  Implementar únicamente el prototipo Android + Windows.
5.  Ejecutar y documentar las pruebas de conectividad, TLS, reconexión y
    batería.
6.  Presentar resultados y solicitar decisión antes de iniciar la Fase
    2.
