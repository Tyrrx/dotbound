using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Application;
using Core;
using Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Mcp;

/// <summary>The MCP surface: names, descriptions and error mapping. The work happens in <see cref="ArchitectureUseCases"/>.</summary>
[McpServerToolType]
public sealed class ArchTools(ArchitectureUseCases uc)
{
    static async Task<T> Run<T>(Func<Task<T>> f)
    {
        try { return await f(); }
        catch (UseCaseException e) { throw new McpException(e.Message); }
    }

    /// <summary>
    /// Call-tool filter: the SDK turns unexpected exceptions into a bare "An error occurred."; log them to stderr and
    /// return the message instead. McpException passes through, it already carries the text meant for the agent.
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> ReportErrors(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (ctx, ct) =>
        {
            try { return await next(ctx, ct); }
            catch (Exception e) when (e is not McpException and not OperationCanceledException)
            {
                ctx.Services?.GetService<ILogger<ArchTools>>()?.LogError(e, "Tool {Tool} failed", ctx.Params?.Name);
                return new() { IsError = true, Content = [new TextContentBlock { Text = $"{ctx.Params?.Name} failed: {e.GetType().Name}: {e.Message}" }] };
            }
        };

    [McpServerTool(Name = "load_solution"), Description("Open a .sln/.slnx with Roslyn. Later calls re-read changed files automatically. Check loadDiagnostics: a partial load hides violations.")]
    public Task<LoadResult> LoadSolution([Description("Path to the .sln or .slnx")] string path, CancellationToken ct) =>
        Run(() => uc.LoadSolution(path, ct));

    [McpServerTool(Name = "validate_model", ReadOnly = true), Description("Compare the architecture model (the attributes in the code) with the code. Lists drift (ModelUnknownReference, ModelUnclassifiedType, ModelUnlayeredProject) with concrete fixes. Call it after every code change.")]
    public Task<ValidationResult> ValidateModel(CancellationToken ct) => Run(() => uc.ValidateModel(ct));

    [McpServerTool(Name = "get_dependency_graph", ReadOnly = true), Description("Dependency graph with Ca/Ce/instability, abstractness and distance (projects only) plus cycles. Refuses while the model is out of sync.")]
    public Task<GraphResult> GetDependencyGraph([Description("project or namespace")] string level = "project", [Description("Optional glob on node names")] string? scope = null, CancellationToken ct = default) =>
        Run(() => uc.GetDependencyGraph(level, scope, ct));

    [McpServerTool(Name = "describe_types", ReadOnly = true), Description("Structural facts per type: kind, bases, mutability, behaviour count, identity, outgoing dependencies and current classification.")]
    public Task<DescribeResult> DescribeTypes(
        [Description("Glob matched against project name, namespace or full type name")] string scope = "*",
        int page = 0, [Description("1-200")] int pageSize = 50, CancellationToken ct = default) =>
        Run(() => uc.DescribeTypes(scope, page, pageSize, ct));

    [McpServerTool(Name = "suggest_classification", ReadOnly = true), Description("Heuristic guesses of DDD/Clean roles with confidence and reason. Writes nothing; confirm with set_classification.")]
    public Task<Suggestion[]> SuggestClassification([Description("Glob on project, namespace or type name")] string? scope = null, bool includeClassified = false, CancellationToken ct = default) =>
        Run(() => uc.SuggestClassification(scope, includeClassified, ct));

    [McpServerTool(Name = "init_metadata"), Description("Write [assembly: Layer] (Domain and Application with default ForbiddenNamespaces) and [assembly: CompositionRoot] into the projects whose names match a default layer (ArchitectureAnnotations.cs). Does nothing once any project declares a layer; creates no architecture.json.")]
    public Task<string> InitMetadata(CancellationToken ct = default) => Run(() => uc.InitMetadata(ct));

    [McpServerTool(Name = "get_metadata", ReadOnly = true), Description("Read the model. section: omit for everything, 'layers' for the globally disabled rules plus the layers (ring, disabled rules, forbidden namespaces) and composition roots declared by the attributes, 'decisions' for ADRs, or a bounded context name (as materialized from the attributes).")]
    public Task<object> GetMetadata(string? section = null, CancellationToken ct = default) => Run(() => uc.GetMetadata(section, ct));

    [McpServerTool(Name = "set_config"), Description("Replace the rules disabled for the whole solution (drift rules included) in the optional .architecture/architecture.json, creating it if needed. Everything else is an attribute: layers with per-layer disabled rules and forbidden namespaces [assembly: Layer(\"Domain\", 0, ForbiddenNamespaces = new[] { \"Microsoft.EntityFrameworkCore*\" })], [assembly: CompositionRoot], and relations between contexts [assembly: ContextRelation(\"Ordering\", \"Billing\", ContextPattern.CustomerSupplier, Via = typeof(...))]. Read it with get_metadata('layers') first.")]
    public Task<string> SetConfig(ArchitectureConfig config, CancellationToken ct = default) => Run(() => uc.SetConfig(config, ct));

    [McpServerTool(Name = "set_classification"), Description("Batch-assign types to a bounded context with a role by writing the role attribute (e.g. [ValueObject]) on each type's declaration, replacing any role it had. The contexts must already be declared with [assembly: BoundedContext]. Aggregate members, events and repositories belong in the [AggregateRoot] attribute instead.")]
    public Task<string> SetClassification(ClassificationEntry[] entries, CancellationToken ct = default) => Run(() => uc.SetClassification(entries, ct));

    [McpServerTool(Name = "check_architecture", ReadOnly = true), Description("Run the rule catalogue (see resource arch://rules) against the model; returns violation counts per rule and file plus heuristic 0-10 scores. Drill down with ruleIds and details=true. Refuses while the model is out of sync.")]
    public Task<CheckResult> CheckArchitecture([Description("Restrict to these rule ids")] Rule[]? ruleIds = null, bool includeBaselined = false,
        [Description("Also list every violation (message, line, fix hint); combine with ruleIds to keep it small")] bool details = false, CancellationToken ct = default) =>
        Run(() => uc.CheckArchitecture(ruleIds, includeBaselined, details, ct));

    [McpServerTool(Name = "simulate_change", ReadOnly = true), Description("What-if on the model: apply a patch (config, layers, context upserts, classifications) in memory and report violations introduced and resolved. For code changes, edit the code and call validate_model then check_architecture.")]
    public Task<SimulateResult> SimulateChange(SimulatePatch patch, CancellationToken ct = default) => Run(() => uc.SimulateChange(patch, ct));

    [McpServerTool(Name = "record_decision"), Description("Write an architecture decision record to .architecture/decisions/NNNN-slug.json. Refuses while the model is out of sync.")]
    public Task<Adr> RecordDecision(string title, [Description("proposed, accepted, deprecated or superseded")] string status,
        string context, string decision, string consequences, string[]? alternatives = null, CancellationToken ct = default) =>
        Run(() => uc.RecordDecision(title, status, context, decision, consequences, alternatives, ct));

    [McpServerTool(Name = "baseline_violations"), Description("Accept the current violations (all, or only the given rules) so CI only fails on new ones: writes [AcceptViolation] on each violating type, or on the assembly (ArchitectureAnnotations.cs) for project-level violations. Also removes the [AcceptViolation]s of those rules that no longer match a violation (reported as StaleAccept). Drift cannot be baselined: repair the model instead.")]
    public Task<string> BaselineViolations(Rule[]? ruleIds = null, CancellationToken ct = default) => Run(() => uc.BaselineViolations(ruleIds, ct));
}

[McpServerResourceType]
public static class ArchResources
{
    [McpServerResource(UriTemplate = "arch://rules", Name = "rules", MimeType = "text/markdown"), Description("The rule catalogue and where each rule comes from.")]
    public static string Rules() =>
        "| Rule | Source | Check |\n|---|---|---|\n" + string.Join("\n", global::Core.Rules.Catalogue.Select(r => $"| {r.Id} | {r.Source} | {r.Check} |"));

