using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core;
using Jarvis.Core.Store;
using Jarvis.Service;
using SherpaOnnx;

namespace Jarvis.Voice;

static class Where
{
    public static string Audio(string f) => Near(Path.Combine("audio", f));
    /// <summary>The small models come with the program. A copy in the models folder is used first.</summary>
    static string Near(string f) { var own = Path.Combine(Paths.Models, f); if (File.Exists(own)) return own; var with = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "models", f)); return File.Exists(with) ? with : own; }
    public static string Kws(string f) => Near(Path.Combine("audio", "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01", f));
    public static string Tiny(string f) => Near(Path.Combine("audio", "sherpa-onnx-whisper-tiny", f));
    public static string Kokoro(string f) => Path.Combine(Paths.Models, "audio", "kokoro-multi-lang-v1_0", f);
}

/// <summary>Cleans, finds and cuts out speech. Runs on one thread, on 32 ms frames.</summary>
public sealed class Ears : IDisposable
{
    readonly VoiceActivityDetector _vad; readonly OnlineSpeechDenoiser? _clean; KeywordSpotter? _spot; OnlineStream? _wake; bool _was; readonly List<float> _keep = []; int _hot, _quiet, _bargeHot; readonly float _pause; readonly List<float> _past = []; int _from = -1;
    /// <summary>Started: speech is certain. Paused: a short gap, worth starting recognition on. Resumed: the gap wasn't the end. Finished: the turn is over.</summary>
    public event Action? Started; public event Action<float[]>? Paused; public event Action? Resumed; public event Action<float[]>? Finished; public event Action? Woken; public event Action? Interrupted; public bool Wake { get; private set; }

    /// <param name="pause">Silence that ends a turn. Shorter feels quicker but cuts people off.</param>
    public Ears(bool denoise, float pause = .55f)
    {
        var v = new VadModelConfig { SampleRate = Mic.Rate, NumThreads = 1 }; v.SileroVad.Model = Where.Audio("silero_vad.onnx"); v.SileroVad.Threshold = .28f; v.SileroVad.MinSilenceDuration = .22f; _pause = pause; v.SileroVad.MinSpeechDuration = .08f; v.SileroVad.MaxSpeechDuration = 25; v.SileroVad.WindowSize = Mic.Frame; _vad = new(v, 40);
        if (denoise) { var d = new OnlineSpeechDenoiserConfig(); d.Model.Gtcrn.Model = Where.Audio("gtcrn_simple.onnx"); d.Model.NumThreads = 1; _clean = new(d); }
    }

    /// <summary>How readily the name is heard: tuned for reliable “Jarvis” / “Hey Jarvis” detection while Whisper verifies the transcript.</summary>
    public static float Boost = 2.0f, Sure = .12f;

    public void EnableWake(bool on)
    {
        Wake = on; if (!on || _spot != null) return;
        var c = new KeywordSpotterConfig { MaxActivePaths = 4, KeywordsScore = Boost, KeywordsThreshold = Sure }; c.FeatConfig.SampleRate = Mic.Rate; c.FeatConfig.FeatureDim = 80; c.ModelConfig.Transducer.Encoder = Where.Kws("encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx"); c.ModelConfig.Transducer.Decoder = Where.Kws("decoder-epoch-12-avg-2-chunk-16-left-64.onnx"); c.ModelConfig.Transducer.Joiner = Where.Kws("joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx"); c.ModelConfig.Tokens = Where.Kws("tokens.txt"); c.ModelConfig.NumThreads = 1;
        // The library reads the names once, from a file (handed over in memory they lose their accents), so the file is this moment's own.
        var file = Path.Combine(Path.GetTempPath(), $"jarvis-names-{Guid.NewGuid():n}.txt"); File.WriteAllText(file, Names(), new UTF8Encoding(false)); c.KeywordsFile = file;
        try { _spot = new(c); _wake = _spot.CreateStream(); } finally { try { File.Delete(file); } catch (IOException) { } }
    }
    /// <summary>Spellings of the name in the spotter's own word pieces, covering how people say it.</summary>
    static string Names()
    {
        var known = File.ReadLines(Where.Kws("tokens.txt")).Select(l => l.Split(' ')[0]).ToHashSet();
        // Clean wake spellings focused on "Jarvis" / "Hey Jarvis" (removed noisy phrases that triggered on normal speech).
        string[] say = ["▁JA R VI S", "▁JA R V IS", "▁JA R V I S", "▁J A R V I S", "▁JA V AS", "▁JA R V ES", "▁HE Y ▁JA R VI S", "▁HE Y ▁JA R V IS", "▁HE Y ▁J A R V I S", "▁HE Y ▁JA V AS", "▁O K ▁JA R VI S", "▁H I ▁JA R VI S"];
        return string.Join('\n', say.Where(s => s.Split(' ').All(known.Contains)).Select(s => s + " @JARVIS"));
    }

