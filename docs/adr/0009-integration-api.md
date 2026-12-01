# ADR-0009 — API de integración Android (DexDesktop) por ContentProvider con permiso

- Estado: aceptada (beta)
- Fecha: 2026-11-29

## Decisión
- `content://dev.mobilebridge.integration/{devices,status}` (consulta) y `call("share_text")`,
  protegidos por el permiso `dev.mobilebridge.permission.INTEGRATION` (`dangerous`).
- Compartir archivos desde otras apps usa el `ACTION_SEND` estándar (actividad «Enviar al PC»).
- Mobile Bridge no depende de ninguna app integradora.

Ver docs/integration/android-api.md.
