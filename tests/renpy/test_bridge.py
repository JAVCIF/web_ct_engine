"""Pruebas del puente de Ren'Py contra el juego simulado (fake_renpy_game.py).
Uso: python tests/renpy/test_bridge.py [puerto]"""
import hashlib
import hmac
import json
import os
import socket
import subprocess
import sys
import threading
import time

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 9394
KEY = "ab" * 32
HERE = os.path.dirname(os.path.abspath(__file__))
fails = 0


def check(ok, what):
    global fails
    print(("  OK  " if ok else "  FALLA ") + what)
    if not ok:
        fails += 1


class Conn:
    def __init__(self, auth=True):
        self.s = socket.create_connection(("127.0.0.1", PORT))
        self.s.settimeout(5)
        self.f = self.s.makefile("rb")
        self.n = 0
        if auth:
            nonce = self.call("hello")["r"]["nonce"]
            self.call("auth", mac(nonce, PORT))

    def call(self, m, *a, **kw):
        self.n += 1
        req = {"id": self.n, "m": m, "a": list(a)}
        req.update(kw)
        self.s.sendall((json.dumps(req) + "\n").encode())
        try:
            return json.loads(self.f.readline())
        except (socket.timeout, ValueError):
            return None


def mac(nonce, port):
    return hmac.new(KEY.encode(), ("%s:%d" % (nonce, port)).encode(), hashlib.sha256).hexdigest()


def run_job(c, begin):
    c.call(*begin)
    while True:
        r = c.call("scanStep", 25)["r"]
        if r["done"]:
            return r


game = subprocess.Popen([sys.executable, os.path.join(HERE, "fake_renpy_game.py"), str(PORT), KEY],
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    for _ in range(40):
        try:
            socket.create_connection(("127.0.0.1", PORT), timeout=0.5).close()
            break
        except OSError:
            time.sleep(0.25)

    print("Autenticación")
    raw = Conn(auth=False)
    h = raw.call("hello")["r"]
    check("nonce" in h and "title" not in h and "dir" not in h, "saludo sin autenticar: solo el reto")
    mute = Conn(auth=False)   # aparte: tras un tiempo agotado el socket de Python ya no se puede leer
    mute.s.settimeout(1.5)
    check(mute.call("eval", "1+1") is None, "sin autenticar, eval no recibe respuesta")
    check(raw.call("auth", mac(h["nonce"], PORT + 1))["ok"] is False, "respuesta para otro puerto: rechazada")
    check(raw.call("auth", mac(h["nonce"], PORT))["ok"] is True, "respuesta correcta: autorizada")
    check("title" in raw.call("hello")["r"], "autenticado, el saludo trae título y carpeta")

    c = Conn()
    print("Valores")
    c.call("eval", "oro = 616\ninv = {17: 42, 'wood': 42}\ntasa = 1.5\nbandera = True\nlargo = 'y'*100 + 'FINAL'")
    check(c.call("write", ["store", "tasa"], "2,25")["r"] and c.call("eval", "tasa")["r"] == "2.25", "coma decimal al editar")
    check(c.call("write", ["store", "oro"], "abc")["r"] is False, "texto inválido: la escritura falla")
    check(c.call("write", ["store", "bandera"], "quizas")["r"] is False, "sí/no inválido: falla")
    check(c.call("lock", ["store", "no_existe", "x"], "1")["r"] is False, "congelar una ruta inexistente: falla")
    raw_v = c.call("readRaw", ["store", "largo"])["r"]["value"]
    check(len(raw_v) == 105 and raw_v.endswith("FINAL"), "readRaw devuelve el texto completo")

    print("Escáner por partes")
    r = run_job(c, ("scanBegin", "first", {"type": "number", "mode": "exact", "value": 42}))
    paths = [x["pathText"] for x in c.call("results", 0, 10)["r"]["rows"]]
    check("store.inv[17]" in paths and "store.inv.wood" in paths, "encuentra claves numéricas de diccionarios: %s" % paths)
    run_job(c, ("scanBegin", "first", {"type": "number", "mode": "exact", "value": 616}))
    c.call("eval", "oro = 700")
    run_job(c, ("scanBegin", "next", {"type": "number", "mode": "increased"}))
    row = [x for x in c.call("results", 0, 10)["r"]["rows"] if x["pathText"] == "store.oro"]
    check(row and row[0]["previous"] == 616 and row[0]["value"] == 700, "«Anterior» 616 → 700")

    print("Foto A/B por partes")
    run_job(c, ("snapBegin", "A"))
    c.call("eval", "oro = 900")
    run_job(c, ("snapBegin", "B"))
    d = c.call("diff", 100)["r"]
    check(any(x["pathText"] == "store.oro" for x in d["rows"]), "comparar: store.oro cambió")

    print("Órdenes vencidas")
    busy = threading.Thread(target=lambda: Conn().call("eval", "import time\ntime.sleep(3)", timeout=10))
    busy.start()
    time.sleep(0.4)
    r = c.call("eval", "oro += 200", timeout=1)
    check(r and r.get("e") == "busy", "con el juego ocupado responde busy")
    busy.join()
    time.sleep(0.5)
    check(c.call("eval", "oro")["r"] == "900", "y la orden vencida no se ejecuta después")
finally:
    game.kill()

print("TODO OK" if fails == 0 else "%d FALLAS" % fails)
sys.exit(fails)
