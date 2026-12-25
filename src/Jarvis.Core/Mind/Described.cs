using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Mind;

/// <summary>
/// Fits a file to the way a person describes it. "Class ninth ki paper pattern wali PDF" means "9th FA2 Exam Paper
/// Pattern 2026.pdf": the words may come in any order, in either script, with numbers spoken or written, and with extra ones.
/// </summary>
public static partial class Described
{
    static readonly Dictionary<string, string> Same = [];
    static readonly string[][] Near = [["paper", "exam", "exams", "examination", "test", "पेपर", "परीक्षा", "एग्जाम", "एग्ज़ाम", "टेस्ट"], ["pattern", "blueprint", "scheme", "format", "structure", "पैटर्न"], ["bill", "invoice", "inv", "receipt", "बिल", "इनवॉइस", "रसीद"], ["resume", "रिज्यूमे", "रिज़्यूमे", "cv", "biodata", "बायोडाटा"], ["photo", "picture", "image", "img", "pic", "फोटो", "फ़ोटो", "तस्वीर"], ["recording", "video", "vid", "clip", "वीडियो"]];
    static Described()
    {
        foreach (var l in new[]
        {
            "1 one first ek pehla pehli एक पहला पहली फर्स्ट", "2 two second doosra dusra दूसरा दूसरी सेकंड ii", "3 three third teen teesra तीन तीसरा तीसरी थर्ड iii", "4 four fourth char chaar chautha चार चौथा चौथी फोर्थ iv", "5 five fifth paanch panch पांच पाँच पांचवीं पाँचवीं फिफ्थ", "6 six sixth chhe chhah छह छठी छठा सिक्स्थ vi",
            "7 seven seventh saat सात सातवीं सातवी सेवंथ सेवेंथ vii", "8 eight eighth aath आठ आठवीं आठवी एट्थ एथ viii", "9 nine ninth nau nauvi nauvin navmi नौ नौवीं नौवी नवमी नवीं नाइन नाइंथ नाइन्थ नाईंथ ix", "10 ten tenth das dasvi dasvin दस दसवीं दसवी टेन टेंथ टेन्थ", "11 eleven eleventh gyarah gyarahvi ग्यारह ग्यारहवीं इलेवंथ इलेवेंथ xi", "12 twelve twelfth barah barahvi बारह बारहवीं ट्वेल्थ xii",
            "class std standard grade kaksha क्लास कक्षा", "gujarati guj gujrati गुजराती", "maths math mathematics ganit गणित मैथ्स मैथ", "science sci vigyan विज्ञान साइंस", "english eng इंग्लिश अंग्रेजी", "hindi हिंदी हिन्दी",
        }) { var w = l.Split(' '); foreach (var x in w) Same[x.Normalize()] = w[0]; }
    }
    static readonly HashSet<string> Filler = [.. "file files folder document doc pdf photo picture image video the a an my mera meri mere that this which is in on of for to from with about named called wala wali wale ka ki ke ko mein me par pe hai hoga hogi padi pada jo vo wo woh ek open kholo khol kholna kholna find search download downloads desktop jara zara na फाइल फ़ाइल फोल्डर फ़ोल्डर पीडीएफ डाउनलोड डाउनलोड्स वाला वाली वाले का की के को में पर पे है हैं होगी होगा पड़ी पड़ा जो वो वह मेरा मेरी मेरे खोल खोलो खोलना खोलनी ज़रा जरा ना इस उस यह ये और थी था do दो de दे karo kar करो कर i".Normalize().Split(' ')];

    [GeneratedRegex(@"\d+|[\p{L}\p{M}]+")] private static partial Regex Piece();
    static List<string> Tokens(string s, bool said)
    {
        var l = new List<string>(); var wasNumber = false;
        foreach (Match m in Piece().Matches(Regex.Replace(s.Normalize(), @"(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant()))
        {
            var w = m.Value; var number = char.IsDigit(w[0]); if (wasNumber && w is "st" or "nd" or "rd" or "th" or "वीं" or "वी") { wasNumber = false; continue; } wasNumber = number; if (number) w = w.TrimStart('0') is { Length: > 0 } x ? x : "0";
            if (said && Filler.Contains(w)) continue; l.Add(Same.GetValueOrDefault(w, w));
        }
        return l;
    }

    /// <summary>From 0 to 1: how much of the description the name accounts for. A number has to be the same number.</summary>
    public static double Fits(string said, string name)
    {
        var want = Tokens(said, true).Distinct().ToList(); if (want.Count == 0) return 0; var have = Tokens(name, false); if (have.Count == 0) return 0; double got = 0, all = 0; var used = new HashSet<int>();
        foreach (var w in want)
        {
            var weight = w == "class" ? .4 : char.IsDigit(w[0]) ? 1.2 : 1; all += weight; var (best, at) = (0.0, -1);
            for (int i = 0; i < have.Count; i++) { if (used.Contains(i)) continue; var s = w == have[i] ? 1 : char.IsDigit(w[0]) || char.IsDigit(have[i][0]) ? 0 : Math.Max(Onscreen.Alike(w, have[i]), Near.Any(g => g.Contains(w) && g.Contains(have[i])) ? .7 : 0); if (s > best) (best, at) = (s, i); }
            if (at >= 0) { used.Add(at); got += best * weight; }
        }
        return got / all;
    }

    static readonly (string Words, string[] Ext)[] Types =
    [
        (@"pdf|पीडीएफ", [".pdf"]), (@"photos?|pictures?|images?|screenshots?|फोटो|फ़ोटो|तस्वीर|इमेज", [".jpg", ".jpeg", ".png", ".webp", ".avif", ".gif", ".heic", ".bmp"]), (@"videos?|movies?|recordings?|clips?|वीडियो|विडियो|मूवी", [".mp4", ".mkv", ".mov", ".webm", ".avi"]),
        (@"songs?|audio|music|mp3|गाना|ऑडियो", [".mp3", ".wav", ".m4a", ".flac", ".aac"]), (@"excel|spreadsheets?|sheets?|csv|एक्सेल", [".xlsx", ".xls", ".csv", ".ods"]), (@"word|docx?|वर्ड", [".docx", ".doc", ".odt", ".rtf"]), (@"ppt|powerpoint|presentations?|slides?|पीपीटी", [".pptx", ".ppt"]), (@"zip|rar|ज़िप|जिप", [".zip", ".rar", ".7z"]),
    ];
    /// <summary>The kinds of file a description asks for, or null for any.</summary>
    public static string[]? Kind(string said) { foreach (var (w, x) in Types) if (Regex.IsMatch(said, $@"(?<![\w\p{{M}}])(?:{w})(?![\w\p{{M}}])", RegexOptions.IgnoreCase)) return x; return null; }
    /// <summary>The usual folder a description names, or null.</summary>
    public static string? Folder(string said) { foreach (var (n, w) in new[] { ("downloads", "downloads?|डाउनलोड\\S*"), ("desktop", "desktop|डेस्कटॉप"), ("documents", "documents? folder|my documents|डॉक्यूमेंट\\S*"), ("screenshots", "screenshots? folder") }) if (Regex.IsMatch(said, $@"(?<!\w)(?:{w})(?!\w)", RegexOptions.IgnoreCase)) return n; return null; }
}
