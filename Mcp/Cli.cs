using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

public sealed class CheckSettings : CommandSettings
{
    [CommandArgument(0, "<solution>")]
    [Description("Path to the .sln or .slnx")]
    public string Solution { get; init; } = "";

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
    public static CommandApp Create()
    {
        var app = new CommandApp();
        app.Configure(c => c.AddCommand<CheckCommand>("check").WithDescription("Run the architecture rules; exit 1 on violations."));
        return app;
    }
}

/// <summary>check &lt;solution&gt;; exit 0 clean, 1 violations at or above --fail-on, 2 setup problem.</summary>
public sealed class CheckCommand : AsyncCommand<CheckSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, CheckSettings s, CancellationToken ct)
    {
        var facts = await Facts.LoadAsync(s.Solution, ct);
        if (Metadata.LoadModel(facts.Root) is not { } model)
        {
            AnsiConsole.MarkupLineInterpolated($"[red]No {Metadata.Dir}/architecture.json next to the solution; run init_metadata first.[/]");
            return 2;
        }
        foreach (var d in facts.Diagnostics) Console.Error.WriteLine($"load: {d}");
        var result = Checker.Run(facts, model, Metadata.LoadBaseline(facts.Root), includeBaselined: s.IncludeBaselined);
        if (result.Count > 0)
        {
            var table = new Table().AddColumns("Rule", "Severity", "Location", "Message");
            foreach (var v in result.Violations)
                table.AddRow(v.RuleId, v.Severity.ToString(), v.File is null ? "-" : $"{v.File}:{v.Line}", Markup.Escape(v.Message));
            AnsiConsole.Write(table);
        }
        AnsiConsole.MarkupLineInterpolated($"Clean Architecture {result.Scores.CleanArchitecture}/10 · DDD {result.Scores.DomainDrivenDesign}/10 · {result.Baselined} baselined");
        return result.Violations.Any(v => v.Severity >= s.FailOn) ? 1 : 0;
    }
}
