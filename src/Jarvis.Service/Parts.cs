using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Jarvis.Core;

namespace Jarvis.Service;

/// <param name="To">Where it ends up under the models folder: the file itself, or the folder an archive is opened into.</param>
/// <param name="Proof">A file that exists once the archive has been opened; null for a plain file.</param>
public sealed record Piece(string Url, long Size, string Sha256, string To, string? Proof = null);
public sealed record Download(string Id, string Name, string What, string Needs, Piece[] Pieces, int GpuGb = 0);

/// <summary>
/// The large pieces that make JARVIS work without the internet. Each comes from its own publisher, only when the owner
/// asks for it, and is used only if its fingerprint is exactly the one listed here.
/// </summary>
public sealed class Parts(HttpClient? http = null, Download[]? list = null)
{
    const string HF = "https://huggingface.co", GH = "https://github.com", Llama = GH + "/ggml-org/llama.cpp/releases/download/b13435/";
    static readonly Piece[] Runner =
    [
        new(Llama + "llama-b13435-bin-win-cuda-13.5-x64.zip", 230106910, "87fbc108d57e6aad439463efa6d1753702eae45fecbca133616247e5b6737dde", "bin/llama", "bin/llama/llama-server.exe"),
        new(Llama + "cudart-llama-bin-win-cuda-13.5-x64.zip", 426314199, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba", "bin/llama", "bin/llama/cublas64_13.dll"),
    ];
    public const string Large = "llm/gemma-4-12b-it-qat-q4_0.gguf", Medium = "llm/gemma-4-E4B_q4_0-it.gguf", Small = "llm/gemma-4-E2B_q4_0-it.gguf";
    public static readonly Download[] Standard =
    [
        new("voice", "Offline voice", "Speaks English and Hindi without the internet. Runs on the processor.", "", [new(GH + "/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-multi-lang-v1_0.tar.bz2", 349886476, "60703707bc05ccd48d60e1eb723f38b07d6e474795a0b6a588d7220400e0f7a4", "audio", "audio/kokoro-multi-lang-v1_0/model.onnx")]),
        new("hearing", "Offline hearing", "Understands speech without the internet, and makes subtitles.", "An NVIDIA card with 4 GB.",
        [
            new(HF + "/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin", 574041195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2", "asr/ggml-large-v3-turbo-q5_0.bin"),
            new(GH + "/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-win-cuda-12.4.0-x64.zip", 735571214, "34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039", "bin/whisper", "bin/whisper/Release/whisper-server.exe"),
        ], 4),
        new("mind.small", "Offline AI, small", "Gemma 4 E2B. For simple requests; it makes more mistakes.", "An NVIDIA card with 6 GB.", [.. Runner, new(HF + "/google/gemma-4-E2B-it-qat-q4_0-gguf/resolve/main/gemma-4-E2B_q4_0-it.gguf", 3349516256, "fa401b55b07ee70a54c6dae3903c783a6e65064312529ea57175cb5f8dec6634", Small)], 6),
        new("mind.medium", "Offline AI, medium", "Gemma 4 E4B. A middle way.", "An NVIDIA card with 8 GB.", [.. Runner, new(HF + "/google/gemma-4-E4B-it-qat-q4_0-gguf/resolve/main/gemma-4-E4B_q4_0-it.gguf", 5154941280, "676c35070db6dbe52f93e9c864ee0fba4eddea94b9c875d9cb10daff453fbaee", Medium)], 8),
        new("mind.large", "Offline AI, large", "Gemma 4 12B, the one JARVIS was built and tested with.", "An NVIDIA card with 12 GB or more.", [.. Runner, new(HF + "/google/gemma-4-12B-it-qat-q4_0-gguf/resolve/main/gemma-4-12b-it-qat-q4_0.gguf", 6975879296, "93567e57a8fe10b23569b9d9ec38cd005deedf71e29477c421a4b83f418a538b", Large)], 12),
    ];

    const int DiskFull = unchecked((int)0x80070070);
    readonly Download[] _all = list ?? Standard; readonly HttpClient _http = http ?? new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly Lock _gate = new(); CancellationTokenSource? _stop; string? _at, _doing; long _got, _total; readonly Dictionary<string, string> _failed = [];
    public event Action<string>? Finished;
    static string Full(string p) => Path.Combine(Paths.Models, p.Replace('/', Path.DirectorySeparatorChar));
    static bool Has(Piece p) => File.Exists(Full(p.Proof ?? p.To));
    public static bool Has(Download p) => p.Pieces.All(Has);

    public object Report()
    {
        lock (_gate) return new { folder = Paths.Models, free = Free(), gpu = Gpu.Value, runtime = Runtime, busy = _at != null, parts = _all.Select(p => new { p.Id, p.Name, p.What, p.Needs, p.GpuGb, left = p.Pieces.Where(x => !Has(x)).Sum(x => x.Size), installed = Has(p), busy = _at == p.Id, got = _at == p.Id ? _got : 0, total = _at == p.Id ? _total : 0, doing = _at == p.Id ? _doing : null, failed = _failed.GetValueOrDefault(p.Id) }).ToList() };
    }
    static long Free() { try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Paths.Models))!).AvailableFreeSpace; } catch (Exception e) when (e is IOException or ArgumentException) { return 0; } }

    /// <summary>The NVIDIA card and its memory, as its own driver reports it. Asked once.</summary>
    public static readonly Lazy<object?> Gpu = new(() =>
    {
        try { using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"), "--query-gpu=name,memory.total --format=csv,noheader,nounits") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; var l = p.StandardOutput.ReadLine()?.Split(','); p.WaitForExit(4000); return l is [var n, var m] && double.TryParse(m, System.Globalization.CultureInfo.InvariantCulture, out var mb) ? new { name = n.Trim(), gb = Math.Round(mb / 1024) } : null; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    });

    /// <summary>The offline AI and hearing are C++ programs, and need Microsoft's runtime for those. Many PCs have it from a game or another program, but a fresh one doesn't.</summary>
    public static bool Runtime => new[] { "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll" }.All(x => File.Exists(Path.Combine(Environment.SystemDirectory, x)));

    public void Stop() { lock (_gate) _stop?.Cancel(); }

    /// <summary>Starts in the background; progress is in <see cref="Report"/>.</summary>
    public Task Get(string id)
    {
        var p = _all.FirstOrDefault(x => x.Id == id) ?? throw new ArgumentException("Unknown download."); var left = p.Pieces.Where(x => !Has(x)).ToList(); CancellationTokenSource stop;
        lock (_gate)
        {
            if (_at != null) throw new InvalidOperationException("One download at a time. Wait for the other one, or stop it."); if (left.Count == 0) return Task.CompletedTask;
            // An archive needs room for itself and for what is inside it.
            var need = left.Sum(x => x.Proof != null ? x.Size * 5 / 2 : x.Size) + 500_000_000; if (Free() is > 0 and var free && free < need) throw new InvalidOperationException($"Not enough room: this needs {need / 1e9:0.0} GB free, and there is {free / 1e9:0.0} GB. Choose a folder on another drive.");
            _at = id; _failed.Remove(id); _got = 0; _total = left.Sum(x => x.Size); stop = _stop = new();
        }
        return Task.Run(async () =>
        {
            try { foreach (var x in left) await One(x, stop.Token); Log.Info($"{id} is installed"); Finished?.Invoke(id); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { lock (_gate) _failed[id] = "Stopped. It continues from here next time."; }
            catch (Exception e) { Log.Error("download " + id, e); lock (_gate) _failed[id] = e is HttpRequestException or IOException { HResult: not DiskFull } or TimeoutException ? "The connection broke. Try again; it continues where it stopped." : e.Message; }
            finally { lock (_gate) { _at = _doing = null; _stop = null; } }
        });
    }

    async Task One(Piece p, CancellationToken c)
    {
        var name = Path.GetFileName(new Uri(p.Url).LocalPath); var temp = Full(Path.Combine("tmp", name + ".part")); Directory.CreateDirectory(Path.GetDirectoryName(temp)!); long before; lock (_gate) { _doing = "Downloading"; before = _got; } Exception? last = null;
        for (int i = 0; i < 6; i++)
        {
            try { await Fetch(p, temp, before, c); last = null; break; }
            catch (Exception e) when (!c.IsCancellationRequested && e is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError or HttpStatusCode.TooManyRequests } or IOException { HResult: not DiskFull } or OperationCanceledException) { if (c.IsCancellationRequested) throw; last = e; await Task.Delay(TimeSpan.FromSeconds(Math.Min(20, 1 << i)), c); }
        }
        if (last != null) throw last is OperationCanceledException ? new TimeoutException("The server stopped sending.") : last; lock (_gate) _doing = "Checking";
        string sum; await using (var f = File.OpenRead(temp)) sum = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, c));
        if (sum != p.Sha256) { File.Delete(temp); throw new InvalidDataException("What arrived isn't the file I expected, so I deleted it. Try again."); }
        if (p.Proof == null) { Directory.CreateDirectory(Path.GetDirectoryName(Full(p.To))!); File.Move(temp, Full(p.To), true); }
        else { lock (_gate) _doing = "Unpacking"; await Open(temp, Full(p.To), name, c); if (!Has(p)) throw new InvalidDataException("The archive didn't contain what I expected."); File.Delete(temp); }
        lock (_gate) _got = before + p.Size;
    }

    async Task Fetch(Piece p, string temp, long before, CancellationToken c)
    {
        var have = File.Exists(temp) ? new FileInfo(temp).Length : 0; if (have > p.Size) { File.Delete(temp); have = 0; } if (have == p.Size) { lock (_gate) _got = before + have; return; }
        using var q = new HttpRequestMessage(HttpMethod.Get, p.Url); if (have > 0) q.Headers.Range = new RangeHeaderValue(have, null);
        using var r = await _http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, c); r.EnsureSuccessStatusCode(); if (r.StatusCode != HttpStatusCode.PartialContent) have = 0; // the server starts over, so do we
        await using var s = await r.Content.ReadAsStreamAsync(c); await using var f = new FileStream(temp, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20); var b = new byte[1 << 18];
        while (true)
        {
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(c); quiet.CancelAfter(TimeSpan.FromSeconds(60)); var n = await s.ReadAsync(b, quiet.Token); if (n == 0) break;
            have += n; if (have > p.Size) throw new InvalidDataException("The file is larger than it should be, so I stopped."); await f.WriteAsync(b.AsMemory(0, n), c); lock (_gate) _got = before + have;
        }
        if (have < p.Size) throw new IOException("The connection closed early.");
    }

    static async Task Open(string archive, string to, string name, CancellationToken c)
    {
        Directory.CreateDirectory(to); if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { await Task.Run(() => ZipFile.ExtractToDirectory(archive, to, true), c); return; }
        await using var s = new Bunzip(File.OpenRead(archive)); await Task.Run(() => TarFile.ExtractToDirectoryAsync(s, to, true, c), c);
    }

    /// <summary>Takes away only what this list put there. What two parts share stays while the other one needs it.</summary>
    public void Remove(string id)
    {
        var p = _all.FirstOrDefault(x => x.Id == id) ?? throw new ArgumentException("Unknown download."); lock (_gate) if (_at != null) throw new InvalidOperationException("Wait for the download to finish first.");
        var others = _all.Where(x => x.Id != id && Has(x)).SelectMany(x => x.Pieces).Select(x => x.To).ToHashSet();
        foreach (var x in p.Pieces.Where(x => !others.Contains(x.To)))
        {
            if (x.Proof == null) { File.Delete(Full(x.To)); continue; }
            // "audio" is shared with other models, so there only this archive's own folder goes.
            var at = Full(x.To == "audio" ? "audio/" + x.Proof.Split('/')[1] : x.To); if (Directory.Exists(at)) Directory.Delete(at, true);
        }
    }
}
