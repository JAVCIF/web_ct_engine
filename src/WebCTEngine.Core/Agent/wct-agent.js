// Web CT Engine — agente que se inyecta en el juego (NW.js / Electron) vía CDP.
// No toca archivos: vive solo en memoria mientras el juego corre.
// Todas las funciones públicas devuelven valores serializables a JSON.
(function () {
"use strict";
var VERSION = "1.5.0";   // misma versión que Web CT (si cambia, se reinyecta)
var W = window;
if (W.__wct && W.__wct.version === VERSION) { return; }
// Versión anterior inyectada: soltar sus congelados y detener sus temporizadores
if (W.__wct) {
	try { W.__wct.unlockAll(); W.__wct.watch(false); if (W.__wct.dispose) { W.__wct.dispose(); } } catch (e) { }
}
var timers = [];

var A = { version: VERSION, lang: "es" };

/////////////////////////////////////////////////////////////////////////////
// Utilidades
/////////////////////////////////////////////////////////////////////////////
function L(es, en) { return A.lang === "es" ? es : en; }
function isNum(v) { return typeof v === "number" && v === v; }   // descarta NaN
function resolve(path) {
	var o = W;
	for (var i = 0; i < path.length; i++) {
		if (o === null || o === undefined) { return undefined; }
		o = o[path[i]];
	}
	return o;
}
function fmtPath(path) {
	var s = String(path[0]);
	for (var i = 1; i < path.length; i++) {
		var k = path[i];
		s += (typeof k === "number" || /^\d+$/.test(String(k))) ? "[" + k + "]" : "." + k;
	}
	return s;
}
function fmtTail(tail) {
	var s = "";
	for (var i = 0; i < tail.length; i++) {
		var k = tail[i];
		if (typeof k === "number" || /^\d+$/.test(String(k))) { s += "[" + k + "]"; }
		else { s += (s ? "." : "") + k; }
	}
	return s;
}
// Identidad de una ruta: en JavaScript a[0] y a["0"] son la misma celda, así que las claves
// numéricas se guardan como número (si no, dos congelados distintos pisarían la misma variable).
function pkey(path) {
	return JSON.stringify(path.map(function (k, i) {
		return i > 0 && typeof k === "string" && /^(0|[1-9]\d{0,8})$/.test(k) ? Number(k) : k;
	}));
}
function short(v) {
	if (typeof v === "string") {
		if (v.length <= 80) { return v; }
		var n = 79, c = v.charCodeAt(n - 1);
		if (c >= 0xD800 && c <= 0xDBFF) { n--; }   // no partir pares sustitutos
		return v.substr(0, n) + "…";
	}
	return v;
}

/////////////////////////////////////////////////////////////////////////////
// Perfil del motor
/////////////////////////////////////////////////////////////////////////////
function profile() {
	if (W.DataManager && W.Scene_Boot && W.Utils && W.Utils.RPGMAKER_NAME) {
		return W.Utils.RPGMAKER_NAME === "MZ" ? "rmmz" : "rmmv";
	}
	if (W.TYRANO && W.TYRANO.kag && W.TYRANO.kag.stat) { return "tyrano"; }
	if (W.SugarCube && W.SugarCube.State && W.SugarCube.State.variables) { return "sugarcube"; }
	return "generic";
}
function isRM() { var p = profile(); return p === "rmmv" || p === "rmmz"; }

A.info = function () {
	// instance: cambia si la página se recarga o el juego se reinicia (no al reinyectar el agente)
	if (!W.__wct_iid) { W.__wct_iid = Date.now().toString(36) + Math.random().toString(36).slice(2); }
	var p = profile(), r = { profile: p, title: document.title || "", url: String(location.href), instance: W.__wct_iid };
	try { r.exe = (typeof process !== "undefined" && process.execPath) ? String(process.execPath) : null; } catch (e) { r.exe = null; }
	if (p === "rmmv" || p === "rmmz") {
		r.engine = "RPG Maker " + W.Utils.RPGMAKER_NAME + " " + (W.Utils.RPGMAKER_VERSION || "");
		r.inGame = !!W.$gameVariables;
		r.title = (W.$dataSystem && W.$dataSystem.gameTitle) || r.title;
		r.mapId = W.$gameMap && W.$gameMap.mapId ? W.$gameMap.mapId() : 0;
	} else if (p === "tyrano") {
		r.engine = "TyranoScript";
		r.inGame = true;
	} else if (p === "sugarcube") {
		var ver = "";
		try { ver = W.SugarCube.version && W.SugarCube.version.short ? " " + W.SugarCube.version.short() : ""; } catch (e) { }
		r.engine = "Twine · SugarCube" + ver;
		try { r.title = (W.SugarCube.Story && W.SugarCube.Story.title) || r.title; } catch (e) { }
		r.inGame = true;
	} else {
		r.engine = L("Genérico (HTML5)", "Generic (HTML5)");
		r.inGame = true;
	}
	return r;
};

/////////////////////////////////////////////////////////////////////////////
// Etiquetas legibles
/////////////////////////////////////////////////////////////////////////////
var ACTOR_KEYS = { _hp: "HP", _mp: "MP", _tp: "TP", _level: null, _exp: "EXP", _name: null };
function dbName(arr, id) { return arr && arr[id] && arr[id].name ? arr[id].name : ""; }

A.label = function (path) {
	var r = path[0], p = profile();
	if (p === "rmmv" || p === "rmmz") {
		var sys = W.$dataSystem || {};
		if (r === "$gameVariables" && path[1] === "_data" && path.length === 3) {
			return L("Variable ", "Variable ") + path[2] + ": " + ((sys.variables && sys.variables[path[2]]) || "");
		}
		if (r === "$gameSwitches" && path[1] === "_data" && path.length === 3) {
			return "Switch " + path[2] + ": " + ((sys.switches && sys.switches[path[2]]) || "");
		}
		if (r === "$gameParty") {
			if (path[1] === "_gold") { return L("Oro", "Gold"); }
			if (path[1] === "_items" && path.length === 3) { return L("Objeto ", "Item ") + path[2] + ": " + dbName(W.$dataItems, path[2]); }
			if (path[1] === "_weapons" && path.length === 3) { return L("Arma ", "Weapon ") + path[2] + ": " + dbName(W.$dataWeapons, path[2]); }
			if (path[1] === "_armors" && path.length === 3) { return L("Armadura ", "Armor ") + path[2] + ": " + dbName(W.$dataArmors, path[2]); }
		}
		if (r === "$gameActors" && path[1] === "_data" && path.length >= 4) {
			var a = W.$gameActors && W.$gameActors._data[path[2]];
			var head = "Actor " + path[2] + (a && a._name ? " (" + a._name + ")" : "");
			var k = path[3];
			if (k === "_level") { return head + " " + L("Nivel", "Level"); }
			if (k === "_paramPlus" && path.length === 5) {
				var t = sys.terms && sys.terms.params && sys.terms.params[path[4]];
				return head + " " + (t || "param " + path[4]) + " (+)";
			}
			if (k === "_exp" && path.length === 5) { return head + " EXP"; }
			if (ACTOR_KEYS[k]) { return head + " " + ACTOR_KEYS[k]; }
			return head + " " + path.slice(3).join(".");
		}
		if (r === "$gamePlayer" && path[1] === "_moveSpeed") { return L("Velocidad del jugador", "Player speed"); }
	}
	if (p === "tyrano") {
		var s = path.join(".");
		if (s.indexOf("TYRANO.kag.stat.f.") === 0) { return "f." + fmtTail(path.slice(4)); }
		if (s.indexOf("TYRANO.kag.variable.sf.") === 0) { return "sf." + fmtTail(path.slice(4)); }
		if (s.indexOf("TYRANO.kag.variable.tf.") === 0) { return "tf." + fmtTail(path.slice(4)); }
	}
	if (p === "sugarcube" && path[0] === "SugarCube" && path[1] === "State" && path.length > 3) {
		if (path[2] === "variables") { return "$" + fmtTail(path.slice(3)); }
		if (path[2] === "temporary") { return "_" + fmtTail(path.slice(3)); }
	}
	return "";
};

/////////////////////////////////////////////////////////////////////////////
// Recorrido de objetos (para el escáner)
/////////////////////////////////////////////////////////////////////////////
var SKIP_PREFIX = /^(Window|Sprite|Bitmap|Tilemap|ShaderTilemap|Spriteset|Scene_|Game_Interpreter|WebAudio|Html5Audio|Graphics|Stage|Container|Texture|BaseTexture|ObservablePoint|Matrix|Filter|ColorMatrixFilter|ToneFilter|ToneSprite|Weather|ScreenSprite|CacheEntry|CacheMap|ImageCache|Renderer|WebGLRenderer|CanvasRenderer|Effekseer|Howl|jQuery|PIXI)/;
var SKIP_EXACT = { Map: 1, Set: 1, WeakMap: 1, WeakSet: 1, Promise: 1, RegExp: 1, Date: 1, AudioContext: 1, Point: 1, Rectangle: 1, Video: 1 };
var SKIP_KEYS = { _list: 1, _interpreter: 1, _interpreters: 1, parent: 1, _parent: 1, children: 1, _children: 1, _sprites: 1, _bitmap: 1, _texture: 1 };
var MAX_DEPTH = 7, MAX_LEAVES = 1500000;

var baseGlobals = null;
function builtinGlobals() {
	if (baseGlobals) { return baseGlobals; }
	baseGlobals = {};
	try {
		var f = document.createElement("iframe");
		f.style.display = "none";
		document.documentElement.appendChild(f);
		Object.getOwnPropertyNames(f.contentWindow).forEach(function (k) { baseGlobals[k] = 1; });
		f.parentNode.removeChild(f);
	} catch (e) { }
	["__wct", "nw", "require", "process", "global", "module", "exports", "Buffer", "setImmediate", "clearImmediate", "chrome"]
		.forEach(function (k) { baseGlobals[k] = 1; });
	return baseGlobals;
}

function roots(scope) {
	var p = profile(), out = [];
	if ((p === "rmmv" || p === "rmmz") && scope !== "all") {
		["$gameVariables", "$gameSwitches", "$gameActors", "$gameParty", "$gamePlayer", "$gameSystem",
		 "$gameMap", "$gameTroop", "$gameTimer", "$gameScreen", "$gameSelfSwitches", "$gameTemp"]
			.forEach(function (k) { if (W[k]) { out.push([k]); } });
		// globales "$game..." agregados por plugins
		Object.keys(W).forEach(function (k) {
			if (k.indexOf("$game") === 0 && W[k] && typeof W[k] === "object" && out.every(function (r) { return r[0] !== k; })) { out.push([k]); }
		});
		return out;
	}
	if (p === "sugarcube" && scope !== "all") {
		return [["SugarCube", "State", "variables"], ["SugarCube", "State", "temporary"]]
			.filter(function (r) { var o = resolve(r); return o && typeof o === "object"; });
	}
	if (p === "tyrano" && scope !== "all") {
		out.push(["TYRANO", "kag", "stat", "f"]);
		out.push(["TYRANO", "kag", "variable", "sf"]);
		out.push(["TYRANO", "kag", "variable", "tf"]);
		return out.filter(function (r) { return resolve(r) && typeof resolve(r) === "object"; });
	}
	var base = builtinGlobals();
	Object.getOwnPropertyNames(W).forEach(function (k) {
		if (base[k]) { return; }
		var v;
		try { v = W[k]; } catch (e) { return; }
		if (v === null || v === undefined) { return; }
		if (typeof v === "object" || typeof v === "number" || typeof v === "string" || typeof v === "boolean") { out.push([k]); }
	});
	if (scope === "all" && (p === "rmmv" || p === "rmmz")) {
		// en "todo" se excluye la base de datos estática ($dataXxx) salvo que se pida
		out = out.filter(function (r) { return String(r[0]).indexOf("$data") !== 0; });
	}
	return out;
}

function skipObj(o) {
	if (o === W || o === document) { return true; }
	if (typeof Node !== "undefined" && o instanceof Node) { return true; }
	if (typeof ArrayBuffer !== "undefined" && (o instanceof ArrayBuffer || ArrayBuffer.isView(o))) { return true; }
	var c = o.constructor && o.constructor.name;
	return !!(c && (SKIP_EXACT[c] || SKIP_PREFIX.test(c)));
}

// Variables y switches de RPG Maker: incluye los IDs aún no usados (null) como 0 / false
function rmVirtualLength(path) {
	if (!isRM() || path.length !== 2 || path[1] !== "_data") { return 0; }
	var s = W.$dataSystem || {};
	if (path[0] === "$gameVariables") { return s.variables ? s.variables.length : 0; }
	if (path[0] === "$gameSwitches") { return s.switches ? s.switches.length : 0; }
	return 0;
}
function rmDefault(path) {
	if (!isRM() || path.length !== 3 || path[1] !== "_data") { return undefined; }
	if (path[0] === "$gameVariables") { return 0; }
	if (path[0] === "$gameSwitches") { return false; }
	return undefined;
}
function readLeaf(path) {
	var v = resolve(path);
	if (v === null || v === undefined) { var d = rmDefault(path); if (d !== undefined) { return d; } }
	return v;
}

// Recorrido reanudable: procesa objetos hasta el plazo (deadline) y puede seguir en otra llamada.
// Así el escáner trabaja por partes y el juego no se congela con estructuras grandes.
function Walker(rootList, onLeaf) {
	this.seen = typeof WeakSet !== "undefined" ? new WeakSet() : null;
	this.stack = []; this.count = 0; this.truncated = false; this.onLeaf = onLeaf;
	var self = this;
	rootList.forEach(function (r) {
		var v = resolve(r);
		if (v !== null && typeof v === "object") { self.stack.push({ o: v, p: r, d: 0 }); }
		else if (v !== undefined && v !== null) { onLeaf(r, v); self.count++; }
	});
}
// true = terminado
Walker.prototype.run = function (deadline) {
	var stack = this.stack, seen = this.seen, onLeaf = this.onLeaf, n = 0;
	while (stack.length) {
		if ((++n & 31) === 0 && Date.now() > deadline) { return false; }
		var it = stack.pop(), o = it.o;
		if (seen) { if (seen.has(o)) { continue; } seen.add(o); }
		if (it.d > 0 && skipObj(o)) { continue; }
		var keys, isArr = Array.isArray(o);
		if (isArr) {
			var len = Math.max(o.length, rmVirtualLength(it.p));
			keys = new Array(len);
			for (var i = 0; i < len; i++) { keys[i] = i; }
		} else {
			try { keys = Object.keys(o); } catch (e) { continue; }
		}
		for (var j = 0; j < keys.length; j++) {
			var k = keys[j];
			if (!isArr && SKIP_KEYS[k]) { continue; }
			var v;
			try { v = o[k]; } catch (e) { continue; }
			var p = it.p.concat([k]);
			if (v === null || v === undefined) {
				var d = rmDefault(p);
				if (d !== undefined) { onLeaf(p, d); this.count++; }
				continue;
			}
			var t = typeof v;
			if (t === "object") {
				if (it.d + 1 < MAX_DEPTH) { stack.push({ o: v, p: p, d: it.d + 1 }); }
			} else if (t === "number" || t === "string" || t === "boolean") {
				onLeaf(p, v); this.count++;
				if (this.count >= MAX_LEAVES) { this.truncated = true; stack.length = 0; break; }
			}
		}
	}
	return true;
};

function walk(rootList, onLeaf) {
	var w = new Walker(rootList, onLeaf);
	w.run(Infinity);
	return { count: w.count, truncated: w.truncated };
}

// Hojas (valores simples) bajo una ruta, aplanando objetos y arreglos
function flatLeaves(base, maxDepth, limit, onLeaf) {
	var o = resolve(base), count = 0;
	if (!o || typeof o !== "object") { return 0; }
	var rec = function (obj, tail, depth) {
		var keys;
		if (Array.isArray(obj)) { keys = []; for (var n = 0; n < obj.length; n++) { keys.push(n); } }
		else { try { keys = Object.keys(obj).sort(); } catch (e) { return; } }
		for (var j = 0; j < keys.length && count < limit; j++) {
			var k = keys[j], v;
			try { v = obj[k]; } catch (e) { continue; }
			var t = tail.concat([k]);
			if (v !== null && typeof v === "object") {
				if (depth < maxDepth && !skipObj(v)) { rec(v, t, depth + 1); }
				continue;
			}
			if (v === undefined || typeof v === "function") { continue; }
			count++;
			onLeaf(t, v);
		}
	};
	rec(o, [], 0);
	return count;
}

/////////////////////////////////////////////////////////////////////////////
// Escáner tipo Cheat Engine
/////////////////////////////////////////////////////////////////////////////
var scan = null;   // { type, items: [{p, o}] }
var EPS = 1e-6;

function typeOk(type, v) {
	if (type === "number") { return isNum(v); }
	if (type === "string") { return typeof v === "string"; }
	if (type === "bool") { return typeof v === "boolean"; }
	return false;
}
function eq(type, v, x, opt) {
	if (type === "number") {
		if (opt && opt.rounded) { return Math.round(v) === Math.round(x) || Math.floor(v) === x; }
		return Math.abs(v - x) <= EPS;
	}
	if (type === "string") { return opt && opt.caseSensitive ? v === x : String(v).toLowerCase() === String(x).toLowerCase(); }
	return v === x;
}
function match(mode, type, v, o, x, y, opt) {
	if (!typeOk(type, v)) { return false; }
	switch (mode) {
		case "unknown": return true;
		case "exact": return eq(type, v, x, opt);
		case "notequal": return !eq(type, v, x, opt);
		case "contains": return String(v).toLowerCase().indexOf(String(x).toLowerCase()) >= 0;
		case "greater": return v > x;
		case "less": return v < x;
		case "between": return v >= Math.min(x, y) && v <= Math.max(x, y);
		case "changed": return type === "number" ? Math.abs(v - o) > EPS : v !== o;
		case "unchanged": return type === "number" ? Math.abs(v - o) <= EPS : v === o;
		case "increased": return v > o;
		case "decreased": return v < o;
		case "incby": return Math.abs((v - o) - x) <= EPS;
		case "decby": return Math.abs((o - v) - x) <= EPS;
	}
	return false;
}

// args: { type: number|string|bool, mode, value, value2, scope: game|all, rounded, caseSensitive }
A.firstScan = function (args) {
	var t0 = Date.now(), items = [], opt = args;
	var x = args.value, y = args.value2;
	var res = walk(roots(args.scope), function (p, v) {
		if (match(args.mode, args.type, v, v, x, y, opt)) { items.push({ p: p, o: v }); }
	});
	scan = { type: args.type, items: items };
	return { count: items.length, truncated: res.truncated, scanned: res.count, ms: Date.now() - t0 };
};

// ---- Escaneo por partes: scanBegin("first"|"next", args) y luego scanStep(ms) hasta done.
// Cada paso trabaja unos milisegundos y devuelve el control al juego.
var job = null;
A.scanBegin = function (kind, args) {
	var x = args.value, y = args.value2, t0 = Date.now();
	if (kind === "next") {
		if (!scan) { job = null; return { ok: false, error: "noscan" }; }
		job = { kind: "next", args: args, i: 0, out: [], t0: t0 };
	} else {
		var items = [];
		job = { kind: "first", args: args, items: items, t0: t0,
		        w: new Walker(roots(args.scope), function (p, v) {
		            if (match(args.mode, args.type, v, v, x, y, args)) { items.push({ p: p, o: v }); }
		        }) };
	}
	return { ok: true };
};
A.scanStep = function (ms) {
	if (!job) { return { done: true, error: "nojob" }; }
	var deadline = Date.now() + Math.max(5, Math.min(ms || 25, 200)), j = job, a = j.args;
	if (j.kind === "snap") {
		if (!j.w.run(deadline)) { return { done: false, scanned: j.n.c, found: j.n.c }; }
		snaps[j.slot] = j.map;
		job = null;
		return { done: true, scanned: j.n.c, found: j.n.c, snap: { count: j.n.c, truncated: j.w.truncated } };
	}
	if (j.kind === "first") {
		if (!j.w.run(deadline)) { return { done: false, scanned: j.w.count, found: j.items.length }; }
		scan = { type: a.type, items: j.items };
		job = null;
		return { done: true, scanned: j.w.count, found: j.items.length,
		         result: { count: j.items.length, truncated: j.w.truncated, scanned: j.w.count, ms: Date.now() - j.t0 } };
	}
	var items = scan.items;
	while (j.i < items.length) {
		if ((j.i & 255) === 0 && Date.now() > deadline) { return { done: false, scanned: j.i, total: items.length, found: j.out.length }; }
		var it = items[j.i++], v = readLeaf(it.p);
		if (match(a.mode, scan.type, v, it.o, a.value, a.value2, a)) { it.b = it.o; it.o = v; j.out.push(it); }
	}
	scan.items = j.out;
	job = null;
	return { done: true, scanned: items.length, total: items.length, found: j.out.length,
	         result: { count: j.out.length, ms: Date.now() - j.t0 } };
};
A.scanCancel = function () { job = null; return true; };
// Foto A/B por partes (mismo scanStep)
A.snapBegin = function (slot) {
	var map = {}, n = { c: 0 };
	job = { kind: "snap", slot: slot === "B" ? "B" : "A", map: map, n: n, t0: Date.now(),
	        w: new Walker(roots("game"), function (p, v) {
	            if (typeof v === "string" && v.length > 200) { return; }
	            map[pkey(p)] = { p: p, v: v }; n.c++;
	        }) };
	return { ok: true };
};

A.nextScan = function (args) {
	if (!scan) { return { count: 0, error: "noscan" }; }
	var t0 = Date.now(), out = [], items = scan.items, opt = args;
	for (var i = 0; i < items.length; i++) {
		var it = items[i], v = readLeaf(it.p);
		// it.o = referencia para el próximo filtro · it.b = valor que tenía antes de este filtro (columna «Anterior»)
		if (match(args.mode, scan.type, v, it.o, args.value, args.value2, opt)) { it.b = it.o; it.o = v; out.push(it); }
	}
	scan.items = out;
	return { count: out.length, ms: Date.now() - t0 };
};

A.resetScan = function () { scan = null; return true; };

// Página de resultados: [{i, path, pathText, label, value, previous, locked}]
A.results = function (offset, count) {
	if (!scan) { return { total: 0, rows: [] }; }
	var rows = [], end = Math.min(scan.items.length, offset + count);
	for (var i = offset; i < end; i++) {
		var it = scan.items[i];
		rows.push({ i: i, path: it.p, pathText: fmtPath(it.p), label: A.label(it.p),
		            value: short(readLeaf(it.p)), previous: short(it.b !== undefined ? it.b : it.o), locked: !!locks[pkey(it.p)] });
	}
	return { total: scan.items.length, rows: rows };
};

/////////////////////////////////////////////////////////////////////////////
// Lectura / escritura
/////////////////////////////////////////////////////////////////////////////
// Lee varias rutas de una vez (refresco de la tabla de trucos)
A.read = function (paths) {
	return paths.map(function (p) {
		var v = readLeaf(p);
		return { value: v === undefined ? null : short(v), exists: v !== undefined, locked: !!locks[pkey(p)], label: A.label(p) };
	});
};

// Valor completo (sin recortar): lo usa Web CT para recordar los congelados y reponerlos tras F5
A.readRaw = function (path) {
	var v = readLeaf(path);
	return { exists: v !== undefined, value: v === undefined ? null : v };
};

// Texto del usuario → valor del tipo actual. BAD = no se puede convertir (la escritura falla).
var BAD = {};
var NUM_RX = /^[-+]?(\d+([.,]\d*)?|[.,]\d+)([eE][-+]?\d+)?$/;
function parseNum(s) {
	var t = String(s).trim();
	if (!NUM_RX.test(t)) { return BAD; }
	var n = Number(t.replace(",", "."));   // la coma decimal vale igual que en el escáner
	return isNum(n) ? n : BAD;
}
function coerce(path, value) {
	var cur = readLeaf(path);
	if (typeof value !== "string") { return value; }
	if (typeof cur === "number") { return parseNum(value); }
	if (typeof cur === "boolean") {
		var b = value.trim().toLowerCase();
		if (/^(true|1|on|sí|si|yes)$/.test(b)) { return true; }
		if (/^(false|0|off|no)$/.test(b)) { return false; }
		return BAD;
	}
	return value;
}

A.write = function (path, value) {
	value = coerce(path, value);
	if (value === BAD) { return false; }
	var lk = locks[pkey(path)];
	if (lk) { lk.value = value; }
	bypass = true;
	try {
		// RPG Maker: usar setValue para que el mapa se refresque (eventos, páginas)
		if (isRM() && path.length === 3 && path[1] === "_data" &&
		    (path[0] === "$gameVariables" || path[0] === "$gameSwitches") && W[path[0]]) {
			W[path[0]].setValue(path[2], value);
		} else {
			var parent = resolve(path.slice(0, -1));
			if (parent === null || typeof parent !== "object") { return false; }
			parent[path[path.length - 1]] = value;
			if (isRM() && W.Game_Battler && parent instanceof W.Game_Battler && parent.refresh) { parent.refresh(); }
		}
	} finally { bypass = false; }
	return true;
};

/////////////////////////////////////////////////////////////////////////////
// Congelado: la propiedad se vuelve un accessor que siempre devuelve el valor
// congelado e ignora escrituras del juego. Se reinstala si el juego reemplaza
// el objeto (cargar partida, cambiar de escena...).
/////////////////////////////////////////////////////////////////////////////
var locks = {};
var bypass = false;

function install(L) {
	var parent = resolve(L.path.slice(0, -1));
	var key = L.path[L.path.length - 1];
	if (parent === null || parent === undefined || typeof parent !== "object") { return false; }
	var d = Object.getOwnPropertyDescriptor(parent, key);
	if (d && d.get && d.get.__wct === L) { return true; }
	if (d && d.configurable === false) { return false; }
	var getter = function () { return L.value; };
	getter.__wct = L;
	try {
		Object.defineProperty(parent, key, {
			get: getter,
			set: function (nv) {
				if (bypass) { L.value = nv; return; }
				if (nv !== L.value) { logWrite(L.path, L.value, nv, source(), true); }
			},
			enumerable: true, configurable: true
		});
	} catch (e) { return false; }
	return true;
}

function uninstall(L) {
	var parent = resolve(L.path.slice(0, -1));
	if (parent === null || parent === undefined || typeof parent !== "object") { return; }
	var key = L.path[L.path.length - 1];
	var d = Object.getOwnPropertyDescriptor(parent, key);
	if (d && d.get && d.get.__wct === L) {
		Object.defineProperty(parent, key, { value: L.value, writable: true, enumerable: true, configurable: true });
	}
}

// value opcional: si no se da, congela el valor actual
A.lock = function (path, value) {
	var k = pkey(path);
	var v = value === undefined || value === null ? readLeaf(path) : coerce(path, value);
	if (v === undefined || v === BAD) { return false; }
	var prev = locks[k];
	var L = prev || { path: path };
	var oldValue = L.value;
	L.value = v;
	var ok = install(L);
	// Si no se pudo congelar, no queda ninguna orden pendiente que se aplique más tarde
	if (!ok) {
		if (prev) { L.value = oldValue; } else { delete locks[k]; }
		return false;
	}
	locks[k] = L;
	if (isRM() && W.$gameMap && W.$gameMap.requestRefresh) { W.$gameMap.requestRefresh(); }
	return ok;
};

A.unlock = function (path) {
	var k = pkey(path), L = locks[k];
	if (!L) { return false; }
	uninstall(L);
	delete locks[k];
	return true;
};

A.unlockAll = function () { Object.keys(locks).forEach(function (k) { uninstall(locks[k]); }); locks = {}; return true; };
A.locked = function () { return Object.keys(locks).map(function (k) { return { path: locks[k].path, value: locks[k].value }; }); };

timers.push(setInterval(function () {
	for (var k in locks) { install(locks[k]); }
}, 200));

/////////////////////////////////////////////////////////////////////////////
// Monitor: quién cambia qué
/////////////////////////////////////////////////////////////////////////////
var log = [], seq = 0, watchOn = false, ctx = null;

function commonEventName(list) {
	if (!W.$dataCommonEvents || !list) { return null; }
	for (var i = 1; i < W.$dataCommonEvents.length; i++) {
		var ce = W.$dataCommonEvents[i];
		if (ce && ce.list === list) { return "CE" + ce.id + (ce.name ? " " + ce.name : ""); }
	}
	return null;
}

// Ubicación actual del juego (para cambios detectados por sondeo)
function whereNow() {
	var p = profile();
	try {
		if (p === "tyrano") {
			var st = W.TYRANO.kag.stat, ft = W.TYRANO.kag.ftag || {};
			var line = st.current_line != null ? st.current_line : ft.current_order_index;
			return (st.current_scenario || "?") + (line != null ? ":" + line : "");
		}
		if (p === "sugarcube") { return L("pasaje ", "passage ") + (W.SugarCube.State.passage || "?"); }
		if (isRM() && W.$gameMap && W.$gameMap.mapId) { return L("Mapa", "Map") + W.$gameMap.mapId(); }
	} catch (e) { }
	return "—";
}

function source() {
	if (ctx) {
		var ce = commonEventName(ctx._list);
		if (ce) { return ce; }
		if (ctx._eventId > 0 && W.$gameMap) { return L("Mapa", "Map") + W.$gameMap.mapId() + " EV" + ctx._eventId; }
		if (W.$gameParty && W.$gameParty.inBattle && W.$gameParty.inBattle()) { return L("Tropa", "Troop"); }
		return L("intérprete", "interpreter");
	}
	try {
		var st = new Error().stack.split("\n");
		for (var i = 2; i < st.length; i++) {
			var line = st[i].trim();
			if (line.indexOf("__wct") < 0 && line.indexOf("wct-agent") < 0 && line.indexOf("<anonymous>") < 0) {
				return line.replace(/^at\s+/, "").replace(/\(?(file|chrome-extension|app):\/\/[^)]*\/([^/)]+)\)?/, "($2)").substr(0, 120);
			}
		}
	} catch (e) { }
	return "plugin/script";
}

