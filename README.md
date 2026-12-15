<p align="center">
  <img src="docs/logo.png" width="72" alt="Web CT Engine">
</p>

<h1 align="center">Web CT Engine</h1>

<p align="center">
  <b>A Cheat Engine–style scanner and cheat table for games that run on a scripting engine:</b><br>
  RPG Maker MV/MZ · RPG Maker XP/VX/VX Ace · TyranoScript · Twine (SugarCube) · Ren'Py · NW.js / Electron / HTML
</p>

<p align="center">
  <a href="#english">English</a> · <a href="#español">Español</a>
</p>

---

## English

### Why

Cheat Engine reads raw process memory. That works, but on scripted engines it is painful: values live inside a JavaScript/Ruby/Python heap, they move around, RPG Maker VX Ace stores your 100 gold as `201`, and parallel events keep putting things back (*"I set HP to 999 and it reverts"*).

Web CT Engine talks to the **engine itself** instead. You search for the number you see on screen, you get readable names (`Variable 25 · HP Yuu`, `Gold`, `Twilight · hp`, `$love.rin`, `f.intro.trust`), freezing actually beats the game's own events, and the Monitor tells you **which event changed what** (`CE 6 (HP drain) · line 1`).

### Supported games

| Engine | How Web CT connects | Variables tab | Monitor shows the source as |
|---|---|---|---|
| **RPG Maker MV / MZ** | debug port added to `package.json` (`chromium-args`) | variables & switches with names | exact common / map event |
| **RPG Maker XP / VX / VX Ace** | Ruby bridge `WebCT_Scripts.dat` + the `Scripts=` line of `Game.ini` (works with encrypted `.rgssad/.rgss2a/.rgss3a` too) | variables & switches with names | common / map event and line |
| **TyranoScript** | debug port in `package.json` | `f`, `sf`, `tf` (nested) | `file.ks:line` |
| **Twine · SugarCube** | `.html` opened in Edge/Chrome with its own profile (or NW.js builds) | `$variables`, `_temporary` | passage |
| **Ren'Py 7 / 8** | Python bridge `webct_bridge.py` + `.rpy` in `game/` | `store`, `persistent` | `file.rpy:line` |
| **Other NW.js / Electron / HTML** | debug port | — (generic scanner) | table paths |

**Not supported:** native engines (Wolf RPG Editor, Unity, Unreal, KiriKiri…) → use regular Cheat Engine. Games packed into a single protected `.exe` (Enigma Virtual Box, etc.) can't take the port/bridge. Twine Harlowe works only through the generic scanner.

### Features

- **Scanner**: first scan (exact, unknown, greater/less, between, text, true/false) and next scans (changed, unchanged, increased, decreased, increased/decreased by…). Results come with readable labels. Scans run **in small slices**, so the game keeps running and you see the progress even on huge games.
- **Cheat table** per game, Cheat Engine style:
  - **values**: edit in place and **freeze** (beats parallel events; survives loading a save, changing passage and F5);
  - **scripts** with `[ENABLE]` / `[DISABLE]` sections (checkbox toggles them) or one-shot scripts; re-applied on reconnect and when the game reloads;
  - collapsible **groups** ("activate children with the group", "hide children while off");
  - **`.wcte` files**: the table plus the game it belongs to. Associate the extension and double-click a table: Web CT tells you which game it's for and offers to launch it, or to point to it if it moved. Everything loads disabled; foreign tables are validated and you're warned if they contain scripts.
- **Variables** per engine, with filter and freeze. On RPG Maker:
  - a **Meaning** column: name variables yourself (saved per game and inside `.wcte` tables), or get an automatic meaning from the built-in **offline glossary** of common Japanese terms (好感度 → affection, 所持金 → money…), or from **optional** Google/DeepL translation;
  - **Where it's used**: select a variable or switch to see which common events, maps and troops change or check it, with the surrounding (already translated) dialogue.
