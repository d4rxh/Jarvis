using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Voice;

/// <summary>
/// Turns English, Hindi and the mixture people actually speak into the phonemes Kokoro was trained on. English comes from
/// the model's own lexicon; everything else is worked out here, so one voice can switch language inside a sentence.
/// </summary>
public sealed partial class Phonemes
{
    readonly Dictionary<string, string> _en = new(200_000, StringComparer.Ordinal); readonly HashSet<char> _known;
    readonly Dictionary<string, string> _own = new(StringComparer.OrdinalIgnoreCase);
    public Phonemes(string lexicon, string tokens)
    {
        foreach (var l in File.ReadLines(lexicon)) { var i = l.IndexOf(' '); if (i > 0) _en.TryAdd(l[..i], l[(i + 1)..].Replace(" ", "")); }
        _known = [.. File.ReadLines(tokens).Where(l => l.Length > 0).Select(l => l[0])];
        Learn("itachi", "ɪtˈɑːʧi"); Learn("इताची", "ɪtˈaːʧi"); Learn("इटाची", "ɪtˈaːʧi"); Learn("sir", "sˈɜː"); Learn("wifi", "wˈIfI"); Learn("llm", "ˌɛlˌɛlˈɛm"); Learn("nvidia", "ɛnvˈɪdiə"); Learn("ollama", "Qlˈɑːmə"); Learn("gemini", "ʤˈɛmɪnI"); Learn("ffmpeg", "ˌɛfˌɛfˈɛmpɛɡ"); Learn("vidiq", "vˌɪdˌIkjˈuː"); Learn("github", "ɡˈɪthʌb"); Learn("ai", "ˌAˈI");
    }
    /// <summary>The owner's pronunciation dictionary. Accepts phonemes, or a respelling in ordinary letters.</summary>
    public void Learn(string word, string say) => _own[word.Trim()] = say.Any(c => "ˈˌːəɪʊɛɔæɑʌʃʒʤʧŋθðɹɾɖʈ".Contains(c)) ? say : string.Join("", say.Split(' ', '-').Select(p => English(p.ToLowerInvariant())));

    /// <summary>Sentences as phoneme strings, short enough to start speaking early and never too long for the model.</summary>
    public List<string> Read(string text, string lang)
    {
        var outp = new List<string>();
        foreach (var part in Early(Split(Normal(text, lang)))) { var p = Sentence(part, lang); if (p.Any(char.IsLetter)) outp.Add(p.Length > 480 ? p[..480] : p); }
        return outp;
    }

    /// <summary>The first piece is kept short, at a place where a person would breathe, so the voice begins while the rest is still being made.</summary>
    static IEnumerable<string> Early(IEnumerable<string> parts)
    {
        var first = true;
        foreach (var p in parts)
        {
            if (first && p.Length > 34) { var m = Regex.Match(p, @"^(.{9,44}?[,;:—])\s+(?=\S{2,})|^(.{16,42}?)\s+(?=(and|because|but|which|with|from|before|after|so|aur|lekin|kyunki|और|लेकिन|क्योंकि)\s)"); if (m.Success) { var h = m.Value.Trim(); yield return h.EndsWith(',') || h.EndsWith(';') || h.EndsWith(':') ? h[..^1] + "," : h + ","; yield return p[m.Length..]; first = false; continue; } }
            first = false; yield return p;
        }
    }

    public static IEnumerable<string> Split(string text)
    {
        foreach (var s in Regex.Split(text.Trim(), @"(?<=[.!?।…])\s+|\n+").Where(s => s.Trim().Length > 0))
        {
            var rest = s.Trim();
            while (rest.Length > 170) { var cut = rest.LastIndexOfAny([',', ';', ':', '—'], 165); if (cut < 60) cut = rest.LastIndexOf(' ', 165); if (cut < 20) cut = 165; yield return rest[..(cut + 1)].Trim(); rest = rest[(cut + 1)..].Trim(); }
            if (rest.Length > 0) yield return rest;
        }
    }

