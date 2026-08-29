using Neo4j.Driver;

namespace RepoDNA.Shared;

public static class Neo4jConnection
{
    public static IDriver CreateDriver()
    {
        var uri = Environment.GetEnvironmentVariable("REPODNA_NEO4J_URI") ?? "bolt://localhost:7687";
        var user = Environment.GetEnvironmentVariable("REPODNA_NEO4J_USER") ?? "neo4j";
        var password = Environment.GetEnvironmentVariable("REPODNA_NEO4J_PASSWORD") ?? "changeme123"
            ?? throw new InvalidOperationException(
                "REPODNA_NEO4J_PASSWORD environment variable is not set.");

        return GraphDatabase.Driver(uri, AuthTokens.Basic(user, password));
    }
}
