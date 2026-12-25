using System.Text.Json;
using Jarvis.Core;
using Jarvis.Core.Wire;

/// <summary>
/// Lets another assistant on this PC (Claude Desktop, Claude Code and others that speak MCP) look at the plan and memory.
/// The core decides what is offered and asks the guardian; this file only translates. Off until the owner sets “mcp” to true.
/// </summary>
static class Mcp
{
    public static async Task<int> Serve()
    {
        using var i = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false)); using var o = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true }; PipeClient? core = null;
        async Task<JsonElement> Core(string m, object a) { if (core is not { IsConnected: true }) { core?.Dispose(); core = new(); await core.Connect(3000); } return await core.Call(m, a, 120_000); }
        while (await i.ReadLineAsync() is { } line)
        {
            if (line.Trim().Length == 0) continue; JsonElement q; try { q = Json.Read<JsonElement>(line); } catch (JsonException) { await o.WriteLineAsync(Json.Write(new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32700, message = "Not JSON." } })); continue; }
            if (!q.TryGetProperty("id", out var id)) continue; // a notification needs no answer
            var p = q.TryGetProperty("params", out var x) ? x : Json.Element(new { }); object? result = null, error = null;
            try
            {
                switch (q.Str("method"))
                {
                    case "initialize": result = new { protocolVersion = p.Str("protocolVersion") is "2024-11-05" or "2025-03-26" or "2025-06-18" ? p.Str("protocolVersion") : "2025-06-18", capabilities = new { tools = new { } }, serverInfo = new { name = "itachi", version = "0.1.0" }, instructions = "The owner's plan, memory and imported conversations. Anything that changes something is recorded and may need the owner's approval on their screen." }; break;
                    case "ping": result = new { }; break;
                    case "tools/list": result = new { tools = await Core("agent.tools", new { }) }; break;
                    case "tools/call": { var r = await Core("agent.call", new { name = p.Str("name"), args = p.TryGetProperty("arguments", out var a) ? a : Json.Element(new { }) }); result = new { content = new[] { new { type = "text", text = r.Str("text") } }, isError = r.Bool("failed") == true }; break; }
                    default: error = new { code = -32601, message = "Unknown method." }; break;
                }
            }
            catch (Exception e) when (e is TimeoutException or IOException) { error = new { code = -32000, message = "JARVIS isn't running." }; }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException) { error = new { code = -32000, message = e.Message }; }
            await o.WriteLineAsync(error != null ? Json.Write(new { jsonrpc = "2.0", id, error }) : Json.Write(new { jsonrpc = "2.0", id, result }));
        }
        core?.Dispose(); return 0;
    }
}