    string Sentence(string s, string lang)
    {
        var b = new StringBuilder();
        foreach (Match m in Regex.Matches(s, @"[\p{L}\p{M}‌‍]+(?:['’][\p{L}]+)*|[.,!?;:—…।]|\s+"))
        {
            var t = m.Value; if (string.IsNullOrWhiteSpace(t)) { if (b.Length > 0 && b[^1] != ' ') b.Append(' '); continue; }
            if (t.Length == 1 && ".,!?;:—…।".Contains(t)) { while (b.Length > 0 && b[^1] == ' ') b.Length--; b.Append(t == "।" ? '.' : t[0]); continue; }
            b.Append(Word(t, lang));
        }
        var r = new string([.. b.ToString().Trim().Replace("ã", "a\u0303").Replace("ĩ", "i\u0303").Replace("ũ", "u\u0303").Replace("ẽ", "e\u0303").Replace("õ", "o\u0303").Where(c => c == ' ' || _known.Contains(c))]); return r.Length > 0 && (char.IsLetter(r[^1]) || r[^1] is 'ː' or '\u0303') ? r + "." : r;
    }

    string Word(string w, string lang)
    {
        var clean = w.Replace('’', '\''); if (_own.TryGetValue(clean, out var own)) return own;
        if (w.Any(c => c is >= 'ऀ' and <= 'ॿ')) return Hindi(w);
        var low = clean.ToLowerInvariant();
        if (lang is "hinglish" or "hi" && (Roman.TryGetValue(low, out var r) || clean.Length > 1 && !clean.All(char.IsUpper) && !IsEnglish(low) && (r = Romanised(low)) != null)) return r;
        return English(clean);
    }
    bool IsEnglish(string low) => _en.ContainsKey(low) || Parts(low) != null;

    // ------------------------------------------------------------ English

    static readonly Dictionary<char, string> Letter = new() { ['a'] = "A", ['b'] = "biː", ['c'] = "siː", ['d'] = "diː", ['e'] = "iː", ['f'] = "ɛf", ['g'] = "ʤiː", ['h'] = "Aʧ", ['i'] = "I", ['j'] = "ʤA", ['k'] = "kA", ['l'] = "ɛl", ['m'] = "ɛm", ['n'] = "ɛn", ['o'] = "Q", ['p'] = "piː", ['q'] = "kjuː", ['r'] = "ɑː", ['s'] = "ɛs", ['t'] = "tiː", ['u'] = "juː", ['v'] = "viː", ['w'] = "dˈʌbᵊljuː", ['x'] = "ɛks", ['y'] = "wI", ['z'] = "zɛd" };

    public string English(string w)
    {
        var low = w.ToLowerInvariant(); if (_own.TryGetValue(low, out var own)) return own;
        // A short all-capital word is an abbreviation unless everyone says it as a word.
        var caps = w.Length is > 1 and <= 5 && w.Where(char.IsLetter).All(char.IsUpper); if (caps && (w.Length <= 3 || !_en.ContainsKey(low)) && low is not ("it" or "is" or "to" or "of" or "in" or "on" or "ok" or "no" or "and" or "the" or "not" or "you" or "sir" or "ram")) return Spell(low);
        if (w.Length > 2 && w.EndsWith('s') && w[..^1].All(char.IsUpper)) return Spell(low[..^1]) + "z";
        if (_en.TryGetValue(low, out var p)) return p; if (Parts(low) is { } q) return q;
        return low.Length <= 4 && !low.Any(c => "aeiouy".Contains(c)) ? Spell(low) : Guess(low);
    }
    static string Spell(string s) { var l = s.Where(Letter.ContainsKey).Select(c => Letter[c]).ToList(); if (l.Count == 0) return ""; for (int i = 0; i < l.Count - 1; i++) l[i] = "ˌ" + l[i]; if (!l[^1].Contains('ˈ')) l[^1] = "ˈ" + l[^1]; return string.Join("", l); }