- **Send between tabs**: right-click in the Cheat table, Scanner or Variables (multi-select with Ctrl/Shift) → *Add to cheat table*, *Watch in Monitor*, *Send to Compare*. Double-click a variable to add it to the table.
- **Party** (RPG Maker MV/MZ/XP/VX/VX Ace): gold, actors (level, HP, MP, TP, EXP) and the full inventory with database names.
- **Monitor**: who changed what, in every engine, including the game's *blocked attempts* to change a frozen value. *Watched only* shows just your table paths and the ones you sent to it.
- **Compare A/B**: snapshot A → do something in game → snapshot B → list of what changed. With *Sent only*, it lists just the paths you sent, changed (≠) or not (=).
- **Console** inside the game (JavaScript; Python on Ren'Py; Ruby on RPG Maker XP/VX/VX Ace) with per-engine examples and "Save as script" to send it to the table.
- **Games list** with engine detection, Locale Emulator support, game verification by exe/folder, auto-reconnect.
- English / Spanish UI, dark Fluent theme.

### How it works

Web CT never attaches to the process or reads memory. It opens a local channel to the engine and injects a small agent:

```
            ┌──────────── Chrome DevTools Protocol (127.0.0.1:9222) ────────────┐
Web CT ─────┤  NW.js / Electron / Edge-Chrome  →  JS agent (window.__wct)      │  MV/MZ, Tyrano, SugarCube, HTML
            ├──────────── line-delimited JSON over TCP (127.0.0.1) ─────────────┤
            │  Ren'Py  →  webct_bridge.py (runs on Ren'Py's main thread)        │
            │  RGSS    →  WebCT_Scripts.dat (Ruby; Winsock via Win32API,         │
            │             served once per frame from Graphics.update)           │
            └────────────────────────────────────────────────────────────────────┘
```

All three agents expose the same API (scan, read/write, freeze, vars, monitor, snapshot/diff, party, eval), so the UI is identical for every engine.

**What it changes in your game.** By default it's undone **automatically**: NW.js gets its `package.json` back as soon as the game opens the port, and the Ren'Py/RGSS bridges are removed when the game closes (Settings → *Restore games automatically*). You can also undo it any time with **"Restore original"**:

- **NW.js** (RPG Maker MV/MZ, Tyrano…): only `chromium-args` in `package.json` (backup `package.json.wct.bak`). Some NW.js versions show their default page when given command-line arguments, so the port goes there instead.
- **RPG Maker XP/VX/VX Ace**: adds `WebCT_Scripts.dat` (bridge + loader for the original scripts) and changes only the `Scripts=` line of `Game.ini` (backup `Game.ini.wct.bak`). `Data/` and the encrypted archive are not touched; the original scripts are loaded with `load_data` exactly like the game would.
- **Ren'Py**: copies `webct_bridge.py` and `zz_webct_bridge.rpy` into `game/`; restoring deletes them along with their `.rpyc/.pyc`.
- **HTML / Twine**: nothing; it opens in Edge/Chrome with a separate profile (`%APPDATA%\WebCTEngine\browser`).

### Security

- **Nothing leaves your PC** unless you turn on name translation. Every channel listens on `127.0.0.1` only, and Web CT has no telemetry or update checks. The optional Google/DeepL translation (off by default, asks every time) sends **only variable/switch names**, never values or game data, and caches the result.
- **The Ren'Py and RGSS bridges require authentication.** A random per-user key is created in `%APPDATA%\WebCTEngine\bridge.key` and written into the bridge when the game is prepared. Each connection gets a challenge and must answer `HMAC-SHA256(key, challenge:port)`; the key itself is never sent, and an answer only works for that port. This stops web pages and random programs from driving the game through the bridge. It does **not** stop another program running as your Windows user: it could read the key file, like it could read anything else of yours.
- The NW.js/Chromium debug port can't take a password (that's how Chromium works). It's local-only and, with automatic restore (on by default), it only exists while the game you launched from Web CT is running.
- Paths sent to the agents are validated, and shared `.wcte` tables are sanitized on load and start disabled.
- **Scripts are real code** running inside the game with the game's permissions (file access included). Read scripts from tables you didn't write before enabling them — same rule as Cheat Engine `.CT` tables. Web CT warns you when a table contains scripts.

### Download

