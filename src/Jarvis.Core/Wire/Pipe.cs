using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Jarvis.Core.Wire;

public sealed record Frame(string? Id, string? Method, JsonElement? Params, JsonElement? Result, string? Error, string? Event, JsonElement? Data);

/// <summary>
/// Local conversation between JARVIS's processes: one JSON object per line over a named pipe that Windows restricts to
/// the signed-in user. There is no network listener of any kind.
/// </summary>
public abstract class Peer
{
    public static string Name => Environment.GetEnvironmentVariable("JARVIS_PIPE") ?? "jarvis-core";
    protected const int MaxLine = 4 * 1024 * 1024;
    protected static string Line(object f) => JsonSerializer.Serialize(f, Json.Options) + "\n";

    protected static async Task<string?> ReadLine(StreamReader r, CancellationToken c)
    {
        var s = await r.ReadLineAsync(c);
        return s is { Length: > MaxLine } ? throw new InvalidDataException("Message too large.") : s;
    }
}

public sealed class PipeServer(Func<string, JsonElement, Task<object?>> handle) : Peer, IDisposable
{
    readonly ConcurrentDictionary<Guid, ConcurrentQueue<byte[]>> _out = new();
    readonly ConcurrentDictionary<Guid, SemaphoreSlim> _wake = new();
    readonly CancellationTokenSource _stop = new();
    public event Action<string, Exception>? Failed;
    public int Clients => _out.Count;

    public void Start() => _ = Task.Run(Accept);

    async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? p = null;
            try
            {
                p = new(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
                await p.WaitForConnectionAsync(_stop.Token);
                _ = Task.Run(() => Serve(p));
            }
            catch (OperationCanceledException) { p?.Dispose(); return; }
            catch (Exception e) { p?.Dispose(); Failed?.Invoke("accept", e); await Task.Delay(500); }
        }
    }

    async Task Serve(NamedPipeServerStream p)
    {
        var id = Guid.NewGuid(); var q = new ConcurrentQueue<byte[]>(); var wake = new SemaphoreSlim(0);
        _out[id] = q; _wake[id] = wake;
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var writer = Task.Run(async () =>
        {
            while (!gone.IsCancellationRequested)
            {
                await wake.WaitAsync(gone.Token);
                while (q.TryDequeue(out var b)) await p.WriteAsync(b, gone.Token);
                await p.FlushAsync(gone.Token);
            }
        });
        void Send(object f) { q.Enqueue(Encoding.UTF8.GetBytes(Line(f))); wake.Release(); }
        try
        {
            using var r = new StreamReader(p, new UTF8Encoding(false), false, 8192, true);
            while (await ReadLine(r, gone.Token) is { } line)
            {
                Frame f; try { f = Json.Read<Frame>(line); } catch (JsonException) { continue; }
                if (f.Method == null) continue;
                _ = Task.Run(async () =>
                {
                    try { Send(new { id = f.Id, result = await handle(f.Method, f.Params ?? Json.Element(new { })) ?? new { } }); }
                    catch (Exception e) { Send(new { id = f.Id, error = e.Message }); if (e is not (UnauthorizedAccessException or ArgumentException or KeyNotFoundException or InvalidOperationException)) Failed?.Invoke(f.Method, e); }
                });
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { Failed?.Invoke("serve", e); }
        finally { gone.Cancel(); _out.TryRemove(id, out _); _wake.TryRemove(id, out _); try { await writer; } catch (Exception) { } p.Dispose(); }
    }

    /// <summary>Tells every connected window something. Slow readers lose old levels rather than growing memory.</summary>
    public void Broadcast(string name, object? data = null)
    {
        if (_out.IsEmpty) return;
        var b = Encoding.UTF8.GetBytes(Line(new { @event = name, data }));
        foreach (var (id, q) in _out) { if (q.Count > 400) continue; q.Enqueue(b); if (_wake.TryGetValue(id, out var w)) w.Release(); }
    }

    public void Dispose() => _stop.Cancel();
}

public sealed class PipeClient : Peer, IDisposable
{
    NamedPipeClientStream? _p; StreamWriter? _w; readonly SemaphoreSlim _gate = new(1); readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _wait = new();
    readonly CancellationTokenSource _stop = new(); long _n;
    public event Action<string, JsonElement>? Event;
    public event Action<bool>? Connected;
    public bool IsConnected => _p?.IsConnected == true;

    public async Task Connect(int ms = 3000)
    {
        var p = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await p.ConnectAsync(ms, _stop.Token); } catch { p.Dispose(); throw; }
        _p = p; _w = new(p, new UTF8Encoding(false), 8192, true) { AutoFlush = true };
        _ = Task.Run(Read);
        Connected?.Invoke(true);
    }

    /// <summary>Keeps trying for as long as the window lives, so either side can restart on its own.</summary>
    public async Task Stay(Action? whenMissing = null)
    {
        for (int miss = 0; !_stop.IsCancellationRequested;)
        {
            if (!IsConnected) { try { await Connect(1500); miss = 0; } catch (Exception) { if (miss++ % 20 == 1) whenMissing?.Invoke(); } }
            try { await Task.Delay(500, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    async Task Read()
    {
        var p = _p!;
        try
        {
            using var r = new StreamReader(p, new UTF8Encoding(false), false, 8192, true);
            while (await ReadLine(r, _stop.Token) is { } line)
            {
                var f = Json.Read<Frame>(line);
                if (f.Event != null) Event?.Invoke(f.Event, f.Data ?? default);
                else if (f.Id != null && _wait.TryRemove(f.Id, out var t)) { if (f.Error != null) t.TrySetException(new InvalidOperationException(f.Error)); else t.TrySetResult(f.Result ?? default); }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        p.Dispose();
        foreach (var k in _wait.Keys) if (_wait.TryRemove(k, out var t)) t.TrySetException(new IOException("JARVIS's core stopped."));
        Connected?.Invoke(false);
    }

    public async Task<JsonElement> Call(string method, object? args = null, int ms = 120_000)
    {
        if (_w == null || !IsConnected) throw new IOException("JARVIS's core isn't running.");
        var id = Interlocked.Increment(ref _n).ToString(); var t = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously); _wait[id] = t;
        await _gate.WaitAsync();
        try { await _w.WriteAsync(Line(new { id, method, @params = args ?? new { } })); } finally { _gate.Release(); }
        return await t.Task.WaitAsync(TimeSpan.FromMilliseconds(ms));
    }
    public async Task<T> Call<T>(string method, object? args = null, int ms = 120_000) => (await Call(method, args, ms)).Deserialize<T>(Json.Options)!;

    public void Dispose() { _stop.Cancel(); _p?.Dispose(); }
}