function logWrite(path, oldV, newV, src, blocked) {
	if (!watchOn) { return; }
	var pt = fmtPath(path), last = log[log.length - 1];
	// repeticiones seguidas (p. ej. un evento paralelo cada frame) se agrupan
	if (last && last.pathText === pt && last.src === src && last.blocked === !!blocked) {
		last.val = short(newV); last.t = Date.now(); last.count++; last.n = ++seq;
		return;
	}
	var e = { k: 0, n: ++seq, t: Date.now(), path: path, pathText: pt, label: A.label(path),
	          old: short(oldV), val: short(newV), src: src, blocked: !!blocked, count: 1 };
	e.k = e.n;
	log.push(e);
	if (log.length > 3000) { log.splice(0, log.length - 3000); }
}

function hookRM() {
	if (!isRM() || A._hooked) { return; }
	A._hooked = true;
	var GI = W.Game_Interpreter.prototype, _exec = GI.executeCommand;
	GI.executeCommand = function () {
		var prev = ctx; ctx = this;
		try { return _exec.apply(this, arguments); } finally { ctx = prev; }
	};
	[["Game_Variables", "$gameVariables", 0], ["Game_Switches", "$gameSwitches", false]].forEach(function (d) {
		var P = W[d[0]].prototype, _set = P.setValue;
		P.setValue = function (id, value) {
			var old = this._data[id];
			if (old === null || old === undefined) { old = d[2]; }
			var r = _set.apply(this, arguments);
			if (watchOn && !bypass) {
				var now = this._data[id];
				if (now !== old) { logWrite([d[1], "_data", id], old, now, source(), false); }
			}
			return r;
		};
	});
}

// Sondeo periódico: variables del motor (aplanadas) + rutas de la tabla de trucos.
// RPG Maker ya registra variables/switches con hooks (con el evento exacto).
var pollSnap = null, extraWatch = {};
A.watchPaths = function (paths) {
	extraWatch = {};
	(paths || []).forEach(function (p) { if (Array.isArray(p) && p.length) { extraWatch[pkey(p)] = p; } });
	return true;
};
function engineBases() {
	var p = profile();
	if (p === "tyrano") { return [["TYRANO", "kag", "stat", "f"], ["TYRANO", "kag", "variable", "sf"]]; }
	if (p === "sugarcube") { return [["SugarCube", "State", "variables"]]; }
	return [];
}
function pollTargets() {
	var out = {};
	engineBases().forEach(function (base) {
		flatLeaves(base, 4, 20000, function (tail, v) { var full = base.concat(tail); out[pkey(full)] = full; });
	});
	var rm = isRM();
	Object.keys(extraWatch).forEach(function (k) {
		var p = extraWatch[k];
		if (rm && p.length === 3 && p[1] === "_data" && (p[0] === "$gameVariables" || p[0] === "$gameSwitches")) { return; }
		out[k] = p;
	});
	return out;
}
// Sondeo adaptativo: si una pasada tarda, la siguiente se espacia (como mucho ~4 % del tiempo, máx. 2 s)
var pollNext = 0;
timers.push(setInterval(function () {
	if (!watchOn || Date.now() < pollNext) { return; }
	var t0 = Date.now();
	try { pollOnce(); } finally { pollNext = Date.now() + Math.min(2000, (Date.now() - t0) * 25); }
}, 250));
function pollOnce() {
	var targets = pollTargets(), snap = {}, where = null;
	Object.keys(targets).forEach(function (k) {
		var p = targets[k], v;
		try { v = readLeaf(p); } catch (e) { return; }
		if (v !== null && typeof v === "object") { return; }
		snap[k] = v;
		if (pollSnap && k in pollSnap && pollSnap[k] !== v && !locks[k]) {
			// Por sondeo solo se sabe dónde estaba el juego al notar el cambio, no quién lo hizo
			if (where === null) { where = L("detectado en ", "detected at ") + whereNow(); }
			logWrite(p, pollSnap[k], v, where, false);
		}
	});
	pollSnap = snap;
}

