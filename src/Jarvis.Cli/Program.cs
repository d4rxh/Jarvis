using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Wire;

// jarvis-cli ask "what should I do today"     ask anything
// jarvis-cli status | history | usage         inspect
// jarvis-cli key gemini                       store a key, read without echo and encrypted for this Windows account
// jarvis-cli import <export file>            bring in conversations from ChatGPT, Claude or Gemini
// jarvis-cli mcp                              serve other assistants on this PC (off until “mcp” is turned on)
// jarvis-cli <method> name=value …            any other request the core understands
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0) { Console.WriteLine("jarvis-cli ask \"…\" | status | history | approve id=… | settings | settings.set key=… value=… | key gemini|google.client|google.secret|github | import-key gemini GOOGLE_API_KEY | stop | resume | quit"); return 0; }
if (args[0] == "mcp") return await Mcp.Serve();
using var c = new PipeClient(); try { await c.Connect(4000); } catch (Exception e) when (e is TimeoutException or IOException) { Console.Error.WriteLine("JARVIS isn't running."); return 2; }
try
{
    if (args[0] == "ask") { var r = await c.Call("ask", new { text = string.Join(' ', args.Skip(1)), via = "cli" }, 600_000); Console.WriteLine(r.Str("text")); Console.Error.WriteLine($"[{r.Str("intent")}, {r.Num("ms"):0} ms{(r.Bool("deep") == true ? ", deep" : "")}{(r.Str("approval") is { } a ? ", approval " + a : "")}]"); return 0; }
    if (args[0] == "key" && args.Length > 1) { Console.Error.Write("Paste the value (it won't be shown): "); var s = new StringBuilder(); if (Console.IsInputRedirected) s.Append(Console.In.ReadLine()); else while (Console.ReadKey(true) is { Key: not ConsoleKey.Enter } x) { if (x.Key == ConsoleKey.Backspace) { if (s.Length > 0) s.Length--; } else s.Append(x.KeyChar); } await c.Call("secret.set", new { name = args[1], value = s.ToString() }); Console.WriteLine("\nSaved, encrypted for your Windows account."); return 0; }
    if (args[0] == "import-key" && args.Length > 2) { await c.Call("secret.import", new { name = args[1], variable = args[2] }); Console.WriteLine("Saved, encrypted for your Windows account."); return 0; }
    if (args[0] == "import" && args.Length > 1) { var r = await c.Call("chats.import", new { file = Path.GetFullPath(args[1]) }, 600_000); Console.WriteLine($"{r.Num("added")} added, {r.Num("updated")} updated, {r.Num("skipped")} unchanged or empty."); return 0; }
    var p = args.Skip(1).Select(a => a.Split('=', 2)).Where(a => a.Length == 2).ToDictionary(a => a[0], a => (object)(double.TryParse(a[1], System.Globalization.CultureInfo.InvariantCulture, out var n) && a[0] is "limit" or "hours" or "pause" ? n : a[1]));
    Console.WriteLine(JsonSerializer.Serialize(await c.Call(args[0], p, 1_800_000), new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); return 0;
}
catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or KeyNotFoundException) { Console.Error.WriteLine(e.Message); return 1; }
