using Core;
using Infrastructure;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using ModelContextProtocol;

namespace Mcp;

/// <summary>
/// Keeps one solution open between tool calls and re-reads it from disk whenever files changed,
/// so every tool answers about the current code.
/// </summary>
public sealed class SolutionSession : IDisposable
{
    readonly SemaphoreSlim _lock = new(1, 1);
    MSBuildWorkspace? _ws;
    Solution? _sln;
    List<string> _diags = [];
    Dictionary<string, (DateTime, long)> _stamps = [];

    public Facts? Facts { get; private set; }
    /// <summary>Facts before the most recent change; used to recognise renamed types.</summary>
    public Facts? Previous { get; private set; }

    public async Task<Facts> OpenAsync(string path, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            Previous = null;
            await ReopenAsync(Path.GetFullPath(path), ct);
            return Facts!;
        }
        finally { _lock.Release(); }
    }

    /// <summary>Returns facts for the code as it is on disk now: cached if nothing changed, patched for edits, reloaded for structural changes.</summary>
    public async Task<Facts> CurrentAsync(CancellationToken ct)
    {
        if (_sln is null) throw new McpException("No solution loaded. Call load_solution first.");
        await _lock.WaitAsync(ct);
        try
        {
            var now = Stamp(_sln);
            var changed = now.Keys.Union(_stamps.Keys).Where(k => now.GetValueOrDefault(k) != _stamps.GetValueOrDefault(k)).ToList();
            if (changed.Count == 0) return Facts!;
            Previous = Facts;
            // added/removed files and project or build files change what MSBuild compiles: reopen
            if (changed.Any(p => !p.EndsWith(".cs") || !now.ContainsKey(p) || !_stamps.ContainsKey(p)))
                await ReopenAsync(_sln.FilePath!, ct);
            else
            {
                foreach (var file in changed)
                foreach (var id in _sln.GetDocumentIdsWithFilePath(file))
                    _sln = _sln.WithDocumentText(id, SourceText.From(await File.ReadAllTextAsync(file, ct)));
                Facts = await FactExtractor.FromSolutionAsync(_sln, _diags, ct);
                _stamps = now;
            }
            return Facts!;
        }
        finally { _lock.Release(); }
    }

    public Model? LoadModel(Facts f) => ModelStore.LoadModel(f.Root);

    public Model RequireModel(Facts f) =>
        LoadModel(f) ?? throw new McpException("No architecture model yet; call init_metadata first.");

    /// <summary>The gate: current facts and model, or an error telling the agent to repair the model first.</summary>
    public async Task<(Facts, Model)> InSyncAsync(CancellationToken ct)
    {
        var f = await CurrentAsync(ct);
        var m = RequireModel(f);
        var result = Validate.Run(f, m, Previous);
        if (!result.InSync) throw new McpException(result.Instructions);
        return (f, m);
    }

    async Task ReopenAsync(string path, CancellationToken ct)
    {
        _ws?.Dispose();
        _diags = [];
        _ws = MSBuildWorkspace.Create();
        var diags = _diags;
        _ws.RegisterWorkspaceFailedHandler(e => diags.Add($"{e.Diagnostic.Kind}: {e.Diagnostic.Message}"));
        _sln = await _ws.OpenSolutionAsync(path, cancellationToken: ct);
        Facts = await FactExtractor.FromSolutionAsync(_sln, _diags, ct);
        _stamps = Stamp(_sln);
    }

    /// <summary>mtime and size of the solution, build files, project files and sources (bin/obj excluded).</summary>
    static Dictionary<string, (DateTime, long)> Stamp(Solution sln)
    {
        var root = Path.GetDirectoryName(sln.FilePath!)!;
        var files = new List<string> { sln.FilePath! };
        files.AddRange(Directory.EnumerateFiles(root, "Directory.*.props").Concat(Directory.EnumerateFiles(root, "Directory.*.targets")));
        foreach (var dir in sln.Projects.Select(p => Path.GetDirectoryName(p.FilePath)).OfType<string>().Distinct())
            files.AddRange(Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs") || f.EndsWith(".csproj"))
                .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")));
        var result = new Dictionary<string, (DateTime, long)>();
        foreach (var f in files.Distinct())
        {
            var info = new FileInfo(f);
            if (info.Exists) result[f] = (info.LastWriteTimeUtc, info.Length);
        }
        return result;
    }

    public void Dispose() { _ws?.Dispose(); _lock.Dispose(); }
}