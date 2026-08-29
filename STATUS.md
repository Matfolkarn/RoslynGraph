# repoDNA — Implementation Status

What's actually built vs. what `DESIGN.md`/`parser.md` describe, as of this
writing. `DESIGN.md` is the why, `parser.md` is the target spec, this file is
the current state of the build.

## Indexer (`src/RepoDNA.Indexer`)

Implements all four pipeline stages from `parser.md` in a single pass per
document (Walk and Resolve share one syntax-tree traversal rather than two,
for cost reasons — see `GraphBuilder.cs` remarks).

- **Load** (`SolutionIndexer.cs`) — opens a `.sln` via `MSBuildWorkspace`.
  Kept out of `Program.cs` deliberately: `MSBuildLocator.RegisterDefaults()`
  must run before any method referencing MSBuild/workspace types is
  JIT-compiled, and `Program.cs`'s top-level statements *are* `Main` — so
  `Main` only calls `RegisterDefaults()` and then dispatches into this class.
- **Walk** (`GraphBuilder.cs`, `CSharpTypeDeclarationWalker.cs`,
  `VisualBasicTypeDeclarationWalker.cs`) — finds type-declaration syntax per
  document, resolves each to its symbol, dedupes partials via
  `symbol.OriginalDefinition`, and reads members off
  `INamedTypeSymbol.GetMembers()` rather than continuing the syntax walk (so
  a partial type's member list is complete regardless of which file is
  visited first). Emits one `CodeUnitNode` per `Project`/`Type`/`Method`/
  `Property`/`Field`/`Event`, with the `id` format, `typeKind`/`namespace`/
  `methodKind`/`returnType`/`type` extras, and `locations` (for partials) all
  matching `parser.md`.
- **Resolve** (`GraphBuilder.cs`, `CSharpUsageEdges.cs`, `NodeRegistry.cs`,
  `CallSiteWalker.cs`) — emits all six edge types:
  - `CONTAINS`/`INHERITS`/`IMPLEMENTS`/`OVERRIDES` — computed directly off
    each symbol (`ContainingType`, `BaseType`, `Interfaces`,
    `OverriddenMethod`). Works for both C# and VB.NET, since it's
    symbol-only.
  - `CALLS`/`REFERENCES` — need usage-site syntax (invocation/object-creation
    expressions; parameter/return/field/property type-mention syntax) and
    are **C#-only** right now (see Gaps below).
  - `NodeRegistry` lazily creates external stub nodes (`external: true`, no
    location) the first time an edge targets a BCL/NuGet symbol with no
    source in the solution, per `parser.md`.
- **Write** (`Neo4jWriter.cs`) — batches nodes/edges via `UNWIND`, `MERGE`s on
  `CodeUnit.id`. Structural edges `MERGE` on `(from)-[:TYPE]->(to)` (one per
  pair, idempotent). `CALLS`/`REFERENCES` `MERGE` on
  `(from)-[:TYPE {file, startLine}]->(to)` — this is what keeps re-indexing
  idempotent *without* collapsing distinct call sites into one edge, since
  the location is part of the merge key rather than just a property set
  after the fact.

Verified by indexing `RepoDNA.sln` against itself and, later, against
`eShopOnWeb` (a sibling-directory checkout of the real
[ardalis/eShopOnWeb](https://github.com/dotnet-architecture/eShopOnWeb)
sample — 10 projects, ~1750 in-solution nodes) — spot-checked both via
Neo4j's HTTP query endpoint (no `cypher-shell` available in this
environment). CALLS/INHERITS/IMPLEMENTS/OVERRIDES/REFERENCES all came back
correct, including external stubs for BCL calls.

