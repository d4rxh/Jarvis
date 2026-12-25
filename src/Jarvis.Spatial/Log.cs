using System.Collections.Concurrent;

namespace Jarvis.Shell;

/// <summary>
/// The log is written by a thread of its own. The drive it lives on can stall for half a minute, and on 18 December 2026 that froze
/// the whole interface, because the drawing thread was waiting for one line to be saved. Nobody waits for this file now.
/// </summary>
public static class Log
{
    static readonly string At = Path.Combine(AppContext.BaseDirectory, "spatial.log"); static readonly BlockingCollection<string> Lines = new(4000);
    static readonly Thread Writer = new(Write) { IsBackground = true, Name = "log" };
    static Log() => Writer.Start();
    static void Write()
    {
        try { if (File.Exists(At) && new FileInfo(At).Length > 1_000_000) File.Delete(At); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var l in Lines.GetConsumingEnumerable()) { var all = l; while (Lines.TryTake(out var more)) all += more; try { File.AppendAllText(At, all); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
    /// <summary>Never waits. If the drive has been gone so long that the queue is full, the line is dropped.</summary>
    public static void Info(string m) { try { Lines.TryAdd($"{DateTime.Now:HH:mm:ss.fff} {m}\n"); } catch (InvalidOperationException) { } }
    public static void Error(string w, Exception e) => Info($"ERROR {w}: {e}");
    /// <summary>On the way out: gives the last lines a moment to reach the drive.</summary>
    public static void Finish() { Lines.CompleteAdding(); Writer.Join(800); }
}
