using System.Runtime.CompilerServices;
using Core;
using Infrastructure;
using Mcp;
using Microsoft.Build.Locator;

namespace Tests;

/// <summary>Loads fixture solutions once per run and copies them for tests that write the model.</summary>
public static class Fixture
{
    [ModuleInitializer]
    internal static void RegisterMsBuild() => MSBuildLocator.RegisterDefaults();

    static readonly Dictionary<string, Lazy<Task<Facts>>> Cache = [];

    public static string Root(string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Fixtures", name));
    public static string Sln(string name) => Path.Combine(Root(name), name + ".slnx");

    public static Task<Facts> FactsOf(string name)
    {
        Lazy<Task<Facts>> lazy;
        lock (Cache) lazy = Cache.TryGetValue(name, out var l) ? l : Cache[name] = new(() => FactExtractor.LoadAsync(Sln(name)));
        return lazy.Value;
    }

    public static async Task<(Facts Facts, Model Model)> Load(string name)
    {
        var f = await FactsOf(name);
        return (f, Metadata.Materialize(f, new JsonModelStore().LoadConfig(f.Root)!));
    }

    public static ArchTools Tools() => new(Composition.UseCases(new SolutionSession()));

    /// <summary>All source and model files under a copied fixture, to assert that a call wrote nothing.</summary>
    public static string Snapshot(string root) => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")).Order().Select(f => f + "\n" + File.ReadAllText(f)));

    static readonly string Repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));

    /// <summary>Copies a fixture (without bin/obj) into a fresh temp dir and returns the solution path.</summary>
    public static string Copy(string name, bool withMetadata = true)
    {
        var target = Directory.CreateTempSubdirectory("arch-" + name).FullName;
        foreach (var file in Directory.EnumerateFiles(Root(name), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Root(name), file);
            var parts = rel.Split(Path.DirectorySeparatorChar);
            if (parts.Any(p => p is "bin" or "obj") || (!withMetadata && parts[0] == Metadata.Dir)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, rel))!);
            if (file.EndsWith(".csproj"))   // the copy lives in a temp dir: point the attributes reference back at the repo
                File.WriteAllText(Path.Combine(target, rel), File.ReadAllText(file).Replace("../../../../Architecture.Attributes/", Repo + "/Architecture.Attributes/"));
            else File.Copy(file, Path.Combine(target, rel));
        }
        return Path.Combine(target, name + ".slnx");
    }
}