using System.ComponentModel;
using ModelContextProtocol.Server;
using Neo4j.Driver;

namespace RoslynGraph.McpServer.Tools;

/// <summary>
/// Thin, read-only query tools over the `:CodeUnit` graph described in
/// `parser.md`. Each tool is a single bounded Cypher query — no arbitrary
/// Cypher is ever accepted from the caller (see DESIGN.md, MCP layer).
///
/// Line numbers: the graph stores them 0-based (Roslyn's convention); every
/// result converts to 1-based on the way out (<see cref="ToOneBased"/>), per
/// parser.md, so an agent or editor can open the line as-is.
/// </summary>
[McpServerToolType]
public sealed class GraphTools(IDriver driver)
{
    private const int DefaultLimit = 25;
    private const int MaxLimit = 100;

    [McpServerTool(Name = "search_symbol")]
    [Description("Find CodeUnit nodes (types, methods, properties, fields, events) by name substring, optionally filtered by kind. Returns file and 1-based start/end lines; external (library) symbols have none.")]
    public async Task<IReadOnlyList<SymbolResult>> SearchSymbol(
        [Description("Substring to match against the symbol's simple name, case-insensitive.")] string query,
        [Description("Optional exact kind filter: Project, Type, Method, Property, Field, Event.")] string? kind = null,
        [Description("Maximum results to return (capped at 100).")] int limit = DefaultLimit)
    {
        var effectiveLimit = Math.Clamp(limit, 1, MaxLimit);

        await using var session = driver.AsyncSession();
        return await session.ExecuteReadAsync(async tx =>
        {
            var cursor = await tx.RunAsync(
                """
                MATCH (n:CodeUnit)
                WHERE toLower(n.name) CONTAINS toLower($query)
                  AND ($kind IS NULL OR n.kind = $kind)
                RETURN n.id AS id, n.name AS name, n.kind AS kind,
                       n.file AS file, n.startLine AS startLine, n.endLine AS endLine,
                       coalesce(n.external, false) AS external
                ORDER BY n.name
                LIMIT $limit
                """,
                new { query, kind, limit = effectiveLimit });

            var records = await cursor.ToListAsync();
            return (IReadOnlyList<SymbolResult>)records.Select(ToSymbolResult).ToList();
        });
    }

    [McpServerTool(Name = "find_callers")]
    [Description("Find code that calls the given method, with the file/line (1-based) of each call site. Callers are usually methods, but can also be properties (calls in a getter/setter or initializer) or fields (calls in an initializer); callerKind says which.")]
    public async Task<IReadOnlyList<CallSiteResult>> FindCallers(
        [Description("The id of the target method, as returned by search_symbol, e.g. 'MyApp.Services.OrderService.PlaceOrder(int, string)'.")] string methodId,
        [Description("Maximum results to return (capped at 100).")] int limit = DefaultLimit)
    {
        var effectiveLimit = Math.Clamp(limit, 1, MaxLimit);

        await using var session = driver.AsyncSession();
        return await session.ExecuteReadAsync(async tx =>
        {
            var cursor = await tx.RunAsync(
                """
                MATCH (caller:CodeUnit)-[call:CALLS]->(callee:CodeUnit {id: $methodId})
                RETURN caller.id AS callerId, caller.name AS callerName, caller.kind AS callerKind,
                       call.file AS file, call.startLine AS startLine
                LIMIT $limit
                """,
                new { methodId, limit = effectiveLimit });

            var records = await cursor.ToListAsync();
            return (IReadOnlyList<CallSiteResult>)records.Select(r => new CallSiteResult(
                r["callerId"].As<string>(),
                r["callerName"].As<string>(),
                r["callerKind"].As<string>(),
                r["file"].As<string?>(),
                ToOneBased(r["startLine"].As<int?>()))).ToList();
        });
    }

    [McpServerTool(Name = "find_implementations")]
    [Description("Find what implements an interface or an interface member. Pass an interface id to get the types that directly implement it, or an interface method/property/event id to get the members that implement it (including explicit implementations and ones inherited from a base class).")]
    public async Task<IReadOnlyList<SymbolResult>> FindImplementations(
        [Description("The id of the interface or interface member, as returned by search_symbol, e.g. 'MyApp.Services.IOrderService' or 'MyApp.Services.IOrderService.PlaceOrder(int, string)'.")] string interfaceId,
        [Description("Maximum results to return (capped at 100).")] int limit = DefaultLimit)
    {
        var effectiveLimit = Math.Clamp(limit, 1, MaxLimit);

        await using var session = driver.AsyncSession();
        return await session.ExecuteReadAsync(async tx =>
        {
            var cursor = await tx.RunAsync(
                """
                MATCH (impl:CodeUnit)-[:IMPLEMENTS]->(iface:CodeUnit {id: $interfaceId})
                RETURN impl.id AS id, impl.name AS name, impl.kind AS kind,
                       impl.file AS file, impl.startLine AS startLine, impl.endLine AS endLine,
                       coalesce(impl.external, false) AS external
                LIMIT $limit
                """,
                new { interfaceId, limit = effectiveLimit });

            var records = await cursor.ToListAsync();
            return (IReadOnlyList<SymbolResult>)records.Select(ToSymbolResult).ToList();
        });
    }

