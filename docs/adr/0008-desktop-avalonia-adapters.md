# ADR-0008 — Escritorio con Avalonia y adaptadores por sistema operativo

- Estado: aceptada (beta)
- Fecha: 2026-11-29

## Decisión
- Una app Avalonia 11 (net8.0) para Windows y Linux, interfaz construida por código.
- Funciones nativas detrás de interfaces: `IInputAdapter` (Windows: `SendInput`; Linux: `xdotool`
  en X11), almacén de identidad (Windows: CurrentUser\My; Linux: archivo 0600).
- Portapapeles del PC: sondeo cada 1,5 s solo con sincronización automática activada y un móvil
  conectado (Avalonia no ofrece evento de cambio).
- Se mantiene `mobile-bridge-probe` como herramienta de diagnóstico.

## Limitaciones
- Windows 10 sin TLS 1.3 en SChannel → no compatible (ver informe F1).
- Wayland: control remoto no disponible con xdotool.
- macOS: no evaluado (Fase 7).
