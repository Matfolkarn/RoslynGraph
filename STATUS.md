# RoslynGraph — Implementation Status

What's actually built vs. what `DESIGN.md`/`parser.md` describe, as of this
writing. `DESIGN.md` is the why, `parser.md` is the target spec, this file is
the current state of the build.

## Indexer (`src/RoslynGraph.Indexer`)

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
- **Resolve** (`GraphBuilder.cs`, `CallEdges.cs`, `CSharpUsageEdges.cs`,
  `VisualBasicUsageEdges.cs`, `NodeRegistry.cs`) — emits all six edge types:
  - `CONTAINS`/`INHERITS`/`IMPLEMENTS`/`OVERRIDES` — computed directly off
    each symbol (`ContainingType`, `BaseType`, `Interfaces`,
    `OverriddenMethod`). Works for both C# and VB.NET, since it's
    symbol-only.
  - `IMPLEMENTS` also exists at member level: method/property/event → the
    interface member it implements, via
    `FindImplementationForInterfaceMember`. That covers implicit and explicit
    implementations, VB `Implements` clauses with a different name, and
    implementations inherited from a base class that doesn't itself
    implement the interface.
  - `CALLS` — `CallEdges` (shared by both languages) walks the bound
    `IOperation` tree (`IInvocationOperation`/`IObjectCreationOperation`)
    instead of syntax. That handles VB's ambiguous call syntax (`obj.Speak`
    without parentheses is a call; `x(0)` might be an array index) and C#
    forms like target-typed `new()` without listing them one by one. The
    per-language classes only point it at the syntax that holds code:
    method bodies, property getters/setters/expression bodies, and
    property/field initializers. Calls in accessors and initializers are
    attributed to the property/field node, so a CALLS edge can start at a
    Property or Field, not only a Method.
  - `REFERENCES` — per language: C# reads parameter/return/property/field
    `TypeSyntax`; VB reads `As` clauses (`As Foo` / `As New Foo()`).
  - User-defined operators and conversions (including implicit ones) are
    CALLS too. So are calls in event accessors/initializers and in a C# 12
    primary constructor's `: Base(...)` call. VB `Declare` (P/Invoke)
    statements are Method nodes.
  - Implicit default constructors are Method nodes (`implicit: "true"`),
    located at their type, so `new Foo()` lands on an in-solution node.
  - Source-generated code (Razor, Regex, ...) is walked. Generated
    types/members are nodes; ones only the generator wrote get
    `generated: "true"`. CALLS/REFERENCES the generator wrote itself (Razor's
    render-tree plumbing) are dropped. Code the user wrote in a
    `.razor`/`.cshtml` file follows the `#line` mapping, so its edges point at
    that file and line.
  - Implicit base types (`System.Object`, `ValueType`, `Enum`,
    `MulticastDelegate`) aren't INHERITS edges.
  - Late-bound VB calls (`Option Strict Off` on `Object`) and C# `dynamic`
    have no symbol and produce no edge.
  - Verified against `fixtures/CsFixture` and `fixtures/VbFixture`, plus a
    before/after diff on eShopOnWeb: no existing edge was lost; 79 CALLS
    and 69 member IMPLEMENTS edges were added.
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

Verified by indexing `RoslynGraph.sln` against itself and, later, against
`eShopOnWeb` (a sibling-directory checkout of the real
[ardalis/eShopOnWeb](https://github.com/dotnet-architecture/eShopOnWeb)
sample — 10 projects, ~1750 in-solution nodes) — spot-checked both via
Neo4j's HTTP query endpoint (no `cypher-shell` available in this
environment). CALLS/INHERITS/IMPLEMENTS/OVERRIDES/REFERENCES all came back
correct, including external stubs for BCL calls.

