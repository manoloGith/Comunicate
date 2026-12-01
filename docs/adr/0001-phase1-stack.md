# ADR-0001 — Pila tecnológica de la Fase 1

- Estado: aceptada (Fase 1)
- Fecha: 2026-11-28

## Contexto
CONTEXT.md propone Kotlin (Android), C#/.NET (escritorio) y Rust solo si se justifica.
La Fase 1 solo debe validar conectividad, TLS, reconexión y consumo.

## Decisión
- Android: Kotlin, APIs de plataforma, sin AndroidX, `minSdk 29` (TLS 1.3 de plataforma).
- La lógica de protocolo y servidor vive en un módulo **Kotlin/JVM puro** (`android/core`) que
  usa la app Android y un servidor de pruebas de PC (`tools/test-server`).
- Escritorio: .NET 8 + C#, solo BCL en ejecución. Cliente de consola (sin Avalonia todavía).
- Sin Rust.

## Consecuencias
- El protocolo se prueba en JVM sin emulador y con interoperabilidad real contra .NET.
- El cliente .NET corre también en Linux, útil para pruebas, aunque el objetivo es Windows.
- Android < 10 queda fuera de la Fase 1.
