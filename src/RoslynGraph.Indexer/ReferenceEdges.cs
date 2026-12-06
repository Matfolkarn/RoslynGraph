using Microsoft.CodeAnalysis;
using RoslynGraph.Shared;

namespace RoslynGraph.Indexer;

/// <summary>
/// REFERENCES edges for both languages, once the per-language code has resolved a
/// written type mention (`Task&lt;Order&gt;`, `As List(Of Trick)`, `Order[]`) to its
/// type symbol.
///
/// A mention references every named type inside it, not just the outermost one:
/// `Task&lt;Order&gt;` references both `Task&lt;TResult&gt;` and `Order`, `Order[]`
/// references `Order`, `Dictionary&lt;int, List&lt;Clerk&gt;&gt;` references all four.
/// Otherwise "what uses Order?" misses every async method returning it. All edges
/// from one mention share its file/line.
///
/// Skipped: type parameters (`T` — no node of its own), `void`, and pointers'/
/// arrays' wrappers themselves (only their element type is a named type).
/// </summary>
internal static class ReferenceEdges
{
    public static void Add(
        ITypeSymbol? type, SyntaxNode mention, string ownerId, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (type is null) return;
        if (!GraphBuilder.TryGetUsageSite(mention, repoRoot, registry, out var file, out var line)) return;

        foreach (var named in NamedTypesIn(type))
        {
            edges.Add(new CodeUnitEdge("REFERENCES", ownerId, registry.ResolveTargetId(named, "Type"), file, line));
        }
    }

    private static IEnumerable<INamedTypeSymbol> NamedTypesIn(ITypeSymbol type)
    {
        switch (type)
        {
            case INamedTypeSymbol { SpecialType: SpecialType.System_Void }:
                yield break;

            case INamedTypeSymbol named:
                yield return named;
                foreach (var argument in named.TypeArguments)
                {
                    foreach (var inner in NamedTypesIn(argument)) yield return inner;
                }
                break;

            case IArrayTypeSymbol array:
                foreach (var inner in NamedTypesIn(array.ElementType)) yield return inner;
                break;

            case IPointerTypeSymbol pointer:
                foreach (var inner in NamedTypesIn(pointer.PointedAtType)) yield return inner;
                break;
        }
    }
}
