using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebCTEngine.Core.Launch;

public enum GameKind { Unknown, RpgMakerMV, RpgMakerMZ, Tyrano, NwJs, Electron, RenPy, Html, RpgMakerXP, RpgMakerVX, RpgMakerVXAce }

public sealed record DetectedGame(GameKind Kind, string Title, string Root, bool LooksPacked)
{
    public string? Label { get; init; }
    public bool Supported => Kind != GameKind.Unknown;
    public bool IsRgss => Kind is GameKind.RpgMakerXP or GameKind.RpgMakerVX or GameKind.RpgMakerVXAce;
    /// <summary>Motores que hablan con Web CT por un puente TCP propio (no CDP).</summary>
    public bool UsesBridge => IsRgss || Kind == GameKind.RenPy;
    public string KindText => Label ?? Kind switch
    {
        GameKind.RpgMakerMV => "RPG Maker MV",
        GameKind.RpgMakerMZ => "RPG Maker MZ",
        GameKind.RpgMakerXP => "RPG Maker XP",
        GameKind.RpgMakerVX => "RPG Maker VX",
        GameKind.RpgMakerVXAce => "RPG Maker VX Ace",
        GameKind.Tyrano => "TyranoScript",
        GameKind.NwJs => "NW.js",
        GameKind.Electron => "Electron",
        GameKind.RenPy => "Ren'Py",
        GameKind.Html => "HTML",
        _ => "?"
    };
}

/// <summary>Reconoce el motor mirando la carpeta del ejecutable (sin modificar nada).</summary>
public static class GameDetector
{
    public static DetectedGame Detect(string exePath)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? ".";
        string F(params string[] parts) => Path.Combine([root, .. parts]);

        // Juego HTML suelto (Twine, etc.): se abre en el navegador
        if (exePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || exePath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            return HtmlGame(exePath, root);

        // RPG Maker XP / VX / VX Ace (RGSS): Game.exe + Game.ini (con nombre del .exe)
        if (RgssBridge.Version(exePath) is int rv)
        {
            var k = rv switch { 3 => GameKind.RpgMakerVXAce, 2 => GameKind.RpgMakerVX, _ => GameKind.RpgMakerXP };
            return new(k, RgssBridge.Title(exePath) ?? Folder(root), root, false);
        }

        if (Directory.Exists(F("renpy")) && Directory.Exists(F("game")))
            return new(GameKind.RenPy, RenPyTitle(root) ?? Folder(root), root, false);

        if (File.Exists(F("www", "js", "rpg_core.js")) || File.Exists(F("js", "rpg_core.js")))
            return new(GameKind.RpgMakerMV, RmTitle(root) ?? Folder(root), root, false);
        if (File.Exists(F("js", "rmmz_core.js")) || File.Exists(F("www", "js", "rmmz_core.js")))
            return new(GameKind.RpgMakerMZ, RmTitle(root) ?? Folder(root), root, false);

        foreach (var baseDir in new[] { root, F("resources", "app"), F("www") })
        {
            if (Directory.Exists(Path.Combine(baseDir, "tyrano")) || File.Exists(Path.Combine(baseDir, "data", "system", "Config.tjs")))
                return new(GameKind.Tyrano, TyranoTitle(baseDir) ?? Folder(root), root, false);
        }

        if (File.Exists(F("resources", "app.asar")) || Directory.Exists(F("resources", "app")))
            return new(GameKind.Electron, Folder(root), root, false);
        if (File.Exists(F("package.json")) || File.Exists(F("nw.dll")) || File.Exists(F("nw_elf.dll")))
            return new(GameKind.NwJs, PackageName(root) ?? Folder(root), root, false);

        // Un único .exe grande sin carpetas: probablemente empaquetado (Enigma, etc.)
        bool packed = !Directory.EnumerateDirectories(root).Any() || new FileInfo(exePath).Length > 50L * 1024 * 1024;
        return new(GameKind.Unknown, Folder(root), root, packed);
    }

    private static DetectedGame HtmlGame(string file, string root)
    {
        string title = Path.GetFileNameWithoutExtension(file), kind = "HTML";
        try
        {
            using var r = new StreamReader(file);
            var buf = new char[400_000];
            int n = r.ReadBlock(buf, 0, buf.Length);
            var head = new string(buf, 0, n);
            var t = Regex.Match(head, @"<title>([^<]{1,200})</title>", RegexOptions.IgnoreCase);
            if (t.Success) title = System.Net.WebUtility.HtmlDecode(t.Groups[1].Value.Trim());
            var fmt = Regex.Match(head, @"<tw-storydata[^>]*\bformat=""([^""]+)""", RegexOptions.IgnoreCase);
            if (fmt.Success) kind = "Twine · " + fmt.Groups[1].Value;
            else if (head.Contains("tw-storydata", StringComparison.OrdinalIgnoreCase)) kind = "Twine";
        }
        catch { }
        return new DetectedGame(GameKind.Html, title, root, false) { Label = kind };
    }

    private static string? RenPyTitle(string root)
    {
        try
        {
            var p = Path.Combine(root, "game", "options.rpy");
            if (!File.Exists(p)) return null;
            var m = Regex.Match(File.ReadAllText(p), @"define\s+config\.name\s*=\s*_?\(?\s*[uU]?[""']([^""']+)[""']");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    private static string Folder(string root) => new DirectoryInfo(root).Name;

    private static string? RmTitle(string root)
    {
        foreach (var p in new[] { Path.Combine(root, "data", "System.json"), Path.Combine(root, "www", "data", "System.json") })
        {
            try
            {
                if (!File.Exists(p)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(p));
                if (doc.RootElement.TryGetProperty("gameTitle", out var t) && !string.IsNullOrWhiteSpace(t.GetString()))
                    return t.GetString();
            }
            catch { }
        }
        return null;
    }

    private static string? TyranoTitle(string baseDir)
    {
        try
        {
            var p = Path.Combine(baseDir, "data", "system", "Config.tjs");
            if (!File.Exists(p)) return null;
            var m = Regex.Match(File.ReadAllText(p), @";System\.title\s*=\s*(.+)");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
        catch { return null; }
    }

    private static string? PackageName(string root)
    {
        try
        {
            var p = Path.Combine(root, "package.json");
            if (!File.Exists(p)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            if (doc.RootElement.TryGetProperty("window", out var w) && w.TryGetProperty("title", out var t))
                return t.GetString();
            return doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
        }
        catch { return null; }
    }
}