    public void Hear(float[] frame)
    {
        if (_clean != null) { _keep.AddRange(_clean.Run(frame, Mic.Rate).Samples ?? []); if (_keep.Count < Mic.Frame) return; frame = [.. _keep.Take(Mic.Frame)]; _keep.RemoveRange(0, Mic.Frame); }
        if (Wake && _spot != null && _wake != null)
        {
            _wake.AcceptWaveform(Mic.Rate, frame);
            while (_spot.IsReady(_wake)) { _spot.Decode(_wake); if (_spot.GetResult(_wake).Keyword.Length > 0) { _spot.Reset(_wake); Woken?.Invoke(); } }
        }
        _vad.AcceptWaveform(frame); while (!_vad.IsEmpty()) _vad.Pop(); var now = _vad.IsSpeechDetected(); _past.AddRange(frame);
        if (now && !_was) { if (_from < 0) _from = Math.Max(0, _past.Count - Mic.Rate * 55 / 100); else if (_quiet > 0) Resumed?.Invoke(); _quiet = 0; } // the detector needs a moment, so reach back for the first word
        _hot = now ? _hot + 1 : 0; if (_hot == 1) Started?.Invoke();
        if (!now && _was) { _quiet = Mic.Rate * 22 / 100; Paused?.Invoke(Cut()); } else if (!now && _from >= 0) _quiet += frame.Length;
        if (_from >= 0 && (!now && _quiet >= _pause * Mic.Rate || _past.Count - _from > Mic.Rate * 28)) { var s = Cut(); _from = -1; _quiet = 0; _past.Clear(); Finished?.Invoke(s); }
        if (_from < 0 && _past.Count > Mic.Rate * 2) _past.RemoveRange(0, _past.Count - Mic.Rate); _was = now;
    }
    /// <summary>Runs wake-word spotter AND loud-speech barge-in while JARVIS is speaking, without feeding speaker bleed into normal VAD.</summary>
    public void HearInterrupt(float[] frame, float speakerLevel, float rms)
    {
        if (Wake && _spot != null && _wake != null) HearWake(frame);
        if (rms > Math.Max(0.15f, speakerLevel * 2.5f))
        {
            if (++_bargeHot >= 4) { _bargeHot = 0; Interrupted?.Invoke(); }
        }
        else _bargeHot = 0;
    }
    public void HearWake(float[] frame)
    {
        if (!Wake || _spot == null || _wake == null) return;
        if (_clean != null) { _keep.AddRange(_clean.Run(frame, Mic.Rate).Samples ?? []); if (_keep.Count < Mic.Frame) return; frame = [.. _keep.Take(Mic.Frame)]; _keep.RemoveRange(0, Mic.Frame); }
        _wake.AcceptWaveform(Mic.Rate, frame);
        while (_spot.IsReady(_wake)) { _spot.Decode(_wake); if (_spot.GetResult(_wake).Keyword.Length > 0) { _spot.Reset(_wake); Woken?.Invoke(); } }
    }
    float[] Cut() => [.. _past.Skip(_from).SkipLast(Math.Max(0, _quiet - Mic.Rate * 15 / 100))];
    public void Reset() { _vad.Reset(); _hot = _quiet = _bargeHot = 0; _was = false; _from = -1; _keep.Clear(); _past.Clear(); }
    public bool Hearing => _was;
    public void Dispose() { _vad.Dispose(); _clean?.Dispose(); _wake?.Dispose(); _spot?.Dispose(); }
}

