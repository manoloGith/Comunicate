#!/usr/bin/env bash
# Interoperabilidad v1: servidor Kotlin (mismo núcleo que Android) ↔ cliente .NET.
# Cubre emparejamiento, TLS mutuo, permisos, archivos (con carpetas), portapapeles y complementos.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
WORK="$(mktemp -d)"
PORT="${PORT:-47190}"; UDP="${UDP:-47191}"; BTC="${BTC:-47192}"; BTD="${BTD:-47193}"
trap 'kill ${SRV_PID:-0} 2>/dev/null || true; rm -rf "$WORK"' EXIT

(cd "$ROOT/android" && ./gradlew -q :test-server:installDist)
dotnet build -v q -c Release "$ROOT/desktop/windows/MobileBridge.Probe" >/dev/null
PROBE=(dotnet "$ROOT/desktop/windows/MobileBridge.Probe/bin/Release/net8.0/mobile-bridge-probe.dll" )
SERVER="$ROOT/tools/test-server/build/install/test-server/bin/test-server"

mkdir -p "$WORK/srcdir/sub" "$WORK/pc" "$WORK/pcin"
head -c 3000000 /dev/urandom > "$WORK/big.bin"
echo "hola" > "$WORK/srcdir/a.txt"; head -c 70000 /dev/urandom > "$WORK/srcdir/sub/b.bin"; : > "$WORK/srcdir/empty.txt"
head -c 200000 /dev/urandom > "$WORK/fromphone.bin"

start_server() {
  local before; before=$(grep -c LISTENING "$WORK/server.log" 2>/dev/null || true); before=${before:-0}
  "$SERVER" --port "$PORT" --udp-port "$UDP" --identity "$WORK/id.p12" --registry "$WORK/registry.json" \
    --incoming "$WORK/srvin" --pairing accept --grant-all --notify-on-connect --call-on-connect --offer-on-connect "$WORK/fromphone.bin" --bt-ports "$BTC,$BTD" "$@" >>"$WORK/server.log" 2>&1 &
  SRV_PID=$!
  for _ in $(seq 250); do [ "$(grep -c LISTENING "$WORK/server.log" 2>/dev/null || echo 0)" -gt "$before" ] && break; sleep 0.2; done
}
start_server
P=("${PROBE[@]}"); C=(--data "$WORK/pc" --incoming "$WORK/pcin" --host 127.0.0.1 --port "$PORT")
pass=0; fail=0
ok()   { echo "PASS $1"; pass=$((pass+1)); }
ko()   { echo "FAIL $1"; [ -f "$WORK/$1.out" ] && tail -20 "$WORK/$1.out"; fail=$((fail+1)); }
check() { local n="$1"; shift; if "$@" >"$WORK/$n.out" 2>&1; then ok "$n"; else ko "$n"; fi; }
has() { local n="$1" f="$2" pat="$3"; if grep -q -- "$pat" "$f"; then ok "$n"; else echo "  (no '$pat' en $(basename "$f"))"; ko "$n"; fi; }

check pair "${P[@]}" pair "${C[@]}" --yes
CODE_PC="$(grep -o 'emparejamiento: [0-9]* [0-9]*' "$WORK/pair.out" | awk '{print $2$3}')"
CODE_SRV="$(awk '/PAIRING_CODE/{print $2}' "$WORK/server.log" | tail -1)"
[ -n "$CODE_PC" ] && [ "$CODE_PC" = "$CODE_SRV" ] && ok same_code_both_sides || ko same_code_both_sides
check connect_echo   "${P[@]}" connect "${C[@]}"
has   mutual_tls     "$WORK/connect_echo.out" "tls=Tls13"
check ping           "${P[@]}" ping "${C[@]}" --count 5 --interval 0.1
check reconnect      "${P[@]}" reconnect "${C[@]}" --cycles 15 --pause 0.05
check send_files     "${P[@]}" send "${C[@]}" --files "$WORK/big.bin;$WORK/srcdir"
for f in big.bin srcdir/a.txt srcdir/sub/b.bin srcdir/empty.txt; do
  if cmp -s "$WORK/$f" "$WORK/srvin/$f"; then ok "file_integrity:$f"; else ko "file_integrity:$f"; fi
done
check clip  "${P[@]}" clip  "${C[@]}" --text "copiado en el PC"
check share "${P[@]}" share "${C[@]}" --text "https://example.org/x"
check ring  "${P[@]}" ring  "${C[@]}"
check media "${P[@]}" media "${C[@]}" --key play_pause
sleep 0.5
has clipboard_to_phone "$WORK/server.log" "CLIPBOARD copiado en el PC"
has share_to_phone     "$WORK/server.log" "SHARE https://example.org/x"
has ring_phone         "$WORK/server.log" "RING true"
has media_to_phone     "$WORK/server.log" "MEDIA play_pause"

