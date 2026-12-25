using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jarvis.Core;

public interface IClock { DateTimeOffset Now { get; } }
public sealed class SystemClock : IClock { public DateTimeOffset Now => DateTimeOffset.Now; }
public sealed class FakeClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset Now { get; set; } = start;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Who is speaking. Only <see cref="Owner"/> can approve, grant or change settings.</summary>
public enum Origin { Owner, System, Model, External }

/// <summary>How sure JARVIS is that something is true. Never collapse these into a plain yes/no.</summary>
public enum Certainty { Observed, Assumed, Proposed, Confirmed }

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
    public static string Write<T>(T v) => JsonSerializer.Serialize(v, Options);
    public static T Read<T>(string s) => JsonSerializer.Deserialize<T>(s, Options)!;
    public static JsonElement Element<T>(T v) => JsonSerializer.SerializeToElement(v, Options);
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) ? p.ValueKind == JsonValueKind.String ? p.GetString() : p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : p.GetRawText() : null;
    public static double? Num(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) ? p.ValueKind == JsonValueKind.Number ? p.GetDouble() : p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null : null;
    public static bool? Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) ? p.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
}

public static class Ids
{
    /// <summary>Sortable, unique, short enough to read aloud in a log.</summary>
    public static string New(string prefix) => $"{prefix}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}{RandomNumberGenerator.GetHexString(6, true)}";
    public static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}

public static class Paths
{
    /// <summary>All mutable state lives under one folder so it can be inspected, backed up or deleted in one move.</summary>
    public static string Data { get; set; } = Environment.GetEnvironmentVariable("JARVIS_DATA") ?? FindRoot("data");
    public static string Models { get; set; } = Environment.GetEnvironmentVariable("JARVIS_MODELS") ?? FindRoot("models");
    public static string In(params string[] parts)
    {
        var p = Path.Combine([Data, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        return p;
    }

    static string FindRoot(string leaf)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "jarvis.root"))) return Path.Combine(d.FullName, leaf);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jarvis", leaf);
    }
}
