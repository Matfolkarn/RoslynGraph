# Roslyn Parser — v1 Spec

Implementation reference for the indexer described in `DESIGN.md`. Scope is
v1 only: structural nodes/edges, no source text, no summaries, no
embeddings. See `DESIGN.md` for the rationale behind each choice below —
this file is the "what to build," that one is the "why."

## Pipeline

1. **Load** — `MSBuildWorkspace.OpenSolutionAsync(path)`. Requires the
   solution to be restorable/buildable in the environment (references must
   resolve or affected symbols degrade to error types).
2. **Walk** — for each `Project` in the `Solution`, for each `Document`,
   get the `SyntaxTree` and walk it (`CSharpSyntaxWalker` /
   `VisualBasicSyntaxWalker`) to find declaration nodes: types, methods,
   properties, fields, events. Emit one graph node per declaration symbol
   (see Node identity — dedupe partials via the symbol, not the syntax
   node).
3. **Resolve** — for each project, get the `Compilation` and a
   `SemanticModel` per tree. Use `GetDeclaredSymbol` on declaration nodes
   and `GetSymbolInfo` on usage nodes (invocations, object creations, type
   references) to emit edges.
4. **Write** — batch nodes/edges into Neo4j via the .NET driver. Use `MERGE`
   on `CodeUnit.id` (not `CREATE`) so re-running the indexer updates
   existing nodes/edges instead of duplicating them. Batch with `UNWIND`
   over parameter lists rather than one statement per node/edge.

## Node labels

Common label `:CodeUnit` on every node, plus one specific label:

| Label | Roslyn source |
|---|---|
| `Project` | `Project` (from `Solution.Projects`) |
| `Type` | `INamedTypeSymbol` (class/interface/struct/enum/record/delegate) |
| `Method` | `IMethodSymbol` (includes constructors) |
| `Property` | `IPropertySymbol` |
| `Field` | `IFieldSymbol` |
| `Event` | `IEventSymbol` |

Not modeled as nodes in v1: namespaces (→ `namespace` property on `Type`),
parameters (→ folded into the method id), local functions, lambdas, generic
instantiations (→ always resolve to `OriginalDefinition`).

## Node identity

`id` (unique, constrained) is derived from `symbol.OriginalDefinition`, not
from file/line. Always use `OriginalDefinition` so generic instantiations
(`List<int>`, `List<string>`) collapse to one node (`List<T>`).

Format via a fixed `SymbolDisplayFormat` — fully-qualified containing type,
parameter types, no parameter names:

```
Project   MyApp.Services
Type      MyApp.Services.OrderService
Method    MyApp.Services.OrderService.PlaceOrder(int, string)
Property  MyApp.Services.OrderService.Total
Field     MyApp.Services.OrderService._logger
```

Explicit interface implementations include the interface, so they can't
collide with a same-signature public member on the same type:
`MyApp.Services.OrderService.MyApp.Services.ISaver.Save(MyApp.Order)`.

**Partial types/methods**: `symbol.DeclaringSyntaxReferences` may have more
than one entry. Use the *symbol* as the source of truth for node identity
and members (`INamedTypeSymbol.GetMembers()`), not "descendants of the one
file I happened to walk" — otherwise members declared in other partial
files get missed. Store every declaring location in the `locations`
property (see below), not just the first one found.

**External symbols**: a symbol with no source in the solution (BCL, NuGet
package) still gets a stub node — `external: true`, no location properties.
Don't drop the edge just because the target has no source.

## Node properties

Common to all `CodeUnit` nodes:

| Property | Type | Notes |
|---|---|---|
| `id` | string | unique, see above |
| `name` | string | simple name, e.g. `PlaceOrder` |
| `kind` | string | denormalized label name, for filtering without label-matching |
| `language` | string | `"csharp"` \| `"vbnet"` |
| `file` | string | repo-relative path |
| `startLine`, `endLine` | int | 0-based (Roslyn convention); convert to 1-based only at the MCP boundary if needed |
| `locations` | list | only present when there's more than one declaring location (partials) — list of `{file, startLine, endLine}` |
| `accessibility` | string | from `Accessibility` enum (`Public`, `Private`, etc.) |
| `external` | bool | true for stub nodes with no source in the solution |

Label-specific additions:

| Label | Extra properties |
|---|---|
| `Type` | `typeKind` (`Class`/`Interface`/`Struct`/`Enum`/`Record`/`Delegate`), `namespace` |
| `Method` | `methodKind` (from `IMethodSymbol.MethodKind`), `returnType` (id of the `Type` node, if resolvable) |
| `Property`, `Field` | `type` (id of the `Type` node, if resolvable) |

## Edges

| Type | From → To | Roslyn source | Dedup |
|---|---|---|---|
| `CONTAINS` | `Project`→`Type`, `Type`→`Method`/`Property`/`Field`/`Event`, `Type`→nested `Type` | structural nesting | one per pair |
| `INHERITS` | `Type`→`Type` | `INamedTypeSymbol.BaseType` | one per pair (skip if base is `System.Object`) |
| `IMPLEMENTS` | `Type`→`Type` | `INamedTypeSymbol.Interfaces` (direct only) | one per pair |
| `OVERRIDES` | `Method`→`Method` | `IMethodSymbol.OverriddenMethod` | one per pair |
| `CALLS` | `Method`→`Method` | `GetSymbolInfo` on `InvocationExpressionSyntax` / `ObjectCreationExpressionSyntax` | **not deduped** — one edge per call site |
| `REFERENCES` | any→`Type` | field/property/parameter/return type mentions | one edge per usage site (v1 scope: no casts, attributes, or generic constraints yet) |

`CALLS` and `REFERENCES` carry `file`/`startLine` on the *edge* (the usage
site), since the same caller can call the same callee from multiple
locations and each is a distinct fact worth pointing at. `CONTAINS`,
`INHERITS`, `IMPLEMENTS`, `OVERRIDES` carry no location property — they're
structural and inherently 1:1 per pair; location lives on the node.

## Explicitly out of scope for v1

- Source text of any kind (no snippet properties on nodes/edges).
- Node/edge summaries or embeddings.
- `REFERENCES` beyond field/property/parameter/return type mentions.
- Incremental re-indexing (v1 is full re-index every run via `MERGE`).
