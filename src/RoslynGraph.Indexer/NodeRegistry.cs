using Microsoft.CodeAnalysis;
using RoslynGraph.Shared;

namespace RoslynGraph.Indexer;

/// <summary>
/// Tracks every emitted node by id and lazily creates external stub nodes (BCL/
/// NuGet symbols with no source in the solution) the first time an edge points at
/// one — per parser.md, an edge is never dropped just because its target has no
/// source.
/// </summary>
internal sealed class NodeRegistry
{
    private readonly Dictionary<string, CodeUnitNode> _byId = new();
    private readonly HashSet<SyntaxTree> _generatedTrees = new();
    private readonly SymbolDisplayFormat _idFormat;

    public NodeRegistry(SymbolDisplayFormat idFormat) => _idFormat = idFormat;

    public IReadOnlyCollection<CodeUnitNode> Nodes => _byId.Values;

    public void Add(CodeUnitNode node) => _byId[node.Id] = node;

    /// <summary>Records a tree as source-generator output (Razor, Regex, ...).</summary>
    public void MarkGenerated(SyntaxTree tree) => _generatedTrees.Add(tree);

    public bool IsGenerated(SyntaxTree? tree) => tree is not null && _generatedTrees.Contains(tree);

    /// <summary>
    /// Returns the id an edge should target for <paramref name="symbol"/>. If the
    /// symbol has no source in this solution, creates (once) an external stub node
    /// for it.
    /// </summary>
    public string ResolveTargetId(ISymbol symbol, string kind)
    {
        var original = symbol.OriginalDefinition;
        var id = original.ToDisplayString(_idFormat);

        if (original.DeclaringSyntaxReferences.Length == 0 && !_byId.ContainsKey(id))
        {
            _byId[id] = new CodeUnitNode
            {
                Id = id,
                Name = original.Name,
                Kind = kind,
                Language = string.Empty,
                External = true,
            };
        }

        return id;
    }
}
