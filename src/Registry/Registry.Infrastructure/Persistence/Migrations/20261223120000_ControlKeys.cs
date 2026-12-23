using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Moves control exceptions to the control keys of ADR-0029: widens the column and replaces the former ids. The
    /// mapping is written out here, not read from the catalog, so the migration keeps working when the aliases go.
    /// Audit-trail entries keep the ids they were written with.
    /// </summary>
    public partial class ControlKeys : Migration
    {
        /// <summary>Former id and key pairs, as SQL rows.</summary>
        private const string Pairs = """
                    ('EB-02', 'token-scopes'),
                    ('AS-01', 'persona-assurance'),
                    ('PL-10', 'session-limit'),
                    ('PL-02', 'workload-identity'),
                    ('SP-07', 'admin-mfa'),
                    ('HI-05', 'token-claim-screening'),
                    ('MG-02', 'contract-authorization'),
                    ('LG-06', 'contract-authorization'),
                    ('PL-01', 'manifest-pinning'),
                    ('PL-09', 'write-approval'),
                    ('MG-01', 'backend-mtls'),
                    ('MS-03', 'tool-metadata'),
                    ('MG-F08', 'manifest-signature'),
                    ('MS-16', 'approved-server-stack'),
                    ('PL-07', 'data-model-fit'),
                    ('PL-08', 'provider-hosted-features'),
                    ('PL-06', 'uninspectable-content'),
                    ('LG-04', 'budgets'),
                    ('MG-05', 'rate-limits'),
                    ('PL-03', 'rate-limits'),
                    ('PL-04', 'prompt-inspection'),
                    ('PL-05', 'completion-inspection'),
                    ('MG-06', 'result-inspection'),
                    ('PL-11', 'content-safety'),
                    ('ID-01', 'nonprod-data'),
                    ('ID-04', 'agent-class'),
                    ('ID-06', 'class-limits'),
                    ('LC-04', 'directory-reconciliation'),
                    ('MG-08', 'pipeline-only-config'),
                    ('AR-01', 'approved-agent-stack')
            """;

        /// <summary>
        /// Widens the column and replaces former ids with keys.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ControlId", table: "control_exceptions", type: "character varying(64)", maxLength: 64, nullable: false,
                oldClrType: typeof(string), oldType: "character varying(16)", oldMaxLength: 16);

            migrationBuilder.Sql($"""
                UPDATE control_exceptions e SET "ControlId" = m.key
                FROM (VALUES
                {Pairs}
                ) AS m(id, key)
                WHERE e."ControlId" = m.id;
                """);
        }

        /// <summary>
        /// Restores the former ids and the column width. A merged control returns to the id its component used.
        /// </summary>
        /// <param name="migrationBuilder">Migration builder.</param>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                UPDATE control_exceptions e SET "ControlId" = m.id
                FROM (VALUES
                {Pairs}
                ) AS m(id, key)
                WHERE e."ControlId" = m.key
                  AND m.id <> CASE WHEN e."Component" = 'llm-gateway' THEN 'MG-02' ELSE 'LG-06' END
                  AND m.id <> CASE WHEN e."Component" = 'llm-gateway' THEN 'MG-05' ELSE 'PL-03' END;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "ControlId", table: "control_exceptions", type: "character varying(16)", maxLength: 16, nullable: false,
                oldClrType: typeof(string), oldType: "character varying(64)", oldMaxLength: 64);
        }
    }
}
