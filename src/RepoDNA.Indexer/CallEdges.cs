using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using RepoDNA.Shared;

namespace RepoDNA.Indexer;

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
/// Not captured: late-bound VB calls and C# `dynamic` (no symbol — they bind as
/// IDynamic*Operation), event raise/subscribe (event operations, not invocations),
/// and compiler-inserted implicit calls (an unwritten `base()`, collection
/// initializer `Add` calls) — `IsImplicit` filters those, since they have no call
/// site in source to point at.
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
            if (operation.IsImplicit) continue;

            var callee = operation switch
            {
                IInvocationOperation invocation => invocation.TargetMethod,
                IObjectCreationOperation creation => creation.Constructor,
                _ => null,
            };

            var target = NormalizeCallee(callee);
            if (target is null) continue;

            edges.Add(new CodeUnitEdge(
                "CALLS",
                callerId,
                registry.ResolveTargetId(target, "Method"),
                GraphBuilder.RelativizePath(repoRoot, operation.Syntax.SyntaxTree.FilePath),
                operation.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line));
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
