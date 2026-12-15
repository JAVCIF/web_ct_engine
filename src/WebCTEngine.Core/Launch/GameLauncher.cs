using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using WebCTEngine.Core.Cdp;

namespace WebCTEngine.Core.Launch;

public sealed record OpenGame(int Port, string Browser, string Title, string Url);

/// <summary>
/// Abre el juego con el puerto de depuración (sin tocar sus archivos) y busca
/// juegos que ya estén escuchando.
/// </summary>
public static class GameLauncher
{
    public static string DebugArgs(int port) => $"--remote-debugging-port={port}";

    /// <summary>¿Es Electron? (no lleva carpeta de app como argumento)</summary>
    public static bool IsElectron(string dir) =>
        File.Exists(Path.Combine(dir, "resources", "app.asar")) || Directory.Exists(Path.Combine(dir, "resources", "app"));

    public static int FindFreePort(int start = 9222, int span = 50)
    {
        for (int p = start; p < start + span; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p);
                l.Start(); l.Stop();
                return p;
            }
            catch (SocketException) { }
        }
        throw new InvalidOperationException("no-free-port");
    }

    /// <summary>
    /// Lanza el juego (directo o vía Locale Emulator) y espera a que el puerto responda.
    /// NW.js: el puerto va en package.json ("chromium-args") y el .exe se abre sin argumentos,
    /// porque algunas versiones de NW.js no encuentran el juego si reciben argumentos.
    /// Electron / juegos sin package.json: el puerto va como argumento.
    /// </summary>
    /// <summary>
    /// Restaurar solo: NW.js vuelve a su package.json en cuanto el juego abre el puerto (el proceso
    /// ya leyó los argumentos), y Ren'Py/RGSS quitan el puente cuando el juego se cierra.
    /// Así el puerto no queda abierto si luego abres el juego sin Web CT.
    /// </summary>
    public static bool AutoRestore { get; set; } = true;

    /// <summary>¿Está libre el puerto? (nadie escucha en 127.0.0.1)</summary>
    public static bool PortFree(int port)
    {
        try
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Si el juego está cerrado, deshace lo que Web CT le agregó. true si había algo que deshacer.</summary>
    public static bool RestoreIfIdle(string exePath)
    {
        try { return File.Exists(exePath) && !RgssBridge.IsRunning(exePath) && RestoreOriginal(exePath); }
        catch { return false; }
    }

    public static async Task<int> LaunchAsync(string exePath, bool useLocaleEmulator, string? leProcPath,
                                              int port = 9222, TimeSpan? wait = null, CancellationToken ct = default)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(exePath))!;

        // Puerto ocupado (otro juego abierto): se usa el siguiente libre, así puede haber varios juegos a la vez
        if (await ProbeAnyAsync(port, ct).ConfigureAwait(false) is not null || !PortFree(port))
        {
            int first = port;
            port = -1;
            for (int p = first + 1; p < first + 20; p++)
                if (PortFree(p) && await ProbeAnyAsync(p, ct).ConfigureAwait(false) is null) { port = p; break; }
            if (port < 0) throw new PortBusyException(first);
        }

        var det = GameDetector.Detect(exePath);
        var kind = det.Kind;
        if (kind == GameKind.Html) return await LaunchHtmlAsync(exePath, port, wait, ct).ConfigureAwait(false);

        var gameArgs = new List<string>();
        bool patchedPackage = false;
        if (kind == GameKind.RenPy)
            RenPyBridge.Install(dir, port);
        else if (det.IsRgss)
            RgssBridge.Install(exePath, port);
        else if (!IsElectron(dir) && PackageJsonCompat.FindPackageJson(dir) is not null)
        {
            PackageJsonCompat.EnsurePort(dir, port);
            patchedPackage = true;
        }
        else
            gameArgs.Add($"--remote-debugging-port={port}");

        ProcessStartInfo psi;
        if (useLocaleEmulator && !string.IsNullOrEmpty(leProcPath) && File.Exists(leProcPath))
        {
            psi = new ProcessStartInfo(leProcPath) { WorkingDirectory = dir, UseShellExecute = false };
            psi.ArgumentList.Add("-run");
            psi.ArgumentList.Add(exePath);
        }
        else
        {
            psi = new ProcessStartInfo(exePath) { WorkingDirectory = dir, UseShellExecute = false };
        }
        foreach (var a in gameArgs) psi.ArgumentList.Add(a);
        Process.Start(psi);

        if (det.UsesBridge)
        {
            // Ren'Py tarda más (compila los .rpy la primera vez); RGSS responde al primer fotograma
            var until = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(kind == GameKind.RenPy ? 120 : 60));
            while (DateTime.UtcNow < until)
            {
                ct.ThrowIfCancellationRequested();
                if (await RenPy.RenPyClient.HelloAsync(port, TimeSpan.FromMilliseconds(800), ct).ConfigureAwait(false) is not null) return port;
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            throw new TimeoutException(kind == GameKind.RenPy ? "no-renpy-bridge" : "no-rgss-bridge");
        }
        int ready = await WaitCdpAsync(port, wait ?? TimeSpan.FromSeconds(40), ct).ConfigureAwait(false);
        // El proceso ya abrió el puerto: package.json puede volver a su estado original
        if (patchedPackage && AutoRestore) { try { PackageJsonCompat.Restore(dir); } catch { } }
        return ready;
    }

    private static async Task<int> WaitCdpAsync(int port, TimeSpan wait, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await CdpClient.ProbeAsync(port, TimeSpan.FromMilliseconds(400), ct).ConfigureAwait(false) is not null)
            {
                try
                {
                    var t = await CdpClient.ListTargetsAsync(port, ct).ConfigureAwait(false);
                    if (CdpClient.PickGameTarget(t) is not null) return port;
                }
                catch { }
            }
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        throw new TimeoutException("no-debug-port");
    }

    /// <summary>"cdp", "bridge" (Ren'Py / RGSS) o null según lo que escuche en el puerto.</summary>
    public static async Task<string?> ProbeAnyAsync(int port, CancellationToken ct = default)
    {
        if (await CdpClient.ProbeAsync(port, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false) is not null) return "cdp";
        if (await RenPy.RenPyClient.HelloAsync(port, TimeSpan.FromMilliseconds(700), ct).ConfigureAwait(false) is not null) return "bridge";
        return null;
    }

    // ------------------------------------------------------------------ juegos HTML (Twine…)

    /// <summary>Edge o Chrome instalados (Edge viene con Windows).</summary>
    public static string? FindBrowser()
    {
        var c = new List<string>();
        foreach (var env in new[] { "ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA" })
        {
            var b = Environment.GetEnvironmentVariable(env);
            if (string.IsNullOrEmpty(b)) continue;
            c.Add(Path.Combine(b, "Microsoft", "Edge", "Application", "msedge.exe"));
            c.Add(Path.Combine(b, "Google", "Chrome", "Application", "chrome.exe"));
        }
        return c.FirstOrDefault(File.Exists);
    }

    private static async Task<int> LaunchHtmlAsync(string htmlPath, int port, TimeSpan? wait, CancellationToken ct)
    {
        var browser = FindBrowser() ?? throw new FileNotFoundException("browser");
        // Perfil propio: no toca el navegador del usuario y permite el puerto de depuración
        string profile = Path.Combine(Config.ConfigStore.Folder, "browser");
        Directory.CreateDirectory(profile);
        var psi = new ProcessStartInfo(browser) { UseShellExecute = false };
        psi.ArgumentList.Add($"--remote-debugging-port={port}");
        psi.ArgumentList.Add($"--user-data-dir={profile}");
        psi.ArgumentList.Add("--no-first-run");
        psi.ArgumentList.Add("--no-default-browser-check");
        psi.ArgumentList.Add("--allow-file-access-from-files");
        psi.ArgumentList.Add($"--app={new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri}");
        Process.Start(psi);
        return await WaitCdpAsync(port, wait ?? TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
    }

    /// <summary>Deshace lo que Web CT agregó al juego (package.json, puente de Ren'Py o de RGSS).</summary>
    public static bool RestoreOriginal(string exePath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        var det = GameDetector.Detect(exePath);
        if (det.IsRgss) return RgssBridge.Remove(exePath);
        return det.Kind == GameKind.RenPy ? RenPyBridge.Remove(dir) : PackageJsonCompat.Restore(dir);
    }

    /// <summary>Busca juegos abiertos con depuración en un rango de puertos.</summary>
    public static async Task<List<OpenGame>> ScanOpenGamesAsync(int start = 9222, int span = 20, CancellationToken ct = default)
    {
        var tasks = Enumerable.Range(start, span).Select(async port =>
        {
            var browser = await CdpClient.ProbeAsync(port, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
            if (browser is null)
            {
                var hello = await RenPy.RenPyClient.HelloAsync(port, TimeSpan.FromMilliseconds(700), ct).ConfigureAwait(false);
                if (hello is null) return null;
                string title = hello.Value.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : "";
                bool rgss = hello.Value.TryGetProperty("engine", out var en) && en.GetString() == "rgss";
                return rgss ? new OpenGame(port, "RPG Maker (RGSS)", title, "rgss://")
                            : new OpenGame(port, "Ren'Py", title, "renpy://");
            }
            try
            {
                var t = CdpClient.PickGameTarget(await CdpClient.ListTargetsAsync(port, ct).ConfigureAwait(false));
                return t is null ? null : new OpenGame(port, browser, t.Title, t.Url);
            }
            catch { return null; }
        });
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).OfType<OpenGame>().ToList();
    }

    /// <summary>Procesos de ese .exe que ya están corriendo (para avisar que no tienen puerto).</summary>
    public static List<Process> RunningInstances(string exePath)
    {
        string full = Path.GetFullPath(exePath);
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, full, StringComparison.OrdinalIgnoreCase)) list.Add(p);
                else p.Dispose();
            }
            catch { p.Dispose(); }
        }
        return list;
    }

    /// <summary>Intenta cerrar el juego con normalidad; si no responde, lo termina.</summary>
    public static async Task CloseAsync(IEnumerable<Process> procs, TimeSpan grace)
    {
        foreach (var p in procs)
        {
            try
            {
                p.CloseMainWindow();
                if (!await WaitExitAsync(p, grace).ConfigureAwait(false)) p.Kill(true);
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    private static async Task<bool> WaitExitAsync(Process p, TimeSpan t)
    {
        using var cts = new CancellationTokenSource(t);
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return false; }
    }
}

public sealed class PortBusyException(int port) : Exception($"port-busy:{port}")
{
    public int Port { get; } = port;
}

/// <summary>
/// Pone el puerto de depuración en "chromium-args" de package.json (NW.js), con
/// respaldo la primera vez. Edita solo ese valor como texto para no reformatear
/// el archivo. Restore() devuelve el original.
/// </summary>
public static class PackageJsonCompat
{
    private const string BackupSuffix = ".wct.bak";
    private static readonly Regex ArgsRx = new(@"(""chromium-args""\s*:\s*"")((?:[^""\\]|\\.)*)("")");
    private static readonly Regex PortRx = new(@"\s*--remote-debugging-port=\d+");

    public static string? FindPackageJson(string gameRoot)
    {
        var p = Path.Combine(gameRoot, "package.json");
        return File.Exists(p) ? p : null;
    }

    public static bool IsPatched(string gameRoot) =>
        FindPackageJson(gameRoot) is { } p && File.Exists(p + BackupSuffix);

    /// <summary>Devuelve el texto de package.json con el puerto puesto (sin escribir).</summary>
    public static string WithPort(string text, int port)
    {
        string flag = $"--remote-debugging-port={port}";
        var m = ArgsRx.Match(text);
        if (m.Success)
        {
            string args = PortRx.Replace(m.Groups[2].Value, "").Trim();
            args = (args + " " + flag).Trim();
            return text[..m.Groups[2].Index] + args + text[(m.Groups[2].Index + m.Groups[2].Length)..];
        }
        int brace = text.IndexOf('{');
        if (brace < 0) throw new InvalidDataException("package.json");
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        // ¿el objeto está vacío? entonces sin coma
        bool empty = text[(brace + 1)..].TrimStart().StartsWith('}');
        string line = $"{nl}  \"chromium-args\": \"{flag}\"" + (empty ? nl : ",");
        return text[..(brace + 1)] + line + text[(brace + 1)..];
    }

    public static void EnsurePort(string gameRoot, int port)
    {
        var p = FindPackageJson(gameRoot) ?? throw new FileNotFoundException("package.json");
        var raw = File.ReadAllBytes(p);
        bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
        string updated = WithPort(text, port);
        if (updated == text) return;
        using (JsonDocument.Parse(updated)) { }                  // validar antes de escribir
        if (!File.Exists(p + BackupSuffix)) File.WriteAllBytes(p + BackupSuffix, raw);
        var attr = File.GetAttributes(p);
        if (attr.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(p, attr & ~FileAttributes.ReadOnly);
        File.WriteAllText(p, updated, new UTF8Encoding(bom));
    }

    public static bool Restore(string gameRoot)
    {
        var p = FindPackageJson(gameRoot);
        if (p is null || !File.Exists(p + BackupSuffix)) return false;
        File.Copy(p + BackupSuffix, p, true);
        File.Delete(p + BackupSuffix);
        return true;
    }
}

/// <summary>Instala / quita el puente de Ren'Py (game/webct_bridge.py + game/zz_webct_bridge.rpy).</summary>
public static class RenPyBridge
{
    public const string PyName = "webct_bridge.py";
    public const string RpyName = "zz_webct_bridge.rpy";

    private static string Res(string name)
    {
        using var st = typeof(RenPyBridge).Assembly.GetManifestResourceStream(name)
                       ?? throw new InvalidOperationException(name);
        using var r = new StreamReader(st, Encoding.UTF8);
        return r.ReadToEnd();
    }

    public static bool IsInstalled(string gameRoot) => File.Exists(Path.Combine(gameRoot, "game", RpyName));

    public static void Install(string gameRoot, int port)
    {
        string game = Path.Combine(gameRoot, "game");
        if (!Directory.Exists(game)) throw new DirectoryNotFoundException(game);
        WriteIfChanged(Path.Combine(game, PyName), Res(PyName));
        WriteIfChanged(Path.Combine(game, RpyName), Res(RpyName).Replace("__WCT_PORT__", port.ToString()).Replace("__WCT_KEY__", BridgeKey.Value));
    }

    private static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    public static bool Remove(string gameRoot)
    {
        string game = Path.Combine(gameRoot, "game");
        bool any = false;
        foreach (var f in new[] { PyName, RpyName, "zz_webct_bridge.rpyc", "webct_bridge.pyc", "webct_bridge.pyo" })
        {
            var p = Path.Combine(game, f);
            if (File.Exists(p)) { File.Delete(p); any = true; }
        }
        var cache = Path.Combine(game, "__pycache__");
        if (Directory.Exists(cache))
            foreach (var f in Directory.EnumerateFiles(cache, "webct_bridge*")) { File.Delete(f); any = true; }
        return any;
    }
}
