# ADR-0006 — Perfiles energéticos y descubrimiento por eventos

- Estado: aceptada (beta, pendiente de mediciones)
- Fecha: 2026-11-29

## Decisión
- Perfiles **Inmediato** (heartbeat 30 s, inactividad 90 s, anuncio UDP continuo) y **Ahorro**
  (120 s / 360 s; anuncio UDP solo 3 min tras iniciar, reactivar hotspot o pulsar «Hacer visible»).
- DNS-SD se registra siempre (lo gestiona el sistema).
- El PC reintenta con backoff exponencial con jitter (1 s → 60 s) y, tras 8 fallos, espera a un
  evento de red (`NetworkChange`) o 5 min. Un fallo de identidad pausa los reintentos.
- Sin WakeLock ni sondeo en Android.

## Pendiente
- Medir E0–E3 por perfil (deuda de la Fase 1). Los valores de los perfiles podrán ajustarse.
