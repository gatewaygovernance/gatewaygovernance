using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ServerOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Bounds",
                table: "mcp_servers",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Egress",
                table: "mcp_servers",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Operations",
                table: "mcp_servers",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Bounds",
                table: "mcp_servers");

            migrationBuilder.DropColumn(
                name: "Egress",
                table: "mcp_servers");

            migrationBuilder.DropColumn(
                name: "Operations",
                table: "mcp_servers");
        }
    }
}
