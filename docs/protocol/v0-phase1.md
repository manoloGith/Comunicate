# Protocolo Mobile Bridge — v0 (Fase 1, experimental)

> Estado: **borrador experimental**. Solo sirve para validar la viabilidad de la
> Fase 1 (conectividad, TLS, reconexión y consumo). No es estable: la Fase 2
> definirá la versión 1 con identidad mutua, emparejamiento y permisos.

## 1. Transporte

| Aspecto | Valor v0 |
|---|---|
| Transporte | TCP |
| Puerto por defecto | `47100` (configurable) |
| Cifrado | TLS **1.3 obligatorio** (ni el servidor ni el cliente aceptan versiones previas) |
| Rol TLS | Android = servidor, PC = cliente |
| Autenticación | Solo del servidor. Certificado autofirmado + *pinning* del hash SPKI en el cliente (TOFU o huella indicada por el usuario) |
| Autenticación del cliente | **No** en v0 (pendiente Fase 2: TLS mutuo o emparejamiento) |

### Huella de identidad

`fingerprint = SHA-256( SubjectPublicKeyInfo DER del certificado hoja )`,
representada en hexadecimal en minúsculas, agrupada opcionalmente en bloques
de 4 caracteres para mostrarla al usuario. Se ancla la clave pública, no el
certificado, para que renovar el certificado con la misma clave no rompa el
anclaje.

## 2. Enmarcado (framing)

Cada mensaje de control es una trama:

```
+----------------------+-------------------------------+
| longitud (uint32 BE) | carga JSON UTF-8 (longitud B) |
+----------------------+-------------------------------+
```

- `longitud` > 0 y ≤ `65536` (64 KiB). Una longitud fuera de rango es un error
  de protocolo: el receptor cierra la conexión sin leer la carga.
- La carga es un objeto JSON. Campos desconocidos se ignoran (compatibilidad
  hacia delante).
- Los archivos **no** viajarán por este canal (Fase 4 usará un flujo separado).

## 3. Mensajes

Campos comunes:

| Campo | Tipo | Obligatorio | Descripción |
|---|---|---|---|
| `v` | entero | sí | Versión del protocolo. v0 → `0` |
| `type` | cadena | sí | Tipo de mensaje |
| `id` | entero ≥ 1 | sí | Identificador creciente por emisor y conexión |
| `re` | entero | no | `id` del mensaje al que responde |

Tipos:

| `type` | Dirección | Campos extra | Respuesta |
|---|---|---|---|
| `hello` | C→S | `name` (≤64), `platform`, `protoMin`, `protoMax` | `hello_ack` o `error` |
| `hello_ack` | S→C | `name`, `platform`, `proto`, `heartbeatSec`, `idleTimeoutSec` | — |
| `ping` | ambos | `ts` (ms epoch del emisor) | `pong` |
| `pong` | ambos | `ts` (copiado del ping) | — |
| `echo` | C→S | `text` (≤4096) | `echo_reply` |
| `echo_reply` | S→C | `text` | — |
| `bye` | ambos | `reason` (opcional) | ninguna; se cierra el socket |
| `error` | ambos | `code`, `message` | — |

Códigos de error v0: `bad_frame`, `bad_message`, `unsupported_version`,
`not_ready` (mensaje antes de `hello`), `busy` (límite de conexiones),
`internal`.

Ejemplos en [`protocol/examples/`](../../protocol/examples/) y esquema en
[`protocol/schema/message-v0.schema.json`](../../protocol/schema/message-v0.schema.json).

## 4. Secuencia

```
PC (cliente)                              Android (servidor)
  | TCP connect  ─────────────────────────▶ |
  | TLS 1.3 handshake  ◀───────────────────▶ |  (cliente comprueba pin SPKI)
  | hello{protoMin:0,protoMax:0} ──────────▶ |
  | ◀───────────── hello_ack{proto:0,heartbeatSec:30,idleTimeoutSec:90}
  | ping / echo ... ◀────────────────────▶   |
  | bye ───────────────────────────────────▶ |  (cierre ordenado)
```

## 5. Temporizadores y límites (servidor)

| Parámetro | Valor por defecto |
|---|---|
| Tiempo máximo hasta completar TLS + `hello` | 10 s |
| `heartbeatSec` sugerido al cliente | 30 s |
| `idleTimeoutSec` (sin tramas recibidas → cierre) | 90 s |
| Conexiones simultáneas | 4 |
| Tamaño máximo de trama | 64 KiB |

El cliente envía `ping` cada `heartbeatSec` cuando no hay otro tráfico. El
heartbeat será configurable por perfil energético en la Fase 3.

## 6. Descubrimiento (Fase 1)

Se prueban **tres** mecanismos independientes; ninguno se considera fiable por
sí solo hasta que existan mediciones en dispositivos reales:

1. **mDNS/DNS-SD**: servicio `_mobilebridge._tcp.local.`, registrado en Android
   con `NsdManager`. TXT: `v=0`, `fp=<16 primeros hex de la huella>`.
2. **Sonda UDP por difusión**: el cliente envía la cadena ASCII
   `MBDISCOVER0` al puerto UDP `47101` (difusión limitada y dirigida a la
   subred). El servidor responde por unicast con JSON
   `{"svc":"mobilebridge","v":0,"port":47100,"fp":"<16 hex>","name":"..."}`.
3. **Sonda a la puerta de enlace**: el cliente intenta TCP+TLS a
   `<gateway>:47100` en cada interfaz activa. Hipótesis a validar: en el
   escenario hotspot la puerta de enlace suele ser el propio móvil, pero
   **no se asume**; el resultado se registra como dato de compatibilidad.

La huella parcial anunciada en descubrimiento solo sirve para seleccionar
candidatos; la verificación real es el pin SPKI completo durante TLS.
