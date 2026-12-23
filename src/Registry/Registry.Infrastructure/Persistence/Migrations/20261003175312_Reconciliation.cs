using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Reconciliation runs (plan item 6.10, RG-I03), append-only like the other audit tables.
    /// </summary>
    public partial class Reconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reconciliation_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Sources = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    DriftCount = table.Column<int>(type: "integer", nullable: false),
                    Drifts = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reconciliation_runs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_reconciliation_runs_RunAt",
                table: "reconciliation_runs",
                column: "RunAt");

            migrationBuilder.Sql("CREATE TRIGGER reconciliation_runs_reject_update_delete BEFORE UPDATE OR DELETE ON reconciliation_runs FOR EACH ROW EXECUTE FUNCTION registry_reject_append_only_mutation();");
            migrationBuilder.Sql("CREATE TRIGGER reconciliation_runs_reject_truncate BEFORE TRUNCATE ON reconciliation_runs FOR EACH STATEMENT EXECUTE FUNCTION registry_reject_append_only_mutation();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS reconciliation_runs_reject_truncate ON reconciliation_runs;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS reconciliation_runs_reject_update_delete ON reconciliation_runs;");
            migrationBuilder.DropTable(
                name: "reconciliation_runs");
        }
    }
}
