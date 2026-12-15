// Prueba del puente RGSS contra el juego simulado (tests/rgss/fake_rgss.rb).
using System.Diagnostics;
using System.Text;
using WebCTEngine.Core;
using WebCTEngine.Core.Launch;

int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  OK  " : "  FALLA ") + what); if (!ok) fails++; }

string fake = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../rgss/fake_rgss.rb"));
string dir = Path.Combine(Path.GetTempPath(), "wct_rgss_game");
if (Directory.Exists(dir)) Directory.Delete(dir, true);
Directory.CreateDirectory(dir);
string exe = Path.Combine(dir, "Game.exe");
File.WriteAllBytes(exe, []);
string iniText = "[Game]\r\nLibrary=System\\RGSS301.dll\r\nScripts=Data\\Scripts.rvdata2\r\nTitle=Juego de prueba ñ\r\nRTP=RPGVXAce\r\n";
File.WriteAllText(Path.Combine(dir, "Game.ini"), iniText, new UTF8Encoding(false));
Process.Start("ruby", [fake, dir, "--make-scripts"])!.WaitForExit();

Console.WriteLine("Detección / instalación");
var det = GameDetector.Detect(exe);
Check(det.Kind == GameKind.RpgMakerVXAce && det.Title == "Juego de prueba ñ", $"detecta {det.KindText} · {det.Title}");
int port = 9391;
RgssBridge.Install(exe, port);
RgssBridge.Install(exe, port);   // idempotente
string ini = File.ReadAllText(Path.Combine(dir, "Game.ini"));
Check(ini.Contains("Scripts=WebCT_Scripts.dat\r\n") && ini.Contains("Title=Juego de prueba ñ"), "Game.ini apunta al puente y conserva lo demás");
Check(File.Exists(Path.Combine(dir, "WebCT_Scripts.dat")), "WebCT_Scripts.dat creado");

var game = Process.Start(new ProcessStartInfo("ruby", [fake, dir]) { RedirectStandardError = true, UseShellExecute = false })!;
_ = Task.Run(async () => { var e = await game.StandardError.ReadToEndAsync(); if (e.Length > 0) Console.WriteLine("[ruby] " + e); });
string? probe = null;
for (int i = 0; i < 40 && probe is null; i++) { await Task.Delay(250); probe = await GameLauncher.ProbeAnyAsync(port); }
Check(probe == "bridge", "el puente responde: " + probe);
// Sin autenticarse: el saludo solo trae el reto (nada del juego) y lo demás no recibe respuesta
using (var raw = new System.Net.Sockets.TcpClient())
{
    await raw.ConnectAsync("127.0.0.1", port);
    var st = raw.GetStream();
    var rdr = new StreamReader(st);
    Task<string?>? pending = null;   // una lectura que quedó sin respuesta se reutiliza en la siguiente pregunta
    async Task<string?> Ask(string line)
    {
        await st.WriteAsync(Encoding.ASCII.GetBytes(line + "\n"));
        pending ??= rdr.ReadLineAsync();
        if (await Task.WhenAny(pending, Task.Delay(1500)) != pending) return null;
        var r = pending.Result;
        pending = null;
        return r;
    }
    var hello = await Ask("{\"id\":1,\"m\":\"hello\",\"a\":[]}");
    Check(hello is not null && hello.Contains("\"nonce\"") && !hello.Contains("\"title\"") && !hello.Contains("\"dir\""),
          "saludo sin autenticar: solo el reto, sin título ni carpeta");
    Check(await Ask("{\"id\":2,\"m\":\"eval\",\"a\":[\"1+1\"]}") is null, "sin autenticar, eval no recibe respuesta");
    var bad = await Ask("{\"id\":3,\"m\":\"auth\",\"a\":[\"" + new string('0', 64) + "\"]}");
    Check(bad is not null && bad.Contains("\"ok\":false"), "respuesta falsa al reto: rechazada");
    // Respuesta calculada para OTRO puerto (como haría un programa que reenvía el reto): rechazada
    string nonce = System.Text.Json.JsonDocument.Parse(hello!).RootElement.GetProperty("r").GetProperty("nonce").GetString()!;
    var relay = await Ask("{\"id\":4,\"m\":\"auth\",\"a\":[\"" + WebCTEngine.Core.RenPy.RenPyClient.Mac(nonce, port + 1) + "\"]}");
    Check(relay is not null && relay.Contains("\"ok\":false"), "respuesta para otro puerto: rechazada");
    var good = await Ask("{\"id\":5,\"m\":\"auth\",\"a\":[\"" + WebCTEngine.Core.RenPy.RenPyClient.Mac(nonce, port) + "\"]}");
    Check(good is not null && good.Contains("\"ok\":true"), "respuesta correcta al reto: autorizada");
}
var open = await GameLauncher.ScanOpenGamesAsync(port, 1);
Check(open.Count == 1 && open[0].Browser == "RPG Maker (RGSS)", "aparece en juegos abiertos: " + string.Join(",", open.Select(o => o.Browser + " " + o.Title)));
var id = await GameSession.IdentifyAsync(port);
Check(id?.SameExe(exe) == true, "identifica el juego por carpeta");

