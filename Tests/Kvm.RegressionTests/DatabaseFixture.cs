extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using Control.Data.Context;
using MySqlConnector;
using System.Data.Common;

public sealed class DatabaseFixture : IAsyncDisposable
{
    private readonly DbConnection _admin;
    private readonly string _name;

    private DatabaseFixture(string connectionString, string name, DbConnection admin)
    {
        ConnectionString = connectionString;
        Control = new ControlDatabase(connectionString);
        Cluster = new ClusterDatabaseClient(connectionString);
        _name = name;
        _admin = admin;
    }

    public string ConnectionString { get; }

    public ControlDatabase Control { get; }

    public ClusterDatabaseClient Cluster { get; }

    public static async Task RunAsync(string suite, Func<DatabaseFixture, Task> run, bool control = false)
    {
        string variable = control && Environment.GetEnvironmentVariable("KVM_TEST_MYSQL_CONTROL") is not null
            ? "KVM_TEST_MYSQL_CONTROL"
            : "KVM_TEST_MYSQL";
        string? connectionString = Environment.GetEnvironmentVariable(variable);
        if (connectionString is null)
        {
            Console.WriteLine($"SKIP {suite} MySql integration: set {variable} to a disposable MySQL server with CREATE/DROP DATABASE permission.");
            return;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"{variable} is set but empty; refusing to skip the configured MySQL integration suite.");
        }

        Console.WriteLine($"RUN {suite} MySql integration");
        await using DatabaseFixture fixture = await CreateAsync(connectionString);
        await run(fixture);
        Console.WriteLine($"PASS {suite} MySql integration");
    }

    public static async Task RenameTableAsync(ControlDatabase database, string from, string to)
    {
        await using DbConnection connection = await TestSql.OpenAsync(database);
        await RenameTableAsync(connection, from, to);
    }

    public static async Task RenameTableAsync(ClusterDatabaseClient database, string from, string to)
    {
        await using DbConnection connection = await TestSql.OpenAsync(database);
        await RenameTableAsync(connection, from, to);
    }

    private static async Task RenameTableAsync(DbConnection connection, string from, string to)
    {
        if (from.Any(character => character != '_' && !char.IsAsciiLetterOrDigit(character)) || to.Any(character => character != '_' && !char.IsAsciiLetterOrDigit(character)))
        {
            throw new ArgumentException("Regression table names must be simple local identifiers.");
        }

        await TestSql.ExecuteAsync(connection, null, $"RENAME TABLE {from} TO {to}");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await TestSql.ExecuteAsync(_admin, null, $"DROP DATABASE \x60{_name}\x60");
        }
        finally
        {
            await _admin.DisposeAsync();
        }
    }

    private static async Task<DatabaseFixture> CreateAsync(string connectionString)
    {
        // Database identifiers are generated locally, never taken from the supplied connection string.
        string name = $"kvm_reg_{Guid.NewGuid():N}";
        MySqlConnectionStringBuilder settings = new(connectionString) { Database = string.Empty, Pooling = false };
        DbConnection admin = new MySqlConnection(settings.ConnectionString);
        try
        {
            await admin.OpenAsync();
            await TestSql.ExecuteAsync(admin, null, $"CREATE DATABASE \x60{name}\x60 CHARACTER SET utf8mb4");
            settings.Database = name;
            settings.Pooling = true;
            return new DatabaseFixture(settings.ConnectionString, name, admin);
        }
        catch
        {
            await admin.DisposeAsync();
            throw;
        }
    }
}
