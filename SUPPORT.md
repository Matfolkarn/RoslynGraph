# RoslynGraph — Feature Support Matrix

What the indexer handles today, per language. `STATUS.md` covers how things
are built; this file is the quick "does it handle X?" lookup.

✅ supported and verified · ⚠️ partial or untested · ❌ not supported

The split is **shared / C# / VB.NET**, not C# / .NET / VB.NET: C# and VB.NET
both *are* .NET. What actually differs is which part of the indexer does the
work. Everything that only needs symbols (types, members, inheritance) is one
code path for both languages. Anything that has to read code inside a method
(calls, type mentions) is written separately for each language.

## Shared (both languages)

| Feature | Status | Notes |
|---|---|---|
| Load a `.sln` | ✅ | Via `MSBuildWorkspace`. The solution must be restored first — see External code below |
| Load a single project file | ❌ | Only `.sln` paths are accepted |
| Compile errors stop indexing | ✅ | Errors in source files abort with exit code 2. `--allow-errors` overrides. VB's `My` template errors don't count |
| `--dry-run` (no Neo4j) | ✅ | Prints every edge and flags dangling ones |
| Project / Type / Method / Property / Field / Event nodes | ✅ | |
| Namespaces | ✅ | Stored as a `namespace` property on Type, not as nodes |
| Partial types across files | ✅ | One node; locations in `locationFiles`/`locationStartLines`/`locationEndLines` |
| Line ranges cover the whole declaration | ✅ | Stored 0-based, returned 1-based by the MCP tools. VB uses the full `Class ... End Class` block, not just the header line |
| Generic instantiations | ✅ | Collapse to the open definition (`List<int>` → `List<T>`) |
| `CONTAINS`, `INHERITS`, `IMPLEMENTS`, `OVERRIDES` | ✅ | Type → interface `IMPLEMENTS`; member-level is the next row. Implicit bases (`Object`, `ValueType`, `Enum`) aren't edges |
| Member → the interface member it implements | ✅ | `IMPLEMENTS` from a method/property/event to the interface member. Covers explicit implementations, implementations with a different name, and inherited ones |
| Property accessors, local functions, lambdas as nodes | ❌ | Not nodes, but calls inside them count toward the enclosing property or method |
| Implicit default constructors | ✅ | Method nodes tagged `implicit: "true"`, located at their type |
| Other compiler-generated members (record `Equals`, etc.) | ❌ | Not nodes |
| Explicit interface implementations get their own ID | ✅ | The ID includes the interface: `DualSaver.CsFixture.ISaver.Save(Order)` |
| Source-generated code (Razor, Regex, etc.) | ✅ | Generated types/members are nodes; ones only the generator wrote get `generated: "true"`. The generator's own calls (Razor render plumbing) are dropped. Code you wrote in a `.razor`/`.cshtml` file points at that file and line |
| Event wiring as edges | ❌ | Subscribing/raising produces no edge |
| Mixed C#/VB solutions | — | Out of scope — see below |
| Incremental re-index | ❌ | Full re-index every run; deleted code is never removed from the graph |
| Several codebases in one database | ❌ | Everything merges into one graph |

**Mixed C#/VB solutions are out of scope.** A solution is assumed to be all C#
or all VB. For the record, mixing them breaks in two ways:

1. In a test with a C# project referencing a VB project, the C# code couldn't
   see any VB types (`dotnet build` was fine). All its calls into VB were
   lost. The workspace reports `My` namespace compile errors in every VB
   project, and these probably break the cross-language link. Root cause not
   confirmed.
2. IDs are written in each language's own syntax: `string` vs `String`,
   `List<T>` vs `List(Of T)`. So one type becomes two nodes depending on
   which language referenced it.

## C#