A.watch = function (on) { watchOn = !!on; if (on) { hookRM(); pollSnap = null; } return watchOn; };
A.logSince = function (n) { return log.filter(function (e) { return e.n > n; }); };
A.seq = function () { return seq; };
A.clearLog = function () { log = []; return true; };

/////////////////////////////////////////////////////////////////////////////
// Tablas de variables
/////////////////////////////////////////////////////////////////////////////
// kind: "var" | "sw" (RPG Maker) · "f" | "sf" | "tf" (Tyrano)
A.vars = function (kind) {
	var p = profile(), rows = [];
	if (p === "rmmv" || p === "rmmz") {
		var sys = W.$dataSystem || {};
		var names = kind === "sw" ? sys.switches : sys.variables;
		var root = kind === "sw" ? "$gameSwitches" : "$gameVariables";
		if (!names) { return rows; }
		for (var i = 1; i < names.length; i++) {
			var path = [root, "_data", i];
			var v = W[root] ? readLeaf(path) : (kind === "sw" ? false : 0);
			rows.push({ id: i, name: names[i] || "", value: short(v), path: path, locked: !!locks[pkey(path)] });
		}
	} else if (p === "tyrano" || p === "sugarcube") {
		var base = p === "sugarcube"
			? (kind === "t" ? ["SugarCube", "State", "temporary"] : ["SugarCube", "State", "variables"])
			: kind === "sf" ? ["TYRANO", "kag", "variable", "sf"] :
			  kind === "tf" ? ["TYRANO", "kag", "variable", "tf"] : ["TYRANO", "kag", "stat", "f"];
		var idx = 0;
		flatLeaves(base, 4, 20000, function (tail, v) {
			var path = base.concat(tail);
			rows.push({ id: ++idx, name: fmtTail(tail), value: short(v), path: path, locked: !!locks[pkey(path)] });
		});
	}
	return rows;
};

