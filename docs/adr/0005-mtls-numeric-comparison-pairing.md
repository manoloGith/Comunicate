# ADR-0005 — TLS mutuo y emparejamiento por comparación numérica con compromiso

- Estado: aceptada (v1)
- Fecha: 2026-11-29

## Decisión
- Ambos extremos tienen identidad propia (certificado autofirmado) y se autentican con TLS 1.3 mutuo.
- El emparejamiento compara un código de 6 dígitos derivado de ambas huellas y de nonces con
  compromiso previo (patrón de Bluetooth SSP «numeric comparison» / ZRTP). Primitivas: SHA-256 y TLS.
- Tras emparejar, cada lado ancla la huella del otro (registro local).

## Alternativas descartadas
- TOFU de la Fase 1: no autenticaba al cliente y dependía de comparar 64 hex.
- Exportador de claves TLS (RFC 5705) como vinculación de canal: .NET `SslStream` no lo expone.
- PAKE (SPAKE2/OPAQUE): sin implementación mantenida común en Kotlin y .NET sin dependencias extra.

## Consecuencias
- No se inventan primitivas; el protocolo de compromiso es corto y está cubierto por pruebas
  cruzadas Kotlin/.NET (mismo vector).
- Requiere que el usuario compare el código.
