using Core;

namespace Application;

/// <summary>The facts of the open solution, always for the code as it is on disk now.</summary>
public interface IFactSource
{
    Task<Facts> OpenAsync(string path, CancellationToken ct);
    /// <summary>Throws <see cref="UseCaseException"/> when no solution is open.</summary>
    Task<Facts> CurrentAsync(CancellationToken ct);
}

/// <summary>The solution-wide part of the model: .architecture/architecture.json and the decision records.</summary>
public interface IModelStore
{
    string ConfigPath(string root);
    ArchitectureConfig? LoadConfig(string root);
    /// <summary>Scaffolds the config; false (and nothing written) if it already exists.</summary>
    bool Init(string root, string solutionFile);
    /// <summary>Throws <see cref="ArgumentException"/> for an invalid config.</summary>
    void SaveConfig(string root, ArchitectureConfig config);
    Adr[] LoadDecisions(string root);
    Adr SaveDecision(string root, string title, string status, string context, string decision, string consequences, string[] alternatives);
}

/// <summary>Writes the attribute part of the model into the source files.</summary>
public interface IAnnotationWriter
{
    /// <summary>Replaces each type's role attribute; the context is written only when it cannot be inferred.</summary>
    void SetRoles(Facts facts, IReadOnlyCollection<ClassificationEntry> entries);
    /// <summary>Adds [AcceptViolation] for each violation that is not accepted yet.</summary>
    void Accept(Facts facts, IReadOnlyCollection<Violation> violations);
    /// <summary>Removes these [AcceptViolation] attributes (found at their recorded file and line).</summary>
    void Remove(Facts facts, IReadOnlyCollection<AcceptDecl> accepts);
    /// <summary>Writes [assembly: Layer] (first layer whose project glob matches) into each project that declares no layer yet,
    /// and [assembly: CompositionRoot] into <paramref name="compositionRoot"/> unless some project declares one already.</summary>
    void DeclareLayers(Facts facts, IReadOnlyCollection<Layer> layers, string? compositionRoot);
}

/// <summary>A use case refused the request; the message is meant for the agent or user.</summary>
public sealed class UseCaseException(string message) : Exception(message);