// Para refrescar solo valores de una tabla ya cargada
A.varValues = function (kind) {
	return A.vars(kind).map(function (r) { return [r.value, r.locked]; });
};

/////////////////////////////////////////////////////////////////////////////
// Comparar fotos A/B (qué cambió entre dos momentos)
/////////////////////////////////////////////////////////////////////////////
var snaps = {};
A.snapshot = function (slot) {
	var map = {}, n = 0;
	var res = walk(roots("game"), function (p, v) {
		if (typeof v === "string" && v.length > 200) { return; }
		map[pkey(p)] = { p: p, v: v }; n++;
	});
	snaps[slot === "B" ? "B" : "A"] = map;
	return { count: n, truncated: res.truncated };
};
A.diff = function (limit) {
	var a = snaps.A, b = snaps.B, rows = [], total = 0;
	limit = limit || 5000;
	if (!a || !b) { return { total: 0, rows: [], missing: !a ? "A" : "B" }; }
	var push = function (e, va, vb) {
		total++;
		if (rows.length < limit) {
			rows.push({ path: e.p, pathText: fmtPath(e.p), label: A.label(e.p),
			            a: va === undefined ? null : short(va), b: vb === undefined ? null : short(vb) });
		}
	};
	Object.keys(b).forEach(function (k) {
		var eb = b[k], ea = a[k];
		if (!ea) { push(eb, undefined, eb.v); }
		else if (ea.v !== eb.v) { push(eb, ea.v, eb.v); }
	});
	Object.keys(a).forEach(function (k) { if (!b[k]) { push(a[k], a[k].v, undefined); } });
	return { total: total, rows: rows };
};

