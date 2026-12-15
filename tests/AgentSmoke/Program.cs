// Pruebas del agente JS y del núcleo (sin interfaz).
// Parte 1: sin navegador (glosario, .wcte, números, rutas). Parte 2: contra Chrome con
// --remote-debugging-port y tests/mock/agent-mock.html (y --allow-file-access-from-files para los mapas).
// Uso: AgentSmoke [puerto]   (sin puerto: solo la parte 1)
using System.Text.Json;
using WebCTEngine.Core;
using WebCTEngine.Core.Config;
using WebCTEngine.Core.Names;

int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  OK  " : "  FALLA ") + what); if (!ok) fails++; }
Console.OutputEncoding = System.Text.Encoding.UTF8;

Console.WriteLine("Sin navegador");
Check(Glossary.Gloss("【清潔度】広間/Hall", "es") == "[limpieza] salón/Hall", "glosario: " + Glossary.Gloss("【清潔度】広間/Hall", "es"));
Check(Glossary.Gloss("H時行動許可回数", "en") == "during H action allowed count", "glosario en inglés");
Check(Glossary.Gloss("Gold", "es") == "", "sin japonés no hay glosa");
var tf = new TableFile { Names = new() { ["var:79"] = "  veces H  ", ["evil"] = "x", ["sw:3"] = new string('a', 300) } };
tf.Sanitize();
Check(tf.Names!.Count == 2 && tf.Names["var:79"] == "veces H" && tf.Names["sw:3"].Length == 120, ".wcte: nombres validados y recortados");
Check(NumberText.TryParse("12,5", out var d1) && d1 == 12.5 && !NumberText.TryParse("abc", out _) && !NumberText.TryParse("", out _), "números: coma decimal y rechazo de basura");
Check(GamePath.CanonicalJs("[\"g\",\"arr\",\"0\"]") == GamePath.CanonicalJs("[\"g\",\"arr\",0]") &&
      GamePath.CanonicalJs("[\"g\",\"01\"]") != GamePath.CanonicalJs("[\"g\",1]"), "rutas JS: [\"0\"] = [0], \"01\" no");
bool rejected = false;
try { _ = new GamePath("[\"g\",\"x\"];alert(1)//"); GamePath.Normalize("[\"g\",\"x\"];alert(1)//"); } catch (ArgumentException) { rejected = true; }
Check(rejected, "ruta con inyección rechazada");

if (args.Length == 0) { Console.WriteLine(fails == 0 ? "TODO OK" : $"{fails} FALLAS"); return fails; }

Console.WriteLine("Agente JS (Chrome)");
int port = int.Parse(args[0]);
await using var s = await GameSession.ConnectAsync(port, "es");
Check(s.Info.Profile == "rmmz", "perfil " + s.Info.Profile);
GamePath P(string j) => new(j);
var gold = P("[\"g\",\"gold\"]");

// Escaneo por partes: el juego sigue corriendo, «Anterior» guarda el valor previo al filtro
int steps = 0;
int t0 = int.Parse(await s.EvalAsync("ticks"));
// En RPG Maker «juego» son los objetos $game*; los datos de prueba (window.g) entran con «todo»
var r = await s.FirstScanAsync(new ScanArgs { Value = "616", Scope = ScanScope.All }, new Progress<ScanProgress>(_ => steps++));
int t1 = int.Parse(await s.EvalAsync("ticks"));
Check(r.Count >= 1 && r.Scanned > 180000, $"escaneo: {r.Count} de {r.Scanned} valores en {steps} pasos");
Check(t1 - t0 >= 1, $"el juego siguió corriendo durante el escaneo ({t1 - t0} ticks)");
await s.EvalAsync("g.gold = 700");
r = await s.NextScanAsync(new ScanArgs { Mode = ScanMode.Increased });
var row = (await s.ResultsAsync(0, 10)).Rows.FirstOrDefault(x => x.PathText == "g.gold");
Check(r.Count == 1 && row?.Previous.ToString() == "616" && row.Value.ToString() == "700", $"«Anterior» {row?.Previous} → {row?.Value}");

