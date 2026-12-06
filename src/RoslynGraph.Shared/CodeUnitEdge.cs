namespace RoslynGraph.Shared;

/// <summary>
/// In-memory representation of a graph edge as defined in parser.md. File/StartLine
/// are populated for CALLS/REFERENCES (usage-site edges) and left null for the
/// structural edge types (CONTAINS/INHERITS/IMPLEMENTS/OVERRIDES).
/// </summary>
public sealed record CodeUnitEdge(string Type, string FromId, string ToId, string? File = null, int? StartLine = null);