/////////////////////////////////////////////////////////////////////////////
// Panel de grupo (RPG Maker): oro, personajes, inventario con nombres
/////////////////////////////////////////////////////////////////////////////
function rmDb(kind) { return kind === "weapon" ? W.$dataWeapons : kind === "armor" ? W.$dataArmors : W.$dataItems; }
A.rmParty = function () {
	if (!isRM() || !W.$gameParty || !W.$gameActors) { return null; }
	var P = W.$gameParty;
	var actors = P.members().map(function (a) {
		return { id: a.actorId(), name: a.name(), level: a.level, hp: a.hp, mhp: a.mhp, mp: a.mp, mmp: a.mmp,
		         tp: Math.round(a.tp), exp: a.currentExp ? a.currentExp() : 0 };
	});
	var inv = [];
	[["item", P._items], ["weapon", P._weapons], ["armor", P._armors]].forEach(function (d) {
		var db = rmDb(d[0]) || [];
		for (var i = 1; i < db.length; i++) {
			if (!db[i] || !db[i].name) { continue; }
			inv.push({ kind: d[0], id: i, name: db[i].name, count: (d[1] && d[1][i]) || 0 });
		}
	});
	return { gold: P.gold(), maxGold: P.maxGold ? P.maxGold() : 99999999, actors: actors, inv: inv };
};
A.rmSetGold = function (n) {
	var P = W.$gameParty;
	bypass = true;
	try { P.gainGold(Number(n) - P.gold()); } finally { bypass = false; }
	return P.gold();
};
A.rmSetItem = function (kind, id, count) {
	var item = (rmDb(kind) || [])[id], P = W.$gameParty;
	if (!item) { return -1; }
	bypass = true;
	try { P.gainItem(item, Number(count) - P.numItems(item)); } finally { bypass = false; }
	return P.numItems(item);
};
A.rmSetActor = function (id, field, value) {
	var a = W.$gameActors.actor(id), v = Number(value);
	if (!a || !(v === v)) { return false; }
	bypass = true;
	try {
		if (field === "level") { a.changeLevel(Math.max(1, Math.floor(v)), false); }
		else if (field === "exp") { a.changeExp(Math.max(0, Math.floor(v)), false); }
		else if (field === "hp") { a.setHp(v); }
		else if (field === "mp") { a.setMp(v); }
		else if (field === "tp") { a.setTp(v); }
		else { return false; }
		a.refresh();
	} finally { bypass = false; }
	return true;
};

