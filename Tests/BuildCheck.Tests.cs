using Mcp;
using Xunit;

namespace Tests;

/// <summary>Redirects stdout, so it must not run in parallel with other output-capturing tests.</summary>
[CollectionDefinition("Console", DisableParallelization = true)]
public class ConsoleCollection;

/// <summary>`--format msbuild`: one canonical MSBuild diagnostic per drift item or violation, same exit codes.</summary>
[Collection("Console")]
public class MsbuildFormatTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static async Task<(int Exit, string[] Lines)> Run(params string[] args)
    {
        var old = Console.Out;
        var sw = new StringWriter();
        Console.SetOut(sw);
        try { return (await Cli.Create().RunAsync(args, Ct), sw.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); }
        finally { Console.SetOut(old); }
    }

    [Fact]
    public async Task Validate_prints_one_error_per_drift_item_with_full_paths()
    {
        var (exit, lines) = await Run("validate", Fixture.Sln("Dd"), "--format", "msbuild");
        Assert.Equal(3, exit);
        var errors = lines.Where(l => l.Contains(": error ARCH-")).ToArray();
        Assert.Equal(lines.Length, errors.Length);   // nothing else on stdout
        var (facts, model) = await Fixture.Load("Dd");
        Assert.Equal(Core.Validate.Run(facts, model).Drift.Length, errors.Length);
        Assert.Contains(errors, l => l.StartsWith(Path.Combine(Fixture.Root("Dd"), "Dd.Domain", "Ordering.cs") + "(")
                                     && l.Contains("error ARCH-ModelUnclassifiedType: ") && l.EndsWith("-> call set_classification"));
        Assert.Contains(errors, l => l.Contains("error ARCH-ModelUnknownReference: ") && l.Contains("-> edit the attribute at "));
    }

    [Fact]
    public async Task Check_maps_severities_and_keeps_exit_codes()
    {
        var (exit, lines) = await Run("check", Fixture.Sln("Shop"), "--format", "msbuild");
        Assert.Equal(1, exit);
        Assert.Contains(lines, l => l.StartsWith(Fixture.Root("Shop")) && l.Contains(": error ARCH-DependencyPointsOutward: "));
        Assert.Contains(lines, l => l.StartsWith(Fixture.Sln("Shop") + ": warning ARCH-DependencyCycle: "));
        Assert.Equal(0, (await Run("validate", Fixture.Sln("Clean"), "--format", "msbuild")).Exit);
        var unlayered = Fixture.Copy("Clean");
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(unlayered)!, Infrastructure.AnnotationWriter.AssemblyFile, SearchOption.AllDirectories)) File.Delete(file);
        Assert.Equal(2, (await Run("check", unlayered, "--format", "msbuild")).Exit);
    }

    [Fact]
    public void Diagnostic_without_line_or_file_uses_the_solution_as_origin()
    {
        var sln = Fixture.Sln("Clean");
        Assert.Equal($"{sln}: error ARCH-X: a b", Cli.Diagnostic(sln, null, null, Core.Severity.Error, "X", "a\nb"));
        Assert.Equal($"{Path.Combine(Fixture.Root("Clean"), "a/b.cs")}: warning ARCH-X: t", Cli.Diagnostic(sln, "a/b.cs", null, Core.Severity.Warning, "X", "t"));
    }
}

