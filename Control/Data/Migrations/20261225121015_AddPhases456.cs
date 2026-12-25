using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class AddPhases456 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kvm_bandwidth_templates",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                inbound_mbps = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                outbound_mbps = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                total_bytes_per_second = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                total_iops = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_bandwidth_templates", x => x.id);
                table.ForeignKey(
                    name: "fk_bw_template_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_floating_ips",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                address = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                state = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                notes = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_floating_ips", x => x.id);
                table.ForeignKey(
                    name: "fk_floating_ip_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_ha_policies",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                priority = table.Column<int>(type: "int", nullable: false),
                max_restarts = table.Column<int>(type: "int", nullable: false),
                require_quorum = table.Column<bool>(type: "tinyint(1)", nullable: false),
                state = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ha_policies", x => x.id);
                table.ForeignKey(
                    name: "fk_ha_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_replication_jobs",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                target_node = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                interval_hours = table.Column<int>(type: "int", nullable: false),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                last_status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                next_run_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_replication_jobs", x => x.id);
                table.ForeignKey(
                    name: "fk_repl_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_vm_firewall_rules",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                direction = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                protocol = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                port_range = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                cidr = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                action = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                priority = table.Column<int>(type: "int", nullable: false),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                notes = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_firewall_rules", x => x.id);
                table.ForeignKey(
                    name: "fk_fw_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "uq_bw_template_node_name",
            table: "kvm_bandwidth_templates",
            columns: new[] { "node_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_floating_ip_node_addr",
            table: "kvm_floating_ips",
            columns: new[] { "node_id", "address" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_ha_node_uuid",
            table: "kvm_ha_policies",
            columns: new[] { "node_id", "vm_uuid" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_repl_node_uuid",
            table: "kvm_replication_jobs",
            columns: new[] { "node_id", "vm_uuid" });

        migrationBuilder.CreateIndex(
            name: "ix_fw_node_uuid_priority",
            table: "kvm_vm_firewall_rules",
            columns: new[] { "node_id", "vm_uuid", "priority" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_bandwidth_templates");

        migrationBuilder.DropTable(
            name: "kvm_floating_ips");

        migrationBuilder.DropTable(
            name: "kvm_ha_policies");

        migrationBuilder.DropTable(
            name: "kvm_replication_jobs");

        migrationBuilder.DropTable(
            name: "kvm_vm_firewall_rules");
    }
}
