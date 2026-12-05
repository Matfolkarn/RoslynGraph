using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RepoDNA.Shared;

namespace RepoDNA.Indexer;

/// <summary>
/// C# CALLS and REFERENCES edges (parser.md). This class only locates the C# syntax
/// that holds code or type mentions; call resolution is shared with VB in
/// <see cref="CallEdges"/>.
///
/// CALLS are attributed to the member whose code contains them: a method, or a
/// property (getter/setter bodies, expression body, `= ...` initializer), or a
/// field (`= ...` initializer).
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

        // The whole declaration, not just Body: also covers expression bodies and a
        // constructor's `: base(...)`/`: this(...)` initializer.
        CallEdges.Collect(methodSyntax, methodId, semanticModel, repoRoot, registry, edges);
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

        // `int X => Compute();` / `this[int i] => Lookup(i);`
        var expressionBody = syntax switch
        {
            PropertyDeclarationSyntax p => p.ExpressionBody,
            IndexerDeclarationSyntax i => i.ExpressionBody,
            _ => null,
        };
        CallEdges.Collect(expressionBody?.Expression, propertyId, semanticModel, repoRoot, registry, edges);

        // `List<int> Items { get; } = new();`
        if (syntax is PropertyDeclarationSyntax { Initializer: { } initializer })
        {
            CallEdges.Collect(initializer.Value, propertyId, semanticModel, repoRoot, registry, edges);
        }

        // get/set/init bodies; `get;` auto accessors have neither and are no-ops.
        foreach (var accessor in syntax.AccessorList?.Accessors ?? default)
        {
            CallEdges.Collect(accessor.Body, propertyId, semanticModel, repoRoot, registry, edges);
            CallEdges.Collect(accessor.ExpressionBody?.Expression, propertyId, semanticModel, repoRoot, registry, edges);
        }
    }

    public static void CollectForField(
        IFieldSymbol field, string fieldId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        // A field's declaring syntax is its own declarator (`b = G()` in
        // `int a = F(), b = G();`), so the initializer below is just this field's.
        var syntaxRef = field.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef?.GetSyntax() is not VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variableDecl } declarator)
        {
            return;
        }

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        CollectTypeReference(variableDecl.Type, fieldId, semanticModel, repoRoot, registry, edges);
        CallEdges.Collect(declarator.Initializer?.Value, fieldId, semanticModel, repoRoot, registry, edges);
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
}
