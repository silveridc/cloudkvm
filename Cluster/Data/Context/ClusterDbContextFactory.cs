using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cluster.Data.Context;

// Design-time only for dotnet ef tooling; falls back to an offline placeholder so migration scaffolding needs no live MySQL.
public sealed class ClusterDbContextFactory : IDesignTimeDbContextFactory<ClusterDbContext>
{
    public ClusterDbContext CreateDbContext(string[] args)
    {
        string? configured = Environment.GetEnvironmentVariable("ConnectionStrings__MySql");
        string connectionString = string.IsNullOrWhiteSpace(configured)
            ? "Server=localhost;Database=kvm_cluster_design;GuidFormat=None"
            : configured;
        return new ClusterDbContext(new DbContextOptionsBuilder<ClusterDbContext>()
            .UseMySql(
                connectionString,
                new MySqlServerVersion(new Version(8, 0, 36)),
                mysql => mysql.MigrationsHistoryTable("__EFMigrationsHistory_Cluster"))
            .Options);
    }
}
