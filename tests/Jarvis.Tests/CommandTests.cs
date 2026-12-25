using Jarvis.Core.Mind;
using Xunit;

namespace Jarvis.Tests;

/// <summary>Everyday sentences, most of them the owner's own from the V2 directive, and what each must become without a model.</summary>
public class CommandTests
{
    public static TheoryData<string, string> Said => new()
    {
        { "Jarvis, stop.", "stop" }, { "Wait, stop.", "stop" }, { "Cancel everything.", "stop" },
        { "Jarvis, close that window.", "panels" }, { "close chrome", "window" }, { "minimize chrome", "window" }, { "maximise this window", "window" }, { "chrome band karo", "window" }, { "put chrome on the left", "window" }, { "show the desktop", "window" },
        { "Jarvis, turn the volume down.", "volume" }, { "volume up", "volume" }, { "set the volume to 40", "volume" }, { "awaaz kam karo", "volume" }, { "आवाज़ कम करो", "volume" }, { "mute the sound", "volume" },
        { "Jarvis, continue what you were doing.", "continue" }, { "continue", "continue" }, { "carry on", "continue" },
        { "Jarvis, show me today's schedule.", "agenda" }, { "Tell me what work I have to finish today.", "agenda" }, { "aaj kya karna hai", "agenda" },
        { "Pause it for a second.", "media.pause" }, { "pause", "media.pause" }, { "play it", "media.pause" }, { "video roko", "media.pause" }, { "next song", "media.skip" }, { "previous track", "media.skip" }, { "skip 30 seconds", "media.skip" }, { "go back 10 seconds", "media.skip" },
        { "Jarvis, open YouTube and play the latest video from MKBHD.", "youtube" }, { "play Kesariya on youtube", "youtube" }, { "MKBHD ka latest video chalao", "youtube" }, { "play the latest video from Technical Guruji", "youtube" },
        { "open my latest recording", "file.open" }, { "open my downloads folder", "file.open" }, { "open the file budget 2026", "file.open" }, { "find the file budget 2026", "file.find" }, { "No, I meant yesterday's recording.", "file.open" },
        { "prepare my editing workspace", "workspace" }, { "Jarvis, open my previous project.", "workspace" },
        { "remind me in 20 minutes to check the render", "remind" }, { "set a timer for 10 minutes", "remind" }, { "20 minute baad yaad dilana render check karna", "remind" }, { "remind me to call the editor tomorrow at 5 pm", "remind" },
        { "remind me to finish the script", "task.add" },
        { "scroll down", "scroll" }, { "neeche scroll karo", "scroll" }, { "press enter", "keys" }, { "press ctrl s", "keys" }, { "new tab", "keys" }, { "close this tab", "keys" }, { "go back", "keys" }, { "press the export button", "click" },
        { "what's the weather in Pune", "weather" }, { "aaj mausam kaisa hai", "weather" }, { "what is 18 percent of 45000", "sum" }, { "what is 12 * 34", "sum" },
        { "lock the computer", "power" }, { "shut down the pc", "power" }, { "take a screenshot", "screenshot" },
        { "open chrome", "app.open" }, { "who was Mahatma Gandhi", "knowledge" }, { "what is a transformer", "knowledge" },
    };

    [Theory, MemberData(nameof(Said))]
    public void A_sentence_becomes_its_command(string said, string want) => Assert.Equal(want, Router.Read(said)?.Name ?? "(needs the model)");

