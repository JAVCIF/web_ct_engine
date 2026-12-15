using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebCTEngine.Core.Config;

public static class CheatKind
{
    public const string Value = "value";    // ruta a un valor (congelable)
    public const string Script = "script";  // código con [ENABLE]/[DISABLE] o de un solo uso
    public const string Group = "group";    // encabezado que agrupa otras entradas
}

/// <summary>Una fila de la tabla de trucos (como la lista de direcciones de Cheat Engine).</summary>
public sealed class CheatEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = CheatKind.Value;
    public string? ParentId { get; set; }
    public string Description { get; set; } = "";

    // valor
    public string PathJson { get; set; } = "[]";
    public bool Frozen { get; set; }
    public string? FrozenValue { get; set; }

    // script / grupo
    public string? Code { get; set; }
    public bool Active { get; set; }

    // grupo
    public bool ActivateChildren { get; set; }
    public bool HideChildrenWhenOff { get; set; }
    public bool Collapsed { get; set; }

    [JsonIgnore] public bool IsValue => Kind == CheatKind.Value;
    [JsonIgnore] public bool IsScript => Kind == CheatKind.Script;
    [JsonIgnore] public bool IsGroup => Kind == CheatKind.Group;
}

public sealed class GameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool UseLocaleEmulator { get; set; }
    public DateTime LastPlayed { get; set; }
    public List<CheatEntry> Table { get; set; } = [];
    /// <summary>Rutas extra que el Monitor vigila (además de las de la tabla).</summary>
    public List<string> WatchPaths { get; set; } = [];
    /// <summary>Nombres que el usuario le puso a variables/interruptores ("var:25" → "HP de Yuu").</summary>
    public Dictionary<string, string> VarNames { get; set; } = [];
    /// <summary>Traducciones en línea ya hechas ("es|好感度" → "afecto"), para no volver a enviarlas.</summary>
    public Dictionary<string, string> NameCache { get; set; } = [];
}

public sealed class AppSettings
{
    public string Language { get; set; } = "";          // "" = según Windows
    public string LeProcPath { get; set; } = "";
    public int BasePort { get; set; } = 9222;
    public int RefreshMs { get; set; } = 500;
    /// <summary>Deshacer solo los cambios al juego (ver GameLauncher.AutoRestore).</summary>
    public bool AutoRestore { get; set; } = true;
    /// <summary>"" (desactivada), "google" o "deepl": traducción en línea de nombres de variables.</summary>
    public string Translator { get; set; } = "";
    public string DeepLKey { get; set; } = "";
    public List<GameEntry> Games { get; set; } = [];
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 760;
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WebCTEngine");

    public static string FilePath => Path.Combine(Folder, "config.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Opt) ?? new();
        }
        catch { /* config dañada: se empieza de cero (se respalda abajo) */
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        return new();
    }

    public static void Save(AppSettings s)
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Opt));
        File.Move(tmp, FilePath, true);
    }

    /// <summary>Busca LEProc.exe en lugares típicos.</summary>
    public static string? FindLeProc()
    {
        var candidates = new List<string>();
        foreach (var env in new[] { "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA", "USERPROFILE" })
        {
            var b = Environment.GetEnvironmentVariable(env);
            if (string.IsNullOrEmpty(b)) continue;
            candidates.Add(Path.Combine(b, "Locale Emulator", "LEProc.exe"));
            candidates.Add(Path.Combine(b, "LocaleEmulator", "LEProc.exe"));
            candidates.Add(Path.Combine(b, "Downloads", "Locale.Emulator", "LEProc.exe"));
        }
        candidates.Add(@"C:\Locale Emulator\LEProc.exe");
        candidates.Add(@"C:\Tools\Locale Emulator\LEProc.exe");
        return candidates.FirstOrDefault(File.Exists);
    }
}