public sealed record Heard(string Text, string Lang, double Ms);

/// <summary>Whisper speech recognition: GPU server if downloaded, Groq/OpenAI API if keyed, or built-in SherpaOnnx CPU Whisper Tiny.</summary>
public sealed class Whisper(Settings settings, Secrets? secrets = null) : IDisposable
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(120) }; readonly SemaphoreSlim _gate = new(1); Process? _p; int _port; long _used;
    OfflineRecognizer? _tiny; readonly Lock _tinyGate = new();
    static string Exe => Path.Combine(Paths.Models, "bin", "whisper", "Release", "whisper-server.exe"); static string Model => Path.Combine(Paths.Models, "asr", "ggml-large-v3-turbo-q5_0.bin");
    public static bool Installed => File.Exists(Exe) && File.Exists(Model); public bool Running => _p is { HasExited: false };
    public static bool TinyInstalled => File.Exists(Where.Tiny("tiny-encoder.int8.onnx")) && File.Exists(Where.Tiny("tiny-decoder.int8.onnx")) && File.Exists(Where.Tiny("tiny-tokens.txt"));
    public bool CanListen => Installed || CloudStt() != null || TinyInstalled;
    public string ActiveStt => Installed ? "whisper-gpu" : CloudStt() is not null ? (secrets?.Get("ai.groq") is { Length: > 0 } ? "groq-whisper" : "openai-whisper") : TinyInstalled ? "whisper-tiny-cpu" : "none";
    (string Url, string Model, string Key)? CloudStt() => secrets?.Get("ai.groq") is { Length: > 0 } gk ? ("https://api.groq.com/openai/v1/audio/transcriptions", "whisper-large-v3-turbo", gk) : secrets?.Get("ai.openai") is { Length: > 0 } ok ? ("https://api.openai.com/openai/v1/audio/transcriptions", "whisper-1", ok) : null;
    // Names the model would otherwise mishear. It is a hint to the recogniser, nothing more.
    string Hint => "JARVIS, GitHub, Blender, OBS, YouTube, thumbnail, sponsor, render, script. " + settings.Get("voice.words", "");

    /// <summary>Boosts soft laptop microphones smoothly before Whisper decoding so quiet speech isn't dropped.</summary>
    static float[] Normalize(float[] s)
    {
        if (s.Length == 0) return s;
        float peak = 0; foreach (var x in s) { var a = MathF.Abs(x); if (a > peak) peak = a; }
        if (peak is < 0.006f or >= 0.35f) return s;
        var gain = Math.Min(12f, 0.75f / peak);
        var o = new float[s.Length];
        for (int i = 0; i < s.Length; i++) o[i] = Math.Clamp(s[i] * gain, -1f, 1f);
        return o;
    }

    OfflineRecognizer TinyEngine()
    {
        lock (_tinyGate)
        {
            if (_tiny != null) return _tiny;
            var c = new OfflineRecognizerConfig();
            c.FeatConfig.SampleRate = Mic.Rate; c.FeatConfig.FeatureDim = 80;
            c.ModelConfig.Whisper.Encoder = Where.Tiny("tiny-encoder.int8.onnx");
            c.ModelConfig.Whisper.Decoder = Where.Tiny("tiny-decoder.int8.onnx");
            c.ModelConfig.Whisper.Language = settings.Get("voice.lang", "en");
            c.ModelConfig.Whisper.Task = "transcribe";
            c.ModelConfig.Tokens = Where.Tiny("tiny-tokens.txt");
            c.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            c.ModelConfig.Provider = "cpu";
            c.DecodingMethod = "greedy_search";
            return _tiny = new(c);
        }
    }

    public async Task Ready(CancellationToken c = default)
    {
        if (!Installed && CloudStt() != null) return;
        if (!Installed && TinyInstalled) { await Task.Run(TinyEngine, c); return; }
        await _gate.WaitAsync(c);
        try
        {
            _used = Environment.TickCount64; if (Running) return; if (!Installed) throw new InvalidOperationException("The local speech recogniser isn't installed.");
            var l = new TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); _port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var i = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(Exe)! }; foreach (var a in new[] { "-m", Model, "--host", "127.0.0.1", "--port", _port.ToString(), "-l", "auto", "-fa", "-t", "4" }) i.ArgumentList.Add(a);
            _p = Process.Start(i)!; Leash.Hold(_p); _p.ErrorDataReceived += (_, _) => { }; _p.OutputDataReceived += (_, _) => { }; _p.BeginErrorReadLine(); _p.BeginOutputReadLine(); var w = Stopwatch.StartNew();
            while (w.Elapsed < TimeSpan.FromSeconds(120)) { if (_p.HasExited) throw new InvalidOperationException("The speech recogniser stopped while starting."); try { (await _http.GetAsync($"http://127.0.0.1:{_port}/", c)).Dispose(); _ = await Once(new float[Mic.Rate], "en", c); Log.Info($"speech recogniser ready in {w.ElapsedMilliseconds} ms"); return; } catch (HttpRequestException) { await Task.Delay(60, c); } }
            Stop(); throw new TimeoutException("The speech recogniser took too long to start.");
        }
        finally { _gate.Release(); }
    }

    public async Task<Heard> Read(float[] s, CancellationToken c = default)
    {
        var w = Stopwatch.StartNew();
        s = Normalize(s);
        if (!Installed && CloudStt() is { } cloud)
        {
            try
            {
                var cd = await SendCloud(cloud.Url, cloud.Model, cloud.Key, s, c);
                var ct = cd.Str("text") ?? ""; var cl = cd.Str("language") ?? "en";
                var tidyCloud = Tidy(ct);
                Log.Info($"heard via cloud-stt ({w.ElapsedMilliseconds}ms): {tidyCloud}");
                return new(tidyCloud, cl.StartsWith("hi", StringComparison.OrdinalIgnoreCase) ? "hi" : "en", w.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) when (TinyInstalled && e is not OperationCanceledException) { Log.Error("cloud stt failed, falling back to whisper-tiny", e); }
        }
        if (!Installed && TinyInstalled)
        {
            var txt = await Task.Run(() =>
            {
                var rec = TinyEngine();
                using var st = rec.CreateStream();
                st.AcceptWaveform(Mic.Rate, s);
                rec.Decode(st);
                return st.Result.Text ?? "";
            }, c);
            var tidy = Tidy(txt);
            Log.Info($"heard via whisper-tiny ({w.ElapsedMilliseconds}ms): {tidy}");
            return new(tidy, Jarvis.Core.Mind.Router.Language(tidy) == "hi" ? "hi" : "en", w.Elapsed.TotalMilliseconds);
        }
        await Ready(c); var (t, l) = await Once(s, "auto", c);
        // Hindi is often taken for Urdu or a neighbour; this owner speaks English, Hindi and a mix of both.
        if (l is not ("en" or "english" or "hi" or "hindi")) (t, l) = await Once(s, "hi", c);
        _used = Environment.TickCount64; return new(Tidy(t), l.StartsWith("hi") ? "hi" : "en", w.Elapsed.TotalMilliseconds);
    }
    async Task<JsonElement> SendCloud(string url, string model, string key, float[] s, CancellationToken c)
    {
        using var f = new MultipartFormDataContent(); var b = new ByteArrayContent(Wav.Bytes(s, Mic.Rate)); b.Headers.ContentType = new MediaTypeHeaderValue("audio/wav"); f.Add(b, "file", "a.wav"); f.Add(new StringContent(model), "model"); f.Add(new StringContent("verbose_json"), "response_format"); f.Add(new StringContent("0.0"), "temperature"); f.Add(new StringContent(Hint), "prompt");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = f }; req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var r = await _http.SendAsync(req, c); r.EnsureSuccessStatusCode(); return Json.Read<JsonElement>(await r.Content.ReadAsStringAsync(c));
    }
    /// <summary>What was said and when, for subtitles.</summary>
    public async Task<List<Jarvis.Service.Line>> Timed(float[] s, CancellationToken c = default)
    {
        await Ready(c); var d = await Send(s, "auto", c); var l = d.Str("detected_language") ?? d.Str("language") ?? "en"; if (l is not ("en" or "english" or "hi" or "hindi")) d = await Send(s, "hi", c); _used = Environment.TickCount64;
        if (!d.TryGetProperty("segments", out var g)) return []; var made = new List<Jarvis.Service.Line>();
        // A segment that doesn't begin with a space continues the word before it, so the two belong together.
        foreach (var x in g.EnumerateArray()) { var t = x.Str("text") ?? ""; if (made.Count > 0 && t.Length > 0 && !char.IsWhiteSpace(t[0])) made[^1] = made[^1] with { To = x.Num("end") ?? made[^1].To, Text = made[^1].Text + t }; else made.Add(new(x.Num("start") ?? 0, x.Num("end") ?? 0, t)); }
        return [.. made.Select(x => x with { Text = Tidy(x.Text) }).Where(x => x.Text.Length > 0)];
    }
    async Task<(string, string)> Once(float[] s, string lang, CancellationToken c)
    {
        var d = await Send(s, lang, c); return (d.Str("text") ?? "", d.Str("detected_language") ?? d.Str("language") ?? (lang == "auto" ? "en" : lang));
    }
    async Task<JsonElement> Send(float[] s, string lang, CancellationToken c)
    {
        using var f = new MultipartFormDataContent(); var b = new ByteArrayContent(Wav.Bytes(s, Mic.Rate)); b.Headers.ContentType = new MediaTypeHeaderValue("audio/wav"); f.Add(b, "file", "a.wav"); f.Add(new StringContent("verbose_json"), "response_format"); f.Add(new StringContent(lang), "language"); f.Add(new StringContent("0.0"), "temperature"); f.Add(new StringContent(Hint), "prompt");
        using var r = await _http.PostAsync($"http://127.0.0.1:{_port}/inference", f, c); r.EnsureSuccessStatusCode(); return Json.Read<JsonElement>(await r.Content.ReadAsStringAsync(c));
    }
    /// <summary>Drops the phrases Whisper invents from silence, and repairs the ways it spells the name.</summary>
    public static string Tidy(string t)
    {
        t = Regex.Replace(t, @"\[[^\]]*\]|\([^)]*\)|♪", "").ReplaceLineEndings(" "); t = Regex.Replace(t, @"\s+", " ").Trim(); if (Regex.IsMatch(t, @"^(thank you( for watching| very much)?|thanks for watching|bye|you|\.+|please subscribe.*|subtitles by.*|धन्यवाद|सब्सक्राइब.*)[.! ।]*$", RegexOptions.IgnoreCase)) return "";
        t = Regex.Replace(t, @"\b(j[aei]r?[vw][iaeou]s|jarviz|jarvish|javish|jarvesh|jervis|gervis)\b|जार?्?विस|जर्विस|जरविस|जाविस|जारविस", "Jarvis", RegexOptions.IgnoreCase);
        return t;
    }
    public void Trim(TimeSpan idle) { if (Running && Environment.TickCount64 - _used > idle.TotalMilliseconds) Stop(); }
    public void Stop() { var p = _p; _p = null; if (p is { HasExited: false }) { p.Kill(); p.WaitForExit(3000); } p?.Dispose(); }
    public void Dispose() { Stop(); _tiny?.Dispose(); _tiny = null; _http.Dispose(); }
}

