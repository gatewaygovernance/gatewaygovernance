using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Registry.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FiveAxisRiskAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Axes",
                table: "risk_assessments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Declaration",
                table: "risk_assessments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SecurityConfirmedAt",
                table: "risk_assessments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SecurityConfirmedBy",
                table: "risk_assessments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Axes",
                table: "risk_assessments");

            migrationBuilder.DropColumn(
                name: "Declaration",
                table: "risk_assessments");

            migrationBuilder.DropColumn(
                name: "SecurityConfirmedAt",
                table: "risk_assessments");

            migrationBuilder.DropColumn(
                name: "SecurityConfirmedBy",
                table: "risk_assessments");
        }
    }
}
