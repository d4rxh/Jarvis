using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Mind;

public sealed record Intent(string Name, string Lang, Dictionary<string, string> Slots, double Confidence = 1)
{
    public string? this[string slot] => Slots.GetValueOrDefault(slot);
}

/// <summary>Reads dates the way they are spoken in English, Hindi and Hinglish.</summary>
public static partial class When
{
    static readonly (string[] Words, DayOfWeek Day)[] Week =
    [
        (["monday", "somvar", "somwar", "सोमवार"], DayOfWeek.Monday), (["tuesday", "mangalvar", "mangalwar", "मंगलवार"], DayOfWeek.Tuesday), (["wednesday", "budhvar", "budhwar", "बुधवार"], DayOfWeek.Wednesday),
        (["thursday", "guruvar", "guruwar", "गुरुवार"], DayOfWeek.Thursday), (["friday", "shukravar", "shukrawar", "शुक्रवार"], DayOfWeek.Friday), (["saturday", "shanivar", "shaniwar", "शनिवार"], DayOfWeek.Saturday), (["sunday", "ravivar", "raviwar", "itvaar", "रविवार"], DayOfWeek.Sunday),
    ];
    static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    static readonly Dictionary<string, int> Small = new() { ["a"] = 1, ["an"] = 1, ["one"] = 1, ["ek"] = 1, ["एक"] = 1, ["two"] = 2, ["do"] = 2, ["दो"] = 2, ["three"] = 3, ["teen"] = 3, ["तीन"] = 3, ["four"] = 4, ["char"] = 4, ["चार"] = 4, ["five"] = 5, ["paanch"] = 5, ["panch"] = 5, ["पांच"] = 5, ["पाँच"] = 5, ["six"] = 6, ["chhe"] = 6, ["seven"] = 7, ["saat"] = 7, ["सात"] = 7, ["ten"] = 10, ["das"] = 10, ["दस"] = 10, ["fifteen"] = 15, ["pandrah"] = 15, ["twenty"] = 20, ["bees"] = 20, ["thirty"] = 30, ["tees"] = 30 };
    public static int? Number(string s) => int.TryParse(s, out var n) ? n : Small.TryGetValue(s.ToLowerInvariant(), out var v) ? v : null;

    [GeneratedRegex(@"\b(\d{1,2})(?::(\d{2}))?\s*(am|pm|a\.m\.|p\.m\.|baje|बजे|o'?clock)", RegexOptions.IgnoreCase)] private static partial Regex Clock();
    [GeneratedRegex(@"\b(?:in |after )?(\d+|a|an|one|two|three|four|five|six|seven|ten|ek|do|teen|char|paanch|panch|das|एक|दो|तीन|चार|पांच|पाँच|सात|दस)\s+(minutes?|mins?|hours?|days?|weeks?|din|hafte|ghante|minat|दिन|हफ्ते|घंटे|मिनट)(?!\w)(?:\s+(?:mein|me|baad|में|बाद))?", RegexOptions.IgnoreCase)] private static partial Regex Relative();
    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\b|\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\s+(\d{1,2})(?:st|nd|rd|th)?\b", RegexOptions.IgnoreCase)] private static partial Regex Date();
    [GeneratedRegex(@"\b(20\d\d)-(\d\d)-(\d\d)\b")] private static partial Regex Iso();

