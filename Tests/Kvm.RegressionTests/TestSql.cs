extern alias ClusterApp;

using ClusterApp::Cluster.Data.Context;
using Control.Data.Context;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using System.Data.Common;

// Raw SQL is confined to regression setup, storage assertions and fault injection.
public static class TestSql
{
    public static Task<DbConnection> OpenAsync(ControlDatabase database)
    {
        using ControlDbContext context = database.CreateContext();
        return OpenAsync(context.Database.GetConnectionString()!);
    }

    public static Task<DbConnection> OpenAsync(ClusterDatabaseClient database)
    {
        using ClusterDbContext context = database.CreateContext();
        return OpenAsync(context.Database.GetConnectionString()!);
    }

    public static async Task<DbConnection> OpenAsync(string connectionString)
    {
        MySqlConnection connection = new(connectionString);
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    public static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken cancellationToken = default, params (string Name, object? Value)[] parameters)
    {
        await using DbCommand command = Command(connection, transaction, sql, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static bool ContainsDatabaseException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException)
            {
                return true;
            }
        }

        return false;
    }
}
