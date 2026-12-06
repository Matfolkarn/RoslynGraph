using Neo4j.Driver;

namespace RoslynGraph.Shared;

public static class Neo4jConnection
{
    /// <summary>
    /// Creates the Neo4j driver from ROSLYNGRAPH_NEO4J_URI / _USER / _PASSWORD. URI and
    /// user have local-development defaults; the password deliberately has none, so
    /// a missing setting fails loudly instead of silently trying a well-known one.
    /// </summary>
    /// <exception cref="InvalidOperationException">ROSLYNGRAPH_NEO4J_PASSWORD is not set.</exception>
    public static IDriver CreateDriver()
    {
        var uri = Environment.GetEnvironmentVariable("ROSLYNGRAPH_NEO4J_URI") ?? "bolt://localhost:7687";
        var user = Environment.GetEnvironmentVariable("ROSLYNGRAPH_NEO4J_USER") ?? "neo4j";
        var password = Environment.GetEnvironmentVariable("ROSLYNGRAPH_NEO4J_PASSWORD");
        if (string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException(
                "ROSLYNGRAPH_NEO4J_PASSWORD is not set. Set it to your Neo4j password " +
                "(ROSLYNGRAPH_NEO4J_URI and ROSLYNGRAPH_NEO4J_USER default to bolt://localhost:7687 and neo4j).");
        }

        return GraphDatabase.Driver(uri, AuthTokens.Basic(user, password));
    }
}
