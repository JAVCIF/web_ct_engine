# -*- coding: utf-8 -*-
# Web CT Engine — puente para Ren'Py (7.x / Python 2.7 y 8.x / Python 3).
# Lo instala Web CT Engine en game/ junto con zz_webct_bridge.rpy y se borra con
# "Restaurar original". Abre un canal local (127.0.0.1) con la misma API que el
# agente de JavaScript: escáner, congelado, variables, monitor, comparar y consola.
from __future__ import print_function

import binascii
import hashlib
import hmac
import json
import os
import re
import socket
import sys
import threading
import time
import traceback
import types

try:
    import Queue as queue  # Python 2
except ImportError:  # Python 3
    import queue

try:
    STRING_TYPES = (str, unicode)  # noqa: F821
    INT_TYPES = (int, long)  # noqa: F821
except NameError:
    STRING_TYPES = (str,)
    INT_TYPES = (int,)

import renpy

VERSION = "1.5.0"   # misma versión que Web CT
MAX_DEPTH = 6
MAX_LEAVES = 1500000
EPS = 1e-6

# Nombres del store que no son datos del juego
SKIP_NAMES = set("""renpy config store persistent ui im layout build theme style gui achievement iap updater
director preferences main_menu save_name suppress_overlay mouse_visible default_mouse menu nvl_menu
narrator adv nvl centered extend name_only predict_menu""".split())

_requests = queue.Queue()
S = {
    "locks": {}, "scan": None, "log": [], "seq": 0, "watch": False, "snaps": {},
    "lang": "es", "poll": None, "extra": {}, "tick": 0, "port": 0, "key": None,
    "instance": "%x%x" % (int(time.time() * 1000), id(object())),   # identifica este proceso del juego
    "job": None,
}


def L(es, en):
    return es if S["lang"] == "es" else en


# ---------------------------------------------------------------- rutas

def pkey(path):
    return json.dumps(path, ensure_ascii=False)


def root_obj(name):
    if name == "store":
        return renpy.store
    if name == "persistent":
        return renpy.store.persistent
    raise KeyError(name)


def step(cur, key):
    if isinstance(cur, dict):
        return cur[key]
    if isinstance(cur, (list, tuple)):
        return cur[int(key)]
    return getattr(cur, key)


def resolve(path):
    cur = root_obj(path[0])
    for k in path[1:]:
        cur = step(cur, k)
    return cur


def assign(path, value):
    parent = resolve(path[:-1])
    k = path[-1]
    if isinstance(parent, dict):
        parent[k] = value
    elif isinstance(parent, list):
        parent[int(k)] = value
    else:
        setattr(parent, k, value)


def fmt_path(path):
    out = path[0]
    for k in path[1:]:
        out += "[%s]" % k if isinstance(k, INT_TYPES) else "." + k
    return out


def label(path):
    tail = fmt_path(path)
    if path[0] == "store":
        return tail[len("store."):] if tail.startswith("store.") else tail
    return tail


def short(v):
    if isinstance(v, STRING_TYPES) and len(v) > 80:
        return v[:79] + u"…"
    return v


def is_leaf(v):
    return v is None or isinstance(v, (bool, float) + INT_TYPES + STRING_TYPES)


def is_user_object(v):
    """Objetos de datos del juego (clases definidas en los .rpy), no de Ren'Py."""
    if isinstance(v, (dict, list, tuple)):
        return True
    if isinstance(v, (types.ModuleType, types.FunctionType, types.BuiltinFunctionType, type, types.MethodType)):
        return False
    mod = getattr(type(v), "__module__", "") or ""
    return mod == "store" or mod.startswith("store.")


def children(obj):
    if isinstance(obj, dict):
        for k, v in list(obj.items()):
            if isinstance(k, STRING_TYPES) and not k.startswith("_"):
                yield k, v
            elif isinstance(k, INT_TYPES) and not isinstance(k, bool) and k >= 0:
                yield k, v   # {17: 42}: la ruta lleva el entero (distinto de "17" en Python)
    elif isinstance(obj, (list, tuple)):
        for i, v in enumerate(obj):
            yield i, v
    else:
        d = getattr(obj, "__dict__", None)
        if d:
            for k, v in list(d.items()):
                if isinstance(k, STRING_TYPES) and not k.startswith("_"):
                    yield k, v


