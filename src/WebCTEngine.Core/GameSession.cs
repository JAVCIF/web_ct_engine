using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WebCTEngine.Core.Cdp;
using WebCTEngine.Core.RenPy;

namespace WebCTEngine.Core;

/// <summary>Ruta a un valor dentro del juego, guardada como JSON: ["$gameVariables","_data",25]</summary>
public readonly record struct GamePath(string Json)
{
    public override string ToString() => Json;

    private const int MaxParts = 32, MaxKeyLength = 256;
    private static readonly System.Text.RegularExpressions.Regex RootRx = new(@"^[$A-Za-z_][$\w]*$");

    /// <summary>
    /// Valida y re-serializa la ruta: solo un arreglo de textos y enteros, con un
    /// identificador de JavaScript como raíz. Lo que salga de aquí es seguro para
    /// insertar en el código que se evalúa en el juego (nunca se inserta el texto original).
    /// </summary>
    /// <summary>Identidad en motores JavaScript: a[0] y a["0"] son la misma celda, así que las claves
    /// numéricas pasan a número. (En Python/Ruby 17 y "17" son claves distintas: ahí se usa Normalize.)</summary>
    public static string CanonicalJs(string json)
    {
        using var doc = JsonDocument.Parse(Normalize(json));
        var parts = new List<object>();
        int i = 0;
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.Number) parts.Add(el.GetInt32());
            else
            {
                var k = el.GetString()!;
                parts.Add(i > 0 && JsIndexRx.IsMatch(k) && int.TryParse(k, out int n) ? n : k);
            }
            i++;
        }
        return JsonSerializer.Serialize(parts);
    }

    private static readonly System.Text.RegularExpressions.Regex JsIndexRx = new(@"^(0|[1-9]\d{0,8})$");

    public static string Normalize(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { throw new ArgumentException("path: invalid JSON"); }
        using var _ = doc;
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array) throw new ArgumentException("path: not an array");
        int n = root.GetArrayLength();
        if (n is < 1 or > MaxParts) throw new ArgumentException("path: bad length");
        var parts = new List<object>(n);
        int i = 0;
        foreach (var el in root.EnumerateArray())
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.String:
                    var k = el.GetString()!;
                    if (k.Length is 0 or > MaxKeyLength) throw new ArgumentException("path: bad key");
                    if (i == 0 && !RootRx.IsMatch(k)) throw new ArgumentException("path: bad root");
                    parts.Add(k);
                    break;
                case JsonValueKind.Number when i > 0 && el.TryGetInt32(out int idx) && idx >= 0:
                    parts.Add(idx);
                    break;
                default:
                    throw new ArgumentException("path: bad element");
            }
            i++;
        }
        return JsonSerializer.Serialize(parts);
    }

    public static bool TryCreate(string? json, out GamePath path)
    {
        path = default;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try { path = new GamePath(Normalize(json)); return true; }
        catch (Exception e) when (e is JsonException or ArgumentException) { return false; }
    }
}

public enum ScanType { Number, Text, Bool }
public enum ScanScope { Game, All }

/// <summary>Valor del buscador vacío o inválido (Field = 1 o 2).</summary>
public sealed class ScanValueException(int field) : Exception("bad-scan-value")
{
    public int Field { get; } = field;
}

/// <summary>Números escritos por el usuario: acepta coma o punto decimal (12,5 = 12.5).
/// Es la misma regla que aplican los agentes al editar.</summary>
public static class NumberText
{
    private static readonly System.Text.RegularExpressions.Regex Rx =
        new(@"^[-+]?(\d+([.,]\d*)?|[.,]\d+)([eE][-+]?\d+)?$");

    public static bool TryParse(string? s, out double value)
    {
        value = 0;
        var t = (s ?? "").Trim();
        if (!Rx.IsMatch(t)) return false;
        return double.TryParse(t.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}

public enum ScanMode
{
    Unknown, Exact, NotEqual, Contains, Greater, Less, Between,
    Changed, Unchanged, Increased, Decreased, IncreasedBy, DecreasedBy
}

public sealed class ScanArgs
{
    public ScanType Type { get; set; } = ScanType.Number;
    public ScanMode Mode { get; set; } = ScanMode.Exact;
    public ScanScope Scope { get; set; } = ScanScope.Game;
    public string Value { get; set; } = "";
    public string Value2 { get; set; } = "";
    public bool Rounded { get; set; }
    public bool CaseSensitive { get; set; }
}

public sealed class GameInfo
{
    [JsonPropertyName("profile")] public string Profile { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("engine")] public string Engine { get; set; } = "";
    [JsonPropertyName("inGame")] public bool InGame { get; set; }
    [JsonPropertyName("mapId")] public int MapId { get; set; }
    [JsonPropertyName("exe")] public string? Exe { get; set; }
    [JsonPropertyName("dir")] public string? Dir { get; set; }
    /// <summary>Cambia si el juego se reinicia o la página se recarga (no al reinyectar el agente).</summary>
    [JsonPropertyName("instance")] public string? Instance { get; set; }
    [JsonIgnore] public bool IsRenPy => Profile == "renpy";
    [JsonIgnore] public bool IsSugarCube => Profile == "sugarcube";
    /// <summary>MV/MZ (JavaScript) y XP/VX/VX Ace (RGSS, Ruby): variables, interruptores y grupo.</summary>
    [JsonIgnore] public bool IsRpgMaker => Profile is "rmmv" or "rmmz" or "rgss";
    [JsonIgnore] public bool IsRgss => Profile == "rgss";
    [JsonIgnore] public bool IsTyrano => Profile == "tyrano";
}

public sealed record GameIdentity
{
    [JsonPropertyName("exe")] public string? Exe { get; init; }
    [JsonPropertyName("dir")] public string? Dir { get; init; }
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonIgnore] public int Port { get; init; }

    /// <summary>true/false si se puede comparar por ruta; null si el juego no expone su .exe.</summary>
    public bool? SameExe(string exePath)
    {
        try
        {
            if (!string.IsNullOrEmpty(Exe))
                return string.Equals(Path.GetFullPath(Exe), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(Dir))   // Ren'Py: carpeta del juego
                return string.Equals(Path.GetFullPath(Dir).TrimEnd('\\', '/'),
                                     Path.GetFullPath(Path.GetDirectoryName(exePath)!).TrimEnd('\\', '/'),
                                     StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return null;
    }
}

public sealed class SnapshotInfo
{
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("truncated")] public bool Truncated { get; set; }
}

public sealed class DiffRow
{
    [JsonPropertyName("path")] public JsonElement PathRaw { get; set; }
    [JsonPropertyName("pathText")] public string PathText { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("a")] public JsonElement A { get; set; }
    [JsonPropertyName("b")] public JsonElement B { get; set; }
    [JsonIgnore] public GamePath Path => new(PathRaw.GetRawText());
}

public sealed class DiffResult
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("rows")] public List<DiffRow> Rows { get; set; } = [];
    [JsonPropertyName("missing")] public string? Missing { get; set; }
}

public sealed class RmActor
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("level")] public int Level { get; set; }
    [JsonPropertyName("hp")] public double Hp { get; set; }
    [JsonPropertyName("mhp")] public double Mhp { get; set; }
    [JsonPropertyName("mp")] public double Mp { get; set; }
    [JsonPropertyName("mmp")] public double Mmp { get; set; }
    [JsonPropertyName("tp")] public double Tp { get; set; }
    [JsonPropertyName("exp")] public double Exp { get; set; }
}

public sealed class RmItem
{
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class RmParty
{
    [JsonPropertyName("gold")] public long Gold { get; set; }
    [JsonPropertyName("maxGold")] public long MaxGold { get; set; }
    [JsonPropertyName("actors")] public List<RmActor> Actors { get; set; } = [];
    [JsonPropertyName("inv")] public List<RmItem> Inv { get; set; } = [];
}

public sealed class ScanSummary
{
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("scanned")] public int Scanned { get; set; }
    [JsonPropertyName("truncated")] public bool Truncated { get; set; }
    [JsonPropertyName("ms")] public int Ms { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

/// <summary>Avance de un escaneo por partes.</summary>
public sealed class ScanProgress
{
    [JsonPropertyName("done")] public bool Done { get; set; }
    [JsonPropertyName("scanned")] public int Scanned { get; set; }
    [JsonPropertyName("total")] public int? Total { get; set; }
    [JsonPropertyName("found")] public int Found { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("result")] public ScanSummary? Result { get; set; }
    [JsonPropertyName("snap")] public SnapshotInfo? Snap { get; set; }
}

/// <summary>Dónde se usa una variable o interruptor (RPG Maker).</summary>
public sealed class VarUsage
{
    [JsonPropertyName("supported")] public bool Supported { get; set; }
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("maps")] public int Maps { get; set; }
    [JsonPropertyName("rows")] public List<VarUsageRow> Rows { get; set; } = [];
}

public sealed class VarUsageRow
{
    [JsonPropertyName("where")] public string Where { get; set; } = "";
    [JsonPropertyName("line")] public int Line { get; set; }
    [JsonPropertyName("what")] public string What { get; set; } = "";
    [JsonPropertyName("text")] public List<string> Text { get; set; } = [];
}

public sealed class ScanRow
{
    [JsonPropertyName("i")] public int Index { get; set; }
    [JsonPropertyName("path")] public JsonElement PathRaw { get; set; }
    [JsonPropertyName("pathText")] public string PathText { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("value")] public JsonElement Value { get; set; }
    [JsonPropertyName("previous")] public JsonElement Previous { get; set; }
    [JsonPropertyName("locked")] public bool Locked { get; set; }
    [JsonIgnore] public GamePath Path => new(PathRaw.GetRawText());
}

public sealed class ScanPage
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("rows")] public List<ScanRow> Rows { get; set; } = [];
}

public sealed class ReadResult
{
    [JsonPropertyName("value")] public JsonElement Value { get; set; }
    [JsonPropertyName("exists")] public bool Exists { get; set; }
    [JsonPropertyName("locked")] public bool Locked { get; set; }
    [JsonPropertyName("label")] public string Label { get; set; } = "";
}

public sealed class VarRow
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public JsonElement Value { get; set; }
    [JsonPropertyName("path")] public JsonElement PathRaw { get; set; }
    [JsonPropertyName("locked")] public bool Locked { get; set; }
    [JsonIgnore] public GamePath Path => new(PathRaw.GetRawText());
}

public sealed class LogEntry
{
    [JsonPropertyName("k")] public int K { get; set; }
    [JsonPropertyName("n")] public int N { get; set; }
    [JsonPropertyName("count")] public int Count { get; set; } = 1;
    [JsonPropertyName("t")] public long T { get; set; }
    [JsonPropertyName("path")] public JsonElement PathRaw { get; set; }
    [JsonPropertyName("pathText")] public string PathText { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("old")] public JsonElement Old { get; set; }
    [JsonPropertyName("val")] public JsonElement Val { get; set; }
    [JsonPropertyName("src")] public string Source { get; set; } = "";
    [JsonPropertyName("blocked")] public bool Blocked { get; set; }
    [JsonIgnore] public DateTime Time => DateTimeOffset.FromUnixTimeMilliseconds(T).LocalDateTime;
    [JsonIgnore] public GamePath Path => new(PathRaw.GetRawText());
}

/// <summary>
/// Conexión con un juego: inyecta el agente y expone el escáner, el congelado,
/// las tablas de variables y el monitor. Si el juego recarga la página, vuelve
/// a inyectar el agente y reaplica los congelados automáticamente.
/// </summary>
public sealed class GameSession : IAsyncDisposable
{
    private static readonly Lazy<string> AgentSource = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("wct-agent.js")
                      ?? throw new InvalidOperationException("wct-agent.js no embebido");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    });

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly CdpClient? _cdp;          // NW.js / Electron / navegador
    private readonly RenPyClient? _rp;         // puentes por TCP: Ren'Py (webct_bridge.py) y RGSS (webct_bridge.rb)
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string?> _frozen = new();   // ruta → valor JSON

    /// <summary>Identidad de una ruta según el motor (ver GamePath.CanonicalJs).</summary>
    public string PathKey(GamePath p) => FrozenKey(p);

    /// <summary>Clave de un congelado según el motor (ver GamePath.CanonicalJs).</summary>
    private string FrozenKey(GamePath p) => _cdp is not null ? GamePath.CanonicalJs(p.Json) : GamePath.Normalize(p.Json);
    private string _lang = "es";
    private bool _injectedOnce;

    public int Port { get; }
    public CdpTarget? Target { get; }
    public bool IsRenPy => _rp is not null;
    public GameInfo Info { get; private set; } = new();
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ScanTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public bool IsConnected => _cdp?.IsOpen ?? _rp?.IsOpen ?? false;
    public event Action? Disconnected;
    /// <summary>El agente se volvió a inyectar (la página recargó: F5, etc.).</summary>
    public event Action? Reinjected;

    private GameSession(CdpClient cdp, int port, CdpTarget target)
    {
        _cdp = cdp; Port = port; Target = target;
        _cdp.Disconnected += () => Disconnected?.Invoke();
    }

    private GameSession(RenPyClient rp, int port)
    {
        _rp = rp; Port = port;
        _rp.Disconnected += () => Disconnected?.Invoke();
    }

    /// <summary>
    /// Identifica qué juego hay detrás de un puerto sin inyectar nada:
    /// ruta del .exe (NW.js expone process.execPath) y título.
    /// </summary>
    public static async Task<GameIdentity?> IdentifyAsync(int port, CancellationToken ct = default)
    {
        try
        {
            if (await CdpClient.ProbeAsync(port, TimeSpan.FromMilliseconds(600), ct).ConfigureAwait(false) is null)
            {
                var hello = await RenPyClient.HelloAsync(port, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                if (hello is null) return null;
                var h = hello.Value;
                return new GameIdentity
                {
                    Title = h.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    Dir = h.TryGetProperty("dir", out var d) ? d.GetString() : null,
                    Port = port
                };
            }
            var target = CdpClient.PickGameTarget(await CdpClient.ListTargetsAsync(port, ct).ConfigureAwait(false));
            if (target is null) return null;
            await using var cdp = new CdpClient();
            await cdp.ConnectAsync(target.WebSocketDebuggerUrl!, ct).ConfigureAwait(false);
            var r = await cdp.EvaluateAsync(
                "JSON.stringify({exe:(typeof process!=='undefined'&&process.execPath)||null," +
                "title:(window.$dataSystem&&window.$dataSystem.gameTitle)||document.title||''})",
                TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            var id = JsonSerializer.Deserialize<GameIdentity>(r.GetString() ?? "{}", Json);
            return id is null ? null : id with { Port = port };
        }
        catch { return null; }
    }

    public static async Task<GameSession> ConnectAsync(int port, string lang = "es", CancellationToken ct = default)
    {
        // ¿Ren'Py? (el puente no habla HTTP)
        if (await CdpClient.ProbeAsync(port, TimeSpan.FromMilliseconds(800), ct).ConfigureAwait(false) is null &&
            await RenPyClient.HelloAsync(port, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false) is not null)
        {
            var rp = new RenPyClient();
            await rp.ConnectAsync(port, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var rs = new GameSession(rp, port) { _lang = lang, CallTimeout = TimeSpan.FromSeconds(15) };
            await rs.CallAsync<string>("setLang", [lang], null, ct).ConfigureAwait(false);
            await rs.RefreshInfoAsync(ct).ConfigureAwait(false);
            return rs;
        }
        var targets = await CdpClient.ListTargetsAsync(port, ct).ConfigureAwait(false);
        var target = CdpClient.PickGameTarget(targets) ?? throw new CdpException("no-target");
        var cdp = new CdpClient();
        await cdp.ConnectAsync(target.WebSocketDebuggerUrl!, ct).ConfigureAwait(false);
        var s = new GameSession(cdp, port, target) { _lang = lang };
        await s.RefreshInfoAsync(ct).ConfigureAwait(false);
        s._injectedOnce = true;   // a partir de aquí, cualquier inyección nueva = la página recargó
        return s;
    }

    // ------------------------------------------------------------------ llamadas al agente

    private static string Arg(object? a) => a switch
    {
        GamePath p => GamePath.Normalize(p.Json),
        RawArg r => r.Raw,
        null => "null",
        _ => JsonSerializer.Serialize(a)
    };

    private async Task<string> InjectAsync(CancellationToken ct)
    {
        var cdp = _cdp!;
        await cdp.EvaluateAsync(AgentSource.Value, CallTimeout, ct).ConfigureAwait(false);
        await cdp.EvaluateAsync($"window.__wct.setLang({Arg(_lang)})", CallTimeout, ct).ConfigureAwait(false);
        foreach (var (path, val) in _frozen)
            await cdp.EvaluateAsync($"window.__wct.lock({path},{val ?? "undefined"})", CallTimeout, ct).ConfigureAwait(false);
        return "ok";
    }

    /// <summary>Llama a window.__wct[method](...args) y deserializa la respuesta.</summary>
    public async Task<T?> CallAsync<T>(string method, object?[] args, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        string argsJson = "[" + string.Join(",", args.Select(Arg)) + "]";
        string expr = $"(window.__wct ? window.__wct.call({Arg(method)},{argsJson}) : \"__NOAGENT__\")";
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_rp is not null)
            {
                var res = await _rp.CallAsync(method, argsJson, timeout ?? CallTimeout, ct).ConfigureAwait(false);
                return res.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? default : res.Deserialize<T>(Json);
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var r = await _cdp!.EvaluateAsync(expr, timeout ?? CallTimeout, ct).ConfigureAwait(false);
                string? s = r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                if (s == "__NOAGENT__")
                {
                    await InjectAsync(ct).ConfigureAwait(false);
                    if (_injectedOnce) _ = Task.Run(() => Reinjected?.Invoke());
                    _injectedOnce = true;
                    continue;
                }
                if (s is null) return default;
                return JsonSerializer.Deserialize<T>(s, Json);
            }
            throw new CdpException("agent-inject-failed");
        }
        finally { _gate.Release(); }
    }

    public Task<T?> CallAsync<T>(string method, params object?[] args) => CallAsync<T>(method, args, null, default);

    // ------------------------------------------------------------------ API

    public async Task<GameInfo> RefreshInfoAsync(CancellationToken ct = default)
    {
        Info = await CallAsync<GameInfo>("info", [], null, ct).ConfigureAwait(false) ?? new GameInfo();
        return Info;
    }

    public async Task SetLanguageAsync(string lang)
    {
        _lang = lang;
        await CallAsync<string>("setLang", lang).ConfigureAwait(false);
    }

    /// <summary>Convierte el texto del buscador. Un valor vacío o inválido se rechaza (no se busca 0 sin avisar).
    /// La coma decimal se acepta igual que al editar (los agentes usan la misma regla).</summary>
    private static object ParseValue(ScanType t, string s, int field) => t switch
    {
        ScanType.Number => NumberText.TryParse(s, out var d) ? d : throw new ScanValueException(field),
        ScanType.Bool => s.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "on" or "sí" or "si" or "yes" => true,
            "false" or "0" or "off" or "no" => false,
            _ => throw new ScanValueException(field)
        },
        _ => s
    };

    private static bool NeedsValue(ScanMode m) => m is ScanMode.Exact or ScanMode.NotEqual or ScanMode.Contains or
        ScanMode.Greater or ScanMode.Less or ScanMode.Between or ScanMode.IncreasedBy or ScanMode.DecreasedBy;

    private static string ModeName(ScanMode m) => m switch
    {
        ScanMode.Unknown => "unknown", ScanMode.Exact => "exact", ScanMode.NotEqual => "notequal",
        ScanMode.Contains => "contains", ScanMode.Greater => "greater", ScanMode.Less => "less",
        ScanMode.Between => "between", ScanMode.Changed => "changed", ScanMode.Unchanged => "unchanged",
        ScanMode.Increased => "increased", ScanMode.Decreased => "decreased",
        ScanMode.IncreasedBy => "incby", ScanMode.DecreasedBy => "decby", _ => "exact"
    };

    private static object ToAgentArgs(ScanArgs a) => new Dictionary<string, object?>
    {
        ["type"] = a.Type switch { ScanType.Text => "string", ScanType.Bool => "bool", _ => "number" },
        ["mode"] = ModeName(a.Mode),
        ["scope"] = a.Scope == ScanScope.All ? "all" : "game",
        ["value"] = NeedsValue(a.Mode) ? ParseValue(a.Type, a.Value, 1) : null,
        ["value2"] = a.Mode == ScanMode.Between ? ParseValue(a.Type, a.Value2, 2) : null,
        ["rounded"] = a.Rounded,
        ["caseSensitive"] = a.CaseSensitive
    };

    public Task<ScanSummary> FirstScanAsync(ScanArgs a, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        RunScanAsync("first", a, progress, ct);

    public Task<ScanSummary> NextScanAsync(ScanArgs a, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        RunScanAsync("next", a, progress, ct);

    /// <summary>
    /// Escaneo por partes: el agente trabaja unos milisegundos por llamada (scanStep) y devuelve el control
    /// al juego, así no se congela con estructuras grandes ni vence el plazo. Agentes antiguos: de una vez.
    /// </summary>
    private async Task<ScanSummary> RunScanAsync(string kind, ScanArgs a, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var args = ToAgentArgs(a);   // valida antes de tocar el juego (ScanValueException)
        JsonElement begin;
        try { begin = await CallAsync<JsonElement>("scanBegin", [kind, args], CallTimeout, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await CallAsync<ScanSummary>(kind == "first" ? "firstScan" : "nextScan", [args], ScanTimeout, ct)
                       .ConfigureAwait(false) ?? new();
        }
        if (begin.ValueKind == JsonValueKind.Object && begin.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
            return new ScanSummary { Error = begin.TryGetProperty("error", out var er) ? er.GetString() : "error" };

        // Milisegundos de trabajo por llamada: RGSS va a 60 fps en un solo hilo (Ruby 1.8 es lento)
        int stepMs = _cdp is not null ? 30 : Info.IsRgss ? 12 : 25;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var st = await CallAsync<ScanProgress>("scanStep", [stepMs], CallTimeout, ct).ConfigureAwait(false) ?? new();
                progress?.Report(st);
                if (st.Done) return st.Result ?? new ScanSummary { Error = st.Error };
                if (_cdp is not null) await Task.Delay(10, ct).ConfigureAwait(false);   // un fotograma para el juego
            }
        }
        catch (OperationCanceledException)
        {
            try { await CallAsync<bool>("scanCancel").ConfigureAwait(false); } catch { }
            throw;
        }
    }

    public Task ResetScanAsync() => CallAsync<bool>("resetScan");

    /// <summary>Dónde se cambia o se comprueba una variable ("var") o interruptor ("sw"). Lee todos los mapas.</summary>
    public async Task<VarUsage> VarUsageAsync(string kind, int id) =>
        await CallAsync<VarUsage>("varUsage", [kind, id, 200], ScanTimeout, default).ConfigureAwait(false) ?? new();

    public async Task<ScanPage> ResultsAsync(int offset, int count) =>
        await CallAsync<ScanPage>("results", offset, count).ConfigureAwait(false) ?? new();

    public async Task<List<ReadResult>> ReadAsync(IReadOnlyList<GamePath> paths)
    {
        if (paths.Count == 0) return [];
        string arr = "[" + string.Join(",", paths.Select(p => GamePath.Normalize(p.Json))) + "]";
        return await CallAsync<List<ReadResult>>("read", new RawArg(arr)).ConfigureAwait(false) ?? [];
    }

    /// <summary>Escribe un valor (texto tal cual lo escribe el usuario; el agente lo convierte al tipo actual).</summary>
    public async Task<bool> WriteAsync(GamePath path, string value)
    {
        bool ok = await CallAsync<bool>("write", path, value).ConfigureAwait(false);
        string key = FrozenKey(path);
        if (ok && _frozen.ContainsKey(key)) _frozen[key] = await CurrentJsonAsync(path).ConfigureAwait(false);
        return ok;
    }

    /// <summary>Congela la ruta en su valor actual (o en el valor indicado).</summary>
    public async Task<bool> FreezeAsync(GamePath path, string? value = null)
    {
        bool ok = await CallAsync<bool>("lock", path, value).ConfigureAwait(false);
        if (ok) _frozen[FrozenKey(path)] = await CurrentJsonAsync(path).ConfigureAwait(false);
        return ok;
    }

    public async Task UnfreezeAsync(GamePath path)
    {
        _frozen.Remove(FrozenKey(path));
        await CallAsync<bool>("unlock", path).ConfigureAwait(false);
    }

    public async Task UnfreezeAllAsync()
    {
        _frozen.Clear();
        await CallAsync<bool>("unlockAll").ConfigureAwait(false);
    }

    public bool IsFrozen(GamePath path) => _frozen.ContainsKey(FrozenKey(path));

    /// <summary>Valor completo actual en JSON (read recorta los textos largos para mostrarlos;
    /// para reponer un congelado tras F5 hace falta el valor entero).</summary>
    private async Task<string?> CurrentJsonAsync(GamePath p)
    {
        try
        {
            var r = await CallAsync<JsonElement>("readRaw", p).ConfigureAwait(false);
            return r.ValueKind == JsonValueKind.Object && r.TryGetProperty("exists", out var ex) && ex.ValueKind == JsonValueKind.True
                   && r.TryGetProperty("value", out var v) ? v.GetRawText() : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Puente de una versión anterior sin readRaw: se usa la lectura normal
            var r = await ReadAsync([p]).ConfigureAwait(false);
            return r.Count == 1 && r[0].Exists ? r[0].Value.GetRawText() : null;
        }
    }

    /// <summary>"var" | "sw" (RPG Maker) · "f" | "sf" | "tf" (Tyrano)</summary>
    public async Task<List<VarRow>> VarsAsync(string kind) =>
        await CallAsync<List<VarRow>>("vars", kind).ConfigureAwait(false) ?? [];

    public Task SetWatchAsync(bool on) => CallAsync<bool>("watch", on);

    public async Task<List<LogEntry>> LogSinceAsync(int n) =>
        await CallAsync<List<LogEntry>>("logSince", n).ConfigureAwait(false) ?? [];

    public Task ClearLogAsync() => CallAsync<bool>("clearLog");

    /// <summary>Consola: ejecuta código JS arbitrario y devuelve el resultado como texto.</summary>
    public async Task<string> EvalAsync(string code)
    {
        if (_rp is not null)
        {
            try { return await CallAsync<string>("eval", [code], CallTimeout).ConfigureAwait(false) ?? ""; }
            catch (CdpException e) { return "✖ " + e.Message; }
        }
        string wrapped = "(async function(){ var __r = await (0, eval)(" + JsonSerializer.Serialize(code) + ");" +
                         " if (__r === undefined) return 'undefined';" +
                         " if (typeof __r === 'function') return String(__r);" +
                         " try { var __s = JSON.stringify(__r, function(k,v){ return typeof v === 'function' ? '[function]' : v; }, 2);" +
                         " return __s === undefined ? String(__r) : (__s.length > 200000 ? __s.substr(0,200000)+'\\n…' : __s); }" +
                         " catch (e) { return String(__r) + '  (' + e.message + ')'; } })()";
        try
        {
            var r = await _cdp!.EvaluateAsync(wrapped, CallTimeout).ConfigureAwait(false);
            return r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : r.GetRawText();
        }
        catch (CdpException e) { return "✖ " + e.Message; }
    }

    public ValueTask DisposeAsync() => _cdp is not null ? _cdp.DisposeAsync() : _rp!.DisposeAsync();

    // ------------------------------------------------------------------ monitor, comparar, grupo

    /// <summary>Rutas extra que el monitor vigila (la tabla de trucos).</summary>
    public Task SetWatchPathsAsync(IEnumerable<GamePath> paths) =>
        CallAsync<bool>("watchPaths", new RawArg("[" + string.Join(",", paths.Select(p => GamePath.Normalize(p.Json))) + "]"));

    /// <summary>Foto A/B por partes (como el escaneo): el juego no se congela. Agentes antiguos: de una vez.</summary>
    public async Task<SnapshotInfo> SnapshotAsync(string slot, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        try { await CallAsync<JsonElement>("snapBegin", [slot], CallTimeout, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await CallAsync<SnapshotInfo>("snapshot", [slot], ScanTimeout, ct).ConfigureAwait(false) ?? new();
        }
        int stepMs = _cdp is not null ? 30 : Info.IsRgss ? 12 : 25;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var st = await CallAsync<ScanProgress>("scanStep", [stepMs], CallTimeout, ct).ConfigureAwait(false) ?? new();
            progress?.Report(st);
            if (st.Done) return st.Snap ?? new SnapshotInfo();
            if (_cdp is not null) await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }

    public async Task<DiffResult> DiffAsync(int limit = 5000) =>
        await CallAsync<DiffResult>("diff", [limit], ScanTimeout).ConfigureAwait(false) ?? new();

    public Task<RmParty?> RmPartyAsync() => CallAsync<RmParty>("rmParty");
    public Task<long> RmSetGoldAsync(long gold) => CallAsync<long>("rmSetGold", gold);
    public Task<int> RmSetItemAsync(string kind, int id, int count) => CallAsync<int>("rmSetItem", kind, id, count);
    public Task<bool> RmSetActorAsync(int actorId, string field, double value) => CallAsync<bool>("rmSetActor", actorId, field, value);

    private sealed record RawArg(string Raw);
}
