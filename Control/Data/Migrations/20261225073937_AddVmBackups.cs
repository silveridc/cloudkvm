using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class AddVmBackups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kvm_vm_backup_policies",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                interval_hours = table.Column<int>(type: "int", nullable: false),
                retention_count = table.Column<int>(type: "int", nullable: false),
                retention_days = table.Column<int>(type: "int", nullable: false),
                next_run_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                last_run_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                last_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_backup_policies", x => x.id);
                table.ForeignKey(
                    name: "fk_backup_policy_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_vm_backups",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                agent_id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                policy_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                description = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                state = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                disk_sha256 = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                expires_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                actor_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                correlation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_backups", x => x.id);
                table.ForeignKey(
                    name: "fk_backup_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "ix_backup_policy_due",
            table: "kvm_vm_backup_policies",
            columns: new[] { "enabled", "next_run_at" });

        migrationBuilder.CreateIndex(
            name: "uq_backup_policy_node_uuid",
            table: "kvm_vm_backup_policies",
            columns: new[] { "node_id", "vm_uuid" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_backup_node_uuid_state",
            table: "kvm_vm_backups",
            columns: new[] { "node_id", "vm_uuid", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_backup_state_expires",
            table: "kvm_vm_backups",
            columns: new[] { "state", "expires_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_vm_backup_policies");

        migrationBuilder.DropTable(
            name: "kvm_vm_backups");
    }
}
