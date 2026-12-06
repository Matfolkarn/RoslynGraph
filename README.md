# RoslynGraph

Turns a C# or VB.NET codebase into a graph of its structure and exposes that
graph to AI agents over [MCP](https://modelcontextprotocol.io), so an agent can
answer questions like *"who calls this method?"* or *"what implements this
interface?"* exactly, instead of grepping through source files.

> RoslynGraph is an independent project built on the open-source
> [Roslyn](https://github.com/dotnet/roslyn) compiler platform. It is not
> affiliated with or endorsed by Microsoft.

- **Indexer** — uses Roslyn (the C#/VB compiler) to load a solution and write
  its types, members, calls, references, inheritance and interface
  implementations into Neo4j. Because it uses the compiler's own semantic
  model, overloads, extension methods, VB calls without parentheses, operators,
  partial classes and Razor components resolve to the exact symbol.
- **MCP server** — exposes read-only, bounded query tools over that graph:
  `search_symbol`, `find_callers`, `find_implementations`, `get_type_hierarchy`.

## Status

Structural indexing (v1) and the MCP tools (v2) work and are verified against
the included fixtures and the [eShopOnWeb](https://github.com/dotnet-architecture/eShopOnWeb)
sample. Natural-language search over LLM-written summaries (v3) is planned but
not started.

- [`SUPPORT.md`](SUPPORT.md) — what's supported, per language, and known gaps
- [`STATUS.md`](STATUS.md) — how it's built and current state
- [`DESIGN.md`](DESIGN.md) — design decisions and roadmap
- [`parser.md`](parser.md) — graph schema (nodes, edges, ids)

## Requirements

- .NET 8 SDK
- Neo4j 5 (Community Edition is enough), e.g. via Docker
- A solution (`.sln`) that restores and builds

## Quick start

```bash
# 1. Start Neo4j. Choose your own password; keep ports on localhost.
export ROSLYNGRAPH_NEO4J_PASSWORD='<your-password>'
docker run -d --name roslyngraph-neo4j -p 127.0.0.1:7474:7474 -p 127.0.0.1:7687:7687 \
  -e NEO4J_AUTH="neo4j/$ROSLYNGRAPH_NEO4J_PASSWORD" neo4j:5-community

# 2. Index a solution (restore it first — unresolved packages are fatal).
dotnet restore path/to/YourApp.sln
dotnet run --project src/RoslynGraph.Indexer -- path/to/YourApp.sln

# Or, without Neo4j: print the edges it would write.
dotnet run --project src/RoslynGraph.Indexer -- --dry-run fixtures/CsFixture/CsFixture.sln
```

Indexer options: `--dry-run` (print instead of writing), `--allow-errors`
(index even if the solution has compile errors).

Connection settings come from `ROSLYNGRAPH_NEO4J_PASSWORD` (required),
`ROSLYNGRAPH_NEO4J_URI` (default `bolt://localhost:7687`) and `ROSLYNGRAPH_NEO4J_USER`
(default `neo4j`).

## Connecting an agent

The MCP server speaks stdio. Register it with your MCP client; for clients that
use the common `mcpServers` JSON config:

```json
{
  "mcpServers": {
    "roslyngraph": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/RoslynGraph/src/RoslynGraph.McpServer"],
      "env": { "ROSLYNGRAPH_NEO4J_PASSWORD": "<your-password>" }
    }
  }
}
```

## License

[Apache License 2.0](LICENSE)
