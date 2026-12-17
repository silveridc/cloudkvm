using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Cluster.Data.Migrations;

/// <inheritdoc />
public partial class InitialCluster : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_agent_identity",
            columns: table => new
            {
                id = table.Column<sbyte>(type: "tinyint", nullable: false),
                agent_id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_agent_identity", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_executions",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                method = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                resource = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                correlation = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                started_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                completed_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_executions", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_full_adoptions",
            columns: table => new
            {
                uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                adoption_id = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                storage_fingerprint = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false)
                    .Annotation("MySql:CharSet", "ascii"),
                resources_json = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_full_adoptions", x => x.uuid);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_images",
            columns: table => new
            {
                file = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                size = table.Column<ulong>(type: "bigint unsigned", nullable: false),
                modified = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                virtual_size = table.Column<ulong>(type: "bigint unsigned", nullable: true),
                header = table.Column<bool>(type: "tinyint(1)", nullable: false),
                last_seen = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_images", x => x.file);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_inventory",
            columns: table => new
            {
                id = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                observed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                snapshot_json = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_inventory", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_cluster_provisioning_receipts",
            columns: table => new
            {
                creation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                uuid = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                fingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                agent_id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                image_version_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                image_sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                ip_binding_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                state = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                can_release = table.Column<bool>(type: "tinyint(1)", nullable: false),
                attempt = table.Column<long>(type: "bigint", nullable: false),
                error = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                delete_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_cluster_provisioning_receipts", x => x.creation_id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_image_receipts",
            columns: table => new
            {
                upload_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                attempt_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                version_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                state = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                reserved_bytes = table.Column<long>(type: "bigint", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                receipt_json = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_receipts", x => x.upload_id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_image_transfer_lock",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_transfer_lock", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.InsertData(
            table: "kvm_image_transfer_lock",
            column: "id",
            value: 1);

        migrationBuilder.CreateIndex(
            name: "agent_id",
            table: "kvm_cluster_agent_identity",
            column: "agent_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "adoption_id",
            table: "kvm_cluster_full_adoptions",
            column: "adoption_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "name_created",
            table: "kvm_cluster_full_adoptions",
            columns: new[] { "name", "created_at" });

        migrationBuilder.CreateIndex(
            name: "provisioning_name",
            table: "kvm_cluster_provisioning_receipts",
            column: "name");

        migrationBuilder.CreateIndex(
            name: "provisioning_uuid",
            table: "kvm_cluster_provisioning_receipts",
            column: "uuid",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "attempt_id",
            table: "kvm_image_receipts",
            column: "attempt_id",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_cluster_agent_identity");

        migrationBuilder.DropTable(
            name: "kvm_cluster_executions");

        migrationBuilder.DropTable(
            name: "kvm_cluster_full_adoptions");

        migrationBuilder.DropTable(
            name: "kvm_cluster_images");

        migrationBuilder.DropTable(
            name: "kvm_cluster_inventory");

        migrationBuilder.DropTable(
            name: "kvm_cluster_provisioning_receipts");

        migrationBuilder.DropTable(
            name: "kvm_image_receipts");

        migrationBuilder.DropTable(
            name: "kvm_image_transfer_lock");
    }
}
