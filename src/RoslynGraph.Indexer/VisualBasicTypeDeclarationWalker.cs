using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace RoslynGraph.Indexer;

/// <summary>
/// VB.NET counterpart to <see cref="CSharpTypeDeclarationWalker"/> — see that
/// type's remarks for why members aren't walked here.
/// </summary>
internal sealed class VisualBasicTypeDeclarationWalker : VisualBasicSyntaxWalker
{
    public List<SyntaxNode> TypeDeclarations { get; } = new();

    public override void VisitClassBlock(ClassBlockSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitClassBlock(node);
    }

    public override void VisitStructureBlock(StructureBlockSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitStructureBlock(node);
    }

    // VB Modules are static classes (TypeKind.Module) — home of extension methods,
    // so missing them drops every edge that targets one.
    public override void VisitModuleBlock(ModuleBlockSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitModuleBlock(node);
    }

    public override void VisitInterfaceBlock(InterfaceBlockSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitInterfaceBlock(node);
    }

    public override void VisitEnumBlock(EnumBlockSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitEnumBlock(node);
    }

    public override void VisitDelegateStatement(DelegateStatementSyntax node)
    {
        TypeDeclarations.Add(node);
        base.VisitDelegateStatement(node);
    }
}