// Validación de valores
bool bad = false;
try { await s.FirstScanAsync(new ScanArgs { Mode = ScanMode.Between, Value = "1", Value2 = "" }); } catch (ScanValueException) { bad = true; }
Check(bad, "«Entre» con el segundo valor vacío se rechaza");
Check(await s.WriteAsync(P("[\"g\",\"rate\"]"), "2,25") && await s.EvalAsync("g.rate") == "2.25", "coma decimal al editar");
Check(!await s.WriteAsync(gold, "abc") && await s.EvalAsync("g.gold") == "700", "texto inválido: la escritura falla");
Check(!await s.WriteAsync(P("[\"g\",\"flag\"]"), "quizas"), "sí/no inválido: falla");
Check(!await s.FreezeAsync(P("[\"g\",\"fixed\"]"), "99"), "congelado imposible: falla");
await s.EvalAsync("window.g = Object.assign({}, window.g); 1");
await Task.Delay(500);
Check(await s.EvalAsync("g.fixed") == "5", "y no se aplica más tarde al reemplazar el objeto");

// Identidad de rutas: [0] y ["0"] son la misma celda
var a0 = P("[\"g\",\"arr\",0]"); var a0s = P("[\"g\",\"arr\",\"0\"]");
await s.FreezeAsync(a0, "50"); await s.FreezeAsync(a0s, "50");
await s.UnfreezeAsync(a0s);
var rr = await s.ReadAsync([a0, a0s]);
Check(!rr[0].Locked && !rr[1].Locked && !s.IsFrozen(a0), "[0] y [\"0\"]: un solo congelado");

// Texto largo congelado: vuelve completo tras recargar la página
string big = new string('x', 100) + "FINAL";
await s.EvalAsync($"g.name = '{big}'");
await s.FreezeAsync(P("[\"g\",\"name\"]"));
string inst = s.Info.Instance ?? "";
bool reinj = false; s.Reinjected += () => reinj = true;
await s.EvalAsync("setTimeout(() => location.reload(), 50); 1");
await Task.Delay(1500);
await s.ReadAsync([gold]);
await Task.Delay(600);
await s.RefreshInfoAsync();
Check(reinj && await s.EvalAsync("g.name.length") == "105", "texto largo congelado repuesto completo tras F5");
Check(!string.IsNullOrEmpty(s.Info.Instance) && s.Info.Instance != inst, "la instancia cambia al recargar");

// Monitor por sondeo: «detectado en»
await s.SetWatchAsync(true);
await s.SetWatchPathsAsync([gold]);
await Task.Delay(400);
await s.EvalAsync("g.gold = 800");
await Task.Delay(800);
var log = await s.LogSinceAsync(0);
Check(log.Any(e => e.Source.StartsWith("detectado en")), "monitor: " + string.Join(" | ", log.Select(e => e.Source)));

// Foto A/B por partes
await s.SnapshotAsync("A");
await s.EvalAsync("$gameVariables.setValue(5, 42); 1");
await s.SnapshotAsync("B");
var diff = await s.DiffAsync();
Check(diff.Rows.Any(x => x.Label.StartsWith("Variable 5")), "comparar A/B por partes: " + string.Join(", ", diff.Rows.Select(x => x.Label)));

// Dónde se usa (lee data/Map001.json)
var u = await s.VarUsageAsync("var", 79);
Check(u.Supported && u.Maps == 1 && u.Rows.Count == 3, $"dónde se usa: {u.Rows.Count} usos en {u.Maps} mapa(s)");
Check(u.Rows[0].What == "= 3" && u.Rows[0].Text.Contains("You can only act 3 times.") && u.Rows[0].Text[0].StartsWith("Mia:"),
      "con el diálogo de alrededor y sin códigos de color");

Console.WriteLine(fails == 0 ? "TODO OK" : $"{fails} FALLAS");
return fails;
