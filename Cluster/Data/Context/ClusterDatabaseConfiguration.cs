namespace Cluster.Data.Context;

public static class ClusterDatabaseConfiguration
{
    public static ClusterDatabaseClient Create(string? mysql)
    {
        if (string.IsNullOrWhiteSpace(mysql))
        {
            throw new InvalidOperationException("ConnectionStrings:MySql is required.");
        }

        return new ClusterDatabaseClient(mysql);
    }
}
