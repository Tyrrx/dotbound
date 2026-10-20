namespace Core;

public sealed record Candidate(string Symbol, string Reason, double Confidence);
public sealed record DriftFix(string RuleId, string Symbol, string Problem, string Tool, Candidate[] Candidates, Suggestion? Suggestion);
public sealed record ValidationResult(bool InSync, Violation[] Drift, DriftFix[] Fixes, string Instructions);

/// <summary>Compares the persisted model with the code and proposes how to repair it through the MCP tools.</summary>
public static class Validate
{
    public static ValidationResult Run(Facts f, Model m, Facts? previous, bool forCli = false)
    {
        var drift = Rules.Drift(f, m);
        var fixes = drift.Select(v => Fix(f, m, previous, v)).ToList();
        // a moved/renamed type also shows up as unclassified under its new name; renaming fixes both
        var candidates = fixes.Where(x => x.RuleId == "META001").SelectMany(x => x.Candidates).Select(c => c.Symbol).ToHashSet();
        fixes.RemoveAll(x => x.RuleId == "META002" && candidates.Contains(x.Symbol));
        return new(drift.Count == 0, [.. drift], [.. fixes], Message(fixes, forCli));
    }

    static DriftFix Fix(Facts f, Model m, Facts? previous, Violation v) => v.RuleId switch
    {
        "META001" when v.File?.EndsWith("architecture.json") == true => new(v.RuleId, v.Symbol, v.Message, "set_config", [], null),
        "META001" => Missing(f, m, previous, v),
        "META002" => new(v.RuleId, v.Symbol, v.Message, "set_classification", [],
            Suggest.For(f, m, v.Symbol, includeClassified: false).FirstOrDefault(s => s.Symbol == v.Symbol)),
        _ => new(v.RuleId, v.Symbol, v.Message, "set_config",
        [.. m.Config.Layers.Where(l => v.Symbol.Contains(l.Name, StringComparison.OrdinalIgnoreCase))
            .Select(l => new Candidate(l.Name, "project name contains the layer name", 0.6))], null),
    };

    /// <summary>A type named in the model is gone: find where it moved or what it was renamed to.</summary>
    static DriftFix Missing(Facts f, Model m, Facts? previous, Violation v)
    {
        var referenced = m.Contexts.SelectMany(Metadata.Symbols).ToHashSet();
        var name = v.Symbol[(v.Symbol.LastIndexOf('.') + 1)..];
        var candidates = f.Types.Where(t => t.Name == name && !t.IsNested && !referenced.Contains(t.Fqn))
            .Select(t => new Candidate(t.Fqn, "same name, other namespace (moved)", 0.9)).ToList();
        if (previous?.Types.FirstOrDefault(t => t.Fqn == v.Symbol) is { } old)
        {
            var known = previous.Types.Select(t => t.Fqn).ToHashSet();
            var shape = old.MemberTypes.Union(old.SignatureTypes).ToHashSet();
            foreach (var t in f.Types.Where(t => !known.Contains(t.Fqn) && t.Kind == old.Kind && !referenced.Contains(t.Fqn)))
            {
                var other = t.MemberTypes.Union(t.SignatureTypes).ToHashSet();
                var union = shape.Union(other).Count();
                if (union > 0 && (double)shape.Intersect(other).Count() / union >= 0.8 && candidates.All(c => c.Symbol != t.Fqn))
                    candidates.Add(new(t.Fqn, "new type with the same shape (renamed)", 0.7));
            }
        }
        return new(v.RuleId, v.Symbol, v.Message, candidates.Count > 0 ? "rename_symbols" : "upsert_context", [.. candidates], null);
    }

    public static string Message(IReadOnlyList<DriftFix> fixes, bool forCli, int max = 10)
    {
        if (fixes.Count == 0) return "Model in sync with the code.";
        var lines = new List<string>
        {
            "MODEL OUT OF SYNC: the architecture model no longer matches the code.",
            forCli
                ? "Repair it with the dotnet-architecture MCP tools before doing anything else; do not edit the model files by hand:"
                : "Repair it with this MCP server's tools before doing anything else; do not edit the model files by hand:",
        };
        foreach (var x in fixes.Take(max))
        {
            var hint = x.Candidates.FirstOrDefault() is { } c ? $" (candidate: {c.Symbol}, {c.Reason})"
                : x.Suggestion is { Kind: { } k } ? $" (suggested: {k})" : "";
            lines.Add($"- {x.RuleId} {x.Problem}{hint} -> call {x.Tool}");
        }
        if (fixes.Count > max) lines.Add($"(+{fixes.Count - max} more: call validate_model)");
        lines.Add(forCli ? "Then run validate again." : "Then retry this call.");
        return string.Join("\n", lines);
    }
}