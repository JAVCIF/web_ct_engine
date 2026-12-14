// Prueba de humo del núcleo contra un navegador con --remote-debugging-port.
using WebCTEngine.Core;
using WebCTEngine.Core.Launch;

int port = args.Length > 0 ? int.Parse(args[0]) : 9333;
int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  OK   " : "  FALLA ") + what); if (!ok) fails++; }

var open = await GameLauncher.ScanOpenGamesAsync(port, 1);
Check(open.Count == 1, $"juego abierto detectado en {port}: {open.FirstOrDefault()?.Title}");

await using var s = await GameSession.ConnectAsync(port);
Check(s.Info.IsRpgMaker && s.Info.Title == "Juego Prueba", $"info: {s.Info.Engine} / {s.Info.Title}");

// Escáner: buscar el oro (616), luego cambiarlo desde el juego y "siguiente: = 700"
var sum = await s.FirstScanAsync(new ScanArgs { Value = "616" });
Check(sum.Count >= 1, $"primera búsqueda 616 → {sum.Count} resultados (revisados {sum.Scanned}, {sum.Ms} ms)");
await s.EvalAsync("$gameParty._gold = 700");
sum = await s.NextScanAsync(new ScanArgs { Mode = ScanMode.Exact, Value = "700" });
var page = await s.ResultsAsync(0, 10);
Check(sum.Count == 1 && page.Rows[0].PathText == "$gameParty._gold", $"siguiente = 700 → {page.Rows.FirstOrDefault()?.PathText} «{page.Rows.FirstOrDefault()?.Label}»");

// Búsqueda de valor desconocido + "disminuyó" para encontrar el HP que baja solo
sum = await s.FirstScanAsync(new ScanArgs { Mode = ScanMode.Unknown });
await Task.Delay(350);
sum = await s.NextScanAsync(new ScanArgs { Mode = ScanMode.Decreased });
page = await s.ResultsAsync(0, 10);
Check(page.Rows.Any(r => r.PathText == "$gameActors._data[1]._hp"), "desconocido → disminuyó: " + string.Join(", ", page.Rows.Select(r => r.Label)));

// Congelar la variable 25 (la reescribe un evento común paralelo cada frame)
var v25 = new GamePath("[\"$gameVariables\",\"_data\",25]");
Check(await s.FreezeAsync(v25, "999"), "congelar V25 = 999");
await Task.Delay(300);
var rd = await s.ReadAsync([v25]);
var viaGame = await s.EvalAsync("$gameVariables.value(25)");
Check(rd[0].Value.GetDouble() == 999 && viaGame == "999", $"tras 300 ms el juego sigue viendo {viaGame} ({rd[0].Label})");

// Escribir sobre algo congelado desde la herramienta sí cambia el valor congelado
await s.WriteAsync(v25, "1234");
await Task.Delay(100);
Check(await s.EvalAsync("$gameVariables.value(25)") == "1234", "escribir sobre congelado → 1234");

// Cargar partida (reemplaza $gameVariables): el congelado se reinstala solo
await s.EvalAsync("simulateLoad()");
await Task.Delay(400);
Check(await s.EvalAsync("$gameVariables.value(25)") == "1234", "tras 'cargar partida' sigue congelado");

// Congelar HP del actor
var hp = new GamePath("[\"$gameActors\",\"_data\",1,\"_hp\"]");
await s.FreezeAsync(hp, "500");
await Task.Delay(350);
Check(await s.EvalAsync("$gameActors._data[1]._hp") == "500", "HP congelado en 500 aunque el juego lo baja");

// Monitor: intentos bloqueados muestran el evento común
await s.SetWatchAsync(true);
await s.UnfreezeAsync(v25);
await Task.Delay(200);
var log = await s.LogSinceAsync(0);
Check(log.Any(e => e.Source.StartsWith("CE1 SyncHP")), "monitor: " + string.Join(" | ", log.Take(3).Select(e => $"{e.Label}: {e.Old}→{e.Val} ({e.Source}{(e.Blocked ? ", bloqueado" : "")})")));

// Tabla de variables
var vars = await s.VarsAsync("var");
Check(vars.Count == 40 && vars[24].Name == "HP Yuu", $"tabla de variables: {vars.Count} filas, V25 = {vars[24].Value}");

// Recarga de página (F5): el agente se reinyecta y los congelados se reaplican
await s.EvalAsync("location.reload()");
await Task.Delay(1500);
await s.RefreshInfoAsync();
Check(await s.EvalAsync("$gameActors._data[1]._hp") == "500", "tras F5 el HP sigue congelado (reinyección)");

Console.WriteLine("Consola: " + (await s.EvalAsync("({hp: $gameActors._data[1]._hp, oro: $gameParty._gold})")).Replace("\n", " "));
Console.WriteLine(fails == 0 ? "\nTODO OK" : $"\n{fails} FALLAS");
return fails;
