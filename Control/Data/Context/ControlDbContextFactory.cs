using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Control.Data.Context;

// Design-time only for dotnet ef tooling; falls back to an offline placeholder so migration scaffolding needs no live MySQL.
public sealed class ControlDbContextFactory : IDesignTimeDbContextFactory<ControlDbContext>
{
    public ControlDbContext CreateDbContext(string[] args)
    {
        string? configured = Environment.GetEnvironmentVariable("ConnectionStrings__MySql");
        string connectionString = string.IsNullOrWhiteSpace(configured)
            ? "Server=localhost;Database=kvm_control_design;GuidFormat=None"
            : configured;
        return new ControlDbContext(new DbContextOptionsBuilder<ControlDbContext>()
            .UseMySql(
                connectionString,
                new MySqlServerVersion(new Version(8, 0, 36)),
                mysql => mysql.MigrationsHistoryTable("__EFMigrationsHistory_Control"))
            .Options);
    }
}
