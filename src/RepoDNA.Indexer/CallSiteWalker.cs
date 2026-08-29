using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RepoDNA.Indexer;

/// <summary>
/// Finds CALLS source syntax within a method body: invocations and object
/// creations. Collected as plain SyntaxNode (not ExpressionSyntax) so a
/// constructor's `: base(...)`/`: this(...)` initializer — a
/// ConstructorInitializerSyntax, not an expression — can be added alongside them;
/// SemanticModel.GetSymbolInfo(SyntaxNode) resolves either uniformly.
/// </summary>
internal sealed class CallSiteWalker : CSharpSyntaxWalker
{
    public List<SyntaxNode> CallSites { get; } = new();

    public override void VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        CallSites.Add(node);
        base.VisitInvocationExpression(node);
    }

    public override void VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        CallSites.Add(node);
        base.VisitObjectCreationExpression(node);
    }
}
