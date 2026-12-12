using System.ComponentModel;
using Application;
using Core;
using Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcp;

public enum OutputFormat { Text, Msbuild }

public class SolutionSettings : CommandSettings
{
    [CommandArgument(0, "<solution>")]
    [Description("Path to the .sln or .slnx")]
    public string Solution { get; init; } = "";

    [CommandOption("--format")]
    [Description("Output format: text, or msbuild for one canonical MSBuild diagnostic per item")]
    [DefaultValue(OutputFormat.Text)]
    public OutputFormat Format { get; init; } = OutputFormat.Text;
}

public sealed class CheckSettings : SolutionSettings
{
    [CommandOption("--fail-on")]
    [Description("Lowest severity that fails the run: info, warning or error")]
    [DefaultValue(Severity.Error)]
    public Severity FailOn { get; init; } = Severity.Error;

    [CommandOption("--include-baselined")]
    [Description("Also report violations accepted in baseline.json")]
    public bool IncludeBaselined { get; init; }
}

public static class Cli
{
    public const int OutOfSync = 3;

    public static CommandApp Create()
    {
        var app = new CommandApp();
        app.Configure(c =>
        {
            c.AddCommand<CheckCommand>("check").WithDescription("Run the architecture rules; exit 1 on violations, 3 if the model is out of sync.");
            c.AddCommand<ValidateCommand>("validate").WithDescription("Check that the architecture model still matches the code; exit 3 if not (for hooks and CI).");
            c.AddCommand<InstallBuildCheckCommand>("install-build-check").WithDescription("Make every build of the solution validate the architecture model; run again to upgrade.");
        });
        return app;
    }

    /// <summary>Opens the solution; returns an exit code (after printing why) when the model is missing or out of sync.</summary>
    public static async Task<(ArchitectureUseCases UseCases, int? Exit)> OpenAsync(SolutionSession session, string solution, CancellationToken ct, OutputFormat format = OutputFormat.Text)
    {
        var uc = Composition.UseCases(session);
        var loaded = await uc.LoadSolution(solution, ct);
        // in msbuild mode a load diagnostic must not be parsed as an error by accident, so it is an explicit warning
        foreach (var d in loaded.LoadDiagnostics)
            if (format == OutputFormat.Msbuild) Console.WriteLine(Diagnostic(solution, null, null, Severity.Warning, "Load", d));
            else Console.Error.WriteLine($"load: {d}");
        if (await uc.CurrentModel(ct) is null)
        {
            AnsiConsole.MarkupLineInterpolated($"[red]No {Metadata.Dir}/architecture.json next to the solution; run init_metadata first.[/]");
            return (uc, 2);
        }
        var v = await uc.ValidateModel(ct, forCli: true);
        if (v.InSync) return (uc, null);
        if (format == OutputFormat.Msbuild)
            foreach (var (drift, fix) in v.Drift.Zip(v.Fixes))
                Console.WriteLine(Diagnostic(solution, drift.File, drift.Line, Severity.Error, drift.RuleId.ToString(), Validate.Describe(fix)));
        else Console.WriteLine(v.Instructions);
        return (uc, OutOfSync);
    }

    /// <summary>A canonical MSBuild diagnostic: "&lt;full path&gt;(&lt;line&gt;): error ARCH-&lt;code&gt;: &lt;text&gt;".
    /// File is relative to the solution directory; without one the solution itself is the origin.
    /// Info has no canonical category, so it becomes a plain (non-diagnostic) line.</summary>
    public static string Diagnostic(string solution, string? file, int? line, Severity severity, string code, string text)
    {
        var sln = Path.GetFullPath(solution);
        var origin = file is null ? sln : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sln)!, file));
        if (file is not null && line is { } l) origin += $"({l})";
        var category = severity switch { Severity.Error => "error", Severity.Warning => "warning", _ => "message" };
        return $"{origin}: {category} ARCH-{code}: {text.ReplaceLineEndings(" ")}";
    }
}

/// <summary>validate &lt;solution&gt;; exit 0 in sync, 2 no model, 3 model out of sync.</summary>
public sealed class ValidateCommand : AsyncCommand<SolutionSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, SolutionSettings s, CancellationToken ct)
    {
        using var session = new SolutionSession();
        var (_, exit) = await Cli.OpenAsync(session, s.Solution, ct, s.Format);
        if (exit is null) Console.WriteLine("Model in sync with the code.");
        return exit ?? 0;
    }
}

/// <summary>check &lt;solution&gt;; exit 0 clean, 1 violations at or above --fail-on, 2 no model, 3 model out of sync.</summary>
public sealed class CheckCommand : AsyncCommand<CheckSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, CheckSettings s, CancellationToken ct)
    {
        using var session = new SolutionSession();
        var (uc, exit) = await Cli.OpenAsync(session, s.Solution, ct, s.Format);
        if (exit is { } code) return code;
        var result = await uc.CheckArchitecture(null, s.IncludeBaselined, details: true, ct);
        if (s.Format == OutputFormat.Msbuild)
            foreach (var v in result.Violations)
                Console.WriteLine(Cli.Diagnostic(s.Solution, v.File, v.Line, v.Severity, v.RuleId.ToString(), $"{v.Message} -> {v.FixHint}"));
        else if (result.Count > 0)
        {
            var table = new Table().AddColumns("Rule", "Severity", "Location", "Message");
            foreach (var v in result.Violations)
                table.AddRow(v.RuleId.ToString(), v.Severity.ToString(), v.File is null ? "-" : $"{v.File}:{v.Line}", Markup.Escape(v.Message));
            AnsiConsole.Write(table);
        }
        AnsiConsole.MarkupLineInterpolated($"Clean Architecture {result.Scores.CleanArchitecture}/10 · DDD {result.Scores.DomainDrivenDesign}/10 · {result.Baselined} baselined");
        return result.Violations.Any(v => v.Severity >= s.FailOn) ? 1 : 0;
    }
}