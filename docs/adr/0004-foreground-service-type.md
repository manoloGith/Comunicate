# ADR-0004 — Servicio en primer plano de tipo `connectedDevice`, sin WakeLock

- Estado: aceptada provisionalmente (validar en dispositivos y con la política de Google Play)
- Fecha: 2026-11-28

## Decisión
- `BridgeService` se ejecuta como FGS con `foregroundServiceType="connectedDevice"`.
- No se adquiere WakeLock. MulticastLock solo opcional para medir su efecto.
- `START_STICKY` para que el sistema lo reinicie si mata el proceso (se registra).

## Motivos
- `dataSync` está limitado a 6 h por 24 h en Android 15 y no describe una sesión persistente.
- `connectedDevice` corresponde a «interacción con dispositivos externos»; requiere
  `CHANGE_WIFI_MULTICAST_STATE` (permiso normal) como permiso de conectividad.
- Evitar WakeLock es un requisito energético explícito (no mantener CPU despierta).

## Pendiente
- Confirmar que la política de Play acepta este uso, o si haría falta `specialUse`.
- Medir si, sin WakeLock, el servicio atiende conexiones con pantalla apagada y en Doze.
