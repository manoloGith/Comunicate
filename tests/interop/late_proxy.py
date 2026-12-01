#!/usr/bin/env python3
"""Proxy TCP que empieza a escuchar tras un retraso: simula que el Wi-Fi vuelve a estar disponible."""
import socket, sys, threading, time

listen_port, target_port, delay = int(sys.argv[1]), int(sys.argv[2]), float(sys.argv[3])
time.sleep(delay)
srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
srv.bind(("127.0.0.1", listen_port)); srv.listen(8)
print("PROXY_UP", flush=True)

def pipe(a, b):
    try:
        while (d := a.recv(65536)):
            b.sendall(d)
    except OSError:
        pass
    finally:
        for s in (a, b):
            try: s.shutdown(socket.SHUT_RDWR)
            except OSError: pass

while True:
    c, _ = srv.accept()
    t = socket.create_connection(("127.0.0.1", target_port))
    threading.Thread(target=pipe, args=(c, t), daemon=True).start()
    threading.Thread(target=pipe, args=(t, c), daemon=True).start()