Testing against eShopOnWeb (a real, much larger codebase than RoslynGraph's own)
surfaced two bugs RoslynGraph's self-indexing never exercised, both now fixed:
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
`neo4j` database RoslynGraph's own ~230 nodes already live in, confirmed via
`MATCH (n:CodeUnit:Project)` returning all 13 projects (10 eShopOnWeb + 3
RoslynGraph) after both runs.

## Database (Neo4j)

- **Connection** (`RoslynGraph.Shared/Neo4jConnection.cs`) — reads
  `ROSLYNGRAPH_NEO4J_URI` / `ROSLYNGRAPH_NEO4J_USER` / `ROSLYNGRAPH_NEO4J_PASSWORD`.
  URI and user default to `bolt://localhost:7687` and `neo4j`; the password
  has no default, and both programs exit with a clear message if it's unset.
  Shared between Indexer and MCP server per `DESIGN.md`.
- **Schema bootstrap** (`RoslynGraph.Shared/Neo4jSchema.cs`) — runs
  idempotently (`IF NOT EXISTS`) on every Indexer startup, before any writes:
  - `CREATE CONSTRAINT` uniqueness on `CodeUnit.id` (also backs `MERGE`
    performance — without it every `MERGE` degrades to a full label scan).
  - Indexes on `CodeUnit.name` and `CodeUnit.kind` for the search/filter
    tools.
- No manual DB setup step exists or is needed — schema bootstrap runs as
  part of the Indexer's own startup, every time.

## MCP server (`src/RoslynGraph.McpServer`)

Implements the v2 tool set from `DESIGN.md` — `search_symbol`,
`find_callers`, `find_implementations`, `get_type_hierarchy` — as bounded,
parameterized Cypher queries (no arbitrary Cypher accepted from the caller),
using the shared `Neo4jConnection` and hosted over stdio via the
`ModelContextProtocol` SDK.

- `find_callers` can return Property/Field callers (calls in accessors and
  initializers), with `callerKind` saying which.
- `find_implementations` takes an interface *or* an interface member id; for
  a member it returns the implementing members.
- `get_type_hierarchy` returns `interfaces` (declared on the type) and
  `inheritedInterfaces` (through base classes or interface inheritance)
  separately.
- Line numbers: the graph stores them 0-based (Roslyn); the tools return
  them 1-based, per `parser.md`.

Verified end to end against a live Neo4j holding both fixtures and
eShopOnWeb: every tool called over stdio returned the expected answer for
each fixture case (property callers, VB calls without parentheses,
inherited and renamed interface implementations, result capping).

## What's missing

Per-language support tables live in `SUPPORT.md`; this list is the detail.

- **Event wiring isn't an edge** (either language): `RaiseEvent`,
  `AddHandler`/`+=`, and VB `Handles` clauses produce no CALLS edges.
- **CALLS edge cases dropped by design, not oversight:** calls *to* local
  functions, lambdas and delegate `Invoke` — there's no node to point at.
  Calls *inside* them count toward the enclosing member.
- **REFERENCES scope:** parameter, return, field, property and event types,
  expanded through generic arguments and array element types
  (`Task<Order>` references both `Task<TResult>` and `Order`). Locals,
  casts, `typeof` and attributes aren't REFERENCES yet.
- **Indexer access** (`list[0]`) isn't a CALLS edge: it binds as property
  access, and property reads/writes aren't edges in general.
- **External stubs are thin:** no CONTAINS between a stub type and its stub
  members, and no INHERITS/IMPLEMENTS above a stub, so e.g. a Razor
  component's inherited `IComponent` doesn't show up.
- **Incremental re-indexing** — v1 is full re-index every run via `MERGE`
  (explicitly deferred in `parser.md`). A node/edge that no longer exists in
  source after a re-index is never deleted from the graph.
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
# Neo4j (Community Edition, matches DESIGN.md). Pick your own password, and
# keep the ports on 127.0.0.1 so the database isn't reachable from your network.
export ROSLYNGRAPH_NEO4J_PASSWORD='<your-password>'
docker run -d --name roslyngraph-neo4j -p 127.0.0.1:7474:7474 -p 127.0.0.1:7687:7687 \
  -e NEO4J_AUTH="neo4j/$ROSLYNGRAPH_NEO4J_PASSWORD" neo4j:5-community

# Optional — these are the defaults:
export ROSLYNGRAPH_NEO4J_URI=bolt://localhost:7687
export ROSLYNGRAPH_NEO4J_USER=neo4j

dotnet restore <path-to-solution>.sln   # unresolved packages are fatal, see below
dotnet run --project src/RoslynGraph.Indexer -- <path-to-solution>.sln

# No Neo4j needed: print every edge (and any that point at a missing node,
# which the writer would silently drop) without writing anything.
dotnet run --project src/RoslynGraph.Indexer -- --dry-run fixtures/VbFixture/VbFixture.sln
```

Compile errors in the solution's source files stop the indexer before it
writes anything (exit code 2), because unresolved symbols mean a silently
wrong graph — usually it's unrestored packages. `--allow-errors` indexes
anyway. Errors outside source files are reported but don't count: every VB
project hits some in the built-in `My` template under MSBuildWorkspace,
though `dotnet build` is fine.