    /// <returns>The moment, plus the text with the date words removed. A bare day means the end of that working day.</returns>
    public static (DateTimeOffset? At, string Text, bool HasTime) Parse(string text, DateTimeOffset now, TimeOnly? dayEnd = null)
    {
        DateTime? day = null; TimeOnly? time = null; var rest = text; DateTimeOffset? exact = null;
        void Cut(Match m) => rest = rest.Remove(m.Index, m.Length).Insert(m.Index, " ");
        static Match Word(string s, string w) => Regex.Match(s, $@"(?<!\w)({w})(?!\w)", RegexOptions.IgnoreCase);
        var today = now.LocalDateTime.Date;

        if (Clock().Match(rest) is { Success: true } c && int.Parse(c.Groups[1].Value) is var h and <= 24)
        {
            var min = c.Groups[2].Success ? int.Parse(c.Groups[2].Value) : 0; var half = c.Groups[3].Value.ToLowerInvariant();
            if (half.StartsWith('p') && h < 12) h += 12; else if (half.StartsWith('a') && h == 12) h = 0;
            else if (half is "baje" or "बजे" && h < 9) h += 12; // "5 baje" in this owner's day means the afternoon
            if (h < 24 && min < 60) { time = new(h, min); Cut(c); }
        }
        if (Iso().Match(rest) is { Success: true } i) { day = new(int.Parse(i.Groups[1].Value), int.Parse(i.Groups[2].Value), int.Parse(i.Groups[3].Value)); Cut(i); }
        else if (Date().Match(rest) is { Success: true } d)
        {
            var dd = int.Parse(d.Groups[1].Success ? d.Groups[1].Value : d.Groups[4].Value); var mm = Array.IndexOf(Months, (d.Groups[2].Success ? d.Groups[2].Value : d.Groups[3].Value).ToLowerInvariant()[..3]) + 1;
            if (dd >= 1 && dd <= DateTime.DaysInMonth(now.Year, mm)) { day = new(now.Year, mm, dd); if (day < today.AddDays(-30)) day = day.Value.AddYears(1); Cut(d); }
        }
        else if (Relative().Match(rest) is { Success: true } r && Number(r.Groups[1].Value) is { } n)
        {
            var unit = r.Groups[2].Value.ToLowerInvariant();
            if (unit.StartsWith("mi") || unit.StartsWith("मि")) exact = now.AddMinutes(n);
            else if (unit.StartsWith("ho") || unit.StartsWith("gh") || unit.StartsWith("घ")) exact = now.AddHours(n);
            else day = today.AddDays(unit.StartsWith('w') || unit.StartsWith("haf") || unit.StartsWith("ह") ? 7 * n : n);
            Cut(r);
        }
        else if (Word(rest, "day after tomorrow|parso|परसों") is { Success: true } p) { day = today.AddDays(2); Cut(p); }
        else if (Word(rest, "tomorrow|tmrw|kal|कल") is { Success: true } k) { day = today.AddDays(1); Cut(k); }
        else if (Word(rest, "today|tonight|aaj|आज") is { Success: true } a) { day = today; Cut(a); }
        else foreach (var (words, dow) in Week)
            if (Word(rest, $@"(next\s+)?({string.Join('|', words)})") is { Success: true } w)
            {
                var add = ((int)dow - (int)now.LocalDateTime.DayOfWeek + 7) % 7;
                day = today.AddDays(add == 0 ? 7 : add); Cut(w); break;
            }
        if (exact == null && day == null && time == null) return (null, text.Trim(), false);
        // Remove the little words that only existed to attach the date.
        const string Glue = "by|on|at|before|for|due|till|until|tak|ko|ke liye|तक|को";
        rest = Regex.Replace(rest, @"\s{2,}", " ").Trim(' ', ',', '.');
        for (string was = ""; was != rest;) { was = rest; rest = Regex.Replace(rest, $@"(^|\s)({Glue})$|^(तक|को|tak)\s", " ", RegexOptions.IgnoreCase).Trim(' ', ',', '.'); }
        if (exact != null) return (exact, rest, true);
        var dt = (day ?? today) + (time ?? dayEnd ?? new TimeOnly(21, 0)).ToTimeSpan();
        if (day == null && dt < now.LocalDateTime) dt = dt.AddDays(1);
        return (new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt)), rest, time != null);
    }
}

