using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Control.Data.Migrations;

/// <inheritdoc />
public partial class AddPhase7OpsAndIdentity : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "kvm_alert_events",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                rule_id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                rule_name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                node_name = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                metric = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                observed_value = table.Column<double>(type: "double", nullable: false),
                threshold = table.Column<double>(type: "double", nullable: false),
                state = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                triggered_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                resolved_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_alert_events", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_alert_rules",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                metric = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                threshold = table.Column<double>(type: "double", nullable: false),
                node_filter = table.Column<string>(type: "varchar(63)", maxLength: 63, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                webhook_url = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_alert_rules", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_api_tokens",
            columns: table => new
            {
                id = table.Column<string>(type: "char(32)", maxLength: 32, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                owner_user_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                owner_user_name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                name = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                token_prefix = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                token_hash = table.Column<string>(type: "char(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                permissions_json = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                expires_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                last_used_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                revoked = table.Column<bool>(type: "tinyint(1)", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_api_tokens", x => x.id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateTable(
            name: "kvm_user_totp",
            columns: table => new
            {
                user_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin")
                    .Annotation("MySql:CharSet", "ascii"),
                protected_secret = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                recovery_hashes_json = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_kvm_user_totp", x => x.user_id);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_bin");

        migrationBuilder.CreateIndex(
            name: "ix_alert_event_lookup",
            table: "kvm_alert_events",
            columns: new[] { "rule_id", "node_name", "state" });

        migrationBuilder.CreateIndex(
            name: "ix_api_token_owner",
            table: "kvm_api_tokens",
            column: "owner_user_id");

        migrationBuilder.CreateIndex(
            name: "uq_api_token_hash",
            table: "kvm_api_tokens",
            column: "token_hash",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "kvm_alert_events");

        migrationBuilder.DropTable(
            name: "kvm_alert_rules");

        migrationBuilder.DropTable(
            name: "kvm_api_tokens");

        migrationBuilder.DropTable(
            name: "kvm_user_totp");
    }
}