    [McpServerResource(UriTemplate = "arch://schema", Name = "schema", MimeType = "application/json"), Description("JSON Schemas of the optional files under .architecture/. Layers (with forbidden namespaces), composition root, contexts, context relations, roles, glossary and accepted violations are attributes in the code (namespace Architecture).")]
    public static string Schema()
    {
        JsonNode S(Type t) => JsonSchemaExporter.GetJsonSchemaAsNode(JsonModelStore.Json, t);
        return new JsonObject
        {
            ["architecture.json"] = S(typeof(ArchitectureConfig)),
            ["decisions/NNNN-slug.json"] = S(typeof(Adr)),
        }.ToJsonString(JsonModelStore.Json);
    }
}

[McpServerPromptType]
public static class ArchPrompts
{
    [McpServerPrompt(Name = "review"), Description("Assess a solution against Clean Architecture and DDD.")]
    public static string Review([Description("Path to the .sln/.slnx")] string solution) => $"""
         Review the architecture of {solution}.
         1. load_solution; stop and report if loadDiagnostics is non-empty.
         2. If get_metadata fails, run init_metadata, then review the [assembly: Layer] and [assembly: CompositionRoot] attributes it wrote with the user and fix them in the code.
         3. check_architecture for the overview (counts per rule and file), then check_architecture(ruleIds, details: true) for each rule worth explaining.
            Explain each failing row in scores.failedRows in plain language and cite the fixHint.
         4. Propose the three changes with the best payoff. Do not edit code or metadata without confirmation.
         """;

