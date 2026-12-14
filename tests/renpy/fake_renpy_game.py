import sys, types, time
renpy = types.ModuleType("renpy"); store = types.ModuleType("store")
class Persistent(object): pass
Persistent.__module__ = "renpy.persistent"
class Player(object): pass
Player.__module__ = "store"
store.persistent = Persistent(); store.persistent.clears = 2; store.persistent._internal = 9
store.gold = 616; store.name = u"Hana"; store.flags = {"met_rin": True, "route": "A"}; store.stats = [10, 20, 30]
p = Player(); p.hp = 151; p.love = 12; store.player = p
store._private = 1; store.main_menu = False
store.some_func = lambda: 1
class Prefs(object): pass
Prefs.__module__ = "renpy.preferences"
store.preferences = Prefs(); store.preferences.skip_unseen = False
renpy.save_persistent = lambda: None
store.renpy = renpy
renpy.store = store
renpy.config = types.SimpleNamespace(periodic_callbacks=[], statement_callbacks=[], basedir="/tmp/rpgame", name="Juego RenPy", window_title="x")
renpy.version_only = "8.3.0"
line = [100]
renpy.exports = types.SimpleNamespace(get_filename_line=lambda: ("script.rpy", line[0]))
sys.modules["renpy"] = renpy
sys.path.insert(0, __import__("os").path.join(__import__("os").path.dirname(__file__), "..", "..", "src", "WebCTEngine.Core", "Agent"))
import webct_bridge
webct_bridge.start(int(sys.argv[1]), sys.argv[2] if len(sys.argv) > 2 else None)
t = 0
while True:                      # "hilo principal" de Ren'Py
    time.sleep(0.05); t += 1
    for cb in renpy.config.periodic_callbacks: cb()
    if t % 4 == 0:               # una "sentencia" del juego: el HP baja
        line[0] += 1
        store.player.hp -= 1
        for cb in renpy.config.statement_callbacks: cb("say")
