using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using RoslynGraph.Shared;

namespace RoslynGraph.Indexer;

/// <summary>
/// CALLS edges for both languages. Works on the bound IOperation tree rather than
/// syntax, so the per-language code only has to say *which* syntax holds code
/// (a method, an accessor, an initializer expression); finding and resolving the
/// calls inside it is language-neutral.
///
/// Why operations instead of syntax: VB call syntax is ambiguous (`obj.Speak` is a
/// call without parentheses; `x(0)` parses as an invocation whether it's a call, an
/// array index or a default property), and C# has call forms a syntax walker has to
/// enumerate one by one (`new()`, constructor initializers). The operation tree has
/// already resolved all of that: real calls are IInvocationOperation, constructor
/// calls are IObjectCreationOperation.
///
/// User-defined operators (`a + b`) and conversions (`decimal d = money;`) are
/// calls too: they run a method the solution declares. The operation tree resolves
/// them to OperatorMethod; built-in operators have none and are skipped.
///
/// Not captured: late-bound VB calls and C# `dynamic` (no symbol — they bind as
/// IDynamic*Operation), event raise/subscribe (event operations, not invocations),
/// and compiler-inserted implicit calls (an unwritten `base()`, collection
/// initializer `Add` calls) — `IsImplicit` filters those, since they have no call
/// site in source to point at. The one implicit operation kept is a user-defined
/// conversion: it has no syntax of its own, but the converted expression is a
/// real, written site.
/// </summary>
internal static class CallEdges
{
    /// <summary>
    /// Emits one CALLS edge per call site inside <paramref name="codeSyntax"/>,
    /// attributed to <paramref name="callerId"/>. <paramref name="codeSyntax"/> can be
    /// a whole method declaration, an accessor, or a bare initializer expression; null
    /// (no body, auto accessor, no initializer) is a no-op.
    /// </summary>
    public static void Collect(
        SyntaxNode? codeSyntax, string callerId, SemanticModel semanticModel, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (codeSyntax is null) return;
        if (semanticModel.GetOperation(codeSyntax) is not { } root) return;

        // AndSelf: for an initializer, the expression itself may be the call
        // (`= new Foo()`, `As New Foo()`).
        foreach (var operation in root.DescendantsAndSelf())
        {
            if (operation.IsImplicit && operation is not IConversionOperation { OperatorMethod: not null }) continue;

            var callee = operation switch
            {
                IInvocationOperation invocation => invocation.TargetMethod,
                IObjectCreationOperation creation => creation.Constructor,
                IBinaryOperation binary => binary.OperatorMethod,
                IUnaryOperation unary => unary.OperatorMethod,
                IConversionOperation conversion => conversion.OperatorMethod,
                IIncrementOrDecrementOperation increment => increment.OperatorMethod,
                ICompoundAssignmentOperation compound => compound.OperatorMethod,
                _ => null,
            };

            var target = NormalizeCallee(callee);
            if (target is null) continue;
            if (!GraphBuilder.TryGetUsageSite(operation.Syntax, repoRoot, registry, out var file, out var line)) continue;

            edges.Add(new CodeUnitEdge("CALLS", callerId, registry.ResolveTargetId(target, "Method"), file, line));
        }
    }

    /// <summary>
    /// Maps a bound callee onto the node id space: extension calls back to their
    /// static declaration (`ReducedFrom`), generic instantiations to the open
    /// definition, and drops method kinds that have no node (local functions,
    /// lambdas, delegate Invoke, accessors).
    /// </summary>
    private static IMethodSymbol? NormalizeCallee(IMethodSymbol? method)
    {
        if (method is null) return null;
        var target = (IMethodSymbol)(method.ReducedFrom ?? method).OriginalDefinition;
        return GraphBuilder.LinkableMethodKinds.Contains(target.MethodKind) ? target : null;
    }
}
