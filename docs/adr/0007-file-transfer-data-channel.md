# ADR-0007 — Transferencias por canal de datos TLS separado, iniciado por el PC

- Estado: aceptada (v1)
- Fecha: 2026-11-29

## Decisión
- Oferta/aceptación/confirmación por el canal de control; bytes por una conexión mTLS nueva
  (`role:"data"`) que **siempre abre el PC** («push» para enviar, «pull» para recibir).
- Integridad: SHA-256 por archivo calculado antes de ofrecer. Reanudación: el receptor declara
  los bytes de cada parcial en `file_accept`.

## Motivos
- El control no se bloquea durante transferencias grandes.
- Que siempre conecte el PC evita depender de conexiones entrantes al PC (cortafuegos de Windows)
  y reutiliza la misma autenticación.

## Coste
- Calcular el hash obliga a leer los archivos antes de enviarlos (latencia inicial en archivos grandes).
