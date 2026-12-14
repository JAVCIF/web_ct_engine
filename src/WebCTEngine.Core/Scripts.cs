using System.Text.RegularExpressions;

namespace WebCTEngine.Core;

/// <summary>Secciones de un script al estilo Cheat Engine: [ENABLE] / [DISABLE].</summary>
public sealed record ScriptSections(string Enable, string Disable, bool Toggle)
{
    private static readonly Regex Header = new(@"^\s*\[(ENABLE|DISABLE)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public static ScriptSections Parse(string code)
    {
        var ms = Header.Matches(code ?? "");
        if (ms.Count == 0) return new(code ?? "", "", false);
        string enable = "", disable = "";
        for (int i = 0; i < ms.Count; i++)
        {
            int start = ms[i].Index + ms[i].Length;
            int end = i + 1 < ms.Count ? ms[i + 1].Index : code!.Length;
            string body = code![start..end].Trim('\r', '\n');
            if (ms[i].Groups[1].Value.Equals("ENABLE", StringComparison.OrdinalIgnoreCase)) enable += body + "\n";
            else disable += body + "\n";
        }
        return new(enable.TrimEnd(), disable.TrimEnd(), true);
    }

    public static bool IsError(string result) => result.StartsWith("✖");
}

/// <summary>Ejemplos de scripts por motor.</summary>
public sealed record ScriptTemplate(string Engine, string NameEs, string NameEn, string Code)
{
    public string Name(string lang) => lang == "en" ? NameEn : NameEs;
}

public static class ScriptTemplates
{
    /// <summary>"rm" | "rgss" | "tyrano" | "sugarcube" | "renpy" | "generic"</summary>
    public static string EngineOf(GameInfo? info) => info?.Profile switch
    {
        "rmmv" or "rmmz" => "rm",
        "rgss" => "rgss",
        "tyrano" => "tyrano",
        "sugarcube" => "sugarcube",
        "renpy" => "renpy",
        _ => "generic"
    };