await using var s = await GameSession.ConnectAsync(port, "es");
Check(s.Info.IsRgss && s.Info.IsRpgMaker && s.Info.Engine.Contains("VX Ace") && s.Info.Title == "Prueba RGSS ñ" && s.Info.InGame,
      $"info: {s.Info.Profile} · {s.Info.Engine} · {s.Info.Title} · en juego={s.Info.InGame}");

Console.WriteLine("Variables");
var vars = await s.VarsAsync("var");
var v25 = vars.FirstOrDefault(v => v.Id == 25);
Check(vars.Count == 25 && v25?.Name == "HP Yuu" && v25.Value.ToString() == "151", $"25 variables, V25 «{v25?.Name}» = {v25?.Value}");
var sw = await s.VarsAsync("sw");
Check(sw.Count == 2 && sw[1].Name == "Puerta abierta", "interruptores con nombre");

Console.WriteLine("Escáner (número tal cual se ve en pantalla)");
var party = await s.RmPartyAsync();
long gold = party!.Gold;
var sum = await s.FirstScanAsync(new ScanArgs { Mode = ScanMode.Between, Value = (gold - 3).ToString(), Value2 = gold.ToString() });   // el oro baja solo
var page = await s.ResultsAsync(0, 50);
var goldRow = page.Rows.FirstOrDefault(r => r.Label == "Oro");
Check(goldRow is not null, $"busca {gold} → {sum.Count} resultados, incluye «Oro» ({goldRow?.PathText})");
await Task.Delay(1200);   // el evento común gasta 1 de oro cada 30 fotogramas
var next = await s.NextScanAsync(new ScanArgs { Mode = ScanMode.Decreased });
page = await s.ResultsAsync(0, 50);
Check(next.Count >= 1 && page.Rows.Any(r => r.Label == "Oro"), $"«disminuyó» deja {next.Count}: {string.Join(", ", page.Rows.Select(r => r.Label))}");

Console.WriteLine("Escribir / congelar");
var gp = new GamePath("[\"$game_party\",\"@gold\"]");
Check(await s.WriteAsync(gp, "1234"), "escribe oro 1234");
var rd = await s.ReadAsync([gp]);
Check(rd[0].Value.ToString() is "1234" or "1233", "lee oro " + rd[0].Value);
await s.SetWatchAsync(true);
await s.FreezeAsync(gp, "5000");
var v25p = new GamePath("[\"$game_variables\",25]");
await s.FreezeAsync(v25p, "999");
await Task.Delay(1500);
rd = await s.ReadAsync([gp, v25p]);
Check(rd[0].Value.ToString() == "5000" && rd[1].Value.ToString() == "999", $"congelados aguantan: oro {rd[0].Value}, V25 {rd[1].Value}");
Check(rd[0].Value.ValueKind == System.Text.Json.JsonValueKind.Number, "sigue siendo número entero de Ruby");
var log = await s.LogSinceAsync(0);
foreach (var e in log.Take(6)) Console.WriteLine($"     · {e.Label} | {e.Old} → {e.Val} | {e.Source} | bloqueado={e.Blocked} ×{e.Count}");
Check(log.Any(e => e.Blocked && e.Label.StartsWith("Variable 25") && e.Source.Contains("EC 6 (Bajar HP)") && e.Source.Contains("línea 1")),
      "monitor: intento bloqueado de V25 con origen «EC 6 (Bajar HP) · línea 1»");
