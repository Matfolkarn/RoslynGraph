using Microsoft.CodeAnalysis;
using RoslynGraph.Shared;
using CS = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace RoslynGraph.Indexer;

internal sealed class GraphBuildResult
{
    public required List<CodeUnitNode> Nodes { get; init; }
    public required List<CodeUnitEdge> Edges { get; init; }

    /// <summary>Compile errors in the solution's own source files, across all projects.</summary>
    public required int SourceErrorCount { get; init; }
}

/// <summary>
/// Load/Walk/Resolve stages from parser.md, combined into a single pass per
/// document rather than three separate tree traversals: finds declaration syntax,
/// emits one CodeUnitNode per declaration symbol, and emits edges directly off
/// each symbol as it's visited. Structural edges (CONTAINS/INHERITS/IMPLEMENTS/
/// OVERRIDES) are symbol-only and work for both C# and VB.NET. CALLS and
/// REFERENCES need per-language usage-site handling — see
/// <see cref="CSharpUsageEdges"/> and <see cref="VisualBasicUsageEdges"/>
/// (exercised by fixtures/VbFixture).
/// </summary>
internal static class GraphBuilder
{
    internal static readonly SymbolDisplayFormat IdFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        // IncludeExplicitInterface: `void ISaver.Save(Order)` and a public
        // `Save(Order)` on the same class are different members and need different
        // ids — without it both render as `DualSaver.Save(Order)` and collapse.
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeExplicitInterface,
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
        MethodKind.DeclareMethod, // VB `Declare Function ... Lib "x"` (P/Invoke)
    ];

    private static readonly Dictionary<string, string> EmptyExtras = new();

    public static async Task<GraphBuildResult> BuildAsync(Solution solution, string repoRoot)
    {
        var registry = new NodeRegistry(IdFormat);
        var edges = new List<CodeUnitEdge>();
        var sourceErrorCount = 0;

        foreach (var project in solution.Projects)
        {
            var projectNode = BuildProjectNode(project, repoRoot);
            registry.Add(projectNode);

            var compilation = await project.GetCompilationAsync();
            if (compilation is null) continue; // project type Roslyn can't compile (shouldn't happen for C#/VB)

            sourceErrorCount += ReportCompilationErrors(project, compilation);

            var language = project.Language == LanguageNames.CSharp ? "csharp" : "vbnet";
            var seenTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

            // Hand-written documents, then source-generator output (Razor components,
            // Regex/LoggerMessage generators, ...). The compilation already contains
            // the generated trees, so symbols in them resolve and edges point at
            // them; without walking them too, those edges dangle.
            var generatedDocuments = (await project.GetSourceGeneratedDocumentsAsync()).ToList();
            foreach (var generated in generatedDocuments)
            {
                if (await generated.GetSyntaxTreeAsync() is { } generatedTree) registry.MarkGenerated(generatedTree);
            }

            foreach (var document in project.Documents.Where(d => d.SourceCodeKind == SourceCodeKind.Regular)
                         .Concat<Document>(generatedDocuments))
            {
                var tree = await document.GetSyntaxTreeAsync();
                if (tree is null || !compilation.ContainsSyntaxTree(tree)) continue;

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

        // Distinct: a member IMPLEMENTS edge for an inherited implementation is found
        // from every type that inherits it. Usage edges dedupe on (from, to, file,
        // line), which is exactly the writer's MERGE key, so nothing real is lost.
        return new GraphBuildResult
        {
            Nodes = registry.Nodes.ToList(),
            Edges = edges.Distinct().ToList(),
            SourceErrorCount = sourceErrorCount,
        };
    }

    /// <summary>
    /// Unresolved references (unrestored NuGet packages, a project reference the
    /// workspace failed to load) don't stop Roslyn — the affected symbols just bind
    /// to error types, which silently become bogus external stub nodes or missing
    /// CALLS edges. Prints every error and returns how many are in the solution's
    /// own source files; the caller treats those as fatal by default.
    ///
    /// Errors outside source files are reported but not counted. In practice that's
    /// VB's built-in `My` template, which MSBuildWorkspace fails to compile in every
    /// VB project (root cause unknown; `dotnet build` is fine). Counting those would
    /// make every VB solution fail. User code that actually touches `My.*` still
    /// fails in its own source file, so it's still caught.
    /// </summary>
    private static int ReportCompilationErrors(Project project, Compilation compilation)
    {
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (errors.Count == 0) return 0;

        var inSource = errors.Where(IsInSourceFile).ToList();
        var outside = errors.Where(e => !IsInSourceFile(e)).ToList();

        Console.Error.WriteLine(
            $"[compile] {project.Name}: {inSource.Count} error(s) in source files, {outside.Count} outside them (not counted). First few:");
        foreach (var error in inSource.Take(5).Concat(outside.Take(2)))
        {
            Console.Error.WriteLine($"  {error}");
        }

        return inSource.Count;

        static bool IsInSourceFile(Diagnostic d) =>
            d.Location.IsInSource && !string.IsNullOrEmpty(d.Location.SourceTree?.FilePath);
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

        // Implicit bases (every class/struct/enum/delegate has one) carry no
        // information, so they're not edges — same reasoning as System.Object.
        if (typeSymbol.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType
                or SpecialType.System_Enum or SpecialType.System_MulticastDelegate) } baseType)
        {
            edges.Add(new CodeUnitEdge("INHERITS", typeId, registry.ResolveTargetId(baseType, "Type")));
        }

        foreach (var iface in typeSymbol.Interfaces)
        {
            edges.Add(new CodeUnitEdge("IMPLEMENTS", typeId, registry.ResolveTargetId(iface, "Type")));
        }

        foreach (var member in typeSymbol.GetMembers())
        {
            if (member.IsImplicitlyDeclared && !IsImplicitDefaultConstructor(member)) continue;
            ProcessMember(member, typeId, language, projectLanguage, compilation, repoRoot, registry, edges);
        }

        EmitMemberImplementsEdges(typeSymbol, registry, edges);
    }

    /// <summary>
    /// The compiler-generated `new Foo()` constructor of a class with no declared
    /// constructor. Unlike other generated members (record Equals, etc.) it's the
    /// target of real, written call sites — `new Foo()`, a derived `: base()` — so
    /// it gets a node; otherwise those CALLS land on an `external` stub for what is
    /// in-solution code.
    /// </summary>
    private static bool IsImplicitDefaultConstructor(ISymbol member) =>
        member is IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false, Parameters.Length: 0 };

    /// <summary>
    /// Member-level IMPLEMENTS: method/property/event → the interface member it
    /// implements, so "who implements IOrderService.PlaceOrder()" is one hop. Covers
    /// implicit (matching name) and explicit (`IFoo.Bar` / VB `Implements`)
    /// implementations, and implementations inherited from a base class that doesn't
    /// itself implement the interface — which is why it asks the type
    /// (FindImplementationForInterfaceMember) instead of reading each member.
    /// </summary>
    private static void EmitMemberImplementsEdges(
        INamedTypeSymbol typeSymbol, NodeRegistry registry, List<CodeUnitEdge> edges)
    {
        if (typeSymbol.TypeKind == TypeKind.Interface) return;

        foreach (var iface in typeSymbol.AllInterfaces)
        {
            foreach (var ifaceMember in iface.GetMembers())
            {
                var kind = ifaceMember switch
                {
                    // Accessors are skipped: the property/event itself gets the edge.
                    IMethodSymbol { MethodKind: MethodKind.Ordinary } => "Method",
                    IPropertySymbol => "Property",
                    IEventSymbol => "Event",
                    _ => null,
                };
                if (kind is null) continue;

                // Must be a node: in source, written by hand (not record/compiler
                // generated), and for methods a kind that gets a node at all.
                var impl = typeSymbol.FindImplementationForInterfaceMember(ifaceMember);
                if (impl is null || impl.IsImplicitlyDeclared || impl.DeclaringSyntaxReferences.Length == 0) continue;
                if (impl is IMethodSymbol implMethod && !LinkableMethodKinds.Contains(implMethod.MethodKind)) continue;

                edges.Add(new CodeUnitEdge(
                    "IMPLEMENTS",
                    impl.OriginalDefinition.ToDisplayString(IdFormat),
                    registry.ResolveTargetId(ifaceMember, kind)));
            }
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
                else if (projectLanguage == LanguageNames.VisualBasic)
                {
                    VisualBasicUsageEdges.CollectForMethod(method, methodId, compilation, repoRoot, registry, edges);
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
                else if (projectLanguage == LanguageNames.VisualBasic)
                {
                    VisualBasicUsageEdges.CollectForProperty(property, propertyId, compilation, repoRoot, registry, edges);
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
                else if (projectLanguage == LanguageNames.VisualBasic)
                {
                    VisualBasicUsageEdges.CollectForField(field, fieldId, compilation, repoRoot, registry, edges);
                }

                break;
            }

            case IEventSymbol evt:
            {
                var eventId = BuildAndRegister(evt, "Event", language, repoRoot, EmptyExtras, registry);
                edges.Add(new CodeUnitEdge("CONTAINS", typeId, eventId));

                if (projectLanguage == LanguageNames.CSharp)
                {
                    CSharpUsageEdges.CollectForEvent(evt, eventId, compilation, repoRoot, registry, edges);
                }
                else if (projectLanguage == LanguageNames.VisualBasic)
                {
                    VisualBasicUsageEdges.CollectForEvent(evt, eventId, compilation, repoRoot, registry, edges);
                }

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
        if (method.IsImplicitlyDeclared) extra["implicit"] = "true"; // generated, no syntax of its own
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
        var node = BuildMemberNode(symbol, kind, language, repoRoot, extra, registry);
        registry.Add(node);
        return node.Id;
    }

    private static CodeUnitNode BuildMemberNode(
        ISymbol symbol, string kind, string language, string repoRoot, IReadOnlyDictionary<string, string> extra,
        NodeRegistry registry)
    {
        var locations = symbol.DeclaringSyntaxReferences
            .Select(r => DeclarationExtent(symbol, r.GetSyntax()).GetLocation())
            .Where(l => l.IsInSource)
            .ToList();

        // Implicit members have no syntax; Roslyn locates them at their type's name.
        if (locations.Count == 0)
        {
            locations = symbol.Locations.Where(l => l.IsInSource).ToList();
        }

        string? file = null;
        int? start = null;
        int? end = null;
        List<CodeLocation>? locationList = null;

        if (locations.Count == 1)
        {
            var span = UserFacingSpan(locations[0]);
            file = RelativizePath(repoRoot, span.Path);
            start = span.StartLinePosition.Line;
            end = span.EndLinePosition.Line;
        }
        else if (locations.Count > 1)
        {
            locationList = locations.Select(l =>
            {
                var span = UserFacingSpan(l);
                return new CodeLocation(
                    RelativizePath(repoRoot, span.Path),
                    span.StartLinePosition.Line,
                    span.EndLinePosition.Line);
            }).ToList();
        }

        // Purely generator-written (a Razor component's class, its BuildRenderTree):
        // flag it so queries can tell it apart. A method from a Razor `@code` block
        // maps back to the .razor file, so it counts as user-written and isn't flagged.
        if (locations.Count > 0 && locations.All(l => IsGeneratorPlumbing(l, registry)))
        {
            extra = new Dictionary<string, string>(extra) { ["generated"] = "true" };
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

    /// <summary>
    /// The syntax spanning a declaration's whole extent. C# declaring syntax mostly
    /// already does (primary constructors aside); VB's is only the header statement (`Class Foo`, `Sub Bar()`), one line
    /// long, so startLine/endLine would both be the header. The full extent is the
    /// enclosing block (`Class ... End Class`). Abstract/interface/auto members have
    /// no block and stay as their single header line, which is their full extent.
    /// </summary>
    private static SyntaxNode DeclarationExtent(ISymbol symbol, SyntaxNode syntax) => syntax switch
    {
        // A C# primary constructor's declaring syntax is its whole type; its own
        // extent is just the `(string name, ...)` parameter list on the header.
        CS.TypeDeclarationSyntax { ParameterList: { } parameters } when symbol is IMethodSymbol => parameters,
        VB.TypeStatementSyntax { Parent: VB.TypeBlockSyntax block } => block,
        VB.EnumStatementSyntax { Parent: VB.EnumBlockSyntax block } => block,
        // Property/event statements derive from MethodBaseSyntax, but their blocks
        // aren't MethodBlockBaseSyntax — match them before the general method case.
        VB.PropertyStatementSyntax { Parent: VB.PropertyBlockSyntax block } => block,
        VB.EventStatementSyntax { Parent: VB.EventBlockSyntax block } => block,
        VB.MethodBaseSyntax { Parent: VB.MethodBlockBaseSyntax block } => block,
        _ => syntax,
    };

    /// <summary>
    /// Where a location points for a person reading the code: through a `#line`
    /// mapping if there is one (generated Razor code maps the parts the user wrote
    /// back to the .razor/.cshtml file), otherwise the file itself.
    /// </summary>
    private static FileLinePositionSpan UserFacingSpan(Location location)
    {
        var mapped = location.GetMappedLineSpan();
        return mapped.HasMappedPath ? mapped : location.GetLineSpan();
    }

    /// <summary>
    /// In a source-generated file and not mapped back to user source — code the
    /// generator wrote, like Razor's `__builder.OpenElement(...)` render calls.
    /// </summary>
    private static bool IsGeneratorPlumbing(Location location, NodeRegistry registry) =>
        registry.IsGenerated(location.SourceTree) && !location.GetMappedLineSpan().HasMappedPath;

    /// <summary>
    /// File/line for a CALLS or REFERENCES edge at <paramref name="site"/>, or false
    /// when the site is generator plumbing: those edges are dropped, since nobody
    /// wrote that call and it would swamp the real ones (Razor's render-tree calls
    /// alone doubled eShopOnWeb's CALLS). Sites the user wrote inside a .razor/.cshtml
    /// file report that file and line.
    /// </summary>
    internal static bool TryGetUsageSite(
        SyntaxNode site, string repoRoot, NodeRegistry registry, out string file, out int line)
    {
        var location = site.GetLocation();
        if (IsGeneratorPlumbing(location, registry))
        {
            file = string.Empty;
            line = 0;
            return false;
        }

        var span = UserFacingSpan(location);
        file = RelativizePath(repoRoot, span.Path);
        line = span.StartLinePosition.Line;
        return true;
    }

    internal static string RelativizePath(string repoRoot, string? absolutePath) =>
        string.IsNullOrEmpty(absolutePath) ? string.Empty : Path.GetRelativePath(repoRoot, absolutePath).Replace('\\', '/');
}