    public static readonly IReadOnlyList<ScriptTemplate> All =
    [
        // ---------------------------------------------------------------- RPG Maker MV/MZ
        new("rm", "Oro máximo", "Max gold",
            "// Un solo uso: se ejecuta al marcarlo\n$gameParty.gainGold($gameParty.maxGold());"),
        new("rm", "Todos los objetos ×99", "All items ×99",
            "[$dataItems, $dataWeapons, $dataArmors].forEach(function (db) {\n  db.forEach(function (it) { if (it && it.name) $gameParty.gainItem(it, 99); });\n});"),
        new("rm", "No gastar objetos", "Items are not consumed",
            "[ENABLE]\n// Guarda la función original una sola vez y la reemplaza\nwindow.__wctConsume = window.__wctConsume || Game_Party.prototype.consumeItem;\nGame_Party.prototype.consumeItem = function (item) { };\n\n[DISABLE]\nif (window.__wctConsume) Game_Party.prototype.consumeItem = window.__wctConsume;"),
        new("rm", "Modo dios (HP/MP del grupo no bajan)", "God mode (party HP/MP never drop)",
            "[ENABLE]\nwindow.__wctSetHp = window.__wctSetHp || Game_BattlerBase.prototype.setHp;\nwindow.__wctSetMp = window.__wctSetMp || Game_BattlerBase.prototype.setMp;\nGame_BattlerBase.prototype.setHp = function (hp) {\n  if (this.isActor && this.isActor()) hp = this.mhp;\n  window.__wctSetHp.call(this, hp);\n};\nGame_BattlerBase.prototype.setMp = function (mp) {\n  if (this.isActor && this.isActor()) mp = this.mmp;\n  window.__wctSetMp.call(this, mp);\n};\n$gameParty.members().forEach(function (a) { a.recoverAll(); });\n\n[DISABLE]\nGame_BattlerBase.prototype.setHp = window.__wctSetHp;\nGame_BattlerBase.prototype.setMp = window.__wctSetMp;"),
        new("rm", "Atravesar paredes", "Walk through walls",
            "[ENABLE]\n$gamePlayer.setThrough(true);\n\n[DISABLE]\n$gamePlayer.setThrough(false);"),
        new("rm", "Velocidad x2", "Speed x2",
            "[ENABLE]\n$gamePlayer.setMoveSpeed(5);\n\n[DISABLE]\n$gamePlayer.setMoveSpeed(4);"),
        new("rm", "Sin encuentros aleatorios", "No random encounters",
            "[ENABLE]\nwindow.__wctEnc = window.__wctEnc || Game_Player.prototype.canEncounter;\nGame_Player.prototype.canEncounter = function () { return false; };\n\n[DISABLE]\nGame_Player.prototype.canEncounter = window.__wctEnc;"),
        new("rm", "Cambiar switch y variable", "Set a switch and a variable",
            "// Cambia los números por los IDs de tu juego (pestaña Variables)\n$gameSwitches.setValue(10, true);\n$gameVariables.setValue(25, 999);"),
        new("rm", "Subir a todos al nivel 99", "Everyone to level 99",
            "$gameParty.members().forEach(function (a) { a.changeLevel(99, false); a.recoverAll(); });"),

        // ---------------------------------------------------------------- RPG Maker XP / VX / VX Ace (Ruby)
        new("rgss", "Oro máximo", "Max gold",
            "# Ruby dentro del juego. Un solo uso: se ejecuta al marcarlo\n$game_party.gain_gold(9999999)"),
        new("rgss", "Todos los objetos ×99", "All items ×99",
            "[$data_items, $data_weapons, $data_armors].each_with_index do |db, k|\n  db.each do |it|\n    next if it.nil? || it.name.to_s.empty?\n    if defined?(RPG::BaseItem) then $game_party.gain_item(it, 99)   # VX / VX Ace\n    elsif k == 0 then $game_party.gain_item(it.id, 99)              # XP\n    elsif k == 1 then $game_party.gain_weapon(it.id, 99)\n    else $game_party.gain_armor(it.id, 99)\n    end\n  end\nend\nnil"),
        new("rgss", "Modo dios (HP del grupo no baja)", "God mode (party HP never drops)",
            "[ENABLE]\n$wct_god = true\nclass Game_Battler\n  unless method_defined?(:wct_god_hp=)\n    alias_method :wct_god_hp=, :hp=\n    def hp=(v)\n      v = (respond_to?(:mhp) ? mhp : maxhp) if $wct_god && is_a?(Game_Actor)\n      self.wct_god_hp = v\n    end\n  end\nend\n($game_party.respond_to?(:members) ? $game_party.members : $game_party.actors).each { |a| a.recover_all }\nnil\n\n[DISABLE]\n$wct_god = false"),
        new("rgss", "Atravesar paredes", "Walk through walls",
            "[ENABLE]\n$game_player.instance_variable_set('@through', true)\n\n[DISABLE]\n$game_player.instance_variable_set('@through', false)"),
        new("rgss", "Velocidad x2", "Speed x2",
            "[ENABLE]\n$game_player.instance_variable_set('@move_speed', 5)\n\n[DISABLE]\n$game_player.instance_variable_set('@move_speed', 4)"),
        new("rgss", "Sin encuentros aleatorios", "No random encounters",
            "[ENABLE]\n$game_system.encounter_disabled = true\n\n[DISABLE]\n$game_system.encounter_disabled = false"),
        new("rgss", "Cambiar switch y variable", "Set a switch and a variable",
            "# Cambia los números por los IDs de tu juego (pestaña Variables)\n$game_switches[10] = true\n$game_variables[25] = 999\n$game_map.need_refresh = true"),
        new("rgss", "Subir a todos al nivel 99", "Everyone to level 99",
            "($game_party.respond_to?(:members) ? $game_party.members : $game_party.actors).each do |a|\n  a.respond_to?(:change_level) ? a.change_level(99, false) : a.level = 99\n  a.recover_all\nend\nnil"),
        new("rgss", "Ver datos del grupo", "Show party data",
            "$game_party.instance_variables.map { |iv| [iv, $game_party.instance_variable_get(iv)] }"),
        new("rgss", "Estructura activar/desactivar", "Enable/disable structure",
            "[ENABLE]\n# Lo que pasa al marcar la casilla (Ruby)\n\n[DISABLE]\n# Lo que pasa al desmarcarla"),

        // ---------------------------------------------------------------- TyranoScript
        new("tyrano", "Cambiar una variable f", "Set an f variable",
            "// f = variables de la partida, sf = del sistema\nTYRANO.kag.stat.f.afecto = 100;"),
        new("tyrano", "Desbloquear (variable de sistema)", "Unlock (system variable)",
            "TYRANO.kag.variable.sf.galeria_completa = true;\nif (TYRANO.kag.saveSystemVariable) TYRANO.kag.saveSystemVariable();"),
        new("tyrano", "Fijar variable mientras esté activo", "Keep a variable while active",
            "[ENABLE]\nwindow.__wctTy = setInterval(function () { TYRANO.kag.stat.f.dinero = 9999; }, 200);\n\n[DISABLE]\nclearInterval(window.__wctTy);"),
        new("tyrano", "Ver todas las variables f", "Show all f variables",
            "JSON.stringify(TYRANO.kag.stat.f, null, 2)"),

        // ---------------------------------------------------------------- Twine · SugarCube
        new("sugarcube", "Cambiar una variable", "Set a variable",
            "SugarCube.State.variables.gold = 9999;"),
        new("sugarcube", "Ir a un pasaje", "Go to a passage",
            "// Cambia el nombre por el del pasaje\nSugarCube.Engine.play(\"Inicio\");"),
        new("sugarcube", "Fijar variable mientras esté activo", "Keep a variable while active",
            "[ENABLE]\nwindow.__wctSc = setInterval(function () { SugarCube.State.variables.energy = 100; }, 200);\n\n[DISABLE]\nclearInterval(window.__wctSc);"),

        // ---------------------------------------------------------------- Ren'Py (Python)
        new("renpy", "Cambiar una variable", "Set a variable",
            "# Python dentro del juego (store)\ngold = 9999"),
        new("renpy", "Desbloquear galería (persistent)", "Unlock gallery (persistent)",
            "persistent.gallery_unlocked = True\nrenpy.save_persistent()"),
        new("renpy", "Saltar también lo no leído", "Skip unseen text too",
            "[ENABLE]\npreferences.skip_unseen = True\n\n[DISABLE]\npreferences.skip_unseen = False"),
        new("renpy", "Listar variables del juego", "List game variables",
            "sorted(k for k in vars(renpy.store) if not k.startswith('_'))[:200]"),

        // ---------------------------------------------------------------- Genérico
        new("generic", "Estructura activar/desactivar", "Enable/disable structure",
            "[ENABLE]\n// Lo que pasa al marcar la casilla\n\n[DISABLE]\n// Lo que pasa al desmarcarla"),
        new("generic", "Buscar variables globales del juego", "Find the game's globals",
            "Object.keys(window).filter(function (k) { return !/^(on|webkit)/.test(k); }).slice(0, 300)"),
    ];

    /// <summary>Plantillas del motor; las genéricas (JavaScript) solo para motores web.</summary>
    public static IEnumerable<ScriptTemplate> For(string engine) =>
        All.Where(t => t.Engine == engine || (t.Engine == "generic" && engine is not ("renpy" or "rgss")));
}
