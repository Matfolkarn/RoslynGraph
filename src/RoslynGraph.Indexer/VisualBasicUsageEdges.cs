using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;
using RoslynGraph.Shared;

namespace RoslynGraph.Indexer;

/// <summary>
/// VB.NET counterpart to <see cref="CSharpUsageEdges"/>: CALLS and REFERENCES edges.
/// Only locates the VB syntax that holds code or type mentions; call resolution
/// (including why VB needs the operation tree, not syntax) is in <see cref="CallEdges"/>.
/// Same per-member SemanticModel rule applies (resolve it from the member's own
/// syntax tree via the Compilation — partial types span files).
///
/// VB-specific syntax shape: a member's declaring syntax is its header statement
/// (`Sub Foo(...)`, `Property X As T`), and the code lives in the parent block.
/// </summary>
internal static class VisualBasicUsageEdges
{
    public static void CollectForMethod(
        IMethodSymbol method, string methodId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = method.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef is null) return;

        // VB's declaring syntax is the header statement (`Sub Foo(...)`); the body is
        // its parent block. MustOverride/interface/Declare members have no block.
        var block = syntaxRef.GetSyntax() switch
        {
            MethodBlockBaseSyntax b => b,
            MethodBaseSyntax s => s.Parent as MethodBlockBaseSyntax,
            _ => null,
        };

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        var header = block?.BlockStatement ?? syntaxRef.GetSyntax() as MethodBaseSyntax;

        CallEdges.Collect(block, methodId, semanticModel, repoRoot, registry, edges);

        // Parameter/return REFERENCES apply to body-less members too (interface,
        // MustOverride), matching C#, which reads them off the declaration.
        if (header?.ParameterList is { } parameterList)
        {
            foreach (var parameter in parameterList.Parameters)
            {
                CollectTypeReference(TypeOf(parameter.AsClause), methodId, semanticModel, repoRoot, registry, edges);
            }
        }

        // Only Functions (ordinary or `Declare Function`) have a return As clause;
        // Subs and constructors don't.
        var returnClause = header switch
        {
            MethodStatementSyntax m => m.AsClause,
            DeclareStatementSyntax d => d.AsClause,
            _ => null,
        };
        CollectTypeReference(TypeOf(returnClause), methodId, semanticModel, repoRoot, registry, edges);
    }

    public static void CollectForProperty(
        IPropertySymbol property, string propertyId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = property.DeclaringSyntaxReferences.FirstOrDefault();
        var statement = syntaxRef?.GetSyntax() switch
        {
            PropertyStatementSyntax s => s,
            PropertyBlockSyntax b => b.PropertyStatement,
            _ => null,
        };
        if (statement is null) return;

        var semanticModel = compilation.GetSemanticModel(syntaxRef!.SyntaxTree);
        CollectTypeReference(TypeOf(statement.AsClause), propertyId, semanticModel, repoRoot, registry, edges);
        CollectInitializerCalls(statement.AsClause, statement.Initializer, propertyId, semanticModel, repoRoot, registry, edges);

        // Get/Set bodies live in the parent block; auto-properties have no block.
        if (statement.Parent is PropertyBlockSyntax block)
        {
            foreach (var accessor in block.Accessors)
            {
                CallEdges.Collect(accessor, propertyId, semanticModel, repoRoot, registry, edges);
            }
        }
    }

    public static void CollectForEvent(
        IEventSymbol evt, string eventId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        var syntaxRef = evt.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef?.GetSyntax() is not EventStatementSyntax statement) return;

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        CollectTypeReference(TypeOf(statement.AsClause), eventId, semanticModel, repoRoot, registry, edges);

        // `Custom Event`: AddHandler/RemoveHandler/RaiseEvent bodies live in the parent block.
        if (statement.Parent is EventBlockSyntax block)
        {
            foreach (var accessor in block.Accessors)
            {
                CallEdges.Collect(accessor, eventId, semanticModel, repoRoot, registry, edges);
            }
        }
    }

    public static void CollectForField(
        IFieldSymbol field, string fieldId, Compilation compilation, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        // A VB field's declaring syntax is the ModifiedIdentifier (`_x` in
        // `Private _x, _y As Foo`); the As clause sits on the parent declarator.
        var syntaxRef = field.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef?.GetSyntax().Parent is not VariableDeclaratorSyntax declarator) return;

        var semanticModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
        CollectTypeReference(TypeOf(declarator.AsClause), fieldId, semanticModel, repoRoot, registry, edges);
        CollectInitializerCalls(declarator.AsClause, declarator.Initializer, fieldId, semanticModel, repoRoot, registry, edges);
    }

    /// <summary>
    /// VB has two initializer forms: `As New Foo()` (the constructor call is the As
    /// clause itself) and `As Foo = Create()` (an equals-value initializer).
    /// </summary>
    private static void CollectInitializerCalls(
        AsClauseSyntax? asClause, EqualsValueSyntax? initializer, string ownerId, SemanticModel semanticModel,
        string repoRoot, NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (asClause is AsNewClauseSyntax asNew)
        {
            CallEdges.Collect(asNew.NewExpression, ownerId, semanticModel, repoRoot, registry, edges);
        }

        CallEdges.Collect(initializer?.Value, ownerId, semanticModel, repoRoot, registry, edges);
    }

    /// <summary>
    /// `As Foo` → Foo; `As New Foo()` → Foo. Null when there's no As clause
    /// (implicit Object, or a type character like `name$`) — there's no type
    /// mention in source to point a REFERENCES edge at.
    /// </summary>
    private static TypeSyntax? TypeOf(AsClauseSyntax? clause) => clause switch
    {
        SimpleAsClauseSyntax simple => simple.Type,
        AsNewClauseSyntax { NewExpression: ObjectCreationExpressionSyntax creation } => creation.Type,
        _ => null,
    };

    private static void CollectTypeReference(
        TypeSyntax? typeSyntax, string ownerId, SemanticModel semanticModel, string repoRoot,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (typeSyntax is null) return;

        // GetTypeInfo comes back empty for the type name inside `As New Foo()` (it's
        // part of an object-creation expression, not a standalone type mention);
        // GetSymbolInfo still binds it to the type.
        var type = semanticModel.GetTypeInfo(typeSyntax).Type
            ?? semanticModel.GetSymbolInfo(typeSyntax).Symbol as ITypeSymbol;
        ReferenceEdges.Add(type, typeSyntax, ownerId, repoRoot, registry, edges);
    }
}
