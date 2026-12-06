namespace RoslynGraph.Shared;

public sealed record CodeLocation(string File, int StartLine, int EndLine);

/// <summary>
/// In-memory representation of a `:CodeUnit` node as defined in parser.md, prior
/// to being written to Neo4j.
/// </summary>
public sealed class CodeUnitNode
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required string Language { get; init; }
    public bool External { get; init; }
    public string? Accessibility { get; init; }

    // Populated when the declaration has exactly one source location.
    public string? File { get; init; }
    public int? StartLine { get; init; }
    public int? EndLine { get; init; }

    // Populated instead of File/StartLine/EndLine when the declaration spans
    // multiple source locations (partial types/methods).
    public IReadOnlyList<CodeLocation>? Locations { get; init; }

    // Label-specific extras: typeKind/namespace (Type), methodKind/returnType
    // (Method), type (Property/Field).
    public IReadOnlyDictionary<string, string> ExtraProperties { get; init; } =
        new Dictionary<string, string>();
}