def store_roots():
    out = []
    for name, v in list(vars(renpy.store).items()):
        if name.startswith("_") or name in SKIP_NAMES:
            continue
        if is_leaf(v) or is_user_object(v):
            out.append(["store", name])
    try:
        if renpy.store.persistent is not None:
            out.append(["persistent"])
    except Exception:
        pass
    return out


def walk_gen(roots, on_leaf, state, max_depth=MAX_DEPTH, limit=MAX_LEAVES):
    """Recorrido reanudable: cede el control cada ~64 objetos (escaneo por partes).
    state: {"count": n, "truncated": bool}."""
    seen = set()
    stack = []
    for r in roots:
        try:
            v = resolve(r)
        except Exception:
            continue
        if is_leaf(v):
            if v is not None:
                on_leaf(r, v)
                state["count"] += 1
        elif is_user_object(v) or r == ["persistent"]:
            stack.append((v, r, 0))
    n = 0
    while stack:
        n += 1
        if n % 64 == 0:
            yield None
        obj, path, depth = stack.pop()
        if id(obj) in seen:
            continue
        seen.add(id(obj))
        try:
            items = list(children(obj))
        except Exception:
            continue
        for k, v in items:
            p = path + [k]
            if v is None:
                continue
            if is_leaf(v):
                on_leaf(p, v)
                state["count"] += 1
                if state["count"] >= limit:
                    state["truncated"] = True
                    stack = []
                    break
            elif depth + 1 < max_depth and is_user_object(v):
                stack.append((v, p, depth + 1))


def walk(roots, on_leaf, max_depth=MAX_DEPTH, limit=MAX_LEAVES):
    state = {"count": 0, "truncated": False}
    for _ in walk_gen(roots, on_leaf, state, max_depth, limit):
        pass
    return state


# ---------------------------------------------------------------- escáner

def type_ok(t, v):
    if t == "number":
        return isinstance(v, (float,) + INT_TYPES) and not isinstance(v, bool)
    if t == "string":
        return isinstance(v, STRING_TYPES)
    if t == "bool":
        return isinstance(v, bool)
    return False


def eq(t, v, x, opt):
    if t == "number":
        if opt.get("rounded"):
            return round(v) == round(x) or int(v) == x
        return abs(v - x) <= EPS
    if t == "string":
        return v == x if opt.get("caseSensitive") else (u"%s" % v).lower() == (u"%s" % x).lower()
    return v == x


def match(mode, t, v, o, x, y, opt):
    if not type_ok(t, v):
        return False
    try:
        if mode == "unknown":
            return True
        if mode == "exact":
            return eq(t, v, x, opt)
        if mode == "notequal":
            return not eq(t, v, x, opt)
        if mode == "contains":
            return (u"%s" % x).lower() in (u"%s" % v).lower()
        if mode == "greater":
            return v > x
        if mode == "less":
            return v < x
        if mode == "between":
            return min(x, y) <= v <= max(x, y)
        if mode == "changed":
            return abs(v - o) > EPS if t == "number" else v != o
        if mode == "unchanged":
            return abs(v - o) <= EPS if t == "number" else v == o
        if mode == "increased":
            return v > o
        if mode == "decreased":
            return v < o
        if mode == "incby":
            return abs((v - o) - x) <= EPS
        if mode == "decby":
            return abs((o - v) - x) <= EPS
    except Exception:
        return False
    return False


def read_leaf(path):
    try:
        return resolve(path)
    except Exception:
        return None


def m_firstScan(a):
    t0 = time.time()
    items = []
    t, mode = a.get("type"), a.get("mode")

    def on_leaf(p, v):
        if match(mode, t, v, v, a.get("value"), a.get("value2"), a):
            items.append([p, v])

    res = walk(store_roots(), on_leaf)
    S["scan"] = {"type": t, "items": items}
    return {"count": len(items), "scanned": res["count"], "truncated": res["truncated"],
            "ms": int((time.time() - t0) * 1000)}


# ---- Escaneo por partes: scanBegin("first"|"next", args) y luego scanStep(ms) hasta done.
def m_scanBegin(kind, a):
    t0 = time.time()
    if kind == "next":
        if not S["scan"]:
            S["job"] = None
            return {"ok": False, "error": "noscan"}
        S["job"] = {"kind": "next", "a": a, "i": 0, "out": [], "t0": t0}
        return {"ok": True}
    items = []
    t, mode = a.get("type"), a.get("mode")

    def on_leaf(p, v):
        if match(mode, t, v, v, a.get("value"), a.get("value2"), a):
            items.append([p, v])

    state = {"count": 0, "truncated": False}
    S["job"] = {"kind": "first", "a": a, "items": items, "state": state, "t0": t0,
                "gen": walk_gen(store_roots(), on_leaf, state)}
    return {"ok": True}