    [McpServerTool(Name = "get_type_hierarchy")]
    [Description("Get a type's base types, the interfaces it declares directly, the interfaces it gets indirectly (through base classes or interface inheritance), and its direct subtypes.")]
    public async Task<TypeHierarchyResult> GetTypeHierarchy(
        [Description("The id of the type, as returned by search_symbol, e.g. 'MyApp.Services.OrderService'.")] string typeId)
    {
        await using var session = driver.AsyncSession();
        return await session.ExecuteReadAsync(async tx =>
        {
            var ancestorsCursor = await tx.RunAsync(
                """
                MATCH (t:CodeUnit {id: $typeId})-[:INHERITS*]->(ancestor:CodeUnit)
                RETURN DISTINCT ancestor.id AS id, ancestor.name AS name, ancestor.kind AS kind,
                       ancestor.file AS file, ancestor.startLine AS startLine, ancestor.endLine AS endLine,
                       coalesce(ancestor.external, false) AS external
                """,
                new { typeId });
            var ancestors = (await ancestorsCursor.ToListAsync()).Select(ToSymbolResult).ToList();

            var descendantsCursor = await tx.RunAsync(
                """
                MATCH (t:CodeUnit {id: $typeId})<-[:INHERITS]-(descendant:CodeUnit)
                RETURN descendant.id AS id, descendant.name AS name, descendant.kind AS kind,
                       descendant.file AS file, descendant.startLine AS startLine, descendant.endLine AS endLine,
                       coalesce(descendant.external, false) AS external
                """,
                new { typeId });
            var descendants = (await descendantsCursor.ToListAsync()).Select(ToSymbolResult).ToList();

            var interfacesCursor = await tx.RunAsync(
                """
                MATCH (t:CodeUnit {id: $typeId})-[:IMPLEMENTS]->(iface:CodeUnit)
                RETURN iface.id AS id, iface.name AS name, iface.kind AS kind,
                       iface.file AS file, iface.startLine AS startLine, iface.endLine AS endLine,
                       coalesce(iface.external, false) AS external
                """,
                new { typeId });
            var interfaces = (await interfacesCursor.ToListAsync()).Select(ToSymbolResult).ToList();

            // Through a base class (`INHERITS*0..` then IMPLEMENTS) and/or interface
            // inheritance (trailing `IMPLEMENTS*0..`: an interface's IMPLEMENTS edges
            // are its base interfaces). Paths only ever leave Type nodes, so
            // member-level IMPLEMENTS edges can't leak in.
            var inheritedCursor = await tx.RunAsync(
                """
                MATCH (t:CodeUnit {id: $typeId})-[:INHERITS*0..]->(:Type)-[:IMPLEMENTS]->(:Type)-[:IMPLEMENTS*0..]->(iface:Type)
                WHERE NOT (t)-[:IMPLEMENTS]->(iface)
                RETURN DISTINCT iface.id AS id, iface.name AS name, iface.kind AS kind,
                       iface.file AS file, iface.startLine AS startLine, iface.endLine AS endLine,
                       coalesce(iface.external, false) AS external
                """,
                new { typeId });
            var inheritedInterfaces = (await inheritedCursor.ToListAsync()).Select(ToSymbolResult).ToList();

            return new TypeHierarchyResult(ancestors, interfaces, inheritedInterfaces, descendants);
        });
    }

    private static int? ToOneBased(int? zeroBasedLine) => zeroBasedLine + 1;

    private static SymbolResult ToSymbolResult(IRecord r) => new(
        r["id"].As<string>(),
        r["name"].As<string>(),
        r["kind"].As<string>(),
        r["file"].As<string?>(),
        ToOneBased(r["startLine"].As<int?>()),
        ToOneBased(r["endLine"].As<int?>()),
        r["external"].As<bool>());
}

public sealed record SymbolResult(
    string Id,
    string Name,
    string Kind,
    string? File,
    int? StartLine,
    int? EndLine,
    bool External);

public sealed record CallSiteResult(
    string CallerId,
    string CallerName,
    string CallerKind,
    string? File,
    int? StartLine);

public sealed record TypeHierarchyResult(
    IReadOnlyList<SymbolResult> Ancestors,
    IReadOnlyList<SymbolResult> Interfaces,
    IReadOnlyList<SymbolResult> InheritedInterfaces,
    IReadOnlyList<SymbolResult> Descendants);
