using System.ComponentModel;
using ModelContextProtocol.Server;
using Neo4j.Driver;

namespace RepoDNA.McpServer.Tools;

/// <summary>
/// Thin, read-only query tools over the `:CodeUnit` graph described in
/// `parser.md`. Each tool is a single bounded Cypher query — no arbitrary
/// Cypher is ever accepted from the caller (see DESIGN.md, MCP layer).
/// </summary>
[McpServerToolType]
public sealed class GraphTools(IDriver driver)
{
    private const int DefaultLimit = 25;
    private const int MaxLimit = 100;

    [McpServerTool(Name = "search_symbol")]
    [Description("Find CodeUnit nodes (types, methods, properties, fields, events) by name substring, optionally filtered by kind.")]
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
    [Description("Find methods that call the given method, with the file/line of each call site.")]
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
                r["startLine"].As<int?>())).ToList();
        });
    }

    [McpServerTool(Name = "find_implementations")]
    [Description("Find types that directly implement the given interface.")]
    public async Task<IReadOnlyList<SymbolResult>> FindImplementations(
        [Description("The id of the interface, as returned by search_symbol, e.g. 'MyApp.Services.IOrderService'.")] string interfaceId,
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
    [Description("Get the base types, directly implemented interfaces, and direct subtypes of a type.")]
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

            return new TypeHierarchyResult(ancestors, interfaces, descendants);
        });
    }

    private static SymbolResult ToSymbolResult(IRecord r) => new(
        r["id"].As<string>(),
        r["name"].As<string>(),
        r["kind"].As<string>(),
        r["file"].As<string?>(),
        r["startLine"].As<int?>(),
        r["endLine"].As<int?>(),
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
    IReadOnlyList<SymbolResult> Descendants);