    /// <summary>Known stems with ordinary endings, and two known words written as one.</summary>
    string? Parts(string w)
    {
        static bool Hard(string p) => p.Length > 0 && "ptkfθ".Contains(p[^1]); static bool Hiss(string p) => p.Length > 0 && "szʃʒʧʤ".Contains(p[^1]);
        string? S(int cut, string add = "") => w.Length - cut >= 2 && _en.TryGetValue(w[..^cut] + add, out var p) ? p : null; string? r;
        if (w.EndsWith("'s") && (r = S(2) ?? Parts(w[..^2])) != null || w.EndsWith('s') && (r = S(1) ?? (w.EndsWith("es") ? S(2) : null) ?? (w.EndsWith("ies") ? S(3, "y") : null)) != null) return r + (Hiss(r) ? "ɪz" : Hard(r) ? "s" : "z");
        if (w.EndsWith("ed") && (r = S(1) ?? S(2) ?? (w.EndsWith("ied") ? S(3, "y") : null) ?? (w.Length > 5 && w[^3] == w[^4] ? S(3) : null)) != null) return r + (r[^1] is 't' or 'd' ? "ɪd" : Hard(r) || "sʃʧ".Contains(r[^1]) ? "t" : "d");
        if (w.EndsWith("ing") && (r = S(3) ?? S(3, "e") ?? (w.Length > 6 && w[^4] == w[^5] ? S(4) : null)) != null) return r + (r[^1] == 'ə' ? "ɹɪŋ" : "ɪŋ");
        if (w.EndsWith("er") && (r = S(2) ?? S(1) ?? (w.Length > 5 && w[^3] == w[^4] ? S(3) : null)) != null) return r + "ə"; if (w.EndsWith("ly") && (r = S(2)) != null) return r + "li"; if (w.EndsWith("ness") && (r = S(4)) != null) return r + "nəs"; if (w.EndsWith("less") && (r = S(4)) != null) return r + "ləs";
        if (w.StartsWith("re") && w.Length > 5 && _en.TryGetValue(w[2..], out var a)) return "ɹˌiː" + a; if (w.StartsWith("un") && w.Length > 5 && _en.TryGetValue(w[2..], out a)) return "ʌn" + a;
        if (w.Length >= 7) for (int i = w.Length - 3; i >= 3; i--) if (_en.TryGetValue(w[..i], out var x) && _en.TryGetValue(w[i..], out var y)) return x + y.Replace('ˈ', 'ˌ');
        return null;
    }

    static readonly (string From, string To)[] Rules = [("tion", "ʃən"), ("sion", "ʒən"), ("ough", "Q"), ("augh", "ɔː"), ("eigh", "A"), ("igh", "I"), ("tch", "ʧ"), ("sch", "sk"), ("ch", "ʧ"), ("sh", "ʃ"), ("th", "θ"), ("ph", "f"), ("wh", "w"), ("ck", "k"), ("qu", "kw"), ("ng", "ŋ"), ("gh", "ɡ"), ("kn", "n"), ("wr", "ɹ"), ("dge", "ʤ"),
        ("ee", "iː"), ("ea", "iː"), ("oo", "uː"), ("ou", "W"), ("ow", "W"), ("ai", "A"), ("ay", "A"), ("oi", "Y"), ("oy", "Y"), ("au", "ɔː"), ("aw", "ɔː"), ("ie", "iː"), ("ei", "A"), ("ey", "i"), ("eu", "juː"), ("ew", "juː"), ("ar", "ɑː"), ("or", "ɔː"), ("er", "ə"), ("ir", "ɜː"), ("ur", "ɜː"), ("oa", "Q"), ("ue", "uː"), ("aa", "ɑː"),
        ("bb", "b"), ("dd", "d"), ("ff", "f"), ("gg", "ɡ"), ("ll", "l"), ("mm", "m"), ("nn", "n"), ("pp", "p"), ("rr", "ɹ"), ("ss", "s"), ("tt", "t"), ("zz", "z"), ("x", "ks"), ("j", "ʤ"), ("y", "i"), ("c", "k"), ("q", "k"), ("g", "ɡ"), ("r", "ɹ"), ("a", "æ"), ("e", "ɛ"), ("i", "ɪ"), ("o", "ɒ"), ("u", "ʌ")];
    /// <summary>Last resort for invented names: spelling rules, stressed on the first full vowel of the last-but-one syllable.</summary>
    static string Guess(string w)
    {
        var parts = new List<string>(); int i = 0; w = w.Replace("'", "");
        while (i < w.Length)
        {
            if (w[i] == 'c' && i + 1 < w.Length && "eiy".Contains(w[i + 1])) { parts.Add("s"); i++; continue; } if (w[i] == 'y' && i == 0) { parts.Add("j"); i++; continue; } if (w[i] == 'e' && i == w.Length - 1 && i > 1) break;
            if (i == w.Length - 1 && parts.Count > 1 && "aiou".Contains(w[i])) { parts.Add(w[i] switch { 'a' => "ə", 'i' => "i", 'o' => "Q", _ => "uː" }); break; }
            if (i + 2 < w.Length && "aiou".Contains(w[i]) && w[i + 2] == 'e' && i + 3 == w.Length && !"aeiouwyxr".Contains(w[i + 1])) { parts.Add(w[i] switch { 'a' => "A", 'i' => "I", 'o' => "Q", _ => "uː" }); i++; continue; }
            var r = Rules.FirstOrDefault(x => string.CompareOrdinal(w, i, x.From, 0, x.From.Length) == 0); if (r.From != null) { parts.Add(r.To); i += r.From.Length; } else { parts.Add(w[i].ToString()); i++; }
        }
        var v = parts.Select((p, n) => (p, n)).Where(x => "aæɛɪiɒʌuʊɔɑɜəAIQWYO".Contains(x.p[0])).Select(x => x.n).ToList(); if (v.Count > 0) { var s = v.Count >= 2 ? v[^2] : v[0]; parts[s] = "ˈ" + parts[s]; } return string.Join("", parts);
    }

