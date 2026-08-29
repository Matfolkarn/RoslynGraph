using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RepoDNA.Shared;

namespace RepoDNA.Indexer;

/// <summary>
/// CALLS and REFERENCES edges (parser.md): usage-site syntax resolved via
/// SemanticModel.GetSymbolInfo/GetTypeInfo. C#-only — see GraphBuilder remarks.
///
/// Takes a Compilation rather than a pre-fetched SemanticModel: a member's
/// declaring syntax reference can belong to a different file than whichever
/// document the caller was walking when it found the member (partial types), and
/// Roslyn throws ArgumentException ("Syntax node is not within syntax tree") if a
/// SemanticModel is used against a node from the wrong tree. Each method below
/// resolves its own SemanticModel from the member's actual syntax tree.
/// </summary>
internal static class CSharpUsageEdges
{
    public static void CollectForMethod(
        IMethodSymbol method, string methodId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = method.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef is null) return;
        if (syntaxRef.GetSyntax() is not BaseMethodDeclarationSyntax methodSyntax) return;

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);

        CollectCallSites(methodSyntax, methodId, semanticModel, repoRoot, registry, edges);
        CollectParameterReferences(methodSyntax.ParameterList, methodId, semanticModel, repoRoot, registry, edges);

        if (methodSyntax is MethodDeclarationSyntax { ReturnType: var returnTypeSyntax })
        {
            CollectTypeReference(returnTypeSyntax, methodId, semanticModel, repoRoot, registry, edges);
        }
    }

    public static void CollectForProperty(
        IPropertySymbol property, string propertyId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = property.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef?.GetSyntax() is not BasePropertyDeclarationSyntax syntax) return;

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        CollectTypeReference(syntax.Type, propertyId, semanticModel, repoRoot, registry, edges);
    }

    public static void CollectForField(
        IFieldSymbol field, string fieldId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = field.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef?.GetSyntax() is not VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variableDecl })
        {
            return;
        }

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        CollectTypeReference(variableDecl.Type, fieldId, semanticModel, repoRoot, registry, edges);
    }

    private static void CollectCallSites(
        BaseMethodDeclarationSyntax methodSyntax, string methodId, SemanticModel semanticModel, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var walker = new CallSiteWalker();
        if (methodSyntax.Body is not null) walker.Visit(methodSyntax.Body);
        if (methodSyntax.ExpressionBody is not null) walker.Visit(methodSyntax.ExpressionBody);
        if (methodSyntax is ConstructorDeclarationSyntax { Initializer: { } initializer })
        {
            // `: base(...)` / `: this(...)` — a real call, but not an
            // InvocationExpressionSyntax/ObjectCreationExpressionSyntax so the
            // walker above doesn't see it.
            walker.CallSites.Add(initializer);
        }

        foreach (var callSite in walker.CallSites)
        {
            var callee = NormalizeCallee(semanticModel.GetSymbolInfo(callSite).Symbol);
            if (callee is null) continue;

            edges.Add(new CodeUnitEdge(
                "CALLS",
                methodId,
                registry.ResolveTargetId(callee, "Method"),
                GraphBuilder.RelativizePath(repoRoot, callSite.SyntaxTree.FilePath),
                callSite.GetLocation().GetLineSpan().StartLinePosition.Line));
        }
    }

    private static void CollectParameterReferences(
        ParameterListSyntax? parameterList, string ownerId, SemanticModel semanticModel, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (parameterList is null) return;

        foreach (var parameter in parameterList.Parameters)
        {
            if (parameter.Type is not null)
            {
                CollectTypeReference(parameter.Type, ownerId, semanticModel, repoRoot, registry, edges);
            }
        }
    }

    private static void CollectTypeReference(
        TypeSyntax? typeSyntax, string ownerId, SemanticModel semanticModel, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (typeSyntax is null) return;

        var type = semanticModel.GetTypeInfo(typeSyntax).Type;
        if (type is not INamedTypeSymbol { SpecialType: not SpecialType.System_Void } namedType) return;

        edges.Add(new CodeUnitEdge(
            "REFERENCES",
            ownerId,
            registry.ResolveTargetId(namedType, "Type"),
            GraphBuilder.RelativizePath(repoRoot, typeSyntax.SyntaxTree.FilePath),
            typeSyntax.GetLocation().GetLineSpan().StartLinePosition.Line));
    }

    private static IMethodSymbol? NormalizeCallee(ISymbol? symbol)
    {
        if (symbol is not IMethodSymbol method) return null;
        var target = (IMethodSymbol)(method.ReducedFrom ?? method).OriginalDefinition;
        return GraphBuilder.LinkableMethodKinds.Contains(target.MethodKind) ? target : null;
    }
}
