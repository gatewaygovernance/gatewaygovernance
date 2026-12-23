using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Migration shadow period on contracts (plan item 7.2). The shadow end date is part of the reviewed terms, so the
    /// immutability guard is extended to cover it.
    /// </summary>
    public partial class ContractShadowPeriod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ShadowUntil",
                table: "access_contracts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION registry_guard_contract_update() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 'Draft' AND (
                           NEW."Grants"::text IS DISTINCT FROM OLD."Grants"::text
                        OR NEW."EffectiveFrom" IS DISTINCT FROM OLD."EffectiveFrom"
                        OR NEW."ExpiresAt" IS DISTINCT FROM OLD."ExpiresAt"
                        OR NEW."AgentCallsPerMinute" IS DISTINCT FROM OLD."AgentCallsPerMinute"
                        OR NEW."ShadowUntil" IS DISTINCT FROM OLD."ShadowUntil"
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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

            migrationBuilder.DropColumn(
                name: "ShadowUntil",
                table: "access_contracts");
        }
    }
}