| Feature | Status | Notes |
|---|---|---|
| Method calls `foo.Bar()` | ✅ | Exact overload resolved |
| `new Foo()` | ✅ | `CALLS` to the constructor |
| Target-typed `new()` | ✅ | |
| `: base(...)` / `: this(...)` | ✅ | |
| Extension methods | ✅ | Point at the static declaration |
| Generic methods | ✅ | |
| Calls inside lambdas / local functions | ✅ | Count toward the enclosing method |
| Calls *to* local functions, delegate invocations | ❌ | No node to point at |
| Calls in property getters/setters, expression bodies, property/field initializers | ✅ | Attributed to the property or field |
| Calls in event `add`/`remove` and event initializers | ✅ | Attributed to the event |
| Primary constructors (C# 12) | ✅ | The `: Base(...)` call and parameter types. The node's lines are the parameter list |
| User-defined operators and conversions | ✅ | Including implicit conversions (`decimal d = money;`) |
| Indexer access (`list[0]`) | ❌ | Binds as property access, and property access isn't an edge |
| Implicit calls (`foreach`, `using`, `await`) | ❌ | |
| `REFERENCES` from parameter, return, field and property types | ✅ | |
| `REFERENCES` through generic arguments and arrays | ✅ | `Task<Order>` references both `Task<TResult>` and `Order` |
| `REFERENCES` from locals, casts, `typeof`, attributes | ❌ | |

Verified against `fixtures/CsFixture`.

## VB.NET

| Feature | Status | Notes |
|---|---|---|
| Calls with parentheses | ✅ | |
| Calls without parentheses (`Return Speak`) | ✅ | Bound operation tree, not syntax |
| Array index / default property not mistaken for calls | ✅ | |
| `New Foo()`, `Dim x As New Foo()` | ✅ | |
| `MyBase.New` / `Me.New` | ✅ | |
| Extension methods | ✅ | |
| `Module`s | ✅ | Were missing entirely before this change |
| Partial classes | ✅ | |
| Late-bound calls (`Option Strict Off`) | ❌ | Unfixable — resolved at runtime, so there's no symbol |
| `Handles` / `AddHandler` / `RaiseEvent` | ❌ | |
| Calls in property `Get`/`Set`, property/field initializers (incl. `As New`) | ✅ | Attributed to the property or field |
| Calls in `Custom Event` accessors | ✅ | Attributed to the event |
| User-defined operators and conversions | ✅ | Including `Widening Operator CType` |
| `Declare` (P/Invoke) | ✅ | Method nodes with parameter/return REFERENCES |
| `My.*` namespace | ❌ | The workspace fails to compile the built-in `My` code in every VB project, even single-language ones. Code that uses `My.*` loses its edges |
| `REFERENCES` from `As` clauses (params, return, field, property) | ✅ | Includes `As New Foo()` |
| `REFERENCES` through generic arguments and arrays | ✅ | `As List(Of Trick)` references `List(Of T)` and `Trick` |
| `REFERENCES` from implicit types | ❌ | No `As` clause means no type mention |

Verified against `fixtures/VbFixture`.

## External code (NuGet, BCL, plain DLLs)

Anything without source in the solution becomes a **stub node** marked
`external: true`, with no file or line. Projects inside the same solution are
full nodes, never stubs.

| Feature | Status | Notes |
|---|---|---|
| Calls into a package (`HttpClient.SendAsync`) | ✅ | `CALLS` → stub |
| Inheriting/implementing package types | ✅ | `INHERITS` / `IMPLEMENTS` → stub |
| What the package does internally | ❌ | No source, so it isn't indexed |
| Stub type ↔ stub member link | ❌ | No `CONTAINS` between stubs |
| Hierarchy above a stub | ❌ | Stubs have no `INHERITS`/`IMPLEMENTS` of their own |
| Package versions | ❌ | IDs have no assembly or version; all versions share one node |
| Unrestored packages | ✅ | Stop indexing (see Compile errors above) instead of producing a wrong graph |

**Restore before indexing.** If a package isn't restored, its symbols don't
resolve. Calls into it disappear, and type references become fake stubs with
no namespace. On RoslynGraph's own solution, restoring one project's packages took
`CALLS` from 296 to 349.
