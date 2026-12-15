using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WebCTEngine.Core.Cdp;

namespace WebCTEngine.Core.RenPy;

/// <summary>
/// Cliente de los puentes de Ren'Py (webct_bridge.py) y RGSS (webct_bridge.rb): JSON por líneas sobre TCP local.
/// Petición: {"id":1,"m":"metodo","a":[...],"timeout":30} · Respuesta: {"id":1,"ok":true,"r":...}
/// Autenticación por reto: "hello" devuelve un nonce y la conexión se autoriza con
/// auth(HMAC-SHA256(clave, nonce + ":" + puerto)). La clave (BridgeKey) nunca viaja, y como la
/// respuesta va ligada al puerto, otro programa que escuche en un puerto vecino no puede reutilizarla.
/// </summary>
public sealed class RenPyClient : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private NetworkStream? _stream;
    private Task? _recv;
    private int _nextId;

    public event Action? Disconnected;
    public bool IsOpen => _tcp.Connected && !_cts.IsCancellationRequested;

    public async Task ConnectAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        await _tcp.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
        _tcp.NoDelay = true;
        _stream = _tcp.GetStream();
        _recv = Task.Run(ReceiveLoop);

        var h = await CallAsync("hello", "[]", timeout, ct).ConfigureAwait(false);
        bool authed = h.ValueKind == JsonValueKind.Object && h.TryGetProperty("auth", out var a) && a.ValueKind == JsonValueKind.True;
        if (!authed && h.ValueKind == JsonValueKind.Object && h.TryGetProperty("nonce", out var n) && n.GetString() is { Length: > 0 } nonce)
            await CallAsync("auth", JsonSerializer.Serialize(new[] { Mac(nonce, port) }), timeout, ct).ConfigureAwait(false);
    }

    /// <summary>Respuesta al reto: HMAC-SHA256(clave, nonce:puerto) en hexadecimal.</summary>
    public static string Mac(string nonce, int port)
    {
        var mac = System.Security.Cryptography.HMACSHA256.HashData(Encoding.ASCII.GetBytes(Launch.BridgeKey.Value),
                                                                   Encoding.ASCII.GetBytes(nonce + ":" + port));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    /// <summary>Devuelve el "hello" del puente si hay uno escuchando en ese puerto.</summary>
    public static async Task<JsonElement?> HelloAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            await using var c = new RenPyClient();
            await c.ConnectAsync(port, timeout, ct).ConfigureAwait(false);
            return await c.CallAsync("hello", "[]", timeout, ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Llama a un método del puente; argsJson es un arreglo JSON ya serializado.</summary>
    public async Task<JsonElement> CallAsync(string method, string argsJson, TimeSpan timeout, CancellationToken ct = default)
    {
        if (_stream is null) throw new CdpException("not-connected");
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        int secs = Math.Max(1, (int)timeout.TotalSeconds);
        string line = $"{{\"id\":{id},\"m\":{JsonSerializer.Serialize(method)},\"a\":{argsJson},\"timeout\":{secs}}}\n";
        var bytes = Encoding.UTF8.GetBytes(line);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try { await _stream.WriteAsync(bytes, ct).ConfigureAwait(false); }
        finally { _sendLock.Release(); }

        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout + TimeSpan.FromSeconds(2), ct)).ConfigureAwait(false);
        if (done != tcs.Task) { _pending.TryRemove(id, out _); throw new CdpException("timeout"); }
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task ReceiveLoop()
    {
        try
        {
            using var reader = new StreamReader(_stream!, new UTF8Encoding(false));
            while (!_cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line is null) break;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idEl) || !_pending.TryRemove(idEl.GetInt32(), out var tcs)) continue;
                    if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                        tcs.TrySetResult(root.TryGetProperty("r", out var r) ? r.Clone() : default);
                    else
                        tcs.TrySetException(new CdpException(root.TryGetProperty("e", out var e) ? e.GetString() ?? "error" : "error"));
                }
                catch (JsonException) { /* línea inválida: se ignora */ }
            }
        }
        catch { }
        finally
        {
            foreach (var p in _pending.Values) p.TrySetException(new CdpException("disconnected"));
            _pending.Clear();
            Disconnected?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _tcp.Close(); } catch { }
        if (_recv is not null) { try { await _recv.ConfigureAwait(false); } catch { } }
        _tcp.Dispose();
    }
}