public static class Wav
{
    public static byte[] Bytes(float[] s, int rate)
    {
        var m = new MemoryStream(44 + s.Length * 2); using var b = new BinaryWriter(m); b.Write("RIFF"u8); b.Write(36 + s.Length * 2); b.Write("WAVEfmt "u8); b.Write(16); b.Write((short)1); b.Write((short)1); b.Write(rate); b.Write(rate * 2); b.Write((short)2); b.Write((short)16); b.Write("data"u8); b.Write(s.Length * 2); foreach (var x in s) b.Write((short)(Math.Clamp(x, -1, 1) * 32767)); b.Flush(); return m.ToArray();
    }
    public static (float[] S, int Rate) Read(string f)
    {
        var d = File.ReadAllBytes(f); int i = 12, rate = 0, ch = 1; while (i + 8 <= d.Length) { var id = Encoding.ASCII.GetString(d, i, 4); var n = BitConverter.ToInt32(d, i + 4); if (id == "fmt ") { ch = BitConverter.ToInt16(d, i + 10); rate = BitConverter.ToInt32(d, i + 12); } if (id == "data") { n = Math.Min(n, d.Length - i - 8); var s = new float[n / 2 / ch]; for (int k = 0; k < s.Length; k++) s[k] = BitConverter.ToInt16(d, i + 8 + k * 2 * ch) / 32768f; return (s, rate); } i += 8 + n + (n & 1); }
        throw new InvalidDataException("Not a wave file.");
    }
    public static float[] Resample(float[] s, int from, int to) { if (from == to) return s; var o = new float[(long)s.Length * to / from]; for (int i = 0; i < o.Length; i++) { var x = (double)i * from / to; var k = (int)x; var f = (float)(x - k); o[i] = s[k] * (1 - f) + (k + 1 < s.Length ? s[k + 1] : 0) * f; } return o; }
}

