using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersonasAndIdentities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "personas",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Audience = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IdentityProvider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    assurance_ial = table.Column<int>(type: "integer", nullable: true),
                    assurance_aal = table.Column<int>(type: "integer", nullable: true),
                    assurance_fal = table.Column<int>(type: "integer", nullable: true),
                    RegulatedCategories = table.Column<List<string>>(type: "text[]", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewBy = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    NeedsReview = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_personas", x => x.Id);
                    table.ForeignKey(
                        name: "FK_personas_persons_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "persons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_personas_OwnerId",
                table: "personas",
                column: "OwnerId");

            // ADR-0012 decision 11: every existing environment principal becomes an active, federated identity with no
            // boundary tags. Fields already present win over the defaults.
            migrationBuilder.Sql("""
                UPDATE agents
                SET "Environments" = (
                    SELECT COALESCE(jsonb_agg('{"State":"Active","CredentialKind":"Federated","BoundaryTags":[]}'::jsonb || e), '[]'::jsonb)
                    FROM jsonb_array_elements("Environments") AS e)
                WHERE jsonb_typeof("Environments") = 'array';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "personas");
        }
    }
}
