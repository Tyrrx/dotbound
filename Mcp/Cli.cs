using System.ComponentModel;
using Application;
using Core;
using Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcp;

public class SolutionSettings : CommandSettings
{
    [CommandArgument(0, "<solution>")]
    [Description("Path to the .sln or .slnx")]
    public string Solution { get; init; } = "";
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
        });
        return app;
    }

    /// <summary>Opens the solution; returns an exit code (after printing why) when the model is missing or out of sync.</summary>
    public static async Task<(ArchitectureUseCases UseCases, int? Exit)> OpenAsync(SolutionSession session, string solution, CancellationToken ct)
    {
        var uc = Composition.UseCases(session);
        var loaded = await uc.LoadSolution(solution, ct);
        foreach (var d in loaded.LoadDiagnostics) Console.Error.WriteLine($"load: {d}");
        if (await uc.CurrentModel(ct) is null)
        {
            AnsiConsole.MarkupLineInterpolated($"[red]No {Metadata.Dir}/architecture.json next to the solution; run init_metadata first.[/]");
            return (uc, 2);
        }
        var v = await uc.ValidateModel(ct, forCli: true);
        if (v.InSync) return (uc, null);
        Console.WriteLine(v.Instructions);
        return (uc, OutOfSync);
    }
}

/// <summary>validate &lt;solution&gt;; exit 0 in sync, 2 no model, 3 model out of sync.</summary>
public sealed class ValidateCommand : AsyncCommand<SolutionSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, SolutionSettings s, CancellationToken ct)
    {
        using var session = new SolutionSession();
        var (_, exit) = await Cli.OpenAsync(session, s.Solution, ct);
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
        var (uc, exit) = await Cli.OpenAsync(session, s.Solution, ct);
        if (exit is { } code) return code;
        var result = await uc.CheckArchitecture(null, s.IncludeBaselined, details: true, ct);
        if (result.Count > 0)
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