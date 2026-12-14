using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebCTEngine.Core.Cdp;

/// <summary>Un objetivo depurable (ventana/página) que expone NW.js o Electron.</summary>
public sealed record CdpTarget(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("webSocketDebuggerUrl")] string? WebSocketDebuggerUrl);

public sealed class CdpException(string message) : Exception(message);

/// <summary>Cliente mínimo del Chrome DevTools Protocol sobre WebSocket.</summary>
public sealed class CdpClient : IAsyncDisposable
{
    // Sin proxy: el juego siempre está en 127.0.0.1
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly ClientWebSocket _ws = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _recv;
    private int _nextId;

    public event Action? Disconnected;
    public bool IsOpen => _ws.State == WebSocketState.Open;

    public static async Task<List<CdpTarget>> ListTargetsAsync(int port, CancellationToken ct = default)
    {
        var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list", ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<CdpTarget>>(json) ?? [];
    }

    /// <summary>Devuelve el navegador/versión si hay algo escuchando en ese puerto.</summary>
    public static async Task<string?> ProbeAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/version", cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("Browser", out var b) ? b.GetString() ?? "?" : "?";
        }
        catch { return null; }
    }

    /// <summary>Elige la ventana del juego entre los objetivos (descarta DevTools y páginas de fondo).</summary>
    public static CdpTarget? PickGameTarget(IEnumerable<CdpTarget> targets)
    {
        var usable = targets.Where(t =>
                t.WebSocketDebuggerUrl is not null &&
                t.Type is "page" or "app" or "webview" &&
                !t.Url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase) &&
                !t.Url.Contains("_generated_background_page", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return usable.FirstOrDefault(t => t.Url.Contains("index.html", StringComparison.OrdinalIgnoreCase))
               ?? usable.FirstOrDefault();
    }

    public async Task ConnectAsync(string wsUrl, CancellationToken ct = default)
    {
        // Sin keep-alive: el servidor de DevTools de Chromium antiguo (NW.js de RPG Maker)
        // trata los frames ping/pong como error y cierra la conexión.
        _ws.Options.KeepAliveInterval = TimeSpan.Zero;
        await _ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
        _recv = Task.Run(ReceiveLoop);
    }

    public async Task<JsonElement> SendAsync(string method, object? parameters, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!IsOpen) throw new CdpException("not-connected");
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var payload = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { } });
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try { await _ws.SendAsync(payload, WebSocketMessageType.Text, true, ct).ConfigureAwait(false); }
        finally { _sendLock.Release(); }

        using var reg = ct.Register(() => tcs.TrySetCanceled());
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct)).ConfigureAwait(false);
        if (done != tcs.Task)
        {
            _pending.TryRemove(id, out _);
            throw new CdpException("timeout");
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Evalúa JS en la página y devuelve el resultado ya convertido (returnByValue).</summary>
    public async Task<JsonElement> EvaluateAsync(string expression, TimeSpan timeout, CancellationToken ct = default)
    {
        var r = await SendAsync("Runtime.evaluate", new
        {
            expression,
            returnByValue = true,
            awaitPromise = true,
            silent = false
        }, timeout, ct).ConfigureAwait(false);

        if (r.TryGetProperty("exceptionDetails", out var ex))
        {
            string msg = ex.TryGetProperty("exception", out var e) && e.TryGetProperty("description", out var d)
                ? d.GetString() ?? "error"
                : ex.TryGetProperty("text", out var t) ? t.GetString() ?? "error" : "error";
            throw new CdpException(msg);
        }
        return r.TryGetProperty("result", out var res) && res.TryGetProperty("value", out var v) ? v : default;
    }

    private async Task ReceiveLoop()
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        try
        {
            while (!_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult res;
                do
                {
                    res = await _ws.ReceiveAsync(buf, _cts.Token).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                if (!HandleMessage(ms.GetBuffer().AsMemory(0, (int)ms.Length))) break;
            }
        }
        catch { /* conexión cerrada */ }
        finally
        {
            foreach (var p in _pending.Values) p.TrySetException(new CdpException("disconnected"));
            _pending.Clear();
            Disconnected?.Invoke();
        }
    }

    private static readonly System.Text.RegularExpressions.Regex IdRx = new(@"^\{\s*""id""\s*:\s*(\d+)");

    /// <summary>Procesa un mensaje. Devuelve false si la sesión terminó (Inspector.detached).</summary>
    private bool HandleMessage(ReadOnlyMemory<byte> data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && _pending.TryRemove(idEl.GetInt32(), out var tcs))
            {
                if (root.TryGetProperty("error", out var err))
                    tcs.TrySetException(new CdpException(err.TryGetProperty("message", out var m) ? m.GetString() ?? "error" : "error"));
                else
                    tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
            }
            else if (root.TryGetProperty("method", out var meth) && meth.GetString() == "Inspector.detached")
            {
                return false;
            }
        }
        catch (JsonException)
        {
            // Mensaje que no se pudo leer (p. ej. texto con caracteres inválidos):
            // se falla solo esa llamada y la conexión sigue viva.
            var head = Encoding.UTF8.GetString(data.Span[..Math.Min(data.Length, 40)]);
            var m = IdRx.Match(head);
            if (m.Success && _pending.TryRemove(int.Parse(m.Groups[1].Value), out var tcs))
                tcs.TrySetException(new CdpException("bad-json"));
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", t.Token).ConfigureAwait(false);
            }
        }
        catch { }
        _ws.Dispose();
        if (_recv is not null) { try { await _recv.ConfigureAwait(false); } catch { } }
    }
}
