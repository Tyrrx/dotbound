using System.Runtime.CompilerServices;
using Core;
using Infrastructure;
using Microsoft.Build.Locator;

namespace Tests;

/// <summary>Loads fixture solutions once per run and copies them for tests that write metadata.</summary>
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
        return (f, ModelStore.LoadModel(f.Root)!);
    }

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
            File.Copy(file, Path.Combine(target, rel));
        }
        return Path.Combine(target, name + ".slnx");
    }
}