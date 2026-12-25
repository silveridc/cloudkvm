using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class AddVmRecycleBin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kvm_vm_recycle_bin",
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
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                creation_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                intent_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                ip_binding_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                primary_ip = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                ownership_kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                state = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                retention_days = table.Column<int>(type: "int", nullable: false),
                recycled_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                expires_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                restored_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                purged_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                actor_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                actor_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                correlation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                manifest_sha256 = table.Column<string>(type: "char(64)", maxLength: 64, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_recycle_bin", x => x.id);
                table.ForeignKey(
                    name: "fk_recycle_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "ix_recycle_node_state",
            table: "kvm_vm_recycle_bin",
            columns: new[] { "node_id", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_recycle_state_expires",
            table: "kvm_vm_recycle_bin",
            columns: new[] { "state", "expires_at" });

        migrationBuilder.CreateIndex(
            name: "ix_recycle_uuid_state",
            table: "kvm_vm_recycle_bin",
            columns: new[] { "vm_uuid", "state" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_vm_recycle_bin");
    }
}
