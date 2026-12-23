using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Enforces contract immutability in the database (RG-03): once a version leaves Draft its content (grants, window,
    /// ceilings, identity) cannot change; terminal versions (Rejected, Revoked) cannot change status; and contract rows
    /// can never be deleted, so history is complete.
    /// </summary>
    public partial class ContractImmutability : Migration
    {
        /// <summary>
        /// Creates the guard function and triggers.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_guard_contract_update() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 'Draft' AND (
                           NEW."Grants"::text IS DISTINCT FROM OLD."Grants"::text
                        OR NEW."EffectiveFrom" IS DISTINCT FROM OLD."EffectiveFrom"
                        OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt"
                        OR NEW."AgentCallsPerMinute" IS DISTINCT FROM OLD."AgentCallsPerMinute"
                        OR NEW."AgentId" IS DISTINCT FROM OLD."AgentId"
                        OR NEW."Version" IS DISTINCT FROM OLD."Version") THEN
                        RAISE EXCEPTION 'access contract % v% is immutable once submitted', OLD."Id", OLD."Version"
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF OLD."Status" IN ('Rejected', 'Revoked') AND NEW."Status" <> OLD."Status" THEN
                        RAISE EXCEPTION 'access contract % is in a terminal state', OLD."Id"
                            USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                """);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_reject_contract_delete() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'access contract history is immutable: DELETE is not permitted'
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER access_contracts_guard_update
                    BEFORE UPDATE ON access_contracts
                    FOR EACH ROW EXECUTE FUNCTION registry_guard_contract_update();
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER access_contracts_reject_delete
                    BEFORE DELETE ON access_contracts
                    FOR EACH ROW EXECUTE FUNCTION registry_reject_contract_delete();
                """);
        }

        /// <summary>
        /// Removes the triggers and functions.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS access_contracts_reject_delete ON access_contracts;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS access_contracts_guard_update ON access_contracts;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS registry_reject_contract_delete();");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS registry_guard_contract_update();");
        }
    }
}