    // ------------------------------------------------------------ Hindi

    static readonly Dictionary<char, string> Con = new()
    {
        ['क'] = "k", ['ख'] = "kʰ", ['ग'] = "ɡ", ['घ'] = "ɡʰ", ['ङ'] = "ŋ", ['च'] = "ʧ", ['छ'] = "ʧʰ", ['ज'] = "ʤ", ['झ'] = "ʤʰ", ['ञ'] = "ɲ", ['ट'] = "ʈ", ['ठ'] = "ʈʰ", ['ड'] = "ɖ", ['ढ'] = "ɖʰ", ['ण'] = "ɳ", ['त'] = "t", ['थ'] = "tʰ", ['द'] = "d", ['ध'] = "dʰ", ['न'] = "n",
        ['प'] = "p", ['फ'] = "pʰ", ['ब'] = "b", ['भ'] = "bʰ", ['म'] = "m", ['य'] = "j", ['र'] = "ɾ", ['ल'] = "l", ['व'] = "ʋ", ['श'] = "ʃ", ['ष'] = "ʃ", ['स'] = "s", ['ह'] = "h", ['ळ'] = "l",
        ['क़'] = "k", ['ख़'] = "x", ['ग़'] = "ɣ", ['ज़'] = "z", ['ड़'] = "ɽ", ['ढ़'] = "ɽʰ", ['फ़'] = "f",
    };
    static readonly Dictionary<char, string> Vow = new() { ['अ'] = "ə", ['आ'] = "aː", ['इ'] = "ɪ", ['ई'] = "iː", ['उ'] = "ʊ", ['ऊ'] = "uː", ['ऋ'] = "ɾɪ", ['ए'] = "eː", ['ऐ'] = "ɛː", ['ओ'] = "oː", ['औ'] = "ɔː", ['ऑ'] = "ɔː", ['ऍ'] = "æ" };
    static readonly Dictionary<char, string> Sign = new() { ['ा'] = "aː", ['ि'] = "ɪ", ['ी'] = "iː", ['ु'] = "ʊ", ['ू'] = "uː", ['ृ'] = "ɾɪ", ['े'] = "eː", ['ै'] = "ɛː", ['ो'] = "oː", ['ौ'] = "ɔː", ['ॉ'] = "ɔː", ['ॅ'] = "æ" };

    sealed class Seg { public string C = "", V = ""; public bool Schwa, Nasal; }

