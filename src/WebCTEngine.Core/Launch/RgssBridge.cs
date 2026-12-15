using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace WebCTEngine.Core.Launch;

/// <summary>
/// Puente para RPG Maker XP / VX / VX Ace (RGSS). No toca los datos del juego:
/// escribe WebCT_Scripts.dat (el puente en Ruby + un cargador de los scripts originales)
/// y cambia la línea "Scripts=" de Game.ini para que apunte ahí. Funciona también con
/// juegos cifrados (.rgssad / .rgss2a / .rgss3a), porque los scripts originales se cargan
/// con load_data igual que lo haría el propio juego. Restaurar deja Game.ini como estaba.
/// </summary>
public static class RgssBridge
{
    public const string DatName = "WebCT_Scripts.dat";
    public const string BackupSuffix = ".wct.bak";
    private const string ResName = "webct_bridge.rb";

    static RgssBridge() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>El RGSS lee el .ini con el mismo nombre del .exe (Game.exe → Game.ini).</summary>
    public static string IniPath(string exePath) => Path.ChangeExtension(Path.GetFullPath(exePath), ".ini");

    /// <summary>3 = VX Ace, 2 = VX, 1 = XP; null si no es un juego RGSS.</summary>
    public static int? Version(string exePath)
    {
        if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        string ini = IniPath(exePath), root = Path.GetDirectoryName(ini)!;
        if (!File.Exists(ini)) return null;
        string text;
        try { text = Encoding.Latin1.GetString(File.ReadAllBytes(ini)); } catch { return null; }
        var lib = Regex.Match(text, @"^\s*Library\s*=\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (lib.Success)
        {
            var l = lib.Groups[1].Value.ToUpperInvariant();
            if (l.Contains("RGSS3")) return 3;
            if (l.Contains("RGSS2")) return 2;
            if (l.Contains("RGSS1")) return 1;
        }
        bool Any(string pattern) { try { return Directory.EnumerateFiles(root, pattern).Any(); } catch { return false; } }
        if (Any("*.rgss3a") || File.Exists(Path.Combine(root, "Data", "Scripts.rvdata2"))) return 3;
        if (Any("*.rgss2a") || File.Exists(Path.Combine(root, "Data", "Scripts.rvdata"))) return 2;
        if (Any("*.rgssad") || File.Exists(Path.Combine(root, "Data", "Scripts.rxdata"))) return 1;
        return null;
    }

    public static string? Title(string exePath)
    {
        try
        {
            var t = IniValue(DecodeIni(File.ReadAllBytes(IniPath(exePath))), "Title");
            return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
        }
        catch { return null; }
    }

    /// <summary>Game.ini puede venir en UTF-8 o en Shift-JIS (juegos japoneses).</summary>
    private static string DecodeIni(byte[] b)
    {
        try { return new UTF8Encoding(false, true).GetString(b).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(932).GetString(b); }
    }

    private static string? IniValue(string text, string key)
    {
        var m = Regex.Match(text, @"^\s*" + key + @"\s*=(.*?)\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string DefaultScripts(int v) => v switch
    {
        3 => @"Data\Scripts.rvdata2",
        2 => @"Data\Scripts.rvdata",
        _ => @"Data\Scripts.rxdata"
    };

    public static bool IsInstalled(string exePath) =>
        File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exePath))!, DatName));

    /// <summary>Instala el puente para el puerto indicado (idempotente).</summary>
    public static void Install(string exePath, int port)
    {
        string ini = IniPath(exePath), root = Path.GetDirectoryName(ini)!, bak = ini + BackupSuffix;
        int v = Version(exePath) ?? throw new InvalidOperationException("not-rgss");
        if (!File.Exists(bak)) File.Copy(ini, bak);

        // La ruta original sale siempre del respaldo (el .ini actual puede estar ya modificado)
        string orig = (IniValue(Encoding.Latin1.GetString(File.ReadAllBytes(bak)), "Scripts") ?? "").Trim();
        if (orig.Length == 0 || orig.Equals(DatName, StringComparison.OrdinalIgnoreCase)) orig = DefaultScripts(v);

        string code = Resource()
            .Replace("__WCT_PORT__", port.ToString())
            .Replace("__WCT_KEY__", BridgeKey.Value)
            .Replace("__WCT_SCRIPTS__", RubyEsc(orig))
            .Replace("__WCT_TITLE__", RubyEsc(Title(exePath) ?? new DirectoryInfo(root).Name))
            .Replace("__WCT_DIR__", RubyEsc(root));
        File.WriteAllBytes(Path.Combine(root, DatName), BuildScripts(code));
        SetScriptsLine(ini, DatName);
    }

    /// <summary>
    /// true si el último Remove dejó WebCT_Scripts.dat porque el juego seguía abierto
    /// (en XP/VX, F12 vuelve a cargar los scripts desde ese archivo: borrarlo rompería el reinicio).
    /// </summary>
    public static bool LastRemoveDeferred { get; private set; }

    /// <summary>¿Hay un proceso del juego abierto? Ante la duda (sin acceso a la ruta) se asume que sí.</summary>
    public static bool IsRunning(string exePath)
    {
        string full = Path.GetFullPath(exePath);
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(full)))
        {
            using (p)
            {
                try
                {
                    var f = p.MainModule?.FileName;
                    if (f is null || string.Equals(Path.GetFullPath(f), full, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { return true; }
            }
        }
        return false;
    }

    /// <summary>Borra un WebCT_Scripts.dat que quedó pendiente (Game.ini ya no lo usa y el juego está cerrado).</summary>
    public static bool CleanupStale(string exePath)
    {
        try
        {
            string ini = IniPath(exePath), root = Path.GetDirectoryName(ini)!, dat = Path.Combine(root, DatName);
            if (!File.Exists(dat) || File.Exists(ini + BackupSuffix) || !File.Exists(ini)) return false;
            var cur = IniValue(Encoding.Latin1.GetString(File.ReadAllBytes(ini)), "Scripts")?.Trim();
            if (string.Equals(cur, DatName, StringComparison.OrdinalIgnoreCase) || IsRunning(exePath)) return false;
            File.Delete(dat);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Quita el puente: "Scripts=" vuelve a su valor original y se borra el .dat
    /// (si el juego sigue abierto, el .dat se deja y se borra más tarde: ver LastRemoveDeferred).</summary>
    public static bool Remove(string exePath)
    {
        LastRemoveDeferred = false;
        string ini = IniPath(exePath), root = Path.GetDirectoryName(ini)!, bak = ini + BackupSuffix;
        bool any = false;
        if (File.Exists(bak))
        {
            var orig = IniValue(Encoding.Latin1.GetString(File.ReadAllBytes(bak)), "Scripts");
            if (File.Exists(ini))
            {
                if (orig is null) File.Copy(bak, ini, true);
                else SetScriptsLine(ini, orig.Trim());
            }
            File.Delete(bak);
            any = true;
        }
        var dat = Path.Combine(root, DatName);
        if (File.Exists(dat))
        {
            if (IsRunning(exePath)) LastRemoveDeferred = true;   // el juego lo puede necesitar al pulsar F12
            else File.Delete(dat);
            any = true;
        }
        return any;
    }

    /// <summary>Cambia solo la línea Scripts= (a nivel de bytes: respeta la codificación del .ini).</summary>
    private static void SetScriptsLine(string ini, string value)
    {
        string text = Encoding.Latin1.GetString(File.ReadAllBytes(ini));
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var rx = new Regex(@"^(\s*Scripts\s*=).*?(\r?)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (rx.IsMatch(text))
            text = rx.Replace(text, m => m.Groups[1].Value + value + m.Groups[2].Value, 1);
        else
        {
            var game = Regex.Match(text, @"^\s*\[Game\]\s*?\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            text = game.Success
                ? text.Insert(game.Index + game.Length, nl + "Scripts=" + value)
                : "[Game]" + nl + "Scripts=" + value + nl + text;
        }
        File.WriteAllBytes(ini, Encoding.Latin1.GetBytes(text));
    }

    private static string Resource()
    {
        using var st = typeof(RgssBridge).Assembly.GetManifestResourceStream(ResName)
                       ?? throw new InvalidOperationException(ResName);
        using var r = new StreamReader(st, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>Texto seguro dentro de '...' en Ruby: todo lo que no sea letra/dígito va como \uXXXX (lo decodifica WebCT.t).</summary>
    public static string RubyEsc(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' or '_' or '-' or '.' or ':')
                sb.Append(c);
            else if (char.IsSurrogate(c))
                sb.Append('?');
            else
                sb.Append("\\u").Append(((int)c).ToString("x4"));
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ Marshal de Ruby

    /// <summary>Scripts en formato RGSS: Marshal de [[id, nombre, zlib(código)]].</summary>
    public static byte[] BuildScripts(string code)
    {
        byte[] z;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, true))
                zs.Write(Encoding.UTF8.GetBytes(code));
            z = ms.ToArray();
        }
        var o = new MemoryStream();
        o.WriteByte(4); o.WriteByte(8);
        o.WriteByte((byte)'['); WriteInt(o, 1);
        o.WriteByte((byte)'['); WriteInt(o, 3);
        o.WriteByte((byte)'i'); WriteInt(o, 51_000_000);
        WriteRaw(o, Encoding.ASCII.GetBytes("Web CT Engine"));
        WriteRaw(o, z);
        return o.ToArray();
    }

    private static void WriteRaw(Stream o, byte[] b)
    {
        o.WriteByte((byte)'"');
        WriteInt(o, b.Length);
        o.Write(b);
    }

    /// <summary>Entero en el formato compacto de Marshal.</summary>
    private static void WriteInt(Stream o, int n)
    {
        if (n == 0) { o.WriteByte(0); return; }
        if (n is > 0 and < 123) { o.WriteByte((byte)(n + 5)); return; }
        if (n is < 0 and > -124) { o.WriteByte((byte)((n - 5) & 0xFF)); return; }
        var bytes = new List<byte>();
        int x = n;
        for (int i = 0; i < 4; i++)
        {
            bytes.Add((byte)(x & 0xFF));
            x >>= 8;
            if (n >= 0 ? x == 0 : x == -1) break;
        }
        o.WriteByte((byte)(n >= 0 ? bytes.Count : -bytes.Count));
        foreach (var b in bytes) o.WriteByte(b);
    }
}