Check(log.Any(e => e.Blocked && e.Label == "Oro"), "monitor: intento bloqueado sobre el oro");
await s.UnfreezeAllAsync();
await Task.Delay(800);
rd = await s.ReadAsync([v25p]);
Check(rd[0].Value.ToString() == "151", "al descongelar el juego vuelve a imponer 151: " + rd[0].Value);

Console.WriteLine("Grupo");
Check(await s.RmSetGoldAsync(77777) is 77777 or 77776, "oro → 77777");
Check(await s.RmSetItemAsync("item", 1, 12) == 12, "Poción → 12");
Check(await s.RmSetItemAsync("item", 2, 150) == 99, "Éter tope 99");
Check(await s.RmSetItemAsync("weapon", 1, 1) == 1, "Espada → 1");
Check(await s.RmSetActorAsync(1, "hp", 400) && await s.RmSetActorAsync(1, "level", 42), "Yuu hp 400, nivel 42");
party = await s.RmPartyAsync();
var yuu = party!.Actors.First();
Check(yuu.Name == "Yuu" && yuu.Hp == 400 && yuu.Level == 42 && yuu.Mhp == 500, $"actor: {yuu.Name} hp {yuu.Hp}/{yuu.Mhp} nv {yuu.Level}");
Check(party.Inv.Any(i => i.Name == "Poción" && i.Count == 12) && party.Inv.Any(i => i.Name == "Éter" && i.Count == 99), "inventario con nombres");
var actorHp = new GamePath("[\"$game_actors\",1,\"@hp\"]");
rd = await s.ReadAsync([actorHp]);
Check(rd[0].Label == "Yuu · hp" && rd[0].Value.ToString() == "400", "etiqueta de actor: " + rd[0].Label);

Console.WriteLine("Comparar / consola / plantillas");
await s.SnapshotAsync("A");
await s.WriteAsync(new GamePath("[\"$game_switches\",2]"), "true");
await s.SnapshotAsync("B");
var diff = await s.DiffAsync();
Check(diff.Rows.Any(r => r.Label.StartsWith("Interruptor 2")), "comparar A/B: " + string.Join(", ", diff.Rows.Select(r => r.Label)));
Check(await s.EvalAsync("$game_party.gold + 1") is "77778" or "77777", "consola Ruby: " + await s.EvalAsync("$game_party.gold + 1"));
Check((await s.EvalAsync("raise 'x'")).StartsWith("✖ RuntimeError"), "consola con error");
foreach (var t in ScriptTemplates.For("rgss"))
{
    var sec = ScriptSections.Parse(t.Code);
    string r1 = await s.EvalAsync(sec.Enable);
    string r2 = sec.Toggle ? await s.EvalAsync(sec.Disable) : "";
    bool ok = !ScriptSections.IsError(r1) && !ScriptSections.IsError(r2);
    // los de jugador/sistema no existen en el simulado
    bool expected = t.Code.Contains("$game_player") || t.Code.Contains("$game_system");
    Check(ok || expected, $"plantilla «{t.NameEs}»{(ok ? "" : " (esperado en el simulado: " + r1 + ")")}");
}
Check(!ScriptTemplates.For("rgss").Any(t => t.Engine == "generic"), "sin plantillas JS en RGSS");

Console.WriteLine("Restaurar");
File.WriteAllText(Path.Combine(dir, "stop.txt"), "");
game.WaitForExit(5000);
Check(RgssBridge.Remove(exe), "quita el puente");
Check(File.ReadAllText(Path.Combine(dir, "Game.ini")) == iniText && !File.Exists(Path.Combine(dir, "WebCT_Scripts.dat")) &&
      !File.Exists(Path.Combine(dir, "Game.ini.wct.bak")), "Game.ini idéntico al original, sin archivos extra");

Console.WriteLine(fails == 0 ? "TODO OK" : $"{fails} FALLAS");
return fails;