def m_scanStep(ms=25):
    j = S.get("job")
    if not j:
        return {"done": True, "error": "nojob"}
    deadline = time.time() + max(5, min(ms or 25, 200)) / 1000.0
    a = j["a"]
    if j["kind"] == "snap":
        st = j["state"]
        for _ in j["gen"]:
            if time.time() > deadline:
                return {"done": False, "scanned": len(j["map"]), "found": len(j["map"])}
        S["snaps"][j["slot"]] = j["map"]
        S["job"] = None
        return {"done": True, "scanned": len(j["map"]), "found": len(j["map"]),
                "snap": {"count": len(j["map"]), "truncated": st["truncated"]}}
    if j["kind"] == "first":
        st = j["state"]
        for _ in j["gen"]:
            if time.time() > deadline:
                return {"done": False, "scanned": st["count"], "found": len(j["items"])}
        S["scan"] = {"type": a.get("type"), "items": j["items"]}
        S["job"] = None
        return {"done": True, "scanned": st["count"], "found": len(j["items"]),
                "result": {"count": len(j["items"]), "scanned": st["count"], "truncated": st["truncated"],
                           "ms": int((time.time() - j["t0"]) * 1000)}}
    sc = S["scan"]
    items = sc["items"]
    while j["i"] < len(items):
        if j["i"] % 256 == 0 and time.time() > deadline:
            return {"done": False, "scanned": j["i"], "total": len(items), "found": len(j["out"])}
        it = items[j["i"]]
        j["i"] += 1
        v = read_leaf(it[0])
        if match(a.get("mode"), sc["type"], v, it[1], a.get("value"), a.get("value2"), a):
            if len(it) > 2:
                it[2] = it[1]
            else:
                it.append(it[1])
            it[1] = v
            j["out"].append(it)
    sc["items"] = j["out"]
    S["job"] = None
    return {"done": True, "scanned": len(items), "total": len(items), "found": len(j["out"]),
            "result": {"count": len(j["out"]), "ms": int((time.time() - j["t0"]) * 1000)}}


def m_scanCancel():
    S["job"] = None
    return True


def m_snapBegin(slot):
    """Foto A/B por partes (se avanza con scanStep)."""
    m = {}

    def on_leaf(p, v):
        if isinstance(v, STRING_TYPES) and len(v) > 200:
            return
        m[pkey(p)] = (p, v)

    state = {"count": 0, "truncated": False}
    S["job"] = {"kind": "snap", "slot": "B" if slot == "B" else "A", "map": m, "state": state,
                "gen": walk_gen(store_roots(), on_leaf, state), "a": {}, "t0": time.time()}
    return {"ok": True}


def m_nextScan(a):
    sc = S["scan"]
    if not sc:
        return {"count": 0, "error": "noscan"}
    t0 = time.time()
    out = []
    for it in sc["items"]:
        v = read_leaf(it[0])
        if match(a.get("mode"), sc["type"], v, it[1], a.get("value"), a.get("value2"), a):
            # it[1] = referencia para el próximo filtro · it[2] = valor antes de este filtro («Anterior»)
            if len(it) > 2:
                it[2] = it[1]
            else:
                it.append(it[1])
            it[1] = v
            out.append(it)
    sc["items"] = out
    return {"count": len(out), "ms": int((time.time() - t0) * 1000)}


def m_resetScan():
    S["scan"] = None
    return True


def m_results(offset, count):
    sc = S["scan"]
    if not sc:
        return {"total": 0, "rows": []}
    rows = []
    for i in range(offset, min(len(sc["items"]), offset + count)):
        it = sc["items"][i]
        p, o = it[0], (it[2] if len(it) > 2 else it[1])
        rows.append({"i": i, "path": p, "pathText": fmt_path(p), "label": label(p),
                     "value": short(read_leaf(p)), "previous": short(o), "locked": pkey(p) in S["locks"]})
    return {"total": len(sc["items"]), "rows": rows}


# ---------------------------------------------------------------- lectura / escritura / congelado

BAD = object()   # el texto no se puede convertir al tipo actual: la escritura falla
NUM_RX = re.compile(r"^[-+]?(\d+([.,]\d*)?|[.,]\d+)([eE][-+]?\d+)?$")