/// <summary>install-build-check: tool-owned targets file, one guarded import, parent chaining, install hint.</summary>
public class InstallBuildCheckTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static string NewSolution(string? sub = null)
    {
        var root = Directory.CreateTempSubdirectory("arch-install").FullName;
        var dir = sub is null ? root : Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
        var sln = Path.Combine(dir, "S.slnx");
        File.WriteAllText(sln, "<Solution />");
        return sln;
    }

    static string Dir(string sln) => Path.GetDirectoryName(sln)!;
    static string Targets(string sln) => Path.Combine(Dir(sln), ".architecture", "ArchValidate.targets");
    static string DirTargets(string sln) => Path.Combine(Dir(sln), "Directory.Solution.targets");
    static int Imports(string sln) => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(DirTargets(sln)), "ArchValidate.targets").Count / 2;

    [Fact]
    public void Template_is_embedded_and_hooks_build_and_mtp_test()
    {
        var t = BuildCheck.Template();
        Assert.Contains("AfterTargets=\"Build;Rebuild;_MTPBuild\"", t);
        Assert.Contains("'$(ArchValidate)' != 'false'", t);
        Assert.Contains("dotnet tool restore", t);
        Assert.DoesNotContain("VSTest", t);
        System.Xml.Linq.XDocument.Parse(t);
    }

    [Fact]
    public async Task Rejects_a_path_that_is_not_a_solution_and_writes_nothing()
    {
        var dir = Directory.CreateTempSubdirectory("arch-install").FullName;
        var notSln = Path.Combine(dir, "x.csproj");
        File.WriteAllText(notSln, "<Project />");
        Assert.NotEqual(0, await Cli.Create().RunAsync(["install-build-check", notSln], Ct));
        Assert.NotEqual(0, await Cli.Create().RunAsync(["install-build-check", Path.Combine(dir, "missing.slnx")], Ct));
        Assert.Equal([notSln], Directory.GetFiles(dir));
    }

    [Fact]
    public void First_install_creates_both_files_with_one_guarded_import()
    {
        var sln = NewSolution();
        var r = BuildCheck.Install(sln, onPath: () => true);
        Assert.Equal([Targets(sln), DirTargets(sln)], r.Changed);
        Assert.Equal(BuildCheck.Template(), File.ReadAllText(Targets(sln)));
        var dt = File.ReadAllText(DirTargets(sln));
        Assert.Contains("<Import Project=\"$(MSBuildThisFileDirectory).architecture/ArchValidate.targets\" Condition=\"Exists(", dt);
        Assert.DoesNotContain("GetPathOfFileAbove", dt);
        Assert.Equal(1, Imports(sln));
    }

    [Fact]
    public void Running_again_upgrades_the_targets_and_leaves_the_import_alone()
    {
        var sln = NewSolution();
        BuildCheck.Install(sln, onPath: () => true);
        File.WriteAllText(Targets(sln), "<Project /> <!-- stale -->");
        var before = File.ReadAllText(DirTargets(sln));
        var r = BuildCheck.Install(sln, onPath: () => true);
        Assert.Equal([Targets(sln)], r.Changed);
        Assert.Equal(BuildCheck.Template(), File.ReadAllText(Targets(sln)));
        Assert.Equal(before, File.ReadAllText(DirTargets(sln)));
    }

    [Fact]
    public void Existing_directory_targets_keeps_its_content_and_gets_the_import_once()
    {
        var sln = NewSolution();
        const string user = """
            <?xml version="1.0" encoding="utf-8"?>
            <!-- team targets -->
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
                <!-- keep me -->
                <Target Name="Mine"   AfterTargets="Build" />
            </Project>
            """;
        File.WriteAllText(DirTargets(sln), user);
        Assert.Contains(DirTargets(sln), BuildCheck.Install(sln, onPath: () => true).Changed);
        var dt = File.ReadAllText(DirTargets(sln));
        var import = System.Text.RegularExpressions.Regex.Match(dt, "  <Import [^\n]*ArchValidate[^\n]*\n").Value;
        Assert.NotEmpty(import);
        Assert.Equal(user, dt.Replace(import, ""));   // every byte of the user's file is kept
        Assert.Equal("http://schemas.microsoft.com/developer/msbuild/2003",
            System.Xml.Linq.XDocument.Parse(dt).Root!.Elements().Last().Name.NamespaceName);
        Assert.DoesNotContain(DirTargets(sln), BuildCheck.Install(sln, onPath: () => true).Changed);
        Assert.Equal(1, Imports(sln));
    }

    [Fact]
    public void Empty_project_element_gets_the_import()
    {
        var sln = NewSolution();
        File.WriteAllText(DirTargets(sln), "<Project />\n");
        BuildCheck.Install(sln, onPath: () => true);
        var root = System.Xml.Linq.XDocument.Parse(File.ReadAllText(DirTargets(sln))).Root!;
        Assert.Equal("Import", Assert.Single(root.Elements()).Name.LocalName);
    }

    [Fact]
    public void A_parent_directory_targets_stays_in_effect()
    {
        var sln = NewSolution("src");
        File.WriteAllText(Path.Combine(Dir(sln), "..", "Directory.Solution.targets"), "<Project />");
        BuildCheck.Install(sln, onPath: () => true);
        var dt = File.ReadAllText(DirTargets(sln));
        Assert.Contains("GetPathOfFileAbove('Directory.Solution.targets', '$(MSBuildThisFileDirectory)../')", dt);
        Assert.True(dt.IndexOf("GetPathOfFileAbove") < dt.IndexOf("ArchValidate.targets"));
    }

    [Fact]
    public void Install_hint_only_when_the_tool_is_neither_pinned_nor_on_path()
    {
        var sln = NewSolution();
        Assert.Null(BuildCheck.Install(sln, onPath: () => true).Hint);
        Assert.Equal("dotnet new tool-manifest\ndotnet tool install dotnet-architecture-mcp", BuildCheck.Install(sln, onPath: () => false).Hint);

        var manifest = Path.Combine(Dir(sln), ".config", "dotnet-tools.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        const string other = """{"version":1,"isRoot":true,"tools":{}}""";
        File.WriteAllText(manifest, other);
        Assert.Equal("dotnet tool install dotnet-architecture-mcp", BuildCheck.Install(sln, onPath: () => false).Hint);
        Assert.Equal(other, File.ReadAllText(manifest));

        File.WriteAllText(manifest, """{"version":1,"isRoot":true,"tools":{"dotnet-architecture-mcp":{"version":"0.1.0","commands":["dotnet-architecture-mcp"]}}}""");
        Assert.Null(BuildCheck.Install(sln, onPath: () => false).Hint);
    }
}
