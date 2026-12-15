using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WebCTEngine.Core.Names;

/// <summary>
/// Glosario sin conexión para nombres de variables japoneses: reemplaza los términos conocidos
/// («好感度_ミア» → «afecto_ミア»). No necesita internet ni configuración.
/// </summary>
public static class Glossary
{
    private static readonly Lazy<(Dictionary<char, List<(string Ja, string Es, string En)>> ByFirst, int Count)> Data = new(Load);

    public static int Count => Data.Value.Count;

    private static (Dictionary<char, List<(string, string, string)>>, int) Load()
    {
        var map = new Dictionary<char, List<(string, string, string)>>();
        int n = 0;
        using var st = typeof(Glossary).Assembly.GetManifestResourceStream("ja-glossary.json");
        if (st is null) return (map, 0);
        using var doc = JsonDocument.Parse(st);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Name.StartsWith('_') || p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() < 2) continue;
            var t = (p.Name, p.Value[0].GetString() ?? "", p.Value[1].GetString() ?? "");
            if (!map.TryGetValue(p.Name[0], out var list)) map[p.Name[0]] = list = [];
            list.Add(t);
            n++;
        }
        foreach (var l in map.Values) l.Sort((a, b) => b.Item1.Length.CompareTo(a.Item1.Length));   // la más larga primero
        return (map, n);
    }

    private static readonly Regex JapaneseRx = new(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}ｦ-ﾟ]");

    public static bool HasJapanese(string? s) => !string.IsNullOrEmpty(s) && JapaneseRx.IsMatch(s);

    // Un término en ASCII (como «H») solo cuenta si no está pegado a otras letras latinas («Hall»)
    private static bool InsideWord(string s, int i, int len) =>
        (i > 0 && char.IsAsciiLetter(s[i - 1])) || (i + len < s.Length && char.IsAsciiLetter(s[i + len]));

    /// <summary>Glosa del nombre, o "" si no tiene japonés o no se reconoció ningún término.</summary>
    public static string Gloss(string name, string lang)
    {
        if (!HasJapanese(name)) return "";
        var map = Data.Value.ByFirst;
        var sb = new StringBuilder();
        bool any = false;
        string s = name.Normalize(NormalizationForm.FormKC);   // ｼｬﾜｰ → シャワー, ＬＶ → LV
        for (int i = 0; i < s.Length;)
        {
            if (map.TryGetValue(s[i], out var cands))
            {
                var hit = cands.FirstOrDefault(c => string.CompareOrdinal(s, i, c.Ja, 0, c.Ja.Length) == 0 &&
                                                    (HasJapanese(c.Ja) || !InsideWord(s, i, c.Ja.Length)));
                if (hit.Ja is not null)
                {
                    string tr = lang == "en" ? hit.En : hit.Es;
                    if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '[' && sb[^1] != '/') sb.Append(' ');
                    sb.Append(tr).Append(' ');
                    i += hit.Ja.Length;
                    any = true;
                    continue;
                }
            }
            char c = s[i] switch { '【' or '［' or '「' => '[', '】' or '］' or '」' => ']', '／' => '/', _ => s[i] };
            if ((c == ']' || c == '/') && sb.Length > 0 && sb[^1] == ' ') sb.Length--;
            sb.Append(c);
            i++;
        }
        return any ? Regex.Replace(sb.ToString(), @"\s{2,}", " ").Trim() : "";
    }
}

/// <summary>
/// Traducción en línea de nombres (opcional, desactivada por defecto). Solo se envían los nombres
/// de variables e interruptores, nunca valores ni datos del juego.
/// </summary>
public static class NameTranslator
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>provider: "google" (sin clave, no oficial) o "deepl" (clave de API). lang: "es" | "en".</summary>
    public static async Task<Dictionary<string, string>> TranslateAsync(string provider, string? deeplKey, string lang,
                                                                         IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        var todo = texts.Where(Glossary.HasJapanese).Distinct().ToList();
        if (todo.Count == 0) return [];
        return provider == "deepl"
            ? await DeepLAsync(deeplKey ?? throw new InvalidOperationException("deepl-key"), lang, todo, ct).ConfigureAwait(false)
            : await GoogleAsync(lang, todo, ct).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> GoogleAsync(string lang, List<string> texts, CancellationToken ct)
    {
        var res = new Dictionary<string, string>();
        // Varios nombres por petición, separados por saltos de línea (la URL no debe pasar de ~2000 caracteres)
        var batch = new List<string>();
        int len = 0;
        async Task Flush()
        {
            if (batch.Count == 0) return;
            var lines = await GoogleOneAsync(lang, string.Join("\n", batch), ct).ConfigureAwait(false);
            if (lines.Count == batch.Count)
                for (int i = 0; i < batch.Count; i++) res[batch[i]] = lines[i];
            else
                foreach (var t in batch)   // no cuadró la división: uno por uno
                {
                    var one = await GoogleOneAsync(lang, t, ct).ConfigureAwait(false);
                    res[t] = string.Join(" ", one);
                }
            batch.Clear();
            len = 0;
        }
        foreach (var t in texts)
        {
            int l = Uri.EscapeDataString(t).Length + 3;
            if (len + l > 1800) await Flush().ConfigureAwait(false);
            batch.Add(t);
            len += l;
        }
        await Flush().ConfigureAwait(false);
        return res;
    }

    private static async Task<List<string>> GoogleOneAsync(string lang, string text, CancellationToken ct)
    {
        string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=ja&tl=" + (lang == "en" ? "en" : "es") +
                     "&dt=t&q=" + Uri.EscapeDataString(text);
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct).ConfigureAwait(false));
        var sb = new StringBuilder();
        foreach (var seg in doc.RootElement[0].EnumerateArray())
            if (seg.ValueKind == JsonValueKind.Array && seg[0].ValueKind == JsonValueKind.String) sb.Append(seg[0].GetString());
        return sb.ToString().Split('\n').Select(x => x.Trim()).ToList();
    }

    private static async Task<Dictionary<string, string>> DeepLAsync(string key, string lang, List<string> texts, CancellationToken ct)
    {
        var res = new Dictionary<string, string>();
        string host = key.Trim().EndsWith(":fx", StringComparison.Ordinal) ? "https://api-free.deepl.com" : "https://api.deepl.com";
        foreach (var chunk in texts.Chunk(50))
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, host + "/v2/translate")
            {
                Content = JsonContent.Create(new { text = chunk, source_lang = "JA", target_lang = lang == "en" ? "EN-US" : "ES" })
            };
            req.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key.Trim());
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"DeepL {(int)resp.StatusCode}");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var arr = doc.RootElement.GetProperty("translations");
            for (int i = 0; i < chunk.Length && i < arr.GetArrayLength(); i++)
                res[chunk[i]] = arr[i].GetProperty("text").GetString() ?? "";
        }
        return res;
    }
}