Grab the latest build from **[Releases](https://github.com/JAVCIF/web_ct_engine/releases)**:

- `WebCTEngine_vX.Y.Z.zip` — small, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- `WebCTEngine_vX.Y.Z_portable.zip` — self-contained, nothing to install.

Requirements: Windows 10/11 x64.

### Quick start

1. **Games** → drop a `Game.exe`, an `.html` or the game folder.
2. **Launch** from Web CT (tick *Locale Emulator* for Japanese games). The engine is detected and the port/bridge is set up.
3. **Scanner** → type the value you see → do something in game → *Next scan*. Add results to the **Cheat table**, freeze or edit them.
4. Save your table as `.wcte` to reuse or share it.

### How freezing works (and when to use a script instead)

| Engine | Frozen value is… |
|---|---|
| RPG Maker MV/MZ, Tyrano, SugarCube, HTML | **intercepted**: the game's write is blocked the moment it happens. If the game replaces the whole object (load a save, start a battle, change passage) it's re-frozen within ~200 ms. |
| RPG Maker XP/VX/VX Ace — variables & switches | **intercepted** (`Game_Variables#[]=`, `Game_Switches#[]=`), with the exact event that tried to change it. |
| RPG Maker XP/VX/VX Ace — everything else (`@hp`, `@gold`, …) | **put back at the end of every frame**. The game can still see the changed value inside that frame. |
| Ren'Py | **put back after every statement** (Python can't intercept an assignment). |

Rows you tick in the cheat table stay ticked: if the game takes the value back (title screen, reload, new objects), Web CT freezes it again with your value as soon as it exists.

> **RPG Maker XP/VX/VX Ace — HP in battle:** freezing `@hp` is not enough. If a hit leaves HP at 0, the game checks for death in that same frame, before the value is put back, and the actor dies anyway. Use the **"God mode"** script example instead (it hooks `hp=`, so HP never drops).

### Scripts

```js
[ENABLE]
// runs when you tick the box
window.__myBackup = window.__myBackup || Game_Party.prototype.consumeItem;   // keep the original ONCE
Game_Party.prototype.consumeItem = function (item) { };                      // replace it

[DISABLE]
// runs when you untick it
Game_Party.prototype.consumeItem = window.__myBackup;                        // restore
```

