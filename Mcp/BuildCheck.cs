using System.ComponentModel;
using System.Xml.Linq;
using Core;
using Spectre.Console.Cli;

namespace Mcp;

/// <summary>Installs the solution-level build check: a tool-owned targets file, imported from Directory.Solution.targets.</summary>
public static class BuildCheck
{
    /// <summary>The NuGet package ID, shown in install hints.</summary>
    public const string PackageId = "Dotbound";
    /// <summary>The tool command: the name in a tool manifest and on PATH.</summary>
    public const string Command = "dotbound";
    const string TargetsName = "ArchValidate.targets";
    const string DirTargets = "Directory.Solution.targets";
    static readonly string ImportPath = $"$(MSBuildThisFileDirectory){Metadata.Dir}/{TargetsName}";

    public static string Template()
    {
        using var s = typeof(BuildCheck).Assembly.GetManifestResourceStream(TargetsName)!;
        return new StreamReader(s).ReadToEnd();
    }

    /// <param name="Changed">Files created or changed, as full paths.</param>
    /// <param name="Hint">How to install the tool, when it is neither in a tool manifest nor on PATH.</param>
    public sealed record Result(IReadOnlyList<string> Changed, string? Hint);

    /// <summary>Writes the targets file (always, so running again upgrades it) and wires it into the solution build.</summary>
    /// <param name="onPath">Whether the tool is on PATH; defaults to searching PATH.</param>
    public static Result Install(string solution, Func<bool>? onPath = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(solution))!;
        var changed = new List<string>();

        var targets = Path.Combine(dir, Metadata.Dir, TargetsName);
        Directory.CreateDirectory(Path.GetDirectoryName(targets)!);
        File.WriteAllText(targets, Template());
        changed.Add(targets);

        var dirTargets = Path.Combine(dir, DirTargets);
        if (File.Exists(dirTargets) ? AddImport(dirTargets) : Create(dirTargets, ParentHasDirTargets(dir)))
            changed.Add(dirTargets);

        var manifest = Manifest(dir);
        var pinned = manifest is not null && File.ReadAllText(manifest).Contains($"\"{Command}\"");
        var hint = pinned || (onPath ?? OnPath)() ? null
            : (manifest is null ? "dotnet new tool-manifest\n" : "") + $"dotnet tool install {PackageId}";
        return new(changed, hint);
    }

    static string ImportElement => $"""<Import Project="{ImportPath}" Condition="Exists('{ImportPath}')" />""";

    static bool Create(string path, bool chainParent)
    {
        const string parent = "$([MSBuild]::GetPathOfFileAbove('Directory.Solution.targets', '$(MSBuildThisFileDirectory)../'))";
        var lines = new List<string> { "<Project>" };
        // a Directory.Solution.targets here hides the one above it, so keep that one in effect
        if (chainParent) lines.Add($"""  <Import Project="{parent}" Condition="'{parent}' != ''" />""");
        lines.Add("  " + ImportElement);
        lines.Add("</Project>");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return true;
    }

    /// <summary>Inserts the import before the closing &lt;/Project&gt;; false when it is already there.
    /// The XML is only parsed to check it: the text is edited in place, so every byte of the user's file is kept,
    /// and the import inherits the file's xmlns (old-style files use the MSBuild namespace).</summary>
    static bool AddImport(string path)
    {
        var text = File.ReadAllText(path);
        var root = XDocument.Parse(text).Root!;
        if (root.Descendants().Any(e => e.Name.LocalName == "Import" && IsOurs((string?)e.Attribute("Project"))))
            return false;
        var close = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (close < 0)   // <Project /> with no children
        {
            var selfClose = text.IndexOf("/>", text.IndexOf("<Project", StringComparison.Ordinal), StringComparison.Ordinal);
            text = text[..selfClose].TrimEnd() + ">\n  " + ImportElement + "\n</Project>" + text[(selfClose + 2)..];
        }
        else
        {
            var head = text[..close];
            var lineStart = head.LastIndexOf('\n') + 1;   // keep the closing tag's own indentation
            text = string.IsNullOrWhiteSpace(head[lineStart..])
                ? head[..lineStart] + "  " + ImportElement + "\n" + text[lineStart..]
                : head + "\n  " + ImportElement + "\n" + text[close..];
        }
        File.WriteAllText(path, text);
        return true;
    }

    static bool IsOurs(string? project) =>
        project?.Replace('\\', '/').EndsWith($"{Metadata.Dir}/{TargetsName}", StringComparison.OrdinalIgnoreCase) == true;

    static bool ParentHasDirTargets(string dir)
    {
        for (var d = Directory.GetParent(dir); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, DirTargets))) return true;
        return false;
    }

    /// <summary>The nearest tool manifest, looked up like `dotnet tool` and the targets file do.</summary>
    static string? Manifest(string dir)
    {
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
            foreach (var candidate in new[] { Path.Combine(d.FullName, ".config", "dotnet-tools.json"), Path.Combine(d.FullName, "dotnet-tools.json") })
                if (File.Exists(candidate)) return candidate;
        return null;
    }

    static bool OnPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Any(p => File.Exists(Path.Combine(p, Command)) || File.Exists(Path.Combine(p, Command + ".exe")));
}

public sealed class InstallSettings : CommandSettings
{
    [CommandArgument(0, "<solution>")]
    [Description("Path to the .sln or .slnx")]
    public string Solution { get; init; } = "";
}

/// <summary>install-build-check &lt;solution&gt;; exit 0 installed, 1 not a solution.</summary>
public sealed class InstallBuildCheckCommand : Command<InstallSettings>
{
    public override int Execute(CommandContext context, InstallSettings s, CancellationToken ct)
    {
        if (!File.Exists(s.Solution) || Path.GetExtension(s.Solution) is not (".sln" or ".slnx"))
        {
            Console.Error.WriteLine($"Not an existing .sln or .slnx: {s.Solution}");
            return 1;
        }
        var r = BuildCheck.Install(s.Solution);
        foreach (var f in r.Changed) Console.WriteLine($"wrote {f}");
        Console.WriteLine("The solution build now validates the architecture model (opt out with -p:ArchValidate=false).");
        if (r.Hint is not null)
            Console.WriteLine($"{BuildCheck.Command} is neither in a tool manifest nor on PATH. Install it:\n{r.Hint}");
        return 0;
    }
}