    /// <summary>Written after the patterns and not used to shape the first version. "(model)" means it must be left to the thinking model.</summary>
    [Theory]
    [InlineData("could you explain why my video got less views", "(model)")] [InlineData("play", "media.pause")] [InlineData("it is far too loud in here for a call", "volume")] [InlineData("it's too quiet", "volume")] [InlineData("is it too loud to record vocals at night", "(model)")] [InlineData("मेरे चैनल के लिए अगला वीडियो किस विषय पर होना चाहिए, एक लाइन में बताओ", "(model)")] [InlineData("agla video kis topic par banau", "(model)")] [InlineData("अगला वीडियो कौन सा है", "next.video")] [InlineData("what is love", "knowledge")] [InlineData("open the pod bay doors and make me a sandwich", "(model)")]
    [InlineData("remind me to record a 10 minute video", "task.add")] [InlineData("remind me to buy milk and eggs", "task.add")] [InlineData("2026-12-18", "(model)")] [InlineData("12/25", "(model)")] [InlineData("3 + 4 * 2", "sum")] [InlineData("45,000 ka 18 percent", "sum")] [InlineData("what is a 4 x 4 engine", "knowledge")]
    [InlineData("actually, my editor's name is Meera", "correct")] [InlineData("no", "(model)")] [InlineData("no, the second one", "refer")] [InlineData("Actually, open the other video.", "refer")] [InlineData("doosra wala kholo", "refer")]
    [InlineData("sab band karo", "panels")] [InlineData("close everything", "panels")] [InlineData("close the system window", "panels")] [InlineData("close premiere pro", "window")] [InlineData("switch to eco mode", "profile")] [InlineData("switch to chrome", "window")]
    [InlineData("crop the video to the first minute", "(model)")] [InlineData("stop the render when it reaches 50 percent", "(model)")] [InlineData("my video should not go up on Friday", "(model)")] [InlineData("the sound in my last video was bad", "(model)")]
    [InlineData("how do I increase the volume of my microphone in OBS", "(model)")] [InlineData("should I lock the edit today", "(model)")] [InlineData("write a script about shutting down the pc", "(model)")] [InlineData("delete my old recordings", "(model)")]
    [InlineData("volume thoda kam karo", "volume")] [InlineData("वॉल्यूम बढ़ाओ", "volume")] [InlineData("गाना चलाओ", "media.pause")] [InlineData("क्रोम बंद करो", "window")] [InlineData("तुम क्या कर सकते हो", "help")] [InlineData("unmute", "quiet.off")] [InlineData("recording mode", "quiet.on")]
    [InlineData("cancel the timer", "remind.list")] [InlineData("wake me up at 6 am", "remind")] [InlineData("half an hour timer", "remind")] [InlineData("10 minute ka break", "(model)")] [InlineData("give me a 10 minute break", "break")]
    [InlineData("find my script file", "file.find")] [InlineData("budget wali file dhundo", "file.find")] [InlineData("find the latest recording", "find.recording")] [InlineData("who is the president of India", "knowledge")] [InlineData("cancel the shutdown", "power")]
    public void Other_ways_of_saying_things(string said, string want) => Assert.Equal(want, Router.Read(said)?.Name ?? "(model)");

    [Theory]
    [InlineData("Pause it for a second. Tell me what work I have to finish today.", "Pause it for a second|Tell me what work I have to finish today")]
    [InlineData("Jarvis, prepare my editing workspace and open my latest recording.", "prepare my editing workspace|open my latest recording")]
    [InlineData("open chrome, open notepad and turn the volume down", "open chrome|open notepad|turn the volume down")]
    [InlineData("open obs then remind me to buy milk and eggs", "open obs|remind me to buy milk and eggs")]
    [InlineData("chrome kholo aur volume kam karo", "chrome kholo|volume kam karo")]
    [InlineData("remind me to buy milk and eggs", null)] [InlineData("open chrome and write me a poem", null)] [InlineData("search for salt and pepper", null)] [InlineData("open YouTube and play the latest video from MKBHD", null)] [InlineData("what is a cat and what is a dog", null)] [InlineData("open chrome", null)]
    public void Two_wishes_are_taken_apart_only_when_every_part_is_understood(string said, string? want) => Assert.Equal(want, Router.Several(said) is { } p ? string.Join("|", p) : null);

    [Theory]
    [InlineData("give me information about RTX 5060 in visual style", "RTX 5060")] [InlineData("explain black holes visually", "black holes")] [InlineData("show me the Taj Mahal in a visual way", "Taj Mahal")] [InlineData("RTX 5060 ke baare mein visual style mein batao", "RTX 5060")]
    [InlineData("RTX 5060 की जानकारी विजुअल स्टाइल में दे", "RTX 5060")] [InlineData("मुझे ताज महल के बारे में विज़ुअल स्टाइल में बताओ", "ताज महल")] [InlineData("Jarvis, tell me about Virat Kohli in visual style", "Virat Kohli")]
    [InlineData("add visual effects to my task list", null)] [InlineData("open visual studio code", null)] [InlineData("who was Mahatma Gandhi", null)] [InlineData("remind me to improve the visuals tomorrow", null)]
    public void Asking_for_something_visual_opens_the_explainer(string said, string? topic) { var i = Router.Read(said); if (topic == null) Assert.NotEqual("explain", i?.Name); else { Assert.Equal("explain", i?.Name); Assert.Equal(topic.Normalize(), i!["topic"]); } }