def parse_num(text, want_int):
    t = text.strip()
    if not NUM_RX.match(t):
        return BAD
    t = t.replace(",", ".")   # la coma decimal vale igual que en el escáner
    if want_int and re.match(r"^[-+]?\d+$", t):
        return int(t)
    try:
        return float(t)
    except ValueError:
        return BAD


def coerce(path, value):
    cur = read_leaf(path)
    if isinstance(value, STRING_TYPES):
        if isinstance(cur, bool):
            b = value.strip().lower()
            if b in ("true", "1", "on", "si", u"s\u00ed", "yes"):
                return True
            if b in ("false", "0", "off", "no"):
                return False
            return BAD
        if isinstance(cur, INT_TYPES):
            return parse_num(value, True)
        if isinstance(cur, float):
            return parse_num(value, False)
    return value


def m_readRaw(path):
    """Valor completo (sin recortar) para recordar congelados."""
    try:
        v = resolve(path)
    except Exception:
        return {"exists": False, "value": None}
    return {"exists": True, "value": v if is_leaf(v) else None}


def m_read(paths):
    out = []
    for p in paths:
        try:
            v = resolve(p)
            ok = True
        except Exception:
            v, ok = None, False
        out.append({"value": short(v) if is_leaf(v) else None, "exists": ok,
                    "locked": pkey(p) in S["locks"], "label": label(p)})
    return out


def m_write(path, value):
    value = coerce(path, value)
    if value is BAD:
        return False
    try:
        assign(path, value)
    except Exception:
        return False
    lk = S["locks"].get(pkey(path))
    if lk is not None:
        lk["value"] = value
    return True


def m_lock(path, value=None):
    v = read_leaf(path) if value is None else coerce(path, value)
    if v is None or v is BAD:
        return False
    try:
        assign(path, v)   # primero se aplica; solo si funciona queda congelado
    except Exception:
        return False
    S["locks"][pkey(path)] = {"path": path, "value": v}
    return True


def m_unlock(path):
    return S["locks"].pop(pkey(path), None) is not None


def m_unlockAll():
    S["locks"] = {}
    return True


def where_now():
    try:
        fn, ln = renpy.exports.get_filename_line()
        return u"%s:%s" % (fn, ln)
    except Exception:
        return u"—"


def apply_locks():
    """Reaplica los congelados; si el juego cambió algo, lo registra como bloqueado."""
    for k, lk in list(S["locks"].items()):
        try:
            cur = resolve(lk["path"])
        except Exception:
            continue
        if cur != lk["value"]:
            log_write(lk["path"], lk["value"], cur, where_now(), True)
            try:
                assign(lk["path"], lk["value"])
            except Exception:
                pass


# ---------------------------------------------------------------- monitor

def log_write(path, old, new, src, blocked):
    if not S["watch"]:
        return
    pt = fmt_path(path)
    log = S["log"]
    last = log[-1] if log else None
    # Repeticiones seguidas se agrupan; los intentos bloqueados se agrupan aunque cambie la línea
    if last and last["pathText"] == pt and last["blocked"] == blocked and (blocked or last["src"] == src):
        S["seq"] += 1
        last.update(val=short(new), t=int(time.time() * 1000), n=S["seq"], src=src)
        last["count"] += 1
        return
    S["seq"] += 1
    log.append({"k": S["seq"], "n": S["seq"], "t": int(time.time() * 1000), "path": path, "pathText": pt,
                "label": label(path), "old": short(old), "val": short(new), "src": src,
                "blocked": blocked, "count": 1})
    if len(log) > 3000:
        del log[:len(log) - 3000]


def poll_monitor():
    snap = {}
    where = [None]

    def on_leaf(p, v):
        k = pkey(p)
        snap[k] = v
        prev = S["poll"]
        if prev is not None and k in prev and prev[k] != v and k not in S["locks"]:
            if where[0] is None:
                # por sondeo solo se sabe dónde estaba el juego al notar el cambio, no quién lo hizo
                where[0] = L(u"detectado en ", u"detected at ") + where_now()
            log_write(p, prev[k], v, where[0], False)

    walk([r for r in store_roots() if r != ["persistent"]], on_leaf, max_depth=5, limit=20000)
    for k, p in list(S["extra"].items()):
        if k not in snap:
            v = read_leaf(p)
            if is_leaf(v):
                on_leaf(p, v)
    S["poll"] = snap


