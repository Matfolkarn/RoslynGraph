using Microsoft.CodeAnalysis;
using RepoDNA.Shared;

namespace RepoDNA.Indexer;

internal sealed class GraphBuildResult
{
    public required List<CodeUnitNode> Nodes { get; init; }
    public required List<CodeUnitEdge> Edges { get; init; }
}

/// <summary>
/// Load/Walk/Resolve stages from parser.md, combined into a single pass per
/// document rather than three separate tree traversals: finds declaration syntax,
/// emits one CodeUnitNode per declaration symbol, and emits edges directly off
/// each symbol as it's visited. Structural edges (CONTAINS/INHERITS/IMPLEMENTS/
/// OVERRIDES) are symbol-only and work for both C# and VB.NET. CALLS and
/// REFERENCES need usage-site syntax (invocation/object-creation expressions,
/// type-mention syntax) and are C#-only for now — see <see cref="CSharpUsageEdges"/>.
/// VB support for those two edge types is a known v1 gap; this repo has no VB
/// source to exercise it against yet.
/// </summary>
internal static class GraphBuilder
{
    internal static readonly SymbolDisplayFormat IdFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    internal static readonly HashSet<MethodKind> LinkableMethodKinds =
    [
        MethodKind.Ordinary,
        MethodKind.Constructor,
        MethodKind.StaticConstructor,
        MethodKind.Destructor,
        MethodKind.Conversion,
        MethodKind.UserDefinedOperator,
        MethodKind.ExplicitInterfaceImplementation,
    ];

    private static readonly Dictionary<string, string> EmptyExtras = new();

    public static async Task<GraphBuildResult> BuildAsync(Solution solution, string repoRoot)
    {
        var registry = new NodeRegistry(IdFormat);
        var edges = new List<CodeUnitEdge>();

        foreach (var project in solution.Projects)
        {
            var projectNode = BuildProjectNode(project, repoRoot);
            registry.Add(projectNode);

            var compilation = await project.GetCompilationAsync();
            if (compilation is null) continue; // project type Roslyn can't compile (shouldn't happen for C#/VB)

            var language = project.Language == LanguageNames.CSharp ? "csharp" : "vbnet";
            var seenTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            foreach (var document in project.Documents)
            {
                if (document.SourceCodeKind != SourceCodeKind.Regular) continue;

                var tree = await document.GetSyntaxTreeAsync();
                if (tree is null) continue;

                var semanticModel = compilation.GetSemanticModel(tree);
                var root = await tree.GetRootAsync();

                foreach (var declSyntax in CollectTypeDeclarationSyntax(root, project.Language))
                {
                    ProcessTypeDeclaration(
                        declSyntax, semanticModel, compilation, project.Language, language, projectNode.Id, repoRoot,
                        seenTypes, registry, edges);
                }
            }
        }

        return new GraphBuildResult { Nodes = registry.Nodes.ToList(), Edges = edges };
    }

    private static void ProcessTypeDeclaration(
        SyntaxNode declSyntax, SemanticModel semanticModel, Compilation compilation, string projectLanguage,
        string language, string projectId, string repoRoot, HashSet<INamedTypeSymbol> seenTypes,
        NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (semanticModel.GetDeclaredSymbol(declSyntax) is not INamedTypeSymbol rawSymbol) return;
        var typeSymbol = (INamedTypeSymbol)rawSymbol.OriginalDefinition;

        // Partial type already emitted from another file — its member list (via
        // GetMembers() below) already reflects all files.
        if (!seenTypes.Add(typeSymbol)) return;

        var typeExtras = new Dictionary<string, string>
        {
            ["typeKind"] = typeSymbol.TypeKind.ToString(),
            ["namespace"] = typeSymbol.ContainingNamespace is { IsGlobalNamespace: false } ns
                ? ns.ToDisplayString()
                : string.Empty,
        };
        var typeId = BuildAndRegister(typeSymbol, "Type", language, repoRoot, typeExtras, registry);

        var containerId = typeSymbol.ContainingType is { } containingType
            ? containingType.OriginalDefinition.ToDisplayString(IdFormat)
            : projectId;
        edges.Add(new CodeUnitEdge("CONTAINS", containerId, typeId));

        if (typeSymbol.BaseType is { SpecialType: not SpecialType.System_Object } baseType)
        {
            edges.Add(new CodeUnitEdge("INHERITS", typeId, registry.ResolveTargetId(baseType, "Type")));
        }

        foreach (var iface in typeSymbol.Interfaces)
        {
            edges.Add(new CodeUnitEdge("IMPLEMENTS", typeId, registry.ResolveTargetId(iface, "Type")));
        }

        foreach (var member in typeSymbol.GetMembers())
        {
            if (member.IsImplicitlyDeclared) continue;
            ProcessMember(member, typeId, language, projectLanguage, compilation, repoRoot, registry, edges);
        }
    }

