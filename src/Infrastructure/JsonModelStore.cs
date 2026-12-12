using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Application;
using Core;

namespace Infrastructure;

/// <summary>The solution-wide part of the model as JSON under <c>.architecture/</c>: the optional architecture.json and decisions/.</summary>
public sealed class JsonModelStore : IModelStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        // the MCP SDK makes these options read-only, which throws without an explicit resolver
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    public string ConfigPath(string root) => Path.Combine(root, Metadata.Dir, "architecture.json");
    static string DecisionsDir(string root) => Path.Combine(root, Metadata.Dir, "decisions");

    static void Write(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, value.GetType(), Json) + "\n");
    }

    static T? Read<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;

    public ArchitectureConfig LoadConfig(string root) =>
        Read<ArchitectureConfig>(ConfigPath(root)) is { } c ? c with { DisabledRules = c.DisabledRules ?? [] } : ArchitectureConfig.None;

    public Adr[] LoadDecisions(string root) =>
        !Directory.Exists(DecisionsDir(root)) ? [] :
            [.. Directory.EnumerateFiles(DecisionsDir(root), "*.json").Order().Select(f => Read<Adr>(f)!)];

    public void SaveConfig(string root, ArchitectureConfig cfg) => Write(ConfigPath(root), cfg with { DisabledRules = cfg.DisabledRules ?? [] });

    public Adr SaveDecision(string root, string title, string status, string context, string decision, string consequences, string[] alternatives)
    {
        var next = LoadDecisions(root).Select(a => a.Id).DefaultIfEmpty(0).Max() + 1;
        var adr = new Adr(next, DateTime.UtcNow.ToString("yyyy-MM-dd"), title, status, context, decision, consequences, alternatives);
        var slug = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        Write(Path.Combine(DecisionsDir(root), $"{next:D4}-{(slug.Length > 50 ? slug[..50] : slug)}.json"), adr);
        return adr;
    }
}