# repoDNA — Progress Summary (2026-08-27)

Status snapshot of what exists, what's verified, and what's still open.
Design rationale lives in `DESIGN.md`; the v1 schema spec lives in
`parser.md`. This file is just "where things stand."

## Solution layout

```
repoDNA.sln  (RepoDNA.sln)
src/
  RepoDNA.Shared/     shared model + Neo4j plumbing
  RepoDNA.Indexer/    Roslyn-based indexer (v1)
  RepoDNA.McpServer/  MCP server exposing graph query tools (v2)
```

Git remote: `git@github.com:Matfolkarn/repoDNA.git`.

## RepoDNA.Shared

- `CodeUnitNode.cs` — in-memory model of a `:CodeUnit` node matching
  `parser.md` (id, name, kind, language, location(s), accessibility,
  external flag, per-kind extra properties).
- `Neo4jConnection.cs` — driver factory, reads
  `REPODNA_NEO4J_URI` / `_USER` / `_PASSWORD` env vars (defaults:
  `bolt://localhost:7687`, `neo4j`, `changeme123`).
- `Neo4jSchema.cs` — idempotent constraint/index setup: unique constraint
  on `CodeUnit.id`, indexes on `name` and `kind`.

## RepoDNA.Indexer

- `SolutionIndexer.cs`, `DeclarationCollector.cs`, plus separate
  `CSharpTypeDeclarationWalker.cs` / `VisualBasicTypeDeclarationWalker.cs`.
- Loads a solution and walks declarations (types/methods/etc. as nodes).
- **Not yet implemented: edge emission.** No `CALLS`/`INHERITS`/
  `IMPLEMENTS`/`OVERRIDES`/`REFERENCES` writing code exists yet — this is
  the semantic-model pass (step 3 in `parser.md`'s pipeline), still to be
  built on top of the current declaration-walking pass.

## RepoDNA.McpServer

Built this session. Thin stdio MCP server, four read-only tools, each a
single bounded Cypher query against the `:CodeUnit` schema:

| Tool | Purpose |
|---|---|
| `search_symbol` | name-substring search, optional `kind` filter |
| `find_callers` | callers of a method + call-site file/line |
| `find_implementations` | direct implementors of an interface |
| `get_type_hierarchy` | ancestors, direct interfaces, direct subtypes of a type |

Verified via a raw JSON-RPC stdio handshake (`initialize` + `tools/list`):
server starts, all four tools register with correct auto-generated JSON
schemas, logs go to stderr so stdout stays clean for the protocol.

**Not yet verified:** no tool has been run against real graph data —
Neo4j isn't up yet, and no indexed data exists (edges aren't emitted yet
either, so `find_callers`/`find_implementations`/`get_type_hierarchy`
would return nothing even once Neo4j is running).

## Environment setup done this session

- .NET SDK 8.0.424 installed user-locally to `~/.dotnet` (no sudo needed).
- `dotnet-architecture/eShopOnWeb` cloned to `/home/hampus/dev/eShopOnWeb`
  as the test fixture repo for the indexer.
- Docker is present but this session can't use it (permission denied on
  the socket, no passwordless sudo) — Neo4j has to be started manually.

## Known gaps / inconsistencies

- **Password mismatch**: `Neo4jConnection`'s default password is
  `changeme123`; the docker run command suggested earlier in this session
  used `repodnadev`. Whichever container gets started, set
  `REPODNA_NEO4J_PASSWORD` to match, or change the default.
- `Neo4jConnection.CreateDriver()` has a dead `?? throw` after
  `?? "changeme123"` — the throw can never fire since the first
  fallback already supplies a value. Not fixed here since it's part of
  the concurrently-developed `Shared` project, not this session's scope.

## Suggested next steps

1. Start Neo4j (`sudo docker run -d --name repodna-neo4j -p7474:7474
   -p7687:7687 -e NEO4J_AUTH=neo4j/<password> neo4j:5`), matching the env
   vars `RepoDNA.Shared` expects.
2. Implement edge emission in `RepoDNA.Indexer` (the semantic-model pass
   from `parser.md`) so `CALLS`/`INHERITS`/`IMPLEMENTS`/`OVERRIDES`/
   `REFERENCES` actually get written.
3. Run the indexer against `eShopOnWeb`.
4. Re-run the MCP tools against real data to confirm the Cypher matches
   what the indexer actually emits.
