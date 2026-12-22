using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HedonicValuations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "valuation_models",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    synthetic = table.Column<bool>(type: "boolean", nullable: false),
                    trained_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: true),
                    first = table.Column<DateOnly>(type: "date", nullable: false),
                    last = table.Column<DateOnly>(type: "date", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    version = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_valuation_models", x => x.id);
                    table.ForeignKey(
                        name: "FK_valuation_models_users_author_id",
                        column: x => x.author_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "valuation_rules",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'2', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    battery = table.Column<decimal>(type: "numeric", nullable: false),
                    small_drive = table.Column<decimal>(type: "numeric", nullable: false),
                    large_drive = table.Column<decimal>(type: "numeric", nullable: false),
                    parts_factor = table.Column<decimal>(type: "numeric", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_valuation_rules", x => x.id);
                    table.ForeignKey(
                        name: "FK_valuation_rules_users_author_id",
                        column: x => x.author_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "valuations",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assessment_id = table.Column<long>(type: "bigint", nullable: false),
                    model_id = table.Column<long>(type: "bigint", nullable: false),
                    rules_id = table.Column<long>(type: "bigint", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: true),
                    result = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_valuations", x => x.id);
                    table.ForeignKey(
                        name: "FK_valuations_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_valuations_technical_assessments_assessment_id",
                        column: x => x.assessment_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "technical_assessments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_valuations_users_author_id",
                        column: x => x.author_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_valuations_valuation_models_model_id",
                        column: x => x.model_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "valuation_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_valuations_valuation_rules_rules_id",
                        column: x => x.rules_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "valuation_rules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "valuation_decisions",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    valuation_id = table.Column<long>(type: "bigint", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    price = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_valuation_decisions", x => x.id);
                    table.ForeignKey(
                        name: "FK_valuation_decisions_users_author_id",
                        column: x => x.author_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_valuation_decisions_valuations_valuation_id",
                        column: x => x.valuation_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "valuations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "laptopdiagnostics",
                table: "valuation_rules",
                columns: new[] { "id", "author_id", "battery", "created_utc", "large_drive", "parts_factor", "small_drive", "version" },
                values: new object[] { 1L, null, 200m, new DateTimeOffset(new DateTime(2026, 12, 22, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 250m, 0.25m, 150m, "1.0" });

            migrationBuilder.CreateIndex(
                name: "IX_valuation_decisions_author_id",
                schema: "laptopdiagnostics",
                table: "valuation_decisions",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuation_decisions_valuation_id",
                schema: "laptopdiagnostics",
                table: "valuation_decisions",
                column: "valuation_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuation_models_author_id",
                schema: "laptopdiagnostics",
                table: "valuation_models",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuation_models_synthetic_id",
                schema: "laptopdiagnostics",
                table: "valuation_models",
                columns: new[] { "synthetic", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_valuation_rules_author_id",
                schema: "laptopdiagnostics",
                table: "valuation_rules",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuations_assessment_id",
                schema: "laptopdiagnostics",
                table: "valuations",
                column: "assessment_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuations_author_id",
                schema: "laptopdiagnostics",
                table: "valuations",
                column: "author_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuations_model_id",
                schema: "laptopdiagnostics",
                table: "valuations",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuations_report_id",
                schema: "laptopdiagnostics",
                table: "valuations",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "IX_valuations_rules_id",
                schema: "laptopdiagnostics",
                table: "valuations",
                column: "rules_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "valuation_decisions",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "valuations",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "valuation_models",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "valuation_rules",
                schema: "laptopdiagnostics");
        }
    }
}
