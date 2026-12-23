using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class VisualInspections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "visual",
                schema: "laptopdiagnostics",
                table: "valuation_rules",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "visual_assessments",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    notes = table.Column<string>(type: "text", nullable: true),
                    items = table.Column<string>(type: "jsonb", nullable: false),
                    swollen = table.Column<bool>(type: "boolean", nullable: false),
                    cracked = table.Column<bool>(type: "boolean", nullable: false),
                    broken_hinge = table.Column<bool>(type: "boolean", nullable: false),
                    missing_charger = table.Column<bool>(type: "boolean", nullable: false),
                    manual = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_visual_assessments", x => new { x.report_id, x.version });
                    table.ForeignKey(
                        name: "FK_visual_assessments_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_visual_assessments_users_author_id",
                        column: x => x.author_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO laptopdiagnostics.valuation_rules
                    (battery,small_drive,large_drive,parts_factor,created_utc,version,visual)
                SELECT battery,small_drive,large_drive,parts_factor,now(),'1.1',
                    '{"Minor":2,"Visible":6,"Severe":12,"Limit":30,"Screen":350,"Hinge":150,"Charger":80}'::jsonb
                FROM laptopdiagnostics.valuation_rules ORDER BY id DESC LIMIT 1
                """);

            migrationBuilder.CreateIndex(
                name: "IX_visual_assessments_author_id",
                schema: "laptopdiagnostics",
                table: "visual_assessments",
                column: "author_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "visual_assessments",
                schema: "laptopdiagnostics");

            migrationBuilder.DropColumn(
                name: "visual",
                schema: "laptopdiagnostics",
                table: "valuation_rules");
        }
    }
}
