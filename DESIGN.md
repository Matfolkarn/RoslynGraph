# RoslynGraph — Design Decisions

Goal: parse the codebase into a graph representing its structure, and expose
that graph to an agent via MCP so it can answer questions about the
codebase's architecture.

## Phasing

- **v1 (current focus): Roslyn indexer → Neo4j graph.** Structural nodes and
  edges only (types, methods, calls, inheritance, implements, references).
  No source text stored in the graph, no summaries, no embeddings, no MCP
  server yet. Get this pipeline solid first.
- **v2: MCP server with structural tools** — `find_callers`,
  `find_implementations`, `get_type_hierarchy`, `search_symbol`, etc.
  against the graph built in v1.
- **v3: source retrieval + semantic search** — `get_source` (read live from
  disk, not stored in the graph) and the summary/embedding layer described
  below. Deliberately deferred: no point designing the summarization prompt
  or `get_source` bounds before the structural graph it builds on top of is
  working end to end.

## Parsing / extraction: Roslyn

- Considered tree-sitter first — valid, language-agnostic, fast, but only
  gives syntax (a CST), not semantics. Cross-file symbol resolution and call
  graphs would need to be hand-rolled on top.
- Codebase is C# (and VB.NET), both strongly typed and both first-class in
  Roslyn (`Microsoft.CodeAnalysis.CSharp` / `Microsoft.CodeAnalysis.VisualBasic`,
  sharing one workspace/symbol model, including mixed C#/VB solutions).
- Decision: use Roslyn instead of tree-sitter. It gives a real semantic
  model — exact overload resolution, inheritance, cross-project symbol
  resolution — rather than name-matched guesses.
- Roslyn does not build a graph itself. The extraction pipeline (to be
  built) will:
  1. Load the solution via `MSBuildWorkspace` (requires the project to be
     restorable/buildable in the environment).
  2. Walk syntax trees to emit graph nodes (types, methods, properties,
     etc.).
  3. Use the semantic model (`GetSymbolInfo`, `SymbolFinder.FindReferencesAsync`,
     etc.) to emit edges: calls, inheritance, implements, references.
- Runs fine on Ubuntu — .NET is fully cross-platform; no Windows/Mono
  dependency.

## Node / edge schema (v1)

Scoped to exactly what the Roslyn pipeline can produce structurally — no
source text, no summaries, no embeddings (those are v3).

**Node labels** — every node gets a common `:CodeUnit` label (per the SQL
future-work note below, for staying language-generic) plus one specific
label:

| Label | Roslyn source | Notes |
|---|---|---|
| `Project` | `Project` from the loaded `Solution` | one per `.csproj`/`.vbproj` |
| `Type` | `INamedTypeSymbol` | class/interface/struct/enum/record/delegate — distinguished by a `typeKind` property, not separate labels |
| `Method` | `IMethodSymbol` | includes constructors (`methodKind` property from `IMethodSymbol.MethodKind`) |
| `Property` | `IPropertySymbol` | |
| `Field` | `IFieldSymbol` | |
| `Event` | `IEventSymbol` | |

Skipped for v1: namespaces as nodes (stored as a `namespace` string property
on `Type` instead — not a clean single container across projects/assemblies,
and a property index gives "everything in namespace X" without modeling the
container); parameters as nodes (folded into the method's signature/id);
local functions, lambdas, and generic type *instantiations*.

**Node identity** — `id` is a unique key (Neo4j uniqueness constraint on
`CodeUnit.id`) derived from the symbol, not file/line:

```
Project:  "MyApp.Services"                                    (assembly/project name)
Type:     "MyApp.Services.OrderService"
Method:   "MyApp.Services.OrderService.PlaceOrder(int, string)"
Property: "MyApp.Services.OrderService.Total"
Field:    "MyApp.Services.OrderService._logger"
```

Generated from `symbol.OriginalDefinition.ToDisplayString(...)` with a fixed
`SymbolDisplayFormat` (fully-qualified containing type, parameter types, no
parameter names). Always use `OriginalDefinition` — for a generic type or
method this collapses every instantiation (`List<int>`, `List<string>`) down
to the one open definition (`List<T>`), so the graph doesn't explode
combinatorially with call-site-specific generic instantiations.

**External/unresolved symbols** — a call or reference into the BCL or a
NuGet package with no source in the solution still gets a stub `CodeUnit`
node (`external: true`, no `file`/`startLine`/`endLine`) rather than being
dropped. "This calls `System.Net.Http.HttpClient.SendAsync`" is a legitimate
structural fact even without source for it.

**Common properties** (all `CodeUnit` nodes): `id`, `name`, `kind`
(label name, denormalized for easy filtering), `language`
(`"csharp"`/`"vbnet"`), `file`, `startLine`, `endLine`, `accessibility`
(from Roslyn's `Accessibility` enum), `external` (bool, default false).
`file`/`startLine`/`endLine` are plain properties, not identity — expected
to drift and get overwritten on re-index. Partial types/methods with
multiple `DeclaringSyntaxReferences` store a `locations` list property
instead of a single file/line.

**Edges:**

| Type | From → To | Source | Cardinality |
|---|---|---|---|
| `CONTAINS` | Project→Type, Type→Method/Property/Field/Event, Type→nested Type | structural nesting | one per pair |
| `INHERITS` | Type→Type | `INamedTypeSymbol.BaseType` (skipped when base is `System.Object` — pure noise) | one per pair |
| `IMPLEMENTS` | Type→Type(interface) | `INamedTypeSymbol.Interfaces` (direct only, not `AllInterfaces` — traversal computes transitive) | one per pair |
| `OVERRIDES` | Method→Method | `IMethodSymbol.OverriddenMethod` | one per pair |
| `CALLS` | Method→Method | `GetSymbolInfo` on invocation/object-creation expressions | **one edge per call site**, not deduped |
| `REFERENCES` | any→Type | field/property/parameter/return type mentions only for v1 (no casts, attributes, generic constraints yet — widen only when a real query needs it) | one per usage site |

`CALLS`/`REFERENCES` are deliberately not deduplicated into one edge per
(caller, callee) pair — a method called from 5 places gets 5 edges, each
carrying its own `file`/`startLine`, so exact call-site pointers survive.
`CONTAINS`/`INHERITS`/`IMPLEMENTS`/`OVERRIDES` are structural — inherently
one per pair, location lives on the node, not the edge.

This satisfies the "generic `CALLS`/`REFERENCES`" requirement from the SQL
future-work section below: the T-SQL indexer later adds `Procedure`/`Table`
node labels and reuses `CALLS` (proc calls proc) and `REFERENCES` (proc
reads/writes table) without new relationship types.

## Graph database: Neo4j

- Compared against Kuzu (embedded, C++, MIT licensed, much lower memory
  footprint — no JVM baseline, scales with configured buffer pool instead of
  a fixed multi-GB floor).
- Decision: Neo4j, despite the heavier memory footprint, per user
  preference.
- Licensing: Community Edition (GPLv3) is free, including internal/
  commercial use — sufficient for this use case. Enterprise Edition
  (clustering, RBAC, hot backups) requires a paid license for production;
  free only for eval/dev. Not needed unless the project outgrows a single
  instance.
- Neo4j has native vector index support, so an embeddings/semantic-search
  layer can be added later inside the same database rather than requiring a
  separate vector store.

## MCP layer: custom, not off-the-shelf mcp-neo4j

- `mcp-neo4j` (Neo4j Labs, MIT licensed — free for enterprise use) exists
  and exposes raw Cypher tools (`read_neo4j_cypher`, `get_neo4j_schema`,
  etc.).
- Decision: build a thin custom MCP server instead. Reasons:
  - Purpose-built tools mapped to the actual schema (e.g. `find_callers`,
    `find_implementations`, `get_type_hierarchy`, `search_symbol` in v2;
    `semantic_search`, `get_source` in v3 — see Phasing) instead of raw
    Cypher the agent has to infer a schema for.
  - Easier to constrain: read-only, bounded result sizes, no arbitrary
    query cost.
  - Tool surface can evolve as it becomes clear which questions are
    actually useful.

## Architecture (two components)

1. **Indexer** — Roslyn-based, offline/on-demand batch job. Parses the
   solution and writes nodes/edges into Neo4j via the Neo4j .NET driver.
   Re-run on meaningful code changes (later: incrementally).
2. **MCP server** (v2+) — exposes purpose-built structural query tools to
   the agent. Returns structural facts plus file+line pointers. v3 adds
   `get_source` to serve the actual source text for a given range, read
   live from disk (never stored in the graph) — needed because the MCP
   server is colocated with the indexed repo but the calling agent may not
   be, so source retrieval has to be a tool call, not an assumption that
   the agent can Read/Grep the repo itself.
   Consistency note for later: if a file changed since the last indexing
   run, a `get_source` line range may drift slightly from what the graph
   recorded (same underlying issue as stale line numbers on re-index
   below). `get_source` should be bounded (max line count per call, no
   full-file dumps) for the same cost-control reasons as the other tools.

## Language: C#

- Indexer is already C#/Roslyn.
- Decision: write the MCP server in C# too, using the official
  `ModelContextProtocol` NuGet SDK (Anthropic/Microsoft-maintained, same
  stdio/HTTP transport support as the TS/Python SDKs).
- Reasoning: share the Neo4j driver setup and DTOs between indexer and MCP
  server instead of duplicating types across a second language/runtime.

## Embeddings — planned for v3, not part of the initial indexer

- Graph traversal itself doesn't need embeddings — it's exact/structural.
  Embeddings solve a different problem: fuzzy natural-language entry points
  ("how does refund processing work?") when the agent doesn't know the
  exact symbol name to start traversal from, or wants a business-level
  explanation rather than a structural fact.
- Decision: this layer is wanted, not dropped — but it's sequenced after
  the v1 Roslyn→graph pipeline and v2 structural MCP tools are working, not
  built alongside them. Two things get added at index time, at that point,
  per unit (method/class, possibly rolled up to a service/feature level):
  1. **Summary** — a short natural-language description of what the unit
     does, generated by an LLM call during indexing and stored as a node
     property (e.g. `summary: "Reverses a payment charge and restocks
     inventory"`). Roslyn gives structure, not intent — nothing else in
     the pipeline produces this.
  2. **Embedding** — the summary text embedded into a vector, stored in
     Neo4j's native vector index (no separate vector store needed).
- Query flow: `semantic_search(query)` embeds the query, runs
  `db.index.vector.queryNodes(...)` for cosine similarity, and returns
  ordinary structured results (name, summary, kind, file, line,
  similarity score) — the raw vector never crosses the MCP boundary. The
  agent then chains into the existing structural tools (`find_callers`,
  `get_type_hierarchy`, etc.) from the matched entry point(s), stitching
  the summaries along that path into a narrative answer.
- Cost/risk is in summary generation, not the embedding step: an LLM call
  per indexed unit means cost and indexing time scale with codebase size,
  and a hallucinated or shallow summary would poison semantic search
  results. Granularity still open — summarizing every method is expensive
  and noisy; class/service-level summaries are likely cheaper and closer
  to "business case" level anyway (see Open / not yet decided).

## Future work: SQL routines parser

- Plan to add a second indexer for T-SQL stored procedures/functions using
  `Microsoft.SqlServer.TransactSql.ScriptDom` (Roslyn-equivalent for T-SQL;
  pure managed code, runs on Linux).
- Would extract SQL nodes (procedures, parameters, tables referenced) and
  edges (calls, reads/writes), merged into the same graph — e.g. linking a
  C# method to a stored procedure it calls via Dapper/EF/ADO.NET.
- Implication for schema now: keep node/edge types generic enough
  (e.g. a `CodeUnit` node with `language`/`kind` properties, generic
  `CALLS`/`REFERENCES` edge types) so SQL objects can be added later without
  restructuring the graph.

## Open / not yet decided

- Specific MCP tool set and their input/output shapes.
- Incremental re-indexing strategy (vs. full re-index).
- Summary granularity for embeddings (per-method vs. per-class/service vs.
  a rolled-up feature-level summary) and the generation prompt itself.
- Whether summaries get regenerated on every re-index (cost) or only when
  a unit's body actually changed (needs change detection first).
