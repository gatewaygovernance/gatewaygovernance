using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Prompts and resources as governed catalog capabilities (JSONB beside tools). Existing servers get empty lists.
    /// Contract grants gain a capability kind inside their JSON; grants stored earlier have none and read as tools, so
    /// immutable contract versions are not rewritten.
    /// </summary>
    public partial class CatalogPromptsAndResources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Prompts",
                table: "mcp_servers",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Resources",
                table: "mcp_servers",
                type: "jsonb",
                nullable: true);

            migrationBuilder.Sql("""UPDATE mcp_servers SET "Prompts" = '[]'::jsonb, "Resources" = '[]'::jsonb WHERE "Prompts" IS NULL;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Prompts",
                table: "mcp_servers");

            migrationBuilder.DropColumn(
                name: "Resources",
                table: "mcp_servers");
        }
    }
}
