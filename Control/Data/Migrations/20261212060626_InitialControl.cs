using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class InitialControl : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "audit_events",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                event_time = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                actor_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                actor_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                action = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                target = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                outcome = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                node = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                operation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                correlation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                changes_json = table.Column<string>(type: "json", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_audit_events", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_access_lock",
            columns: table => new
            {
                id = table.Column<sbyte>(type: "tinyint", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_access_lock", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_roles",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                display_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                permissions_json = table.Column<string>(type: "json", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_roles", x => x.id);
                table.CheckConstraint("chk_kvm_admin_roles_revision", "revision > 0");
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_users",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                user_name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                display_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                role = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                all_nodes = table.Column<bool>(type: "tinyint(1)", nullable: false),
                nodes_json = table.Column<string>(type: "json", nullable: false),
                password_hash = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                fail_count = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                locked_until = table.Column<DateTime>(type: "datetime(6)", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_users", x => x.id);
                table.CheckConstraint("chk_kvm_admin_users_revision", "revision > 0");
                table.CheckConstraint("chk_kvm_admin_users_role", "role IN ('administrator','operator','reader')");
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_audit_receipts",
            columns: table => new
            {
                event_key = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_audit_receipts", x => x.event_key);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_image_catalog",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                file_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                os_family = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                architecture = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_catalog", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_image_lock",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_lock", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_image_versions",
            columns: table => new
            {
                version_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                state = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                payload = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_versions", x => x.version_id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_ipam_lock",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ipam_lock", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_ipam_pools",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                cidr = table.Column<string>(type: "varchar(18)", maxLength: 18, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                first_address = table.Column<long>(type: "bigint", nullable: false),
                last_address = table.Column<long>(type: "bigint", nullable: false),
                gateway = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                dns_json = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                search_json = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ipam_pools", x => x.id);
                table.CheckConstraint("chk_ipam_pool_range", "first_address>=0 AND last_address<=4294967295 AND first_address<=last_address");
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_regions",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                normalized_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_regions", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_resource_lock",
            columns: table => new
            {
                id = table.Column<int>(type: "int", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_resource_lock", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_resource_settings",
            columns: table => new
            {
                setting_key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                setting_value = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_resource_settings", x => x.setting_key);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_resource_scopes",
            columns: table => new
            {
                user_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                all_ip_pools = table.Column<bool>(type: "tinyint(1)", nullable: false),
                ip_pool_ids_json = table.Column<string>(type: "json", nullable: false),
                all_image_versions = table.Column<bool>(type: "tinyint(1)", nullable: false),
                image_version_ids_json = table.Column<string>(type: "json", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_resource_scopes", x => x.user_id);
                table.ForeignKey(
                    name: "fk_kvm_admin_resource_scopes_user",
                    column: x => x.user_id,
                    principalTable: "kvm_admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_sessions",
            columns: table => new
            {
                hash = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                user_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                expires = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                created = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_sessions", x => x.hash);
                table.ForeignKey(
                    name: "fk_kvm_admin_sessions_user",
                    column: x => x.user_id,
                    principalTable: "kvm_admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_admin_user_roles",
            columns: table => new
            {
                user_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                custom_role_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_admin_user_roles", x => x.user_id);
                table.ForeignKey(
                    name: "fk_kvm_admin_user_roles_role",
                    column: x => x.custom_role_id,
                    principalTable: "kvm_admin_roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_kvm_admin_user_roles_user",
                    column: x => x.user_id,
                    principalTable: "kvm_admin_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_ipam_addresses",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                pool_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                address_value = table.Column<long>(type: "bigint", nullable: false),
                address = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                binding_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                revision = table.Column<long>(type: "bigint", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ipam_addresses", x => x.id);
                table.CheckConstraint("chk_ipam_address_value", "address_value>=0 AND address_value<=4294967295");
                table.ForeignKey(
                    name: "fk_ipam_address_pool",
                    column: x => x.pool_id,
                    principalTable: "kvm_ipam_pools",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_node_groups",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                region_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                normalized_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_node_groups", x => x.id);
                table.ForeignKey(
                    name: "fk_group_region",
                    column: x => x.region_id,
                    principalTable: "kvm_regions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_nodes",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                display_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                address = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                region_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                group_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                maintenance = table.Column<bool>(type: "tinyint(1)", nullable: false),
                allow_self_signed = table.Column<bool>(type: "tinyint(1)", nullable: false),
                rpc_token_cipher = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                last_check_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                last_check_json = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_nodes", x => x.id);
                table.ForeignKey(
                    name: "fk_node_group",
                    column: x => x.group_id,
                    principalTable: "kvm_node_groups",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_node_region",
                    column: x => x.region_id,
                    principalTable: "kvm_regions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_creation_intents",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                creation_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                planned_uuid = table.Column<string>(type: "char(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                agent_id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                actor_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                actor_name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                action = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                idempotency_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                fingerprint = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                image_version_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                image_hash = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                mac = table.Column<string>(type: "varchar(17)", maxLength: 17, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                binding_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: true, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                network_json = table.Column<string>(type: "text", nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                request_cipher = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                unmanaged_address = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                unmanaged_address_value = table.Column<long>(type: "bigint", nullable: true),
                state = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                operation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                correlation_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_creation_intents", x => x.id);
                table.ForeignKey(
                    name: "fk_creation_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_image_replicas",
            columns: table => new
            {
                version_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                agent_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                state = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                payload = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                observed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_replicas", x => new { x.version_id, x.node_id });
                table.ForeignKey(
                    name: "fk_img_replica_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_img_replica_version",
                    column: x => x.version_id,
                    principalTable: "kvm_image_versions",
                    principalColumn: "version_id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_image_uploads",
            columns: table => new
            {
                upload_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                version_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                actor_id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                scope_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                fingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                state = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                commit_authorized = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                evidence_json = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                payload = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_image_uploads", x => x.upload_id);
                table.ForeignKey(
                    name: "fk_img_upload_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_img_upload_version",
                    column: x => x.version_id,
                    principalTable: "kvm_image_versions",
                    principalColumn: "version_id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_ipam_pool_nodes",
            columns: table => new
            {
                pool_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                node_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                bridge = table.Column<string>(type: "varchar(15)", maxLength: 15, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ipam_pool_nodes", x => new { x.pool_id, x.node_id, x.bridge });
                table.ForeignKey(
                    name: "fk_ipam_pn_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_ipam_pn_pool",
                    column: x => x.pool_id,
                    principalTable: "kvm_ipam_pools",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_node_agents",
            columns: table => new
            {
                node_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                agent_id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_node_agents", x => x.node_id);
                table.ForeignKey(
                    name: "fk_node_agent_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_vm_metadata",
            columns: table => new
            {
                node_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                vm_uuid = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                display_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                notes = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false, collation: "utf8mb4_0900_ai_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_vm_metadata", x => new { x.node_id, x.vm_uuid });
                table.ForeignKey(
                    name: "fk_vm_metadata_node",
                    column: x => x.node_id,
                    principalTable: "kvm_nodes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_0900_ai_ci");

        migrationBuilder.CreateTable(
            name: "kvm_ipam_bindings",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                intent_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                pool_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                address_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                state = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                revision = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_ipam_bindings", x => x.id);
                table.ForeignKey(
                    name: "fk_ipam_binding_address",
                    column: x => x.address_id,
                    principalTable: "kvm_ipam_addresses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_ipam_binding_intent",
                    column: x => x.intent_id,
                    principalTable: "kvm_creation_intents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_ipam_binding_pool",
                    column: x => x.pool_id,
                    principalTable: "kvm_ipam_pools",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.InsertData(
            table: "kvm_admin_access_lock",
            column: "id",
            value: (sbyte)1);

        migrationBuilder.InsertData(
            table: "kvm_image_lock",
            column: "id",
            value: 1);

        migrationBuilder.InsertData(
            table: "kvm_ipam_lock",
            column: "id",
            value: 1);

        migrationBuilder.InsertData(
            table: "kvm_resource_lock",
            column: "id",
            value: 1);

        migrationBuilder.CreateIndex(
            name: "ix_audit_events_actor",
            table: "audit_events",
            column: "actor_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_events_time_id",
            table: "audit_events",
            columns: new[] { "event_time", "id" });

        migrationBuilder.CreateIndex(
            name: "uq_kvm_admin_roles_name",
            table: "kvm_admin_roles",
            column: "name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_kvm_admin_sessions_expiry",
            table: "kvm_admin_sessions",
            column: "expires");

        migrationBuilder.CreateIndex(
            name: "ix_kvm_admin_sessions_user",
            table: "kvm_admin_sessions",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_kvm_admin_user_roles_role",
            table: "kvm_admin_user_roles",
            column: "custom_role_id");

        migrationBuilder.CreateIndex(
            name: "uq_kvm_admin_users_name",
            table: "kvm_admin_users",
            column: "user_name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "creation_id",
            table: "kvm_creation_intents",
            column: "creation_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_creation_actor_state",
            table: "kvm_creation_intents",
            columns: new[] { "actor_id", "state" });

        migrationBuilder.CreateIndex(
            name: "IX_kvm_creation_intents_node_id",
            table: "kvm_creation_intents",
            column: "node_id");

        migrationBuilder.CreateIndex(
            name: "planned_uuid",
            table: "kvm_creation_intents",
            column: "planned_uuid",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_creation_scope",
            table: "kvm_creation_intents",
            columns: new[] { "actor_id", "node_id", "action", "idempotency_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "file_name",
            table: "kvm_image_catalog",
            column: "file_name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_kvm_image_replicas_node_id",
            table: "kvm_image_replicas",
            column: "node_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_image_uploads_node_id",
            table: "kvm_image_uploads",
            column: "node_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_image_uploads_version_id",
            table: "kvm_image_uploads",
            column: "version_id");

        migrationBuilder.CreateIndex(
            name: "scope_hash",
            table: "kvm_image_uploads",
            column: "scope_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "address",
            table: "kvm_ipam_addresses",
            column: "address",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "address_value",
            table: "kvm_ipam_addresses",
            column: "address_value",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_kvm_ipam_addresses_pool_id",
            table: "kvm_ipam_addresses",
            column: "pool_id");

        migrationBuilder.CreateIndex(
            name: "intent_id",
            table: "kvm_ipam_bindings",
            column: "intent_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_kvm_ipam_bindings_address_id",
            table: "kvm_ipam_bindings",
            column: "address_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_ipam_bindings_pool_id",
            table: "kvm_ipam_bindings",
            column: "pool_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_ipam_pool_nodes_node_id",
            table: "kvm_ipam_pool_nodes",
            column: "node_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_node_groups_region_id",
            table: "kvm_node_groups",
            column: "region_id");

        migrationBuilder.CreateIndex(
            name: "normalized_name",
            table: "kvm_node_groups",
            column: "normalized_name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_kvm_nodes_group_id",
            table: "kvm_nodes",
            column: "group_id");

        migrationBuilder.CreateIndex(
            name: "IX_kvm_nodes_region_id",
            table: "kvm_nodes",
            column: "region_id");

        migrationBuilder.CreateIndex(
            name: "name",
            table: "kvm_nodes",
            column: "name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "normalized_name",
            table: "kvm_regions",
            column: "normalized_name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "audit_events");

        migrationBuilder.DropTable(
            name: "kvm_admin_access_lock");

        migrationBuilder.DropTable(
            name: "kvm_admin_resource_scopes");

        migrationBuilder.DropTable(
            name: "kvm_admin_sessions");

        migrationBuilder.DropTable(
            name: "kvm_admin_user_roles");

        migrationBuilder.DropTable(
            name: "kvm_audit_receipts");

        migrationBuilder.DropTable(
            name: "kvm_image_catalog");

        migrationBuilder.DropTable(
            name: "kvm_image_lock");

        migrationBuilder.DropTable(
            name: "kvm_image_replicas");

        migrationBuilder.DropTable(
            name: "kvm_image_uploads");

        migrationBuilder.DropTable(
            name: "kvm_ipam_bindings");

        migrationBuilder.DropTable(
            name: "kvm_ipam_lock");

        migrationBuilder.DropTable(
            name: "kvm_ipam_pool_nodes");

        migrationBuilder.DropTable(
            name: "kvm_node_agents");

        migrationBuilder.DropTable(
            name: "kvm_resource_lock");

        migrationBuilder.DropTable(
            name: "kvm_resource_settings");

        migrationBuilder.DropTable(
            name: "kvm_vm_metadata");

        migrationBuilder.DropTable(
            name: "kvm_admin_roles");

        migrationBuilder.DropTable(
            name: "kvm_admin_users");

        migrationBuilder.DropTable(
            name: "kvm_image_versions");

        migrationBuilder.DropTable(
            name: "kvm_ipam_addresses");

        migrationBuilder.DropTable(
            name: "kvm_creation_intents");

        migrationBuilder.DropTable(
            name: "kvm_ipam_pools");

        migrationBuilder.DropTable(
            name: "kvm_nodes");

        migrationBuilder.DropTable(
            name: "kvm_node_groups");

        migrationBuilder.DropTable(
            name: "kvm_regions");
    }
}