public interface ITalk { string Id { get; } bool Available { get; } IAsyncEnumerable<float[]> Speak(string text, string lang, CancellationToken c); }

/// <summary>The offline voice: Kokoro on the processor, one sentence at a time, so it starts before it has finished.</summary>
public sealed class LocalVoice(Settings settings) : ITalk, IDisposable
{
    OfflineTts? _t; Phonemes? _p; readonly SemaphoreSlim _gate = new(1); readonly Dictionary<string, float[]> _short = []; long _used;
    public string Id => "kokoro"; public bool Available => File.Exists(Where.Kokoro("model.onnx")); public bool Loaded => _t != null;
    public Phonemes Phonemes { get { Load(); return _p!; } }
    void Load()
    {
        if (_t != null) return; _p = new(Where.Kokoro("lexicon-gb-en.txt"), Where.Kokoro("tokens.txt")); foreach (var l in settings.Get("voice.say", "").Split(['\n', ','], StringSplitOptions.RemoveEmptyEntries)) if (l.Split('=', 2) is [var a, var b]) _p.Learn(a, b);
        var c = new OfflineTtsConfig(); var k = c.Model; k.Kokoro.Model = Where.Kokoro("model.onnx"); k.Kokoro.Voices = Where.Kokoro("voices.bin"); k.Kokoro.Tokens = Where.Kokoro("tokens.txt"); k.Kokoro.Lexicon = Where.Kokoro("lexicon-gb-en.txt"); k.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4); k.Provider = "cpu"; c.Model = k; c.MaxNumSentences = 1; _t = new(c);
    }
    public async Task Warm() { await _gate.WaitAsync(); try { await Task.Run(() => { Load(); Make("ɛm.", 26); }); } finally { _gate.Release(); } }
    float[] Make(string p, int voice) { var s = _t!.GenerateWithConfig("", new OfflineTtsGenerationConfig { Sid = voice, Speed = (float)settings.Number("voice.speed", 1), PhonemeCodepoints = [[.. p.Select(x => (int)x)]] }, null).Samples ?? []; return Trimmed(s, p[^1] is ',' ? .10 : .24); }
    static float[] Trimmed(float[] s, double tail) { int a = 0, b = s.Length - 1; while (a < b && Math.Abs(s[a]) < .012f) a++; while (b > a && Math.Abs(s[b]) < .012f) b--; a = Math.Max(0, a - 360); b = Math.Min(s.Length - 1, b + 480); var o = new float[b - a + 1 + (int)(Speaker.Rate * tail)]; Array.Copy(s, a, o, 0, b - a + 1); return o; }
    public int VoiceFor(string lang) => (int)(lang is "hi" or "hinglish" ? settings.Number("voice.local.hi", 33) : settings.Number("voice.local.en", 26));

    public async IAsyncEnumerable<float[]> Speak(string text, string lang, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken c)
    {
        await _gate.WaitAsync(c);
        try
        {
            if (_t == null) await Task.Run(Load, c); var v = VoiceFor(lang); _used = Environment.TickCount64;
            foreach (var p in _p!.Read(text, lang))
            {
                c.ThrowIfCancellationRequested(); var key = v + p; if (!_short.TryGetValue(key, out var s)) { s = await Task.Run(() => Make(p, v), c); if (p.Length < 40 && _short.Count < 200) _short[key] = s; }
                yield return s;
            }
        }
        finally { _gate.Release(); }
    }
    public void Trim(TimeSpan idle) { if (_t != null && Environment.TickCount64 - _used > idle.TotalMilliseconds && _gate.Wait(0)) { try { _t.Dispose(); _t = null; } finally { _gate.Release(); } } }
    public void Dispose() => _t?.Dispose();
}