    [McpServerPrompt(Name = "classify"), Description("Classify domain types into bounded contexts and roles.")]
    public static string Classify([Description("Optional glob on project/namespace")] string? scope = null) => $"""
         Classify the types{(scope is null ? "" : $" matching {scope}")}.
         1. suggest_classification and describe_types for the scope.
         2. Propose bounded contexts (name, subdomain core/supporting/generic, namespaces) and ask the user to confirm; the server only suggests roles, you decide.
         3. Declare each context in the code that owns it: [assembly: BoundedContext("Name", Subdomain.Core, Namespaces = ["My.Domain.Name*"])]
            (namespace Architecture, package/project Architecture.Attributes). Put [AggregateRoot(Members = ..., Invariants = ..., Events = ..., Repository = typeof(...))]
            on each root and [GlossaryTerm("Term", "meaning")] on the types the language names. Relations between contexts are [assembly: ContextRelation("Using", "Used", ContextPattern.CustomerSupplier)].
         4. set_classification for the remaining types (it writes the role attributes).
         5. validate_model and check_architecture for ModelUnknownReference/ModelUnclassifiedType and the DDD rules; fix what is wrong.
         """;

    [McpServerPrompt(Name = "evolve"), Description("Fix a violation or change the architecture deliberately.")]
    public static string Evolve([Description("Rule id or goal, e.g. DependencyPointsOutward")] string goal) => $"""
         Work towards: {goal}.
         1. check_architecture, then check_architecture(ruleIds, details: true) for the rules involved; pick the violations that matter.
         2. simulate_change for any model change (layers, contexts, relations) and read what it introduces or resolves.
         3. Refactor the code with your refactoring tools.
         4. validate_model. Repair every drift item (edit the attribute it points at or set_classification) until the model is in sync.
         5. check_architecture again: the violation must be gone and no new one introduced.
         6. record_decision for every decision that was not obvious (alternatives included). Use baseline_violations only for debt the user explicitly accepts.
         """;

    public const string Instructions = """
                                       This server checks a .NET solution against its architecture model. The model lives next to the code: bounded contexts, roles,
                                       aggregates, glossary terms, layers with their forbidden namespaces, the composition root, context relations and accepted violations
                                       are attributes (namespace Architecture, e.g. [assembly: BoundedContext(...)], [assembly: Layer("Domain", 0)], [assembly: ContextRelation(...)],
                                       [AggregateRoot], [ValueObject], [AcceptViolation]); globally disabled rules (optional) and decisions are in .architecture/.
                                       The model must always describe the code. Every tool re-reads changed files; check_architecture, get_dependency_graph, simulate_change,
                                       record_decision and baseline_violations refuse with MODEL OUT OF SYNC while it does not.
                                       After every code change call validate_model and repair the model (edit the attribute it points at or set_classification)
                                       before doing anything else. Use set_classification for bulk role changes. Never edit the files under .architecture/ by hand.
                                       """;
}
