using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Core;

namespace Infrastructure;

/// <summary>Reads and writes the model under <c>.architecture/</c>.</summary>
public static class ModelStore
{
    static readonly Regex Name = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        // the MCP SDK makes these options read-only, which throws without an explicit resolver
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    public static string ConfigPath(string root) => Path.Combine(root, Metadata.Dir, "architecture.json");
    static string ContextsDir(string root) => Path.Combine(root, Metadata.Dir, "contexts");
    static string DecisionsDir(string root) => Path.Combine(root, Metadata.Dir, "decisions");
    static string BaselinePath(string root) => Path.Combine(root, Metadata.Dir, "baseline.json");

    static void Write(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, value.GetType(), Json) + "\n");
    }

    static T? Read<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;

    public static ArchitectureConfig? Load(string root) => Read<ArchitectureConfig>(ConfigPath(root));

    public static BoundedContext[] LoadContexts(string root) =>
        !Directory.Exists(ContextsDir(root)) ? [] :
            [.. Directory.EnumerateFiles(ContextsDir(root), "*.json").Order().Select(f => Read<BoundedContext>(f)!)];

    public static Model? LoadModel(string root) => Load(root) is { } c ? new Model(c, LoadContexts(root)) : null;

    public static Adr[] LoadDecisions(string root) =>
        !Directory.Exists(DecisionsDir(root)) ? [] :
            [.. Directory.EnumerateFiles(DecisionsDir(root), "*.json").Order().Select(f => Read<Adr>(f)!)];

    /// <summary>Scaffolds architecture.json; returns null (and writes nothing) if it already exists.</summary>
    public static ArchitectureConfig? Init(string root, string solutionFile, IEnumerable<string> projectNames)
    {
        if (File.Exists(ConfigPath(root))) return null;
        var layers = new Layer[]
        {
            new("Domain", 0, ["*.Domain"]),
            new("Application", 1, ["*.Application"]),
            new("Infrastructure", 2, ["*.Infrastructure"]),
            new("Presentation", 2, ["*.Api", "*.Web", "*.UI", "*.Presentation"]),
            new("Tests", 3, ["*.Tests", "*.Test", "*.Specs"], ["CA006"]),
        };
        string[] forbidden = ["Microsoft.EntityFrameworkCore*", "Microsoft.AspNetCore*"];
        var cfg = new ArchitectureConfig(
            1,
            Path.GetRelativePath(Path.Combine(root, Metadata.Dir), solutionFile).Replace('\\', '/'),
            projectNames.FirstOrDefault(p => layers[3].Projects.Any(g => Metadata.Glob(g, p))),
            layers,
            new() { ["Domain"] = forbidden, ["Application"] = forbidden },
            []);
        Write(ConfigPath(root), cfg);
        return cfg;
    }

    public static void SaveConfig(string root, ArchitectureConfig cfg)
    {
        if (cfg.SchemaVersion != 1) throw new ArgumentException("schemaVersion must be 1.");
        if (cfg.Layers.Length == 0 || cfg.Layers.Select(l => l.Name).Distinct().Count() != cfg.Layers.Length)
            throw new ArgumentException("Layers must be non-empty with unique names.");
        var known = Rules.Catalogue.Select(r => r.Id).ToHashSet();
        var unknown = cfg.DisabledRules.Concat(cfg.Layers.SelectMany(l => l.DisabledRules ?? [])).Where(r => !known.Contains(r)).Distinct().ToArray();
        if (unknown.Length > 0) throw new ArgumentException("Unknown rule ids (see arch://rules): " + string.Join(", ", unknown));
        if (cfg.Layers.FirstOrDefault(l => l.DisabledRules?.Any(Rules.DriftRules.Contains) == true) is { } bad)
            throw new ArgumentException($"Layer {bad.Name} disables a drift rule; repair the model instead.");
        Write(ConfigPath(root), cfg);
    }

    public static void SaveContext(string root, BoundedContext ctx)
    {
        if (!Name.IsMatch(ctx.Name)) throw new ArgumentException($"Invalid context name '{ctx.Name}' (letters, digits, '_' and '-', max 64).");
        Write(Path.Combine(ContextsDir(root), ctx.Name + ".json"), ctx);
    }

    public static Adr SaveDecision(string root, string title, string status, string context, string decision, string consequences, string[] alternatives)
    {
        var next = LoadDecisions(root).Select(a => a.Id).DefaultIfEmpty(0).Max() + 1;
        var adr = new Adr(next, DateTime.UtcNow.ToString("yyyy-MM-dd"), title, status, context, decision, consequences, alternatives);
        var slug = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        Write(Path.Combine(DecisionsDir(root), $"{next:D4}-{(slug.Length > 50 ? slug[..50] : slug)}.json"), adr);
        return adr;
    }

    public static HashSet<string> LoadBaseline(string root) => [.. Read<Baseline>(BaselinePath(root))?.Fingerprints ?? []];

    public static void SaveBaseline(string root, IEnumerable<string> fingerprints) =>
        Write(BaselinePath(root), new Baseline(1, [.. fingerprints.Distinct().Order()]));
}