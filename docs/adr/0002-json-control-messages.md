# ADR-0002 — JSON con tramas de longitud para mensajes de control (v0)

- Estado: aceptada provisionalmente (revisar en Fase 2)
- Fecha: 2026-11-28

## Contexto
CONTEXT.md pide elegir entre JSON y CBOR evaluando simplicidad, tamaño y evolución.

## Decisión
v0 usa **JSON UTF-8** precedido de una longitud uint32 big-endian, máximo 64 KiB.

## Motivos
- Depuración directa en registros y pruebas; ambos lados tienen serializadores
  maduros (kotlinx-serialization, System.Text.Json) sin dependencias adicionales en .NET.
- Los mensajes de control son pequeños (< 200 B); la ventaja de tamaño de CBOR es
  irrelevante frente al coste de TLS y TCP.
- Los archivos irán por un flujo separado (Fase 4), así que el formato de control no
  necesita binarios.
- Campos desconocidos ignorados → evolución compatible hacia delante.

## Revisión
En Fase 2 se reconsiderará CBOR si se necesitan binarios en control (p. ej. desafíos de
emparejamiento) o si se mide un coste apreciable de CPU/energía en el análisis JSON.