    /// <summary>Hindi is written almost as it sounds, except that many inherent vowels are silent. Those are found by rule.</summary>
    public string Hindi(string w)
    {
        w = w.Normalize(NormalizationForm.FormC).Replace("क़", "क़").Replace("ख़", "ख़").Replace("ग़", "ग़").Replace("ज़", "ज़").Replace("ड़", "ड़").Replace("ढ़", "ढ़").Replace("फ़", "फ़");
        if (Irregular.TryGetValue(w, out var x)) return x;
        var s = new List<Seg>();
        for (int i = 0; i < w.Length; i++)
        {
            var c = w[i];
            if (Con.TryGetValue(c, out var k)) { var n = i + 1 < w.Length ? w[i + 1] : '\0'; if (n == '्') { s.Add(new() { C = k }); i++; } else if (Sign.TryGetValue(n, out var v)) { s.Add(new() { C = k, V = v }); i++; } else s.Add(new() { C = k, V = "ə", Schwa = true }); }
            else if (Vow.TryGetValue(c, out var v)) s.Add(new() { V = v });
            else if (c is 'ं' or 'ँ' && s.Count > 0)
            {
                // Before a consonant the dot is that consonant's own nasal; otherwise the vowel itself is nasal.
                var n = i + 1 < w.Length && Con.TryGetValue(w[i + 1], out var nk) ? nk : null; var homo = c == 'ं' && n != null ? n[0] switch { 'k' or 'ɡ' => "ŋ", 'ʧ' or 'ʤ' => "n", 'ʈ' or 'ɖ' => "ɳ", 't' or 'd' or 'n' or 's' or 'ʃ' => "n", 'p' or 'b' or 'm' => "m", _ => null } : null;
                if (homo != null) s.Add(new() { C = homo }); else s[^1].Nasal = true;
            }
            else if (c == 'ः') s.Add(new() { C = "h" });
        }
        bool VowelAt(int i) => i >= 0 && i < s.Count && s[i].V.Length > 0;
        if (s.Count > 1 && s[^1] is { Schwa: true, Nasal: false } last && s.Take(s.Count - 1).Any(q => q.V.Length > 0) && !(last.C == "j" && s[^2].V is "ɪ" or "iː")) last.V = "";
        for (int i = s.Count - 2; i >= 1; i--) if (s[i] is { Schwa: true, Nasal: false } && s[i].V.Length > 0 && VowelAt(i - 1) && s[i + 1].C.Length > 0 && VowelAt(i + 1) && !(s[i - 1].Schwa && i - 1 == 0 && false)) { s[i].V = ""; i--; }
        // Stress falls on the last heavy syllable that isn't the final one, as Hindi speakers do.
        var full = Enumerable.Range(0, s.Count).Where(VowelAt).ToList(); int st = -1; if (full.Count > 0) { st = full.Take(Math.Max(1, full.Count - 1)).LastOrDefault(i => s[i].V.EndsWith('ː'), -1); if (st < 0) st = full[^1] is var f && s[f].V.EndsWith('ː') && full.Count > 1 ? f : full[0]; }
        var b = new StringBuilder(); for (int i = 0; i < s.Count; i++) { b.Append(s[i].C); if (s[i].V.Length > 0) { if (i == st) b.Append('ˈ'); b.Append(s[i].V); if (s[i].Nasal) b.Append('̃'); } } return b.ToString();
    }
    static readonly Dictionary<string, string> Irregular = new() { ["यह"] = "jˈeː", ["वह"] = "ʋˈoː", ["और"] = "ˈɔːɾ", ["है"] = "hɛː", ["हैं"] = "hɛ̃ː", ["में"] = "mẽː", ["नहीं"] = "nəhˈĩː", ["पर"] = "pəɾ", ["कि"] = "kɪ", ["न"] = "nə", ["व"] = "ʋə", ["बहुत"] = "bəhˈʊt", ["रहा"] = "ɾəhˈaː", ["रहे"] = "ɾəhˈeː", ["रही"] = "ɾəhˈiː", ["कह"] = "kˈɛh", ["की"] = "kiː", ["के"] = "keː", ["का"] = "kaː", ["को"] = "koː", ["से"] = "seː", ["ने"] = "neː", ["भी"] = "bʰiː", ["ही"] = "hiː", ["हो"] = "hoː", ["तो"] = "toː", ["जो"] = "ʤoː", ["था"] = "tʰaː", ["थी"] = "tʰiː", ["थे"] = "tʰeː", ["हूँ"] = "hu\u0303ː", ["तैयार"] = "tɛːjˈaːɾ", ["पहले"] = "pˈɛhleː", ["शहर"] = "ʃˈɛhɛɾ" };

    // ------------------------------------------------------------ Hindi in Latin letters

