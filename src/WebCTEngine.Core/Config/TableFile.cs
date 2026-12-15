using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebCTEngine.Core.Config;

public sealed class TableGameInfo
{
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Kind { get; set; } = "";
}

/// <summary>Archivo de tabla de trucos (.wcte): el juego para el que se hizo + sus entradas.</summary>
public sealed class TableFile
{
    public const string Extension = ".wcte";
    public string Format { get; set; } = "wcte";
    public int Version { get; set; } = 1;
    public string App { get; set; } = "Web CT Engine";
    public DateTime Saved { get; set; } = DateTime.Now;
    public TableGameInfo Game { get; set; } = new();
    public List<CheatEntry> Entries { get; set; } = [];
    /// <summary>Nombres puestos por el usuario a variables/interruptores ("var:25" → "HP de Yuu").</summary>
    public Dictionary<string, string>? Names { get; set; }

    [JsonIgnore] public int ScriptCount => Entries.Count(e => e.IsScript);
    [JsonIgnore] public int InvalidSkipped { get; private set; }

    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public void Save(string path)
    {
        Saved = DateTime.Now;
        // Al guardar no se conserva lo "activado": al abrir, todo arranca apagado (como Cheat Engine)
        var copy = Entries.Select(Clone).ToList();
        foreach (var e in copy) { e.Active = false; e.Frozen = false; }
        var file = new TableFile { Game = Game, Entries = copy, Saved = Saved, Names = Names is { Count: > 0 } ? Names : null };
        File.WriteAllText(path, JsonSerializer.Serialize(file, Opt));
    }

    /// <summary>Lee un .wcte (o un .wct.json antiguo: lista simple de entradas) y lo valida.</summary>
    public static TableFile Load(string path)
    {
        string text = File.ReadAllText(path);
        TableFile file;
        using (var doc = JsonDocument.Parse(text))
        {
            file = doc.RootElement.ValueKind == JsonValueKind.Array
                ? new TableFile { Entries = JsonSerializer.Deserialize<List<CheatEntry>>(text, Opt) ?? [] }
                : JsonSerializer.Deserialize<TableFile>(text, Opt) ?? new TableFile();
        }
        file.Sanitize();
        return file;
    }

    /// <summary>
    /// Nada de un archivo ajeno se usa tal cual: rutas validadas y re-serializadas, tipos
    /// conocidos, textos acotados, padres existentes, ids nuevos y todo desactivado.
    /// </summary>
    public void Sanitize()
    {
        var ok = new List<CheatEntry>();
        var idMap = new Dictionary<string, string>();
        int skipped = 0;
        foreach (var e in Entries ?? [])
        {
            if (e is null) { skipped++; continue; }
            e.Kind = e.Kind is CheatKind.Script or CheatKind.Group ? e.Kind : CheatKind.Value;
            if (e.IsValue)
            {
                if (!GamePath.TryCreate(e.PathJson, out var gp)) { skipped++; continue; }
                e.PathJson = gp.Json;
                e.Code = null;
            }
            else
            {
                e.PathJson = "[]";
                e.FrozenValue = null;
            }
            if (e.IsScript && (e.Code is null || e.Code.Length > 200_000)) { skipped++; continue; }
            e.Description = (e.Description ?? "").Length > 200 ? e.Description![..200] : e.Description ?? "";
            if (e.FrozenValue is { Length: > 10_000 }) e.FrozenValue = null;
            e.Active = false;
            e.Frozen = false;
            string newId = Guid.NewGuid().ToString("N");
            if (!string.IsNullOrEmpty(e.Id)) idMap[e.Id] = newId;
            e.Id = newId;
            ok.Add(e);
        }
        var groups = new HashSet<string>(ok.Where(e => e.IsGroup).Select(e => e.Id));
        foreach (var e in ok)
        {
            e.ParentId = e.ParentId is not null && idMap.TryGetValue(e.ParentId, out var np) && groups.Contains(np) && np != e.Id ? np : null;
        }
        BreakCycles(ok);
        Entries = TableTree.Ordered(ok);
        InvalidSkipped = skipped;
        Game ??= new TableGameInfo();
        Game.Name = (Game.Name ?? "").Length > 200 ? Game.Name![..200] : Game.Name ?? "";
        Game.ExePath ??= "";
        Game.Kind ??= "";
        // Nombres: solo "var:N" / "sw:N" con textos cortos
        var names = new Dictionary<string, string>();
        foreach (var (k, v) in Names ?? [])
        {
            if (names.Count >= 10000 || v is null || !System.Text.RegularExpressions.Regex.IsMatch(k ?? "", @"^(var|sw):\d{1,6}$")) continue;
            var t = v.Trim();
            if (t.Length > 0) names[k!] = t.Length > 120 ? t[..120] : t;
        }
        Names = names;
    }

    private static void BreakCycles(List<CheatEntry> list)
    {
        var byId = list.ToDictionary(e => e.Id);
        foreach (var e in list)
        {
            var seen = new HashSet<string> { e.Id };
            var cur = e;
            while (cur.ParentId is not null && byId.TryGetValue(cur.ParentId, out var p))
            {
                if (!seen.Add(p.Id)) { e.ParentId = null; break; }
                cur = p;
            }
        }
    }

    public static CheatEntry Clone(CheatEntry e) =>
        JsonSerializer.Deserialize<CheatEntry>(JsonSerializer.Serialize(e, Opt), Opt)!;
}

/// <summary>Utilidades de árbol para la tabla (grupos y orden de visualización).</summary>
public static class TableTree
{
    /// <summary>Orden de árbol: cada grupo seguido de sus descendientes, respetando el orden original.</summary>
    public static List<CheatEntry> Ordered(IReadOnlyList<CheatEntry> list)
    {
        var ids = new HashSet<string>(list.Select(e => e.Id));
        var children = list.Where(e => e.ParentId is not null && ids.Contains(e.ParentId))
                           .GroupBy(e => e.ParentId!).ToDictionary(g => g.Key, g => g.ToList());
        var outList = new List<CheatEntry>();
        var visited = new HashSet<string>();
        void Add(CheatEntry e)
        {
            if (!visited.Add(e.Id)) return;
            outList.Add(e);
            if (children.TryGetValue(e.Id, out var ch)) foreach (var c in ch) Add(c);
        }
        foreach (var e in list.Where(e => e.ParentId is null || !ids.Contains(e.ParentId))) Add(e);
        foreach (var e in list) Add(e);   // por si quedó algo suelto
        return outList;
    }

    public static int Depth(CheatEntry e, IReadOnlyDictionary<string, CheatEntry> byId)
    {
        int d = 0;
        var cur = e;
        while (cur.ParentId is not null && byId.TryGetValue(cur.ParentId, out var p) && d < 32) { d++; cur = p; }
        return d;
    }

    public static IEnumerable<CheatEntry> Descendants(CheatEntry group, IReadOnlyList<CheatEntry> list)
    {
        foreach (var c in list.Where(x => x.ParentId == group.Id))
        {
            yield return c;
            if (c.IsGroup) foreach (var d in Descendants(c, list)) yield return d;
        }
    }

    /// <summary>¿Se ve la fila? (grupos plegados u ocultos cuando están desactivados)</summary>
    public static bool IsVisible(CheatEntry e, IReadOnlyDictionary<string, CheatEntry> byId)
    {
        var cur = e;
        int guard = 0;
        while (cur.ParentId is not null && byId.TryGetValue(cur.ParentId, out var p) && guard++ < 32)
        {
            if (p.Collapsed || (p.HideChildrenWhenOff && !p.Active)) return false;
            cur = p;
        }
        return true;
    }
}
