using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Audit pipeline tables (plan items 4.9–4.10): the invocation audit query store, the registry trail export watermark
    /// and recorded audit queries. Both audit tables are append-only at the database level, like <c>audit_events</c>.
    /// </summary>
    public partial class AuditPipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_export_watermark",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    LastSequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_export_watermark", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "audit_queries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ExecutedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Filters = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_queries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "invocation_audit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubjectId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Tool = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Document = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invocation_audit", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_queries_ExecutedAt",
                table: "audit_queries",
                column: "ExecutedAt");

            migrationBuilder.CreateIndex(
                name: "IX_invocation_audit_AgentId_Timestamp",
                table: "invocation_audit",
                columns: new[] { "AgentId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_invocation_audit_EventId",
                table: "invocation_audit",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invocation_audit_SubjectId_Timestamp",
                table: "invocation_audit",
                columns: new[] { "SubjectId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_invocation_audit_Timestamp",
                table: "invocation_audit",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_invocation_audit_Tool_Timestamp",
                table: "invocation_audit",
                columns: new[] { "Tool", "Timestamp" });

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_reject_append_only_mutation() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% is append-only: % is not permitted', TG_TABLE_NAME, TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                """);
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"CREATE TRIGGER {table}_reject_update_delete BEFORE UPDATE OR DELETE ON {table} FOR EACH ROW EXECUTE FUNCTION registry_reject_append_only_mutation();");
                migrationBuilder.Sql($"CREATE TRIGGER {table}_reject_truncate BEFORE TRUNCATE ON {table} FOR EACH STATEMENT EXECUTE FUNCTION registry_reject_append_only_mutation();");
            }
        }

        /// <summary>Tables protected by append-only triggers.</summary>
        private static readonly string[] AppendOnlyTables = ["invocation_audit", "audit_queries"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS {table}_reject_truncate ON {table};");
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS {table}_reject_update_delete ON {table};");
            }

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS registry_reject_append_only_mutation();");
            migrationBuilder.DropTable(
                name: "audit_export_watermark");

            migrationBuilder.DropTable(
                name: "audit_queries");

            migrationBuilder.DropTable(
                name: "invocation_audit");
        }
    }
}