Testing against eShopOnWeb (a real, much larger codebase than RepoDNA's own)
surfaced two bugs RepoDNA's self-indexing never exercised, both now fixed:
- **Cross-tree `SemanticModel` mismatch.** `INamedTypeSymbol.GetMembers()`
  returns every member regardless of which file declared it, but the walker
  was reusing whichever document's `SemanticModel` it happened to be on. A
  member declared in a *different* file than the one currently being walked
  (partial classes — Blazor `.razor.cs` code-behind, EF Core migrations) hit
  `ArgumentException: Syntax node is not within syntax tree` the moment
  `CSharpUsageEdges` tried to resolve it. Fixed by resolving each member's
  own `SemanticModel` from its actual syntax tree via the `Compilation`
  (`ProcessMember`/`CSharpUsageEdges` now take `Compilation`, not a
  pre-fetched `SemanticModel`).
- **`locations` isn't a valid Neo4j property shape.** Neo4j node properties
  can only be a primitive or an array of one primitive type — never a list
  of maps. The `list of {file, startLine, endLine}` shape `parser.md`
  describes threw `Neo4j.Driver.TypeException` the first time a partial type
  with real multi-file locations (an EF Core migration) reached the Write
  stage. Fixed in `Neo4jWriter.cs` by flattening into three index-aligned
  parallel arrays instead: `locationFiles`, `locationStartLines`,
  `locationEndLines`. This is a deviation from `parser.md`'s literal
  wording, not just an implementation detail — worth knowing if something
  else (a query, a doc) assumes the list-of-maps shape.

No isolation between codebases exists yet (see the "one shared graph"
discussion) — indexing eShopOnWeb merged its ~1750 nodes into the same
`neo4j` database RepoDNA's own ~230 nodes already live in, confirmed via
`MATCH (n:CodeUnit:Project)` returning all 13 projects (10 eShopOnWeb + 3
RepoDNA) after both runs.

## Database (Neo4j)

- **Connection** (`RepoDNA.Shared/Neo4jConnection.cs`) — reads
  `REPODNA_NEO4J_URI` / `REPODNA_NEO4J_USER` / `REPODNA_NEO4J_PASSWORD`
  (defaults: `bolt://localhost:7687`, `neo4j`, `changeme123`). Shared between
  Indexer and MCP server per `DESIGN.md`.
- **Schema bootstrap** (`RepoDNA.Shared/Neo4jSchema.cs`) — runs
  idempotently (`IF NOT EXISTS`) on every Indexer startup, before any writes:
  - `CREATE CONSTRAINT` uniqueness on `CodeUnit.id` (also backs `MERGE`
    performance — without it every `MERGE` degrades to a full label scan).
  - Indexes on `CodeUnit.name` and `CodeUnit.kind` for the search/filter
    tools.
- No manual DB setup step exists or is needed — schema bootstrap runs as
  part of the Indexer's own startup, every time.

## MCP server (`src/RepoDNA.McpServer`)

Not built by me in this conversation — found already in progress
(`Tools/GraphTools.cs`) partway through this work. Noting it here for a
complete picture: it implements the v2 tool set from `DESIGN.md` —
`search_symbol`, `find_callers`, `find_implementations`,
`get_type_hierarchy` — as bounded, parameterized Cypher queries (no
arbitrary Cypher accepted from the caller), using the shared `Neo4jConnection`
and hosted over stdio via the `ModelContextProtocol` SDK. Current state and
test coverage of this piece haven't been verified as part of this session's
work.

## What's missing

- **VB.NET CALLS/REFERENCES edges.** Structural edges work for VB; usage-site
  edges don't yet — `CSharpUsageEdges` has no VB counterpart. This repo has
  no VB source to test against, so it wasn't built blind.
- **CALLS edge cases dropped by design, not oversight:** calls to local
  functions, lambdas/delegate invocations, and (for now) calls inside
  property/event accessor bodies or field initializers aren't captured —
  there's no Method node for those contexts to attribute the call to.
- **REFERENCES scope:** only fires when the referenced type is an
  `INamedTypeSymbol` — arrays, generic type parameters, and `void` are
  skipped, and generic type *arguments* aren't walked into separately
  (`Task<Foo>` resolves to the open `Task<TResult>` node, not also to
  `Foo`) — consistent with the "collapse to `OriginalDefinition`" identity
  rule but worth knowing if a query expects otherwise.
- **Incremental re-indexing** — v1 is full re-index every run via `MERGE`
  (explicitly deferred in `parser.md`). A node/edge that no longer exists in
  source after a re-index is never deleted from the graph.
- **v2 MCP tool set** — appears to be in progress outside this session (see
  above); not something this work built or verified.
- **v3 (source retrieval + semantic search)** — `get_source`, summaries,
  embeddings — not started; deliberately deferred per `DESIGN.md` phasing.
- **T-SQL indexer** (`DESIGN.md` future-work section) — not started.
- **No per-codebase isolation.** `Neo4jConnection`/`Neo4jWriter` always
  target the server's default database, and `CodeUnit.id` uniqueness is
  global — indexing a second codebase merges it into the same graph as
  whatever's already there (confirmed — see above). Also confirmed against
  the live instance: Neo4j Community Edition 5.26 supports only the default
  `neo4j` + `system` databases — `CREATE DATABASE` and `NODE KEY` (composite
  uniqueness) constraints both throw `Unsupported`/require Enterprise. A
  fix would prefix each id with a repo name (baked into the single-property
  `id` string, since composite constraints aren't available on Community) —
  not yet built.

## Running it

```bash
# Neo4j (Community Edition, matches DESIGN.md)
docker run -d --name repodna-neo4j -p 7474:7474 -p 7687:7687 \
  -e NEO4J_AUTH=neo4j/changeme123 neo4j:5-community

export REPODNA_NEO4J_URI=bolt://localhost:7687
export REPODNA_NEO4J_USER=neo4j
export REPODNA_NEO4J_PASSWORD=changeme123

dotnet run --project src/RepoDNA.Indexer -- <path-to-solution>.sln
```
