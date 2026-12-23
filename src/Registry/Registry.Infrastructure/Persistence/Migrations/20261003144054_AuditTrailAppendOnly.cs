using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Makes <c>audit_events</c> append-only at the database level (RG-03): UPDATE, DELETE and TRUNCATE raise an error
    /// for every role, including the application's own. Production should additionally grant the application role only
    /// INSERT and SELECT on the table.
    /// </summary>
    public partial class AuditTrailAppendOnly : Migration
    {
        /// <summary>
        /// Creates the rejecting trigger function and attaches row- and statement-level triggers.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_reject_audit_mutation() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'audit_events is append-only: % is not permitted', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER audit_events_reject_update_delete
                    BEFORE UPDATE OR DELETE ON audit_events
                    FOR EACH ROW EXECUTE FUNCTION registry_reject_audit_mutation();
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER audit_events_reject_truncate
                    BEFORE TRUNCATE ON audit_events
                    FOR EACH STATEMENT EXECUTE FUNCTION registry_reject_audit_mutation();
                """);
        }

        /// <summary>
        /// Removes the triggers and function.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS audit_events_reject_truncate ON audit_events;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS audit_events_reject_update_delete ON audit_events;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS registry_reject_audit_mutation();");
        }
    }
}