# Permisos sensibles: desactivados por defecto en el PC → el móvil recibe 'forbidden'.
check run_default "${P[@]}" run "${C[@]}" --duration 4
has notification_from_phone "$WORK/run_default.out" "notification app=com.example.chat"
has battery_from_phone      "$WORK/run_default.out" "battery=77"
has clipboard_from_phone    "$WORK/run_default.out" "clipboard_received"
has file_from_phone         "$WORK/run_default.out" "dir=Incoming state=Done"
if cmp -s "$WORK/fromphone.bin" "$WORK/pcin/fromphone.bin"; then ok file_from_phone_integrity; else ko file_from_phone_integrity; fi

# Bluetooth (simulado con TCP en claro → mismo camino que RFCOMM en el móvil): el Wi-Fi no responde (puerto cerrado)
# y el PC pasa solo a Bluetooth, con el mismo TLS 1.3 mutuo y pin de huella.
BT=(--data "$WORK/pc" --incoming "$WORK/pcin_bt" --host 127.0.0.1 --port 9 --fake-bt "127.0.0.1:$BTC:$BTD")
check bt_run   "${P[@]}" run "${BT[@]}" --duration 5 --connect-timeout 40
has   bt_connected          "$WORK/bt_run.out" 'detail="por Bluetooth'
has   bt_notification      "$WORK/bt_run.out" "notification app=com.example.chat"
if cmp -s "$WORK/fromphone.bin" "$WORK/pcin_bt/fromphone.bin"; then ok bt_file_from_phone; else ko bt_file_from_phone; fi
check bt_send  "${P[@]}" send "${BT[@]}" --files "$WORK/big.bin" --connect-timeout 40
if cmp -s "$WORK/big.bin" "$WORK/srvin/big (1).bin" || cmp -s "$WORK/big.bin" "$WORK/srvin/big.bin"; then ok bt_file_to_phone; else ko bt_file_to_phone; fi
has   bt_server_transport   "$WORK/server.log" "transport=bluetooth"
# Primer emparejamiento solo por Bluetooth (PC nuevo, sin Wi-Fi) y uso posterior.
check bt_pair "${P[@]}" pair --data "$WORK/pcbt" --fake-bt "127.0.0.1:$BTC:$BTD" --yes
check bt_pair_run "${P[@]}" run --data "$WORK/pcbt" --incoming "$WORK/pcin_bt3" --port 9 --fake-bt "127.0.0.1:$BTC:$BTD" --duration 4 --connect-timeout 40
has   bt_pair_connected     "$WORK/bt_pair_run.out" 'detail="por Bluetooth'

# El Wi-Fi vuelve (proxy que empieza a escuchar a los 8 s): la sesión pasa sola de Bluetooth a Wi-Fi.
LATE=$((PORT+4))
python3 "$ROOT/tests/interop/late_proxy.py" "$LATE" "$PORT" 8 >/dev/null 2>&1 & PROXY_PID=$!
check bt_upgrade "${P[@]}" run --data "$WORK/pc" --incoming "$WORK/pcin_bt2" --host 127.0.0.1 --port "$LATE" --fake-bt "127.0.0.1:$BTC:$BTD" --duration 50 --connect-timeout 40
kill $PROXY_PID 2>/dev/null || true
has   bt_then_wifi          "$WORK/bt_upgrade.out" 'detail="por Bluetooth'
has   upgraded_to_wifi      "$WORK/bt_upgrade.out" "transport_upgrade wifi"
has   wifi_after_upgrade    "$WORK/bt_upgrade.out" 'state=Connected detail="TLS 1.3'
if grep -q "first_instance_paused\|Otra instancia" "$WORK/bt_upgrade.out"; then ko no_pause_on_upgrade; else ok no_pause_on_upgrade; fi
has call_from_phone         "$WORK/run_default.out" "call_incoming app=com.whatsapp"
has call_answered_on_phone  "$WORK/run_default.out" "call_ended key=call1 reason=answered"
has read_on_phone           "$WORK/run_default.out" "notification_removed key=tg1 read_on_phone=True"
has app_icon_from_phone     "$WORK/run_default.out" "app_icon app=com.whatsapp"
has image_from_phone        "$WORK/run_default.out" "notif_image app=com.whatsapp"
has phone_media_with_art    "$WORK/run_default.out" "media_state active=True playing=True art_bytes="
check phone_media_command "${P[@]}" phonemedia "${C[@]}" --action next
has phone_got_media_command "$WORK/server.log" "MEDIA_COMMAND next"
check silence_call "${P[@]}" silence "${C[@]}" --key call1
has phone_silenced          "$WORK/server.log" "CALL_SILENCE call1"
has silence_confirmed       "$WORK/silence_call.out" "call_silenced mode=vibrate"
check reject_call "${P[@]}" reject "${C[@]}" --key call1 --action 0
has phone_rejected          "$WORK/server.log" "CALL_REJECT call1 0"
if grep -q "input move" "$WORK/run_default.out"; then ko input_blocked_by_default; else ok input_blocked_by_default; fi

