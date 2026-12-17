using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class VmMetricsMinutes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kvm_vm_metrics_minutes",
            columns: table => new
            {
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                minute_utc = table.Column<DateTime>(type: "datetime", nullable: false),
                sampled_at_utc = table.Column<DateTime>(type: "datetime(3)", nullable: false),
                cpu_usage_ratio = table.Column<double>(type: "double", nullable: true),
                memory_used_bytes = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                rx_bytes_per_second = table.Column<double>(type: "double", nullable: true),
                tx_bytes_per_second = table.Column<double>(type: "double", nullable: true),
                read_bytes_per_second = table.Column<double>(type: "double", nullable: true),
                write_bytes_per_second = table.Column<double>(type: "double", nullable: true),
                read_iops = table.Column<double>(type: "double", nullable: true),
                write_iops = table.Column<double>(type: "double", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_metrics_minutes", x => new { x.node_id, x.vm_uuid, x.minute_utc });
                table.ForeignKey(
                    name: "fk_vm_metrics_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "ix_vm_metrics_minute_node",
            table: "kvm_vm_metrics_minutes",
            columns: new[] { "minute_utc", "node_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_vm_metrics_minutes");
    }
}
