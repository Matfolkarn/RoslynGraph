using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynGraph.Indexer;

/// <summary>
/// Finds type-declaration syntax nodes (classes/structs/interfaces/enums/records/
/// delegates), including nested ones. Members are read off the resolved symbol
/// (INamedTypeSymbol.GetMembers()) rather than walked further, so partial types
/// don't get their members double- or under-counted depending on which file the
/// walker happens to visit first — see "Partial types/methods" in parser.md.
/// </summary>
internal sealed class CSharpTypeDeclarationWalker : CSharpSyntaxWalker
{
    public List<SyntaxNode> TypeDeclarations { get; } = new();

    public override void VisitClassDeclaration(ClassDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitClassDeclaration(node);
    }

    public override void VisitStructDeclaration(StructDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitStructDeclaration(node);
    }

    public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitInterfaceDeclaration(node);
    }

    public override void VisitEnumDeclaration(EnumDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitEnumDeclaration(node);
    }

    public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitRecordDeclaration(node);
    }

    public override void VisitDelegateDeclaration(DelegateDeclarationSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitDelegateDeclaration(node);
    }
}