/// <summary>Microsoft Edge neural TTS via the edge-tts CLI and ffmpeg. Free, natural voices including British English and Hindi.</summary>
public sealed class EdgeVoice(Settings settings) : ITalk
{
    public string Id => "edge";
    static string? FindBundledOrPath(string name)
    {
        var baseDir = AppContext.BaseDirectory;
        foreach (var candidate in new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "tools", name)),
            Path.Combine(baseDir, "tools", name),
            Path.Combine(baseDir, name),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var d in dirs)
        {
            var full = Path.Combine(d, name);
            if (File.Exists(full)) return full;
        }
        return null;
    }
    static string? EdgeExe => FindBundledOrPath("edge-tts.exe") ?? FindBundledOrPath("edge-tts");
    static string? PythonExe => FindBundledOrPath("python.exe") ?? FindBundledOrPath("py.exe") ?? FindBundledOrPath("python");
    static string? FfmpegExe => FindBundledOrPath("ffmpeg.exe") ?? FindBundledOrPath("ffmpeg");
    public static string? FfmpegPath => FfmpegExe;
    public bool Available => FfmpegExe != null && (EdgeExe != null || PythonExe != null);

    string VoiceFor(string lang) => lang == "hi"
        ? settings.Get("voice.edge.hi", "hi-IN-MadhurNeural")
        : settings.Get("voice.edge.en", "en-GB-RyanNeural");

    string RateArg()
    {
        var speed = Math.Clamp(settings.Number("voice.speed", 1.0), 0.5, 2.0);
        var pct = (int)Math.Round((speed - 1.0) * 100);
        return pct >= 0 ? $"+{pct}%" : $"{pct}%";
    }

    public async IAsyncEnumerable<float[]> Speak(string text, string lang, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken c)
    {
        var ffmpeg = FfmpegExe;
        if (ffmpeg == null) yield break;
        var clean = Regex.Replace(text, @"https?://\S+", "link");
        clean = Regex.Replace(clean, @"[*_`#~>|]+", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        if (clean.Length == 0) yield break;
        if (clean.Length > 600) clean = clean[..600];

        var id = Guid.NewGuid().ToString("n");
        var mp3 = Path.Combine(Path.GetTempPath(), $"jarvis-tts-{id}.mp3");
        var pcm = Path.Combine(Path.GetTempPath(), $"jarvis-tts-{id}.raw");
        try
        {
            var edge = EdgeExe;
            var py = PythonExe;
            if (edge == null && py == null) yield break;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(c);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));

            var ttsInfo = new ProcessStartInfo(edge ?? py!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            if (edge == null) { ttsInfo.ArgumentList.Add("-m"); ttsInfo.ArgumentList.Add("edge_tts"); }
            ttsInfo.ArgumentList.Add($"--voice={VoiceFor(lang)}");
            ttsInfo.ArgumentList.Add($"--rate={RateArg()}");
            ttsInfo.ArgumentList.Add($"--text={clean}");
            ttsInfo.ArgumentList.Add($"--write-media={mp3}");

            using (var p = Process.Start(ttsInfo) ?? throw new InvalidOperationException("Could not start edge-tts."))
            {
                using var reg = timeout.Token.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { } });
                // Drain stdout and stderr concurrently to prevent Windows pipe buffer deadlocks.
                var errTask = p.StandardError.ReadToEndAsync(timeout.Token);
                var outTask = p.StandardOutput.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);
                var err = (await errTask).Trim();
                _ = await outTask;
                if (p.ExitCode != 0 || !File.Exists(mp3) || new FileInfo(mp3).Length == 0)
                {
                    Log.Info($"edge-tts exit {p.ExitCode}: {(err.Length > 240 ? err[..240] : err)}");
                    throw new InvalidOperationException("edge-tts failed to synthesize speech.");
                }
            }

            var ffInfo = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            ffInfo.ArgumentList.Add("-y");
            ffInfo.ArgumentList.Add("-loglevel"); ffInfo.ArgumentList.Add("error");
            ffInfo.ArgumentList.Add("-i"); ffInfo.ArgumentList.Add(mp3);
            ffInfo.ArgumentList.Add("-f"); ffInfo.ArgumentList.Add("f32le");
            ffInfo.ArgumentList.Add("-ac"); ffInfo.ArgumentList.Add("1");
            ffInfo.ArgumentList.Add("-ar"); ffInfo.ArgumentList.Add(Speaker.Rate.ToString());
            ffInfo.ArgumentList.Add(pcm);

            using (var ff = Process.Start(ffInfo) ?? throw new InvalidOperationException("Could not start ffmpeg."))
            {
                using var reg = timeout.Token.Register(() => { try { if (!ff.HasExited) ff.Kill(true); } catch (InvalidOperationException) { } });
                var errTask = ff.StandardError.ReadToEndAsync(timeout.Token);
                var outTask = ff.StandardOutput.ReadToEndAsync(timeout.Token);
                await ff.WaitForExitAsync(timeout.Token);
                var err = (await errTask).Trim();
                _ = await outTask;
                if (ff.ExitCode != 0 || !File.Exists(pcm))
                {
                    Log.Info($"ffmpeg exit {ff.ExitCode}: {(err.Length > 240 ? err[..240] : err)}");
                    throw new InvalidOperationException("ffmpeg failed to decode edge-tts audio.");
                }
            }

            var raw = await File.ReadAllBytesAsync(pcm, c);
            var samples = new float[raw.Length / 4];
            Buffer.BlockCopy(raw, 0, samples, 0, samples.Length * 4);
            if (samples.Length > 0) yield return samples;
        }
        finally
        {
            try { if (File.Exists(mp3)) File.Delete(mp3); } catch (IOException) { }
            try { if (File.Exists(pcm)) File.Delete(pcm); } catch (IOException) { }
        }
    }
}

/// <summary>Windows' built-in speech. Only for emergencies, and always announced as a fallback.</summary>
public sealed class WindowsVoice : ITalk
{
    public string Id => "windows"; public bool Available => true;
    public async IAsyncEnumerable<float[]> Speak(string text, string lang, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken c)
    {
        using var s = new Windows.Media.SpeechSynthesis.SpeechSynthesizer(); var v = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(x => x.Language.StartsWith(lang == "hi" ? "hi" : "en", StringComparison.OrdinalIgnoreCase)); if (v != null) s.Voice = v;
        using var o = await s.SynthesizeTextToStreamAsync(text); using var m = new MemoryStream(); await o.AsStreamForRead().CopyToAsync(m, c); var f = Path.GetTempFileName(); try { await File.WriteAllBytesAsync(f, m.ToArray(), c); var (a, r) = Wav.Read(f); yield return Wav.Resample(a, r, Speaker.Rate); } finally { File.Delete(f); }
    }
}