def m_watch(on):
    S["watch"] = bool(on)
    S["poll"] = None
    return S["watch"]


def m_watchPaths(paths):
    S["extra"] = dict((pkey(p), p) for p in (paths or []) if p)
    return True


def m_logSince(n):
    return [e for e in S["log"] if e["n"] > n]


def m_clearLog():
    S["log"] = []
    return True


# ---------------------------------------------------------------- variables / comparar / info / consola

def m_vars(kind):
    rows = []
    roots = [["persistent"]] if kind == "persistent" else [r for r in store_roots() if r != ["persistent"]]
    found = []
    walk(roots, lambda p, v: found.append((p, v)), max_depth=5, limit=20000)
    found.sort(key=lambda pv: fmt_path(pv[0]).lower())
    for i, (p, v) in enumerate(found):
        rows.append({"id": i + 1, "name": label(p), "value": short(v), "path": p, "locked": pkey(p) in S["locks"]})
    return rows


def m_snapshot(slot):
    m = {}

    def on_leaf(p, v):
        if isinstance(v, STRING_TYPES) and len(v) > 200:
            return
        m[pkey(p)] = (p, v)

    res = walk(store_roots(), on_leaf)
    S["snaps"]["B" if slot == "B" else "A"] = m
    return {"count": len(m), "truncated": res["truncated"]}


def m_diff(limit=5000):
    a, b = S["snaps"].get("A"), S["snaps"].get("B")
    if a is None or b is None:
        return {"total": 0, "rows": [], "missing": "A" if a is None else "B"}
    rows = []
    total = [0]

    def push(p, va, vb):
        total[0] += 1
        if len(rows) < limit:
            rows.append({"path": p, "pathText": fmt_path(p), "label": label(p), "a": short(va), "b": short(vb)})

    for k, (p, vb) in b.items():
        if k not in a:
            push(p, None, vb)
        elif a[k][1] != vb:
            push(p, a[k][1], vb)
    for k, (p, va) in a.items():
        if k not in b:
            push(p, va, None)
    return {"total": total[0], "rows": rows}


def title():
    try:
        return renpy.config.name or renpy.config.window_title or ""
    except Exception:
        return ""


def m_info():
    in_game = True
    try:
        in_game = not bool(getattr(renpy.store, "main_menu", False))
    except Exception:
        pass
    return {"profile": "renpy", "title": title(), "url": "renpy://", "engine": "Ren'Py " + renpy.version_only,
            "inGame": in_game, "mapId": 0, "exe": None, "dir": renpy.config.basedir,
            "instance": S["instance"]}


def m_eval(code):
    ns = vars(renpy.store)
    try:
        try:
            r = eval(compile(code, "<webct>", "eval"), ns)
        except SyntaxError:
            exec(compile(code, "<webct>", "exec"), ns)
            r = None
        if r is None:
            return "None"
        try:
            return json.dumps(r, ensure_ascii=False, indent=2, default=repr)[:200000]
        except Exception:
            return repr(r)[:200000]
    except Exception:
        return u"✖ " + traceback.format_exc().splitlines()[-1]


def m_setLang(l):
    S["lang"] = "en" if l == "en" else "es"
    return S["lang"]


METHODS = {
    "info": m_info, "firstScan": m_firstScan, "nextScan": m_nextScan, "resetScan": m_resetScan,
    "results": m_results, "read": m_read, "readRaw": m_readRaw,
    "scanBegin": m_scanBegin, "scanStep": m_scanStep, "scanCancel": m_scanCancel, "snapBegin": m_snapBegin, "write": m_write, "lock": m_lock, "unlock": m_unlock,
    "unlockAll": m_unlockAll, "vars": m_vars, "watch": m_watch, "watchPaths": m_watchPaths,
    "logSince": m_logSince, "clearLog": m_clearLog, "snapshot": m_snapshot, "diff": m_diff,
    "eval": m_eval, "setLang": m_setLang,
}


# ---------------------------------------------------------------- hilo principal de Ren'Py