# El usuario del PC concede input/commands/browse.
cat > "$WORK/pc/commands.json" <<J
[{"id":"echo","name":"Eco","exec":"/bin/echo","args":["hola"],"confirm":true}]
J
mkdir -p "$WORK/shared/docs"; echo x > "$WORK/shared/docs/leeme.txt"
cat > "$WORK/pc/shared-folders.json" <<J
[{"id":"docs","name":"Documentos","path":"$WORK/shared/docs"}]
J
check grants "${P[@]}" grants "${C[@]}" --set "echo,files,clipboard,share,notifications,battery,media,ring,input,commands,browse"
check run_granted "${P[@]}" run "${C[@]}" --duration 4 --yes
has input_when_granted  "$WORK/run_granted.out" "input move 5 -5"
has command_confirmed   "$WORK/run_granted.out" "command_confirm id=echo"
has command_result      "$WORK/server.log" 'COMMAND_RESULT {"id":"echo","ok":true,"exitCode":0}'
has browse_roots        "$WORK/server.log" 'FS_ROOTS {"roots":\[{"id":"docs","name":"Documentos"}\]}'
has browse_list         "$WORK/server.log" '"name":"leeme.txt"'

# Dos instancias del PC con la misma identidad: la nueva sustituye a la vieja y la vieja no compite (sin bucle).
"${P[@]}" run "${C[@]}" --duration 9 > "$WORK/inst1.out" 2>&1 &
I1=$!
for _ in $(seq 100); do grep -q session_ready "$WORK/inst1.out" 2>/dev/null && break; sleep 0.1; done
check second_instance_connects "${P[@]}" connect "${C[@]}"
wait $I1 || true
has first_instance_paused "$WORK/inst1.out" "Otra instancia de Comunicate"
if [ "$(grep -c 'session_ready' "$WORK/inst1.out")" -le 1 ]; then ok no_reconnect_fight; else ko no_reconnect_fight; fi
has server_superseded "$WORK/server.log" "session_superseded"

# Otra identidad de PC (no emparejada) no obtiene acceso.
"${P[@]}" connect --data "$WORK/other" --host 127.0.0.1 --port "$PORT" --device "$(awk '/^FINGERPRINT/{print $2}' "$WORK/server.log" | head -1 | cut -c1-8)" >"$WORK/other.out" 2>&1 || true
"${P[@]}" devices --data "$WORK/other" > "$WORK/other_devices.out"
if [ ! -s "$WORK/other_devices.out" ]; then ok other_pc_has_no_pairing; else ko other_pc_has_no_pairing; fi

# Reinicio del servidor con la misma identidad: el emparejamiento persiste.
kill "$SRV_PID"; wait "$SRV_PID" 2>/dev/null || true
start_server
check reconnect_after_restart "${P[@]}" connect "${C[@]}"

# Desemparejar desde el PC: el móvil lo olvida.
check unpair "${P[@]}" unpair "${C[@]}"
check bt_unpair "${P[@]}" unpair --data "$WORK/pcbt" --port 9 --fake-bt "127.0.0.1:$BTC:$BTD"
sleep 0.5
if grep -q '"fingerprint"' "$WORK/registry.json"; then ko phone_forgot_pc; else ok phone_forgot_pc; fi

cp "$WORK"/unpair.out "$WORK"/server.log /tmp/claude-0/-home-user-Comunicate/77668bcd-ee23-5682-b0f1-335ec0b86f8c/scratchpad/ 2>/dev/null || true
[ "$fail" -gt 0 ] && [ -n "${KEEP_ON_FAIL:-}" ] && cp -r "$WORK" "$KEEP_ON_FAIL" || true
echo; echo "RESULT pass=$pass fail=$fail"
[ "$fail" -eq 0 ]