    // Takes a Compilation, not the caller's per-document SemanticModel: GetMembers()
    // returns every member regardless of which file declared it (partial types), so
    // a member's own syntax tree may differ from the type declaration's — CSharpUsageEdges
    // resolves the correct SemanticModel per member from this Compilation instead of
    // reusing a possibly-mismatched one (mismatched SemanticModel/tree throws in Roslyn).
    private static void ProcessMember(
        ISymbol member, string typeId, string language, string projectLanguage, Compilation compilation,
        string repoRoot, NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        switch (member)
        {
            case IMethodSymbol method when LinkableMethodKinds.Contains(method.MethodKind):
            {
                var methodId = BuildAndRegister(method, "Method", language, repoRoot, BuildMethodExtras(method), registry);
                edges.Add(new CodeUnitEdge("CONTAINS", typeId, methodId));

                if (method.OverriddenMethod is { } overridden)
                {
                    edges.Add(new CodeUnitEdge("OVERRIDES", methodId, registry.ResolveTargetId(overridden, "Method")));
                }

                if (projectLanguage == LanguageNames.CSharp)
                {
                    CSharpUsageEdges.CollectForMethod(method, methodId, compilation, repoRoot, registry, edges);
                }

                break;
            }

            case IPropertySymbol property:
            {
                var propertyId = BuildAndRegister(
                    property, "Property", language, repoRoot, BuildTypedMemberExtras(property.Type), registry);
                edges.Add(new CodeUnitEdge("CONTAINS", typeId, propertyId));

                if (projectLanguage == LanguageNames.CSharp)
                {
                    CSharpUsageEdges.CollectForProperty(property, propertyId, compilation, repoRoot, registry, edges);
                }

                break;
            }

            case IFieldSymbol field:
            {
                var fieldId = BuildAndRegister(
                    field, "Field", language, repoRoot, BuildTypedMemberExtras(field.Type), registry);
                edges.Add(new CodeUnitEdge("CONTAINS", typeId, fieldId));

                if (projectLanguage == LanguageNames.CSharp)
                {
                    CSharpUsageEdges.CollectForField(field, fieldId, compilation, repoRoot, registry, edges);
                }

                break;
            }

            case IEventSymbol evt:
            {
                var eventId = BuildAndRegister(evt, "Event", language, repoRoot, EmptyExtras, registry);
                edges.Add(new CodeUnitEdge("CONTAINS", typeId, eventId));
                break;
            }
        }
    }

    private static List<SyntaxNode> CollectTypeDeclarationSyntax(SyntaxNode root, string language)
    {
        if (language == LanguageNames.CSharp)
        {
            var walker = new CSharpTypeDeclarationWalker();
            walker.Visit(root);
            return walker.TypeDeclarations;
        }

        var vbWalker = new VisualBasicTypeDeclarationWalker();
        vbWalker.Visit(root);
        return vbWalker.TypeDeclarations;
    }

    private static CodeUnitNode BuildProjectNode(Project project, string repoRoot) => new()
    {
        Id = project.AssemblyName,
        Name = project.Name,
        Kind = "Project",
        Language = project.Language == LanguageNames.CSharp ? "csharp" : "vbnet",
        File = RelativizePath(repoRoot, project.FilePath),
    };

    private static Dictionary<string, string> BuildMethodExtras(IMethodSymbol method)
    {
        var extra = new Dictionary<string, string> { ["methodKind"] = method.MethodKind.ToString() };
        var returnType = TryFormatType(method.ReturnType);
        if (returnType is not null) extra["returnType"] = returnType;
        return extra;
    }

    private static Dictionary<string, string> BuildTypedMemberExtras(ITypeSymbol type)
    {
        var extra = new Dictionary<string, string>();
        var formatted = TryFormatType(type);
        if (formatted is not null) extra["type"] = formatted;
        return extra;
    }

    private static string? TryFormatType(ITypeSymbol type) =>
        type is IErrorTypeSymbol ? null : type.OriginalDefinition.ToDisplayString(IdFormat);

    private static string BuildAndRegister(
        ISymbol symbol, string kind, string language, string repoRoot,
        IReadOnlyDictionary<string, string> extra, NodeRegistry registry)
    {
        var node = BuildMemberNode(symbol, kind, language, repoRoot, extra);
        registry.Add(node);
        return node.Id;
    }

    private static CodeUnitNode BuildMemberNode(
        ISymbol symbol, string kind, string language, string repoRoot, IReadOnlyDictionary<string, string> extra)
    {
        var locations = symbol.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax().GetLocation())
            .Where(l => l.IsInSource)
            .ToList();

        string? file = null;
        int? start = null;
        int? end = null;
        List<CodeLocation>? locationList = null;

        if (locations.Count == 1)
        {
            var span = locations[0].GetLineSpan();
            file = RelativizePath(repoRoot, locations[0].SourceTree?.FilePath);
            start = span.StartLinePosition.Line;
            end = span.EndLinePosition.Line;
        }
        else if (locations.Count > 1)
        {
            locationList = locations.Select(l =>
            {
                var span = l.GetLineSpan();
                return new CodeLocation(
                    RelativizePath(repoRoot, l.SourceTree?.FilePath),
                    span.StartLinePosition.Line,
                    span.EndLinePosition.Line);
            }).ToList();
        }

        return new CodeUnitNode
        {
            Id = symbol.OriginalDefinition.ToDisplayString(IdFormat),
            Name = symbol.Name,
            Kind = kind,
            Language = language,
            Accessibility = symbol.DeclaredAccessibility.ToString(),
            File = file,
            StartLine = start,
            EndLine = end,
            Locations = locationList,
            ExtraProperties = extra,
        };
    }

    internal static string RelativizePath(string repoRoot, string? absolutePath) =>
        string.IsNullOrEmpty(absolutePath) ? string.Empty : Path.GetRelativePath(repoRoot, absolutePath).Replace('\\', '/');
}