/// <summary>
/// The fast path: understands everyday commands in well under a millisecond with no model and no network. Anything it
/// isn't sure about returns null and goes to the deep path; it never guesses.
/// </summary>
public static class Router
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;
    const string N = @"\d+|five|ten|fifteen|twenty|thirty|das|paanch|bees|दस|पांच|पाँच";
    static readonly (string Name, Regex Rx)[] Rules = Daily.First.Concat(new (string, string)[]
    {
        ("settings.open", @"^(open |show |go to )?(your |apni |jarvis('s)? |itachi('s)? |the |ki |ka |ke |'s )?(settings|preferences|options|control cent(er|re))( kholo| khol do| dikhao)?[.!]*$|^(jarvis|itachi|apni)(?: ?'?s| ki| ka)? settings( kholo| khol do| dikhao)?[.!]*$|^(अपनी |तुम्हारी |जार्विस की )?(सेटिंग्स?|सेटिंग) (खोलो|खोल दो|दिखाओ)[.!]*$"),
        ("stop", @"^(stop[.,]? stop.{0,12}|stop talking|stop|stop it|stop everything|abort|freeze|ruko|ruk jao|ruk ja|bas|bas karo|रुको|रुक जाओ|बस|बस करो)[.!]*$"),
        ("resume", @"^(resume|you can continue|start working again|phir se shuru karo)[.!]*$"),
        ("undo", @"^(undo|undo that|put it back|wapas karo|वापस करो)[.!]*$"),
        ("approve", @"^(?:(?:yes|ok|okay|arre|are|bhai|haan?|ji|maine kaha(?: na)?|mene kaha|अरे|हाँ|हां|जी|ओके|भाई|मैंने कहा(?: ना)?|मैंने बोला)[, ]+)*(?:(?:approved?|go ahead|do it|allowed|allow it|permission granted|you have (?:my )?permission|kar (?:do|de|na)|karo|कर (?:दो|दे|ना)|करो)(?: na| ना| bhai| भाई| please)*|(?:(?:meri|mera|mere|taraf se|meri taraf se|मेरी|मेरी तरफ से)[, ]+)*(?:anumati|permission|parmishan|sahmati|ijaa?zat|approval|अनुमति|परमिशन|पर्मिशन|सहमति|इजाज़त|इजाजत|मंज़ूरी|मंजूरी) (?:hai|he|di|de di|dee|है|हैं|दी|दे दी|दिया|दे रहा हूँ)(?:[,.। ]+.{2,24})?)[.!।]*$"),
        ("decline", @"^(no[, ]*)?(decline|don'?t|don'?t do it|cancel that|mat karo|nahi|रहने दो|मत करो|नहीं)[.!]*$"),
        ("quiet.off", @"\b(you can (talk|speak)( again)?|unmute|(quiet|silent|do not disturb|dnd|privacy|recording|meeting|gaming) mode off|turn off (quiet|dnd|do not disturb|privacy|recording|meeting|gaming)|ab bol sakte ho)\b|(अब बोल सकते हो)"),
        ("quiet.on", @"^(please )?(go to |turn on |enable |start )?(?<mode>quiet|silent|do not disturb|dnd|privacy|recording|meeting|gaming)( mode)?( on| karo| please)?(?: for (?<for>.+))?[.!]*$|^(be quiet|shut up|chup|chup raho|chup ho jao|चुप|चुप रहो)(?: for (?<for>.+))?[.!]*$|^i'?m (?<mode>recording)( now)?[.!]*$"),
        ("break", $@"^(?<n>{N}) ?(more )?(minutes?|mins?|minat|मिनट)( more| aur| please| break| और)?[.!]*$|\b(take|taking|need|give me) a (?:(?<n>{N})[ -]minutes? )?break\b|\bbreak le raha\b"),
        ("profile", @"^(switch to |use |turn on |go )?(the )?(?<p>eco|power saving|balanced|performance|full power) (mode|profile)( on| karo)?[.!]*$"),
        ("time", @"^(what('?s| is) (the )?)?(time|date|day)( is it| now| today)?( right now)?\??$|^what time is it.*|^(kitne baje|kya time|time kya|kitna baja)\b.*|^(कितने बजे|टाइम क्या|क्या समय|क्या टाइम|समय क्या|अभी (कितने|क्या) )"),
        ("agenda", @"\bwhat should i (do|work on)\b( today| now| first)?|\b(my |the )?(plan|agenda|priorities|schedule) (for )?today\b|\btoday'?s (plan|agenda|priorities|work)\b|^(brief me|briefing|what'?s (on )?(my plate|today))|\b(aaj|abhi) (mujhe )?kya (karna|kaam)\b|\baaj ka (plan|kaam|schedule)\b|आज (मुझे )?क्या (करना|काम)|आज का (प्लान|काम)"),
        ("next.video", @"\b(which|what) video (should|do) i (work on|do|make) ?(next|first)?|\bnext video\b.*\?|^(?!.*(\bkis\b|\btopic\b|\bidea|\babout\b|किस|विषय|आइडिया|टॉपिक)).*(\b(kaunsi|konsi|kaun si|agla|agli) video\b|कौन ?सी वीडियो|(अगला|अगली|नेक्स्ट|next) (वीडियो|video))"),
        ("blocking", @"\bwhat('?s| is)( currently)? (blocking|stopping|holding)( me| us)?|\bkya (atka|ruka|ruk)\b|क्या (अटका|रुका)"),
        ("issues", @"\b(any|what) (problems?|issues?|risks?)\b|\bwhat needs (my )?attention\b|\bkoi (problem|dikkat|issue)\b|कोई (प्रॉब्लम|दिक्कत|समस्या)"),
        ("replies", @"\b(which|what) (sponsors?|brands?) (need|needs|is waiting|are waiting).*|\bwho (do i|should i) (need to )?reply\b|\bkis(ko| brand ko)? reply\b|किस ?को (रिप्लाई|जवाब)"),
        ("capacity", @"\b(can i (accept|take( on)?)|do i have (time|room) for|le sakta hu(n|ng)?|kar paunga)\b.*|(ले सकता|ले पाऊंगा|ले पाऊँगा|कर पाऊंगा|कर पाऊँगा).*"),
        ("delay", @"\bwhat (happens|if)\b.*?\b(i )?(delay|push|move|skip|postpone)\b\s*(?<task>.*)|\b(?<task>.+?) (delay|late|postpone) (kar(u|oon|un)?|ho|kiya)( to| toh)? kya hoga\b"),
        ("remaining", @"\bhow much (work|time) (is )?(left|remains?|remaining)\b|\bkitna (kaam|time) (bacha|baaki|baki)\b|कितना काम (बचा|बाकी)"),
        ("delegate", @"\b(which|what) (tasks? )?can you (handle|do|take)( yourself| for me)\b|\b(which|what) tasks? can you (handle|do|take)\b|\btum kya sambhal sakte ho\b|तुम क्या सँभाल"),
        ("ideas", @"\b(video ideas?|content ideas?|what should i make|ideas? (do|batao|dikhao))\b|(वीडियो आइडिया|आइडिया)"),
        ("video.new", @"^(start |plan |create |add |make )?(a )?new (?<sp>sponsored )?video( project)?[ :,]*(called |named |about |on )?(?<title>.+)$|^(nayi|naya|नया|नयी|नई|new|न्यू) (video|वीडियो)[ :,]*(?<title>.+)$"),
        ("task.add", @"^(add( a)? task|new task|todo|to-?do|remind me( to)?|i (need|have) to|mujhe yaad (dilana|dila dena)|yaad dilana)[ :,]*(?<title>.+)$|^(?<title>.+?) (yaad dila(na| dena| do)|याद दिला(ना| देना| दो))[.!]*$"),
        ("task.done", @"^(i('?ve| have)? )?(finished|completed|done with|just finished) (with )?(?<task>.+)$|^(?<task>.+?) (is )?(done|finished|complete|ho gaya|ho gayi|khatam|हो गया|हो गई|हो गयी|ख़त्म|खत्म)[.!]*$"),
        ("task.start", @"^(i'?m |i am )?(starting|started|working on|beginning) (work on |with |on )?(?<task>.+)$|^(?<task>.+?) (shuru kar (raha|rahi) (hu|hun|hoon)|शुरू (कर रहा हूँ|करता हूँ))[.!]*$"),
        ("deals", @"^(show |list )?(me )?(my )?(sponsorships?|sponsors|sponsor status|deals|collaborations|collabs)( status)?\??$|\bsponsor(s)? ka (status|kya)\b"),
        ("payments", @"^(show |list |any )?(me )?(my )?(pending |unpaid |overdue )?(payments?|invoices?)( status| pending)?\??$|\bwho owes me\b|\bmoney (owed|pending)\b|\b(paise|payment) (kab|kahan|pending|aaya)\b|(पेमेंट|पैसे)"),
        ("workspace", @"\b(prepare|set ?up|open) (my |the )?(editing |recording )?(workspace|work ?space|latest project|current project|project)\b|\b(mera )?(workspace|project) (khol|kholo|ready|taiyar)|(वर्कस्पेस|प्रोजेक्ट) (खोलो|तैयार)"),
        ("workspace.set", @"^(set|save|remember) (my |the )?(?<stage>idea|research|script|recording|editing|thumbnail|seo|general|work)(ing)? workspace[ :,]*(to|as|is|with)?[ :]*(?<apps>.+)$"),
        ("silence", @"\b(remove|cut|trim|delete) (the |all )?(silences?|pauses|dead air)\b|\bsilence (hatao|nikalo|remove karo)\b|(साइलेंस|खामोशी) (हटाओ|निकालो)"),
        ("subtitles", @"\b(transcribe|make (the )?(subtitles|captions|a transcript)|(subtitles|captions) (for|from|of)|add (subtitles|captions))\b|\b(subtitles?|captions?) (banao|bana do|nikalo)\b|(सबटाइटल|कैप्शन) (बनाओ|बना दो)"),
        ("find.recording", @"\bfind (the |my )?(latest |last )?(recording|footage|clip)\b(?<when>.*)|\b(?<when>kal|aaj) (wali|ki) recording\b|(?<when>कल|आज) (वाली|की) रिकॉर्डिंग"),
        ("media.pause", @"^(pause|play|pause (the )?(video|music|song|playback|this)|(video|music|gaana) (roko|pause karo)|(वीडियो|गाना|म्यूजिक|म्यूज़िक|video|music) (को )?(रोको|रोक दो|पॉज़? (करो|कर दो)|pause (करो|कर दो)))[.!]*$"),
        ("show.where", @"^(where('?s| is)|show me( where)?|point (to|at))\s+(the )?(?<label>.+?) (button|setting|option|menu|tab|icon|link|field|box)( is)?\??$|^(?<label>.+?) (button|option|setting|menu|tab|icon) (kahan|kaha|kidhar|कहाँ|कहां) (hai|है)\??$"),
        ("click", @"^(click|press|tap|select)( on)?( the)? (?<label>.+?)( button| link| tab)?( please)?[.!]*$|^(?<label>.+?) (par|pe|per|पर|पे) (click|क्लिक|tap|press)( kar\w*| करो| कर| कीजिए)?( do| de| दो| दे| दीजिए)?[.!।]*$|^(?<label>.+?) (ko )?(dabao|daba do|दबाओ|दबा दो)[.!।]*$"),
        ("type", @"^type[ :]+(?<text>.+)$"),
        ("sync", @"^(sync|refresh|check (my )?(mail|email|inbox|calendar)|(mail|email) check karo|मेल चेक करो)( now)?[.!]*$"),
        ("remember", @"^(remember( that)?|note( that)?|yaad rakho( ki)?|yaad rakhna( ki)?|याद रखो( कि)?|याद रखना( कि)?)[ :,]+(?<fact>.+)$"),
        ("remember", @"^(?<fact>my [\w ]{2,30}'s [\w ]{2,24} (is|are) [^?]+?)[.!]*$"), // a stated attribute, not a complaint like "my PC is slow"
        ("correct", @"^(actually|correction|no,? actually|galat,?)[ :,]+(?<fact>.+)$"),
        ("recall", @"^(what do you (know|remember) about|what did (i|we) (say|decide) about|do you remember|tumhe yaad hai)\s*(?<topic>.*?)\??$"),
        ("status", @"^(status|system status|how are you( doing)?|are you (there|online|working)|kaise ho|कैसे हो|sab theek)\??[.!]*$"),
        ("help", @"^(help|what can you do|commands|(tum )?kya kar sakte ho|(तुम )?क्या कर सकते हो)\??$"),
        ("panels", @"^(please )?(?<all>close|hide|clear|dismiss|remove)( all| every)?( of)?( the| my| your)? ?(everything|all|windows|panels|screen)( please)?[.!]*$|^(?<all>sab|saari|सब|सारी) (windows? |विंडो )?(band|hata|बंद|हटा) ?(karo|kar do|o|do|करो|कर दो|ओ|दो)?[.!]*$"),
        ("panels", @"^(please )?(?<last>close|hide|dismiss)( this| that| the| the last)? (window|panel)[.!]*$|^(?<last>ye|yeh|यह|ये) (window |विंडो )?(band|hata|बंद|हटा) ?(karo|kar do|o|do|करो|कर दो|ओ|दो)?[.!]*$"),
        ("panels", @"^(please )?(?<shut>close|hide|dismiss)( the| my)? (?<kind>system|today|knowledge|research|task|answer|prototype controls?|controls)( status| awareness)?( window| panel)?[.!]*$"),
        ("panels", @"^(please )?(?<open>show|open)( me)?( the| my)? (?<kind>system|prototype controls?|controls)( status| awareness)?( window| panel)?[.!]*$"),
        ("hide", @"^(hide|dismiss|go away|close( it| this)?|chhupo|hat jao|हट जाओ|that'?s all|thanks?( you)?|shukriya|dhanyavaad|धन्यवाद|शुक्रिया)[.!]*$"),
    }).Concat(Daily.Last).Concat(new (string, string)[]
    {
        ("url.open", @"^(?:(?:can|could|will) you |please )?(open|go to|launch|visit)\s+(up )?(?<site>(https?://)?[\w-]+(\.[\w-]+)+(/\S*)?)[.!]*$|^(?<site>[\w-]+(\.[\w-]+)+) (kholo|khol do|open karo|खोलो)[.!]*$"),
        ("search", @"^(search|google|look up)( (on |in )?(?<where>youtube|google))?( for)?\s+(?<q>.+?)$|^(?<where>youtube|google) (par|pe|पर) (?<q>.+?) (search karo|dhundo|ढूंढो|सर्च करो)$|^(?<q>.+?) (search karo|dhundo|ढूंढो|सर्च करो)$"),
        ("app.open", @"^(?:(?:can|could|will) you |please )?(open|launch|start|run|go to)( up)?( the| my)? (?<app>[\w+.#&' -]{2,40}?)( app| application| website| site| please)?[.!]*$|^(?<app>[\wऀ-ॿ+.#&' -]{2,40}?) (khol|kholo|khol do|chalu karo|open karo|open kar do|खोलो|खोल दो|चालू करो|ओपन करो|ओपन कर दो|open करो|open कर दो)[.!]*$"),
        ("knowledge", @"^(tell me about|who (is|was|are)|what (is|are|was)( an?| the)?|explain|define)\s+(?<topic>.+?)[?.!]*$|^(?<topic>.+?) (kaun (hai|the|tha|thi)|kya (hai|hota hai|hoti hai)|ke baare mein batao|ke bare me batao|कौन (है|थे|था|थी)|क्या (है|होता है|होती है)|के बारे में बताओ)[?.!।]*$"),
    }).Select(r => (r.Item1, new Regex(r.Item2.Normalize(), O))).ToArray();

    static readonly Regex Wake = new(@"^\s*(hey|ok|okay|hi|arre|sun|suno|अरे|सुनो)?[ ,]*(?:(jarvis|जार्विस|जारविस|itachi|itaachi|इताची|इटाची)(?!\w)[ ,.!:।]*)+", O);
    static readonly Regex Chain = new(@"(?<!\w)(and then|then|after that|aur phir|uske baad|और फिर|उसके बाद)(?!\w)", O);
    static readonly Regex Join = new(@"(?<!\w)(and|aur|और)(?!\w)", O);
    static readonly HashSet<string> HinglishWords = ["hai", "karo", "kar", "kya", "mujhe", "mera", "meri", "kholo", "khol", "ka", "ki", "ke", "ko", "aaj", "kal", "batao", "nahi", "haan", "aur", "mein", "yaad", "kaun", "kahan", "kitna", "raha", "gaya", "gayi", "abhi", "tum", "bhai", "dikhao", "wala", "wali", "chahiye", "dena", "lagao", "band", "ruko", "ruk", "jao", "bas", "chup", "raho"];

    /// <summary>en, hi (Devanagari) or hinglish. Replies follow the language that was spoken, not a setting.</summary>
    public static string Language(string text)
    {
        if (text.Any(c => c is >= 'ऀ' and <= 'ॿ')) return "hi";
        var words = text.ToLowerInvariant().Split([' ', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        return words.Count(HinglishWords.Contains) >= (words.Length <= 4 ? 1 : 2) ? "hinglish" : "en";
    }

    public static string Strip(string text) => Wake.Replace(text.Normalize(), "").Trim();
    /// <summary>The separate commands in one request, when every part is clearly a command; otherwise null.</summary>
    public static string[]? Several(string text) => Daily.Split(text);

    public static Intent? Read(string text) => One(Strip(text)) is { Name: not ("knowledge" or "app.open" or "search" or "pick" or "file.open" or "youtube") } i ? i : Visual(Strip(text)) is { } t ? new("explain", Language(text), new() { ["topic"] = t }) : One(Strip(text));

    static readonly Regex Looks = new(@"(?<![\w\p{M}])(?:(?:in|with) )?(?:a |an )?(?:visual(?:ly|s|ise|ize)?|विज़?ुअल\S*|विज़?ुली|विजुअली)(?:[ -]?(?:style|way|form|format|mode|manner|view|स्टाइल|तरीके|तरीक़े|फॉर्म|फॉर्मेट|मोड|व्यू))?(?: (?:mein|me|main|se|में|मे|से))?(?![\w\p{M}])".Normalize(), O);
    static readonly Regex Front = new(@"^(?:(?:can|could|will) you |please |mujhe |मुझे |प्लीज़? )*(?:(?:give|show|tell|teach|explain|open|make|get)(?: me| us)? )?(?:(?:the|some|all|full|more|complete) )*(?:(?:information|info|details?|facts|knowledge|everything) )?(?:(?:about|on|of|regarding|for) )?(?:the |an? )?".Normalize(), O);
    static readonly Regex Tail = new(@"(?:[ ,]+(?:ke|ki|ka|के|की|का|को|ko|baare|bare|baarey|बारे|mein|me|में|मे|information|info|jaankari|jankari|jaankaari|जानकारी|इन्फॉर्मेशन|इंफॉर्मेशन|इनफार्मेशन|इन्फॉरमेशन|इनफॉरमेशन|details?|डिटेल्?स?|batao|bata|bataiye|samjhao|samjha|dikhao|dikha|do|de|dena|dedo|please|बताओ|बता|बताइए|समझाओ|समझा|दिखाओ|दिखा|दो|दे|देना|कर|करो|प्लीज़?|about it))+$".Normalize(), O);
    /// <summary>The topic of "give me information about X in visual style", in any order and either script; null when it isn't such a wish.</summary>
    public static string? Visual(string text)
    {
        text = Regex.Replace(text.Normalize(), @"[.?!।,]+", " "); if (!Looks.IsMatch(text)) return null; if (Regex.IsMatch(text, @"(visuals?|विज़?ुअल\S*) (effects?|studio|novels?|code|design\w*|arts?|bugs?|basic|इफ़?ेक्ट\S*)".Normalize(), O)) return null; var t = Regex.Replace(Looks.Replace(text, " "), @"\s+", " ").Trim(); t = Front.Replace(t, ""); t = Tail.Replace(" " + t, "").Trim(); t = Front.Replace(t, "").Trim();
        return t.Length is >= 2 and <= 60 && t.Split(' ').Length <= 7 && !Regex.IsMatch(t, @"^(it|this|that|effects?|studio( code)?|style|ye|yeh|isko|इसको|ये|यह)$", O) ? t : null;
    }

    internal static Intent? One(string t)
    {
        var lang = Language(t);
        // A request with two steps is a plan, not a command. Let the planner or the deep path take it apart.
        if (t.Length is 0 or > 220 || Chain.IsMatch(t)) return null;
        // "No, I meant yesterday's recording" corrects the last request; what follows the first word is the new one.
        if (Daily.Fix.Match(t) is { Success: true } f && Match(t[f.Length..], lang) is { } better && Daily.Fixable.Contains(better.Name)) { better.Slots["fix"] = "1"; return better; }
        return Match(t, lang);
    }

    static Intent? Match(string t, string lang)
    {
        if (Sharingan.Asked(t) is { } eye) return new("sharingan", lang, new() { ["on"] = eye ? "1" : "0" });
        if (Sums.Read(t) is { } sum) return new("sum", lang, new() { ["shown"] = sum.Shown, ["value"] = sum.Value.ToString("R", CultureInfo.InvariantCulture) });
        foreach (var (name, rx) in Rules)
        {
            var m = rx.Match(t);
            if (!m.Success) continue;
            var slots = new Dictionary<string, string>();
            // "next" and "back" may match nothing: then they only say which shape the sentence had.
            foreach (var g in rx.GetGroupNames()) if (!char.IsDigit(g[0]) && m.Groups[g].Success) { var v = m.Groups[g].Value.Trim(); if (v.Length > 0 || g is "next" or "back") slots[g] = v.Length > 0 ? v : "1"; }
            if (name is "app.open" or "click" or "window" && slots.Values.Any(Join.IsMatch)) return null;
            if (name is "workspace" && Join.IsMatch(t)) return null; // two wishes; one of them must not be dropped
            return new(name, lang, slots);
        }
        return null;
    }
}