A.dispose = function () { timers.forEach(clearInterval); timers = []; return true; };

A.setLang = function (l) { A.lang = l === "en" ? "en" : "es"; return A.lang; };

// Punto único de entrada desde C#: devuelve siempre un string JSON

/////////////////////////////////////////////////////////////////////////////
// Dónde se usa una variable/interruptor (RPG Maker MV/MZ): eventos comunes, mapas y tropas,
// con las líneas de diálogo de alrededor (que en un juego traducido ya están en tu idioma).
/////////////////////////////////////////////////////////////////////////////
var mapCache = {};
function loadMap(id) {
	if (id in mapCache) { return mapCache[id]; }
	var m = null;
	try {
		var x = new XMLHttpRequest();
		x.open("GET", "data/Map" + ("000" + id).slice(-3) + ".json", false);
		x.overrideMimeType("application/json");
		x.send();
		if (x.status === 200 || x.status === 0) { m = JSON.parse(x.responseText); }
	} catch (e) { m = null; }
	mapCache[id] = m;
	return m;
}
var OPS_SET = ["=", "+=", "-=", "×=", "÷=", "%="];
var OPS_CMP = ["==", "≥", "≤", ">", "<", "≠"];
function cleanText(t) {
	return String(t).replace(/\\[A-Za-z]+\[[^\]]*\]/g, "").replace(/\\[{}.|!><^$]/g, "").trim();
}
// Diálogo cercano: hasta 2 líneas antes y 2 después (Mostrar texto y elecciones)
function nearText(list, i) {
	var before = [], after = [], j, c;
	for (j = i - 1; j >= 0 && j >= i - 15 && before.length < 2; j--) {
		c = list[j];
		if (c.code === 401) { before.unshift(cleanText(c.parameters[0])); }
		else if (c.code === 102) { before.unshift("[" + c.parameters[0].map(cleanText).join(" / ") + "]"); }
	}
	for (j = i + 1; j < list.length && j <= i + 15 && after.length < 2; j++) {
		c = list[j];
		if (c.code === 401) { after.push(cleanText(c.parameters[0])); }
		else if (c.code === 102) { after.push("[" + c.parameters[0].map(cleanText).join(" / ") + "]"); }
	}
	return before.concat(after).filter(function (x) { return x.length > 0; });
}
function operand122(p) {
	switch (p[3]) {
		case 0: return String(p[4]);
		case 1: return "V" + p[4];
		case 2: return "rand(" + p[4] + "~" + p[5] + ")";
		case 4: return "script: " + String(p[4]).substr(0, 40);
		default: return "…";
	}
}
function scanList(list, kind, id, where, out) {
	if (!list) { return; }
	var reV = new RegExp("\\$gameVariables\\.(value|setValue)\\(\\s*" + id + "\\s*[,)]");
	var reS = new RegExp("\\$gameSwitches\\.(value|setValue)\\(\\s*" + id + "\\s*[,)]");
	for (var i = 0; i < list.length; i++) {
		var c = list[i], p = c.parameters || [], what = null;
		if (kind === "var") {
			if (c.code === 122 && id >= p[0] && id <= p[1]) { what = OPS_SET[p[2]] + " " + operand122(p); }
			else if (c.code === 122 && p[3] === 1 && p[4] === id) { what = L("se lee para V", "read into V") + p[0]; }
			else if (c.code === 111 && p[0] === 1 && p[1] === id) { what = L("si ", "if ") + "V" + id + " " + OPS_CMP[p[4]] + " " + (p[2] === 0 ? p[3] : "V" + p[3]); }
			else if (c.code === 111 && p[0] === 1 && p[2] === 1 && p[3] === id) { what = L("se compara con V", "compared with V") + p[1]; }
			else if ((c.code === 355 || c.code === 655) && reV.test(p[0])) { what = "script: " + String(p[0]).trim().substr(0, 60); }
		} else {
			if (c.code === 121 && id >= p[0] && id <= p[1]) { what = "= " + (p[2] === 0 ? "ON" : "OFF"); }
			else if (c.code === 111 && p[0] === 0 && p[1] === id) { what = L("si ", "if ") + "S" + id + " " + (p[2] === 0 ? "ON" : "OFF"); }
			else if ((c.code === 355 || c.code === 655) && reS.test(p[0])) { what = "script: " + String(p[0]).trim().substr(0, 60); }
		}
		if (what !== null) { out.push({ where: where, line: i + 1, what: what, text: nearText(list, i) }); }
	}
}
function pageCond(cnd, kind, id, where, out) {
	if (!cnd) { return; }
	if (kind === "var" && cnd.variableValid && cnd.variableId === id) {
		out.push({ where: where, line: 0, what: L("condición de página: V", "page condition: V") + id + " ≥ " + cnd.variableValue, text: [] });
	}
	if (kind === "sw" && ((cnd.switch1Valid && cnd.switch1Id === id) || (cnd.switch2Valid && cnd.switch2Id === id))) {
		out.push({ where: where, line: 0, what: L("condición de página: S", "page condition: S") + id + " ON", text: [] });
	}
}
A.varUsage = function (kind, id, limit) {
	if (!isRM()) { return { supported: false, rows: [] }; }
	limit = limit || 200;
	var out = [];
	(W.$dataCommonEvents || []).forEach(function (ce) {
		if (!ce) { return; }
		var where = L("EC ", "CE ") + ce.id + (ce.name ? " (" + ce.name + ")" : "");
		if (kind === "sw" && ce.trigger > 0 && ce.switchId === id) {
			out.push({ where: where, line: 0, what: L("activa el evento común (", "triggers the common event (") + (ce.trigger === 2 ? L("paralelo", "parallel") : L("automático", "autorun")) + ")", text: [] });
		}
		scanList(ce.list, kind, id, where, out);
	});
	(W.$dataTroops || []).forEach(function (t) {
		if (!t) { return; }
		(t.pages || []).forEach(function (pg, pi) {
			scanList(pg.list, kind, id, L("Tropa ", "Troop ") + t.id + (t.name ? " (" + t.name + ")" : "") + " · " + L("pág. ", "page ") + (pi + 1), out);
		});
	});
	var infos = W.$dataMapInfos || [], maps = 0;
	for (var mi = 1; mi < infos.length && out.length < limit; mi++) {
		if (!infos[mi]) { continue; }
		var map = loadMap(mi);
		if (!map || !map.events) { continue; }
		maps++;
		map.events.forEach(function (ev) {
			if (!ev) { return; }
			(ev.pages || []).forEach(function (pg, pi) {
				var where = L("Mapa ", "Map ") + mi + " (" + (infos[mi].name || "") + ") · EV" + ev.id + (ev.name ? " " + ev.name : "") + " · " + L("pág. ", "page ") + (pi + 1);
				pageCond(pg.conditions, kind, id, where, out);
				scanList(pg.list, kind, id, where, out);
			});
		});
	}
	return { supported: true, total: out.length, rows: out.slice(0, limit), maps: maps };
};

A.call = function (method, args) {
	var r = A[method].apply(A, args || []);
	return JSON.stringify(r === undefined ? null : r);
};

hookRM();
W.__wct = A;
})();
