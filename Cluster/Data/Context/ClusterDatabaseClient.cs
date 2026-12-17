using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Cluster.Data.Context;

public sealed class ClusterDatabaseClient
{
    private const string _migrationsHistoryTable = "__EFMigrationsHistory_Cluster";
    private static readonly MySqlServerVersion _serverVersion = new(new Version(8, 0, 36));
    private readonly DbContextOptions<ClusterDbContext> _contextOptions;

    public ClusterDatabaseClient(string connectionString)
    {
        // UUID columns belong to the string model, including CHAR(36).
        MySqlConnectionStringBuilder settings = new(connectionString)
        {
            AllowUserVariables = true,
            UseAffectedRows = false,
            GuidFormat = MySqlGuidFormat.None,
        };
        if (string.IsNullOrWhiteSpace(settings.Database))
        {
            throw new InvalidOperationException("ConnectionStrings:MySql must select a database.");
        }

        _contextOptions = new DbContextOptionsBuilder<ClusterDbContext>()
            .UseMySql(settings.ConnectionString, _serverVersion, mysql => mysql.MigrationsHistoryTable(_migrationsHistoryTable))
            .Options;
    }

    public ClusterDbContext CreateContext()
    {
        return new ClusterDbContext(_contextOptions);
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using ClusterDbContext context = CreateContext();
        await context.Database.MigrateAsync(cancellationToken);
    }

    public static bool IsUniqueViolation(Exception exception)
    {
        return exception is MySqlException { Number: 1062 }
            || (exception is DbUpdateException { InnerException: Exception inner } && IsUniqueViolation(inner));
    }
}