    [Fact]
    public void The_details_are_heard_too()
    {
        static string? S(string t, string n) => Router.Read(t)?[n];
        Assert.Equal("MKBHD", S("Jarvis, open YouTube and play the latest video from MKBHD.", "channel")); Assert.Equal("my favorite channel", S("Jarvis, open YouTube and play the latest video from my favorite channel.", "channel")); Assert.Equal("Technical Guruji", S("Technical Guruji ka latest video chalao", "channel"));
        Assert.Equal("40", S("set the volume to 40", "set")); Assert.Equal("down", S("turn the volume down", "dir")); Assert.Equal("yesterday", S("No, I meant yesterday's recording.", "when")); Assert.Equal("1", S("No, I meant yesterday's recording.", "fix")); Assert.Equal("chrome", S("put chrome on the left side", "app")); Assert.Equal("left", S("put chrome on the left side", "op"));
        Assert.Equal("budget 2026", S("open the file budget 2026", "name")); Assert.Equal("Pune", S("what's the weather in Pune today", "place")); Assert.Equal("other", S("Actually, open the other video.", "n")); Assert.Equal("10", S("go back 10 seconds", "n")); Assert.NotNull(S("go back 10 seconds", "back")); Assert.NotNull(S("next song", "next")); Assert.Null(S("previous song", "next"));
        Assert.Equal("Pune", S("main Pune mein rehta hoon", "place")); Assert.Equal("ctrl s", S("press ctrl s", "combo"));
    }

    [Theory] [InlineData("18 percent of 45000", 8100)] [InlineData("what is 12 * 34", 408)] [InlineData("2 + 3 * (4 - 1)", 11)] [InlineData("calculate 100 divided by 8", 12.5)] [InlineData("-3 + 5", 2)] [InlineData("2 ^ 10", 1024)] [InlineData("square root of 144", 12)] [InlineData("1,20,000 / 12 =", 10000)]
    public void Sums_are_exact(string said, double want) => Assert.Equal(want, Sums.Read(said)!.Value.Value, 9);

    [Theory] [InlineData("in 20 minutes to check the render", 1200, "to check the render")] [InlineData("1 hour and 30 minutes", 5400, "")] [InlineData("half an hour", 1800, "")] [InlineData("an hour and a half", 5400, "")] [InlineData("20 minute baad", 1200, "")] [InlineData("aadhe ghante baad", 1800, "")] [InlineData("90 seconds", 90, "")]
    public void Lengths_of_time_are_understood(string said, double seconds, string left) { var f = Spans.Find(said)!.Value; Assert.Equal(seconds, f.Span.TotalSeconds); Assert.Equal(left, f.Left); }

    [Theory]
    [InlineData("open settings")] [InlineData("open jarvis settings")] [InlineData("jarvis settings")] [InlineData("jarvis ki settings kholo")] [InlineData("सेटिंग्स खोलो")]
    public void Settings_commands_are_recognized(string said) => Assert.Equal("settings.open", Router.Read(said)?.Name);

    [Theory]
    [InlineData("Jarvis", true)] [InlineData("Hey Jarvis, what is the time", true)] [InlineData("OK Jarvis", true)] [InlineData("Javis", true)] [InlineData("Jarvish", true)] [InlineData("जर्विस", true)] [InlineData("जार्विस", true)] [InlineData("what is the weather today", false)] [InlineData("open chrome please", false)]
    public void Wake_word_verification_accepts_jarvis_variants_and_rejects_noise(string heard, bool want) => Assert.Equal(want, Jarvis.Voice.Conversation.Called(heard));

    [Theory]
    [InlineData("15min timeline pe jao", "15min")] [InlineData("15 min timeline pe jao", "15 min")] [InlineData("go to 15:00", "15:00")] [InlineData("jump to 15 minutes", "15 minutes")] [InlineData("seek to 1:30 in the video", "1:30")]
    public void Media_timeline_seek_to_is_understood(string said, string wantTo)
    {
        var i = Router.Read(said);
        Assert.Equal("media.skip", i?.Name);
        Assert.Equal(wantTo, i!["to"]);
    }

    [Theory]
    [InlineData("sleep jarvis", "rest")] [InlineData("jarvis sleep", "rest")] [InlineData("side ho jao", "rest")] [InlineData("so jao", "rest")]
    [InlineData("female voice lagao", "voice.gender")] [InlineData("switch to female voice", "voice.gender")] [InlineData("male voice use karo", "voice.gender")]
    public void Stay_sleep_and_voice_gender_commands_are_recognized(string said, string want) => Assert.Equal(want, Router.Read(said)?.Name);

    [Theory]
    [InlineData("open youtube", "app.open")] [InlineData("can you open youtube", "app.open")] [InlineData("youtube kholo", "app.open")] [InlineData("youtube open karo", "app.open")] [InlineData("open youtube.com", "url.open")]
    public void Site_open_commands_are_recognized(string said, string want) => Assert.Equal(want, Router.Read(said)?.Name);
}
