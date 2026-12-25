extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using Control.Data.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;
using System.Data.Common;
using System.Globalization;

public static class PersistenceRegressionTests
{
    private const string _mysql = "Server=127.0.0.1;Port=1;User ID=unused;Database=config_only;Connection Timeout=1;Pooling=false;SslMode=None";

    public static async Task RunPersistenceRegressionTestsAsync()
    {
        VerifyConfiguration();
        await DatabaseFixture.RunAsync("persistence migrations", VerifyMigrationsAsync);
    }

    private static void VerifyConfiguration()
    {
        // The unreachable port proves context construction never opens a connection.
        using ControlDbContext control = new ControlDatabase(_mysql).CreateContext();
        using ClusterDbContext cluster = new ClusterDatabaseClient(_mysql).CreateContext();
        Assert(control.Model.GetEntityTypes().Count() == 39 && cluster.Model.GetEntityTypes().Count() == 8, "Each service context must own only its service's tables.");

        using ControlDbContext controlWithGuidFormat = new ControlDatabase(_mysql + ";GuidFormat=Char32").CreateContext();
        using ClusterDbContext clusterWithGuidFormat = new ClusterDatabaseClient(_mysql + ";GuidFormat=Char36").CreateContext();
        Assert(
            new MySqlConnectionStringBuilder(controlWithGuidFormat.Database.GetConnectionString()!).GuidFormat == MySqlGuidFormat.None
                && new MySqlConnectionStringBuilder(clusterWithGuidFormat.Database.GetConnectionString()!).GuidFormat == MySqlGuidFormat.None,
            "Service contexts must preserve string IDs instead of allowing the driver to infer GUIDs from CHAR column lengths.");

        foreach (string invalid in new[] { string.Empty, " ", "Server=127.0.0.1;User ID=unused", "NotAConnectionString" })
        {
            ExpectInvalid(() => new ControlDatabase(invalid));
            ExpectInvalid(() => new ClusterDatabaseClient(invalid));
        }

        Console.WriteLine("PASS persistence configuration: local MySQL contexts reject invalid connection strings and missing database names without connecting");
    }

    private static async Task VerifyMigrationsAsync(DatabaseFixture fixture)
    {
        // Independent service instances must serialize their first EF history-table creation.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => index % 2 == 0
            ? new ControlDatabase(fixture.ConnectionString).MigrateAsync()
            : new ClusterDatabaseClient(fixture.ConnectionString).MigrateAsync()));

        ControlDatabase restartedControl = new(fixture.ConnectionString);
        ClusterDatabaseClient restartedCluster = new(fixture.ConnectionString);
        await restartedControl.MigrateAsync();
        await restartedCluster.MigrateAsync();

        await using (DbConnection connection = await TestSql.OpenAsync(fixture.ConnectionString))
        {
            foreach (string service in new[] { "Control", "Cluster" })
            {
                await using DbCommand versions = TestSql.Command(connection, null, $"SELECT COUNT(*) FROM __EFMigrationsHistory_{service}");
                Assert(Convert.ToInt32(await versions.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == (service == "Control" ? 6 : 1), "Each service must record each EF migration exactly once across concurrent startup and restart.");
            }

            await using DbCommand tables = TestSql.Command(connection, null, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name LIKE 'kvm_fm_%'");
            Assert(Convert.ToInt32(await tables.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 0, "Startup must not create FluentMigrator history tables.");
        }

        await using ControlDbContext control = restartedControl.CreateContext();
        await using ClusterDbContext cluster = restartedCluster.CreateContext();
        Assert(await control.AccessLocks.CountAsync() == 1 && await control.ResourceLocks.CountAsync() == 1 && await control.ImageLocks.CountAsync() == 1 && await control.IpamLocks.CountAsync() == 1 && await cluster.ImageTransferLocks.CountAsync() == 1, "All singleton lock rows must be seeded exactly once.");
        Assert(!control.Database.HasPendingModelChanges() && !cluster.Database.HasPendingModelChanges(), "Committed EF snapshots must cover both service-local models.");
        Console.WriteLine("PASS EF MySQL migrations: fresh databases, concurrent startup, independent histories, restart, lock seeds and model snapshots");
        await VerifySerializationAsync(fixture.Control);
        await VerifyConstraintsAsync(fixture.Control);
    }

    private static async Task VerifySerializationAsync(ControlDatabase database)
    {
        await using ControlDbContext first = database.CreateContext();
        await using ControlDbContext second = database.CreateContext();
        await ExpectLockFailureAsync(first, "Locking outside a transaction must fail.");

        await using IDbContextTransaction holder = await first.Database.BeginTransactionAsync();
        await using IDbContextTransaction waiter = await second.Database.BeginTransactionAsync();
        await first.LockAccessAsync();
        await second.LockResourcesAsync();
        Task pending = second.LockAccessAsync();
        await Task.WhenAny(pending, Task.Delay(250));
        bool waited = !pending.IsCompleted;
        await holder.CommitAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert(waited, "Updating an unchanged key must serialize writers until the first transaction commits.");

        await second.AccessLocks.ExecuteDeleteAsync();
        await ExpectLockFailureAsync(second, "A missing serialization row must block writes.");
        await waiter.RollbackAsync();
        Assert(await first.AccessLocks.CountAsync() == 1, "Rollback must restore the serialization row.");
        Console.WriteLine("PASS EF MySQL serialization: transaction guard, independent locks, blocking, commit and missing-row rollback");
    }

    private static async Task ExpectLockFailureAsync(ControlDbContext context, string message)
    {
        try
        {
            await context.LockAccessAsync();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    private static async Task VerifyConstraintsAsync(ControlDatabase database)
    {
        await using DbConnection connection = await TestSql.OpenAsync(database);
        await TestSql.ExecuteAsync(connection, null, "CREATE TABLE kvm_constraint_parent(id INTEGER PRIMARY KEY) ENGINE=InnoDB");
        await TestSql.ExecuteAsync(connection, null, "CREATE TABLE kvm_constraint_child(id INTEGER PRIMARY KEY, parent_id INTEGER NOT NULL, FOREIGN KEY(parent_id) REFERENCES kvm_constraint_parent(id) ON DELETE RESTRICT) ENGINE=InnoDB");
        await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_constraint_parent(id) VALUES(1)");
        await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_constraint_child(id,parent_id) VALUES(1,1)");
        try
        {
            await TestSql.ExecuteAsync(connection, null, "INSERT INTO kvm_constraint_parent(id) VALUES(1)");
            throw new InvalidOperationException("A duplicate primary key must fail.");
        }
        catch (DbException exception)
        {
            Assert(ControlDatabase.IsUniqueViolation(exception) && ClusterDatabaseClient.IsUniqueViolation(exception) && !ControlDatabase.IsForeignKeyViolation(exception), "A duplicate key must map only to the MySQL unique-violation classifiers.");
        }

        foreach (string statement in new[] { "INSERT INTO kvm_constraint_child(id,parent_id) VALUES(2,999)", "DELETE FROM kvm_constraint_parent WHERE id=1" })
        {
            try
            {
                await TestSql.ExecuteAsync(connection, null, statement);
                throw new InvalidOperationException("A missing or referenced foreign key must fail.");
            }
            catch (DbException exception)
            {
                Assert(ControlDatabase.IsForeignKeyViolation(exception) && !ControlDatabase.IsUniqueViolation(exception), "Both MySQL foreign-key insert and delete failures must map only to the foreign-key classifier.");
            }
        }

        Assert(!ControlDatabase.IsUniqueViolation(new InvalidOperationException()) && !ControlDatabase.IsForeignKeyViolation(new InvalidOperationException()) && !ClusterDatabaseClient.IsUniqueViolation(new InvalidOperationException()), "Unrelated exceptions must not be reclassified as database conflicts.");
        Console.WriteLine("PASS persistence MySQL: real unique and foreign-key insert/delete classifications");
    }

    private static void ExpectInvalid(Action create)
    {
        try
        {
            create();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("An invalid database configuration must fail before connecting.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