    static readonly Dictionary<string, string> Roman = new()
    {
        ["hai"] = "hɛː", ["hain"] = "hɛ̃ː", ["main"] = "mˈɛ̃ː", ["mein"] = "mẽː", ["hoon"] = "hũː", ["hun"] = "hũː", ["ho"] = "hoː", ["hu"] = "hũː", ["nahi"] = "nəhˈĩː", ["nahin"] = "nəhˈĩː", ["haan"] = "hˈãː", ["ka"] = "kaː", ["ki"] = "kiː", ["ke"] = "keː", ["ko"] = "koː", ["se"] = "seː", ["ne"] = "neː", ["to"] = "toː", ["toh"] = "toː", ["par"] = "pəɾ", ["pe"] = "peː", ["aur"] = "ˈɔːɾ", ["ya"] = "jaː",
        ["aap"] = "ˈaːp", ["aapka"] = "ˈaːpkaː", ["aapke"] = "ˈaːpkeː", ["aapki"] = "ˈaːpkiː", ["aapko"] = "ˈaːpkoː", ["aapne"] = "ˈaːpneː", ["hum"] = "hˈəm", ["mera"] = "mˈeːɾaː", ["mere"] = "mˈeːɾeː", ["meri"] = "mˈeːɾiː", ["mujhe"] = "mˈʊʤʰeː", ["yeh"] = "jˈeː", ["ye"] = "jˈeː", ["yahan"] = "jəhˈãː", ["woh"] = "ʋˈoː", ["wo"] = "ʋˈoː", ["is"] = "ɪs", ["us"] = "ʊs", ["jo"] = "ʤoː", ["abhi"] = "əbʰˈiː", ["aaj"] = "ˈaːʤ", ["kal"] = "kˈəl", ["kya"] = "kjˈaː", ["kuch"] = "kˈʊʧʰ", ["koi"] = "kˈoːiː", ["sab"] = "sˈəb", ["bhi"] = "bʰiː", ["bas"] = "bˈəs",
        ["kar"] = "kˈəɾ", ["karo"] = "kˈəɾoː", ["karna"] = "kˈəɾnaː", ["karne"] = "kˈəɾneː", ["karunga"] = "kəɾˈũːɡaː", ["karta"] = "kˈəɾtaː", ["sakta"] = "sˈəktaː", ["sakte"] = "sˈəkteː", ["raha"] = "ɾəhˈaː", ["rahe"] = "ɾəhˈeː", ["rahi"] = "ɾəhˈiː", ["rahega"] = "ɾəhˈeːɡaː", ["gaya"] = "ɡəjˈaː", ["gaye"] = "ɡəjˈeː", ["gayi"] = "ɡəjˈiː", ["hua"] = "hʊˈaː", ["hui"] = "hʊˈiː", ["tha"] = "tʰaː", ["thi"] = "tʰiː", ["diya"] = "dɪjˈaː", ["liye"] = "lɪjˈeː", ["kiya"] = "kɪjˈaː", ["jayega"] = "ʤaːjˈeːɡaː", ["lagega"] = "ləɡˈeːɡaː", ["hoga"] = "hˈoːɡaː",
        ["theek"] = "ʈʰˈiːk", ["bana"] = "bənˈaː", ["banao"] = "bənˈaːoː", ["ban"] = "bˈən", ["log"] = "lˈoːɡ", ["are"] = "ˈəɾeː", ["din"] = "dˈɪn", ["dono"] = "dˈoːnoː", ["naya"] = "nəjˈaː", ["kam"] = "kˈəm", ["dekho"] = "dˈeːkʰoː", ["sun"] = "sˈʊn", ["bata"] = "bətˈaː", ["raat"] = "ɾˈaːt", ["ek"] = "ˈeːk", ["do"] = "doː", ["teen"] = "tˈiːn", ["char"] = "ʧˈaːɾ", ["paanch"] = "pˈa\u0303ːʧ", ["baje"] = "bəʤˈeː", ["tak"] = "tˈək", ["pehle"] = "pˈɛhleː", ["baad"] = "bˈaːd", ["paas"] = "pˈaːs", ["wapas"] = "ʋˈaːpəs", ["chup"] = "ʧˈʊp", ["batana"] = "bətˈaːnaː", ["dijiye"] = "dˈiːʤɪjeː", ["boliye"] = "bˈoːlɪjeː", ["kaam"] = "kˈaːm", ["mushkil"] = "mˈʊʃkɪl", ["zaroori"] = "zəɾˈuːɾiː", ["lekin"] = "lˈeːkɪn", ["kyunki"] = "kjˈũːkiː", ["kyun"] = "kjˈũː", ["kaise"] = "kˈɛːseː", ["kitna"] = "kˈɪtnaː", ["agla"] = "ˈəɡlaː", ["shuru"] = "ʃʊɾˈuː", ["apna"] = "ˈəpnaː", ["apne"] = "ˈəpneː",
    };
    static readonly (string F, string T)[] Rom = [("chh", "ʧʰ"), ("kh", "kʰ"), ("gh", "ɡʰ"), ("ch", "ʧ"), ("jh", "ʤʰ"), ("th", "tʰ"), ("dh", "dʰ"), ("ph", "pʰ"), ("bh", "bʰ"), ("sh", "ʃ"), ("aa", "aː"), ("ee", "iː"), ("oo", "uː"), ("ai", "ɛː"), ("au", "ɔː"), ("ii", "iː"), ("uu", "uː"), ("a", "ə"), ("e", "eː"), ("i", "ɪ"), ("o", "oː"), ("u", "ʊ"), ("b", "b"), ("c", "k"), ("d", "d"), ("f", "f"), ("g", "ɡ"), ("h", "h"), ("j", "ʤ"), ("k", "k"), ("l", "l"), ("m", "m"), ("n", "n"), ("p", "p"), ("q", "k"), ("r", "ɾ"), ("s", "s"), ("t", "t"), ("v", "ʋ"), ("w", "ʋ"), ("x", "ks"), ("y", "j"), ("z", "z")];
    static string? Romanised(string w)
    {
        if (w.Contains('\'')) return null; var p = new List<string>(); int i = 0; while (i < w.Length) { var r = Rom.FirstOrDefault(x => string.CompareOrdinal(w, i, x.F, 0, x.F.Length) == 0); if (r.F == null) return null; p.Add(r.T); i += r.F.Length; }
        if (p.Count > 1) p[^1] = p[^1] switch { "ə" => "aː", "ɪ" => "iː", "ʊ" => "uː", var x => x };
        var v = p.Select((x, n) => (x, n)).Where(x => "əaɪiʊueoɛɔ".Contains(x.x[0])).Select(x => x.n).ToList(); if (v.Count > 0) { var h = v.Take(Math.Max(1, v.Count - 1)).LastOrDefault(n => p[n].EndsWith('ː'), v[0]); p[h] = "ˈ" + p[h]; } return string.Join("", p);
    }

