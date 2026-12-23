using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Makes identity principals unique across agents in the database (security audit 2026-11): a principal resolves to
    /// one agent's effective policy, so a second agent listing it, or one agent listing it twice, is refused with a
    /// unique violation. The environments are JSONB, so a trigger checks them under a transaction-scoped advisory lock
    /// that serializes concurrent writers.
    /// </summary>
    public partial class AgentPrincipalUniqueness : Migration
    {
        /// <summary>
        /// Creates the guard function and trigger.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_guard_agent_principals() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    clash text;
                BEGIN
                    PERFORM pg_advisory_xact_lock(hashtext('registry_agent_principals'));

                    SELECT e->>'IdentityPrincipalId' INTO clash
                    FROM jsonb_array_elements(COALESCE(NEW."Environments", '[]'::jsonb)) e
                    GROUP BY 1 HAVING count(*) > 1
                    LIMIT 1;
                    IF clash IS NOT NULL THEN
                        RAISE EXCEPTION 'identity principal % is listed more than once on agent %', clash, NEW."Id"
                            USING ERRCODE = 'unique_violation';
                    END IF;

                    SELECT mine->>'IdentityPrincipalId' INTO clash
                    FROM jsonb_array_elements(COALESCE(NEW."Environments", '[]'::jsonb)) mine
                    WHERE EXISTS (
                        SELECT 1 FROM agents a, jsonb_array_elements(a."Environments") theirs
                        WHERE a."Id" <> NEW."Id" AND theirs->>'IdentityPrincipalId' = mine->>'IdentityPrincipalId')
                    LIMIT 1;
                    IF clash IS NOT NULL THEN
                        RAISE EXCEPTION 'identity principal % is registered to another agent', clash
                            USING ERRCODE = 'unique_violation';
                    END IF;

                    RETURN NEW;
                END;
                $$;
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER agents_guard_principals
                    BEFORE INSERT OR UPDATE OF "Environments" ON agents
                    FOR EACH ROW EXECUTE FUNCTION registry_guard_agent_principals();
                """);
        }

        /// <summary>
        /// Removes the trigger and function.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS agents_guard_principals ON agents;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS registry_guard_agent_principals();");
        }
    }
}