Same idea in Ruby (RPG Maker XP/VX/VX Ace) or Python (Ren'Py). Without sections the script runs once. Built-in examples:

| Engine | Examples |
|---|---|
| RPG Maker MV/MZ | max gold, all items ×99, items not consumed, god mode, walk through walls, speed x2, no encounters, switch/variable, level 99 |
| RPG Maker XP/VX/VX Ace (Ruby) | max gold, all items ×99, god mode, walk through walls, speed x2, no encounters, switch/variable, level 99, party data |
| TyranoScript | set an `f`, unlock with `sf`, keep a variable while active, dump all `f` |
| Twine · SugarCube | set a variable, go to a passage, keep a variable while active |
| Ren'Py (Python) | set a variable, unlock gallery (`persistent`), skip unseen text, list variables |

### Build

```
dotnet build WebCTEngine.slnx -c Release
dotnet publish src/WebCTEngine.App -c Release -o publish
dotnet publish src/WebCTEngine.App -c Release -o publish-portable -p:SelfContained=true -p:EnableCompressionInSingleFile=true
```

C# / WPF on .NET 10. Tests (no UI): `tests/run_all.sh` runs the core and JS agent against simulated games in headless Chrome (`tests/CoreSmoke`, `tests/AgentSmoke`), the Ren'Py bridge against a simulated Ren'Py (`tests/renpy/test_bridge.py`) and the RGSS bridge against a simulated RGSS player (`tests/RgssSmoke`, needs Ruby). GitHub Actions runs them on every push. UI texts live in `tools/strings.py` (`python tools/gen_strings.py` regenerates the XAML dictionaries).

### Notes

- Web CT can't hook a game that is already running without the port/bridge; it offers to relaunch it.
- A Steam "verify files" may undo the patch; just launch again from Web CT.
- Use it on single-player games. Inspired by Cheat Engine and [Lucid-Engine](https://github.com/Galactic647/Lucid-Engine).

### License

[MIT](LICENSE) © JAVCIF

---

## Español

### Por qué

Cheat Engine lee la memoria del proceso. Funciona, pero en motores con scripts es un martirio: los valores viven dentro de JavaScript/Ruby/Python, se mueven, RPG Maker VX Ace guarda tus 100 de oro como `201` y los eventos paralelos devuelven todo a su sitio (*"le pongo 999 de HP y vuelve"*).

Web CT Engine habla con el **motor**. Buscas el número que ves en pantalla, ves nombres legibles (`Variable 25 · HP Yuu`, `Oro`, `Twilight · hp`, `$love.rin`, `f.intro.trust`), el congelado le gana a los eventos del juego y el Monitor te dice **qué evento cambió qué** (`EC 6 (Bajar HP) · línea 1`).

### Juegos que sirven

| Motor | Conexión | Pestaña Variables | Origen en el Monitor |
|---|---|---|---|
| **RPG Maker MV / MZ** | puerto en `package.json` (`chromium-args`) | variables e interruptores con nombre | evento común / de mapa exacto |
| **RPG Maker XP / VX / VX Ace** | puente Ruby `WebCT_Scripts.dat` + línea `Scripts=` de `Game.ini` (también con juegos cifrados `.rgssad/.rgss2a/.rgss3a`) | variables e interruptores con nombre | evento común / de mapa y línea |
| **TyranoScript** | puerto en `package.json` | `f`, `sf`, `tf` (anidadas) | `archivo.ks:línea` |
| **Twine · SugarCube** | `.html` en Edge/Chrome con perfil propio (o versiones NW.js) | `$variables`, `_temporales` | pasaje |
| **Ren'Py 7 / 8** | puente `webct_bridge.py` + `.rpy` en `game/` | `store`, `persistent` | `archivo.rpy:línea` |
| **Otros NW.js / Electron / HTML** | puerto | — (escáner genérico) | rutas de la tabla |

**No sirven:** motores nativos (Wolf RPG Editor, Unity, Unreal, KiriKiri…) → Cheat Engine normal. Juegos empaquetados en un solo `.exe` protegido (Enigma Virtual Box, etc.). Twine Harlowe solo con el escáner genérico.

### Funciones

- **Escáner**: primera búsqueda (exacto, desconocido, mayor/menor, entre, texto, sí/no) y siguientes (cambió, no cambió, aumentó, disminuyó, aumentó/disminuyó en…), con nombres legibles. Busca **por partes**: el juego sigue corriendo y ves el avance aunque el juego sea enorme.
- **Tabla de trucos** por juego, estilo Cheat Engine: valores editables y **congelables**; **scripts** con `[ENABLE]`/`[DISABLE]` o de un solo uso; **grupos** plegables; archivos **`.wcte`** con doble clic que te dicen para qué juego son y te ofrecen abrirlo o reconfigurarlo.
- **Variables** por motor, con filtro y congelado. En RPG Maker:
  - columna **Significado**: ponle nombre tú (se guarda por juego y en las `.wcte`), o deja que lo rellene el **glosario sin conexión** de términos japoneses (好感度 → afecto, 所持金 → dinero…) o la traducción **opcional** con Google/DeepL;
  - **Dónde se usa**: al seleccionar una variable o interruptor ves qué eventos comunes, mapas y tropas la cambian o la comprueban, con el diálogo de alrededor (ya traducido).
- **Enviar entre pestañas**: clic derecho en la Tabla, el Escáner o Variables (varias filas con Ctrl/Shift) → *Agregar a la tabla*, *Vigilar en el Monitor*, *Llevar al Comparador*. Doble clic en una variable la agrega a la tabla.
- **Grupo** (RPG Maker MV/MZ/XP/VX/VX Ace): oro, personajes e inventario con nombres.
- **Monitor**: quién cambió qué en todos los motores, incluidos los intentos bloqueados.
- **Comparar A/B**: foto A → haces algo → foto B → lo que cambió.
- **Consola** dentro del juego (JavaScript; Python en Ren'Py; Ruby en RPG Maker XP/VX/VX Ace) con ejemplos por motor.
- **Juegos**: detección de motor, Locale Emulator, verificación por .exe/carpeta, reconexión automática.
- Interfaz en español / inglés, tema oscuro.

### Cómo funciona

Web CT no se cuelga del proceso ni lee memoria: abre un canal local (`127.0.0.1`) con el motor y le inyecta un agente. En los juegos web usa Chrome DevTools Protocol; en Ren'Py y RGSS, un puente propio por TCP que atiende desde el hilo principal del juego (en RGSS, una vez por fotograma desde `Graphics.update`). Los tres agentes tienen la misma API, así que la interfaz es igual para todos.

**Qué toca en el juego.** Por defecto se deshace **solo**: NW.js recupera su `package.json` en cuanto el juego abre el puerto, y los puentes de Ren'Py/RGSS se quitan al cerrar el juego (Ajustes → *Restaurar los juegos automáticamente*). También puedes deshacerlo cuando quieras con **«Restaurar original»**:

- **NW.js** (MV/MZ, Tyrano…): solo `chromium-args` en `package.json` (respaldo `package.json.wct.bak`).
- **RPG Maker XP/VX/VX Ace**: agrega `WebCT_Scripts.dat` y cambia solo la línea `Scripts=` de `Game.ini` (respaldo `Game.ini.wct.bak`). No toca `Data/` ni el archivo cifrado.
- **Ren'Py**: copia `webct_bridge.py` y `zz_webct_bridge.rpy` a `game/`.
- **HTML / Twine**: nada; se abre en Edge/Chrome con un perfil aparte.

### Seguridad

- **Nada sale de tu PC** salvo que actives la traducción de nombres: todo escucha solo en `127.0.0.1` y Web CT no tiene telemetría. La traducción opcional con Google/DeepL (desactivada por defecto y pregunta cada vez) envía **solo los nombres** de variables e interruptores, nunca valores ni datos del juego, y guarda el resultado.
- **Los puentes de Ren'Py y RGSS piden autenticación:** una clave aleatoria por usuario (`%APPDATA%\WebCTEngine\bridge.key`) se escribe en el puente al preparar el juego. Cada conexión recibe un reto y debe responder `HMAC-SHA256(clave, reto:puerto)`: la clave nunca viaja y la respuesta solo vale para ese puerto. Eso frena a páginas web y programas cualesquiera; **no** frena a otro programa que corra con tu usuario de Windows, que podría leer el archivo de la clave igual que cualquier otro archivo tuyo.
- El puerto de NW.js/Chromium no admite clave (así es Chromium). Es solo local y, con la restauración automática (activada por defecto), solo existe mientras corre el juego que abriste desde Web CT.
- Las rutas se validan y las tablas `.wcte` ajenas se revisan al abrirlas y arrancan desactivadas.
- **Los scripts son código de verdad** con los permisos del juego (incluido acceso a archivos): lee los scripts de tablas ajenas antes de activarlos, igual que con las tablas `.CT` de Cheat Engine. Web CT avisa cuando una tabla trae scripts.

### Cómo funciona el congelado (y cuándo usar un script)

| Motor | El valor congelado… |
|---|---|
| RPG Maker MV/MZ, Tyrano, SugarCube, HTML | **se intercepta**: la escritura del juego se bloquea en el momento. Si el juego reemplaza el objeto entero (cargar partida, empezar batalla, cambiar de pasaje) se vuelve a congelar en ~200 ms. |
| RPG Maker XP/VX/VX Ace — variables e interruptores | **se intercepta** (`Game_Variables#[]=`, `Game_Switches#[]=`), con el evento exacto que intentó cambiarlo. |
| RPG Maker XP/VX/VX Ace — todo lo demás (`@hp`, `@gold`…) | **se repone al final de cada fotograma**. Dentro de ese fotograma el juego todavía puede ver el valor cambiado. |
| Ren'Py | **se repone después de cada sentencia** (Python no permite interceptar una asignación). |

Las filas que marcas en la tabla siguen marcadas: si el juego «reclama» el valor (pantalla de título, recarga, objetos nuevos), Web CT lo vuelve a congelar con tu valor en cuanto existe.

> **RPG Maker XP/VX/VX Ace — HP en batalla:** congelar `@hp` no basta. Si un golpe deja el HP en 0, el juego comprueba la muerte en ese mismo fotograma, antes de que se reponga el valor, y el personaje muere igual. Usa el ejemplo de script **«Modo dios»** (intercepta `hp=`, así el HP nunca baja).

### Descarga y uso

Bájalo de **[Releases](https://github.com/JAVCIF/web_ct_engine/releases)** (normal con .NET 10 Desktop Runtime, o *portable* sin instalar nada). Windows 10/11 x64.

1. **Juegos** → arrastra el `Game.exe`, el `.html` o la carpeta.
2. **Abrir** desde Web CT (marca *Locale Emulator* en juegos japoneses).
3. **Escáner** → escribe el valor que ves → haz algo en el juego → *Siguiente*. Manda los resultados a la **Tabla**, congélalos o edítalos.
4. Guarda la tabla como `.wcte` para reusarla o compartirla.

Compilar y pruebas: ver la sección [Build](#build).

### Licencia

[MIT](LICENSE) © JAVCIF