    // ------------------------------------------------------------ numbers and signs

    static readonly string[] Ones = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"], Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
    static readonly string[] Hin = "शून्य एक दो तीन चार पाँच छह सात आठ नौ दस ग्यारह बारह तेरह चौदह पंद्रह सोलह सत्रह अठारह उन्नीस बीस इक्कीस बाईस तेईस चौबीस पच्चीस छब्बीस सत्ताईस अट्ठाईस उनतीस तीस इकतीस बत्तीस तैंतीस चौंतीस पैंतीस छत्तीस सैंतीस अड़तीस उनतालीस चालीस इकतालीस बयालीस तैंतालीस चौवालीस पैंतालीस छियालीस सैंतालीस अड़तालीस उनचास पचास इक्यावन बावन तिरपन चौवन पचपन छप्पन सत्तावन अट्ठावन उनसठ साठ इकसठ बासठ तिरसठ चौंसठ पैंसठ छियासठ सड़सठ अड़सठ उनहत्तर सत्तर इकहत्तर बहत्तर तिहत्तर चौहत्तर पचहत्तर छिहत्तर सतहत्तर अठहत्तर उनासी अस्सी इक्यासी बयासी तिरासी चौरासी पचासी छियासी सत्तासी अट्ठासी नवासी नब्बे इक्यानबे बानबे तिरानबे चौरानबे पचानबे छियानबे सत्तानबे अट्ठानबे निन्यानबे".Split(' ');
    public static string Say(long n, bool hindi)
    {
        if (n < 0) return (hindi ? "माइनस " : "minus ") + Say(-n, hindi);
        if (hindi) return n < 100 ? Hin[n] : n < 1000 ? Hin[n / 100] + " सौ" + Rest(n % 100) : n < 100_000 ? Say(n / 1000, true) + " हज़ार" + Rest(n % 1000) : n < 10_000_000 ? Say(n / 100_000, true) + " लाख" + Rest(n % 100_000) : Say(n / 10_000_000, true) + " करोड़" + Rest(n % 10_000_000);
        return n < 20 ? Ones[n] : n < 100 ? Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : "") : n < 1000 ? Ones[n / 100] + " hundred" + (n % 100 > 0 ? " and " + Say(n % 100, false) : "") : n < 1_000_000 ? Say(n / 1000, false) + " thousand" + Rest2(n % 1000) : n < 1_000_000_000 ? Say(n / 1_000_000, false) + " million" + Rest2(n % 1_000_000) : Say(n / 1_000_000_000, false) + " billion" + Rest2(n % 1_000_000_000);
        static string Rest(long r) => r > 0 ? " " + Say(r, true) : ""; static string Rest2(long r) => r > 0 ? (r < 100 ? " and " : " ") + Say(r, false) : "";
    }

    static string Normal(string t, string lang)
    {
        var hi = lang == "hi"; string N(string s) { var v = s.Replace(",", ""); var d = v.Split('.'); if (!long.TryParse(d[0], out var n)) return s; var a = v.Length == 4 && d.Length == 1 && n is >= 1900 and < 2100 && !hi ? Say(n / 100, false) + " " + (n % 100 == 0 ? "hundred" : n % 100 < 10 ? (n / 100 == 20 ? "" : "oh ") + Say(n % 100, false) : Say(n % 100, false)) : Say(n, hi); if (v.Length == 4 && n is >= 2000 and < 2010 && !hi) a = Say(n, false); return d.Length > 1 ? a + (hi ? " दशमलव " : " point ") + string.Join(" ", d[1].Select(c => Say(c - '0', hi))) : a; }
        t = Regex.Replace(t, @"https?://(?:www\.)?([^\s/]+)\S*", "$1"); t = Regex.Replace(t, @"[“”""*_`#()\[\]]", " "); t = Regex.Replace(t, @"\s[–—-]\s", ", "); t = t.Replace("&", hi ? " और " : " and ").Replace("%", hi ? " प्रतिशत" : " percent").Replace("+", " plus ").Replace("/", " ");
        t = Regex.Replace(t, @"\b(\d{1,2}):(\d\d)\s*(am|pm)?\b", m => $"{N(m.Groups[1].Value)} {(m.Groups[2].Value == "00" ? "" : m.Groups[2].Value[0] == '0' && !hi ? "oh " + N(m.Groups[2].Value[1..]) : N(m.Groups[2].Value.TrimStart('0')))} {m.Groups[3].Value.ToUpperInvariant()}", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"(₹|Rs\.?|\$|€|£)\s*([\d,]+(?:\.\d+)?)", m => N(m.Groups[2].Value) + " " + m.Groups[1].Value switch { "$" => hi ? "डॉलर" : "dollars", "€" => "euros", "£" => "pounds", _ => hi ? "रुपये" : "rupees" });
        t = Regex.Replace(t, @"(\d)(st|nd|rd|th)\b", "$1"); t = Regex.Replace(t, @"(\d)\s*(am|pm)\b", m => m.Groups[1].Value + " " + m.Groups[2].Value.ToUpperInvariant(), RegexOptions.IgnoreCase);
        foreach (var (a, b, h) in new[] { ("GB", "gigabytes", "जीबी"), ("MB", "megabytes", "एमबी"), ("ms", "milliseconds", "मिलीसेकंड"), ("fps", "frames per second", "एफपीएस"), ("Hz", "hertz", "हर्ट्ज़"), ("km", "kilometres", "किलोमीटर"), ("kg", "kilograms", "किलो") }) t = Regex.Replace(t, $@"(?<=\d)\s*{a}\b", " " + (hi ? h : b));
        t = Regex.Replace(t, @"\d[\d,]*(?:\.\d+)*", m => " " + N(m.Value.TrimEnd(',')) + (m.Value.EndsWith(',') ? ", " : " ")); t = Regex.Replace(t, @"(?<=\p{Ll})-(?=\p{L})", " "); t = Regex.Replace(t, @"\b([a-z0-9]+)\.(com|org|net|in|ai|dev|io)\b", "$1 dot $2", RegexOptions.IgnoreCase); return Regex.Replace(t, @"[ \t]+", " ");
    }
}