def tick():
    """Se llama desde Ren'Py (hilo principal): atiende pedidos, congelados y monitor."""
    S["tick"] += 1
    for _ in range(20):
        try:
            job = _requests.get_nowait()
        except queue.Empty:
            break
        # Si Web CT ya recibió "busy" por esta orden, se descarta: nunca se ejecuta tarde
        # (un script que suma oro no debe correr dos veces si el usuario reintenta).
        with job["lock"]:
            if job["state"] != "pending":
                continue
            job["state"] = "running"
        try:
            fn = METHODS[job["m"]]
            job["result"] = {"ok": True, "r": fn(*job.get("a", []))}
        except Exception as e:
            job["result"] = {"ok": False, "e": u"%s: %s" % (type(e).__name__, e)}
        job["event"].set()
    apply_locks()
    # Sondeo adaptativo: si una pasada tarda, la siguiente se espacia (máx. ~4 % del tiempo)
    if S["watch"] and S["tick"] % 5 == 0 and time.time() >= S.get("poll_next", 0):
        t0 = time.time()
        try:
            poll_monitor()
        except Exception:
            pass
        S["poll_next"] = time.time() + min(2.0, (time.time() - t0) * 25)


def statement_callback(*_args):
    if S["locks"]:
        apply_locks()


# ---------------------------------------------------------------- red (hilos aparte)

def expected_mac(nonce):
    """HMAC-SHA256(clave, nonce:puerto): la clave nunca viaja y la respuesta solo vale para este puerto."""
    msg = ("%s:%d" % (nonce, S["port"])).encode("ascii")
    return hmac.new(S["key"].encode("ascii"), msg, hashlib.sha256).hexdigest()


def same(a, b):
    if len(a) != len(b):
        return False
    diff = 0
    for x, y in zip(a, b):
        diff |= ord(x) ^ ord(y)
    return diff == 0


def handle_client(conn):
    try:
        conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)   # respuestas cortas: sin retrasos de Nagle
    except Exception:
        pass
    f = conn.makefile("rb")
    # Cada conexión empieza sin autorizar: solo hello (con un reto) y auth
    nonce = binascii.hexlify(os.urandom(16)).decode("ascii")
    authed = not S["key"]
    try:
        while True:
            line = f.readline()
            if not line:
                break
            try:
                req = json.loads(line.decode("utf-8"))
            except Exception:
                continue
            rid = req.get("id")
            m = req.get("m")
            if m == "auth":
                got = (req.get("a") or [""])[0]
                authed = isinstance(got, STRING_TYPES) and bool(S["key"]) and same(str(got), expected_mac(nonce))
                resp = {"id": rid, "ok": authed, "r": authed} if authed else {"id": rid, "ok": False, "e": "auth"}
            elif m == "hello" and not authed:
                resp = {"id": rid, "ok": True, "r": {"engine": "renpy", "auth": False, "nonce": nonce}}
            elif not authed:
                continue   # sin autenticar: no se responde nada más
            elif m == "hello":
                resp = {"id": rid, "ok": True, "r": {"engine": "renpy", "version": VERSION, "title": title(),
                                                     "dir": renpy.config.basedir, "auth": True}}
            else:
                job = {"m": req.get("m"), "a": req.get("a") or [], "event": threading.Event(),
                       "lock": threading.Lock(), "state": "pending"}
                _requests.put(job)
                done = job["event"].wait(float(req.get("timeout", 30)))
                if not done:
                    with job["lock"]:
                        if job["state"] == "pending":
                            job["state"] = "cancelled"   # el hilo del juego la descartará
                    if job["state"] == "running":
                        job["event"].wait()             # ya empezó: se espera su resultado real
                        done = True
                if done:
                    resp = dict(job["result"], id=rid)
                else:
                    resp = {"id": rid, "ok": False, "e": "busy"}
            data = (json.dumps(resp) + "\n").encode("ascii")   # ASCII: seguro en Python 2 y 3
            conn.sendall(data)
    except Exception:
        pass
    finally:
        try:
            conn.close()
        except Exception:
            pass


def serve(port):
    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", port))
    srv.listen(4)
    while True:
        conn, _ = srv.accept()
        t = threading.Thread(target=handle_client, args=(conn,))
        t.daemon = True
        t.start()


def start(port, key=None):
    if S["port"]:
        return
    S["port"] = port
    S["key"] = key
    cfg = renpy.config
    if hasattr(cfg, "periodic_callbacks"):
        cfg.periodic_callbacks.append(tick)
    else:
        cfg.periodic_callback = tick
    if hasattr(cfg, "statement_callbacks"):
        cfg.statement_callbacks.append(statement_callback)
    t = threading.Thread(target=serve, args=(port,))
    t.daemon = True
    t.start()
