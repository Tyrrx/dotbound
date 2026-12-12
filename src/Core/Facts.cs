namespace Core;

/// <summary>One symbol use, deduped per (project, namespace, target assembly, target namespace, file).</summary>
public sealed record Ref(string FromProject, string FromNs, string ToAssembly, string? ToProject, string ToNs, string File, int Line);

/// <param name="Dir">Project directory relative to the solution directory.</param>
public sealed record ProjectFact(string Name, string[] References, int Types, int AbstractTypes, string Dir = "");

/// <summary>Structural facts about one source type; names are fully qualified without generic arguments.</summary>
public sealed record TypeFact(
    string Fqn, string Name, string Namespace, string Project, string Kind,
    bool IsPublic, bool IsNested, bool IsAbstract, bool IsStatic, bool IsRecord, bool IsReadonlyStruct,
    string[] Bases, int MutableMembers, int BehaviourMethods, bool HasId, bool OverridesEquals,
    string[] MemberTypes, string[] SignatureTypes, string File, int Line);

/// <summary>Type-to-type reference between two solution types (both normalised to their outermost type).</summary>
public sealed record TypeRef(string FromType, string ToType, string File, int Line);

/// <summary>A <c>new</c> expression that instantiates a solution type.</summary>
public sealed record Creation(string FromType, string FromProject, string ToType, string ToProject, string File, int Line);

public sealed record Facts(
    string SolutionPath, ProjectFact[] Projects, Ref[] Refs, TypeFact[] Types, TypeRef[] TypeRefs, Creation[] Creations, string[] Diagnostics,
    Annotations Annotations)
{
    public string Root => Path.GetDirectoryName(SolutionPath)!;

    public IReadOnlyDictionary<string, HashSet<string>> ProjectGraph() =>
        Projects.ToDictionary(p => p.Name, p => p.References.ToHashSet());

    public IReadOnlyDictionary<string, HashSet<string>> NamespaceGraph()
    {
        var g = new Dictionary<string, HashSet<string>>();
        foreach (var r in Refs.Where(r => r.ToProject is not null && r.FromNs != r.ToNs))
        {
            if (!g.TryGetValue(r.FromNs, out var set)) g[r.FromNs] = set = [];
            set.Add(r.ToNs);
            g.TryAdd(r.ToNs, []);
        }
        return g;
    }

    /// <summary>Strongly connected components with more than one node (Tarjan).</summary>
    public static List<List<string>> Cycles(IReadOnlyDictionary<string, HashSet<string>> g)
    {
        var index = new Dictionary<string, int>(); var low = new Dictionary<string, int>();
        var stack = new Stack<string>(); var on = new HashSet<string>(); var result = new List<List<string>>();
        void Visit(string v)
        {
            index[v] = low[v] = index.Count; stack.Push(v); on.Add(v);
            foreach (var w in g.GetValueOrDefault(v) ?? [])
            {
                if (!index.ContainsKey(w)) { Visit(w); low[v] = Math.Min(low[v], low[w]); }
                else if (on.Contains(w)) low[v] = Math.Min(low[v], index[w]);
            }
            if (low[v] != index[v]) return;
            var scc = new List<string>();
            string x;
            do { x = stack.Pop(); on.Remove(x); scc.Add(x); } while (x != v);
            if (scc.Count > 1) result.Add(scc);
        }
        foreach (var v in g.Keys.Order()) if (!index.ContainsKey(v)) Visit(v);
        return result;
    }
}