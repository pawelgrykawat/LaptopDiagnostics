using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TechnicalAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "technical_assessments",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_version = table.Column<string>(type: "text", nullable: false),
                    grade = table.Column<string>(type: "text", nullable: false),
                    assessed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_technical_assessments", x => x.id);
                    table.ForeignKey(
                        name: "FK_technical_assessments_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_technical_assessments_report_id_assessed_at_utc_id",
                schema: "laptopdiagnostics",
                table: "technical_assessments",
                columns: new[] { "report_id", "assessed_at_utc", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "technical_assessments",
                schema: "laptopdiagnostics");
        }
    }
}
