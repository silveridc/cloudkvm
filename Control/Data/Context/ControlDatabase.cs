using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Control.Data.Context;

public sealed class ControlDatabase
{
    private const string _migrationsHistoryTable = "__EFMigrationsHistory_Control";
    private static readonly MySqlServerVersion _serverVersion = new(new Version(8, 0, 36));
    private readonly DbContextOptions<ControlDbContext> _contextOptions;

    public ControlDatabase(string connectionString)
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

        _contextOptions = new DbContextOptionsBuilder<ControlDbContext>()
            .UseMySql(settings.ConnectionString, _serverVersion, mysql => mysql.MigrationsHistoryTable(_migrationsHistoryTable))
            .Options;
    }

    public ControlDbContext CreateContext()
    {
        return new ControlDbContext(_contextOptions);
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using ControlDbContext context = CreateContext();
        await context.Database.MigrateAsync(cancellationToken);
    }

    public static bool IsForeignKeyViolation(Exception exception)
    {
        return exception is MySqlException { Number: 1451 or 1452 }
            || (exception is DbUpdateException { InnerException: Exception inner } && IsForeignKeyViolation(inner));
    }

    public static bool IsUniqueViolation(Exception exception)
    {
        return exception is MySqlException { Number: 1062 }
            || (exception is DbUpdateException { InnerException: Exception inner } && IsUniqueViolation(inner));
    }
}
