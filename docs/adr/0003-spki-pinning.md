# ADR-0003 — Identidad del servidor: clave en AndroidKeyStore + pinning SPKI

- Estado: aceptada para Fase 1; la Fase 2 la ampliará con emparejamiento mutuo
- Fecha: 2026-11-28

## Decisión
- Cada instalación genera un par EC P-256 en AndroidKeyStore con certificado autofirmado.
- La identidad es `SHA-256(SubjectPublicKeyInfo)`. El cliente la ancla:
  - TOFU con confirmación visual (`probe connect --tofu`), comparando con la pantalla del móvil, o
  - huella proporcionada explícitamente (`--fp`).
- No se usan CA ni nombres de host para la confianza.

## Motivos
- No se inventa criptografía: TLS 1.3 estándar + anclaje de clave pública, práctica habitual.
- Anclar la clave (no el certificado) permite renovar el certificado sin re-emparejar.

## Riesgos aceptados en F1
- El servidor no autentica al cliente (pendiente F2).
- TOFU es vulnerable si el primer contacto ocurre con un atacante en la red y el usuario
  no compara la huella.
