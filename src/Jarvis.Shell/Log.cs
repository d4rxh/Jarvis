using System.Collections.Concurrent;

namespace Jarvis.Shell;

/// <summary>Written by a thread of its own, because the drive it lives on can stall for half a minute and nothing on screen may wait for that.</summary>
public static class Log
{
    static readonly BlockingCollection<string> Lines = new(4000); static readonly Thread Writer = new(Write) { IsBackground = true, Name = "log" };
    static Log() { AppDomain.CurrentDomain.ProcessExit += (_, _) => Finish(); Writer.Start(); }
    public static string Path { get; set; } = System.IO.Path.Combine(AppContext.BaseDirectory, "shell.log");
    static void Write() { foreach (var l in Lines.GetConsumingEnumerable()) { var all = l; while (Lines.TryTake(out var more)) all += more; try { File.AppendAllText(Path, all); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } } }
    public static void Info(string s) { try { Lines.TryAdd($"{DateTime.Now:HH:mm:ss.fff} {s}{Environment.NewLine}"); } catch (InvalidOperationException) { } }
    public static void Error(string where, Exception e) => Info($"ERROR {where}: {e}");
    static void Finish() { if (Lines.IsAddingCompleted) return; Lines.CompleteAdding(); Writer.Join(800); }
}
