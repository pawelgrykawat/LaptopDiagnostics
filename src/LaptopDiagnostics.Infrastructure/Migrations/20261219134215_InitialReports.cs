using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "laptopdiagnostics");

            migrationBuilder.CreateTable(
                name: "devices",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "device_identifiers",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    manufacturer = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    first_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_identifiers", x => x.id);
                    table.ForeignKey(
                        name: "FK_device_identifiers_devices_device_id",
                        column: x => x.device_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "diagnostic_reports",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    schema_version = table.Column<string>(type: "text", nullable: false),
                    agent_version = table.Column<string>(type: "text", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    original_bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    content_json = table.Column<string>(type: "jsonb", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_diagnostic_reports", x => x.report_id);
                    table.ForeignKey(
                        name: "FK_diagnostic_reports_devices_device_id",
                        column: x => x.device_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "benchmark_results",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    method_id = table.Column<string>(type: "text", nullable: false),
                    method_version = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    median = table.Column<double>(type: "double precision", nullable: true),
                    unit = table.Column<string>(type: "text", nullable: false),
                    relative_spread = table.Column<double>(type: "double precision", nullable: true),
                    valid_trials = table.Column<int>(type: "integer", nullable: false),
                    on_ac_power = table.Column<bool>(type: "boolean", nullable: true),
                    power_mode = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_benchmark_results", x => x.id);
                    table.ForeignKey(
                        name: "FK_benchmark_results_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hardware_snapshots",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    manufacturer = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    model = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    family = table.Column<string>(type: "text", nullable: true),
                    cpu_name = table.Column<string>(type: "text", nullable: true),
                    cpu_cores = table.Column<int>(type: "integer", nullable: true),
                    cpu_threads = table.Column<int>(type: "integer", nullable: true),
                    ram_bytes = table.Column<decimal>(type: "numeric(20,0)", precision: 20, scale: 0, nullable: true),
                    ram_module_count = table.Column<int>(type: "integer", nullable: true),
                    graphics_json = table.Column<string>(type: "jsonb", nullable: false),
                    disks_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hardware_snapshots", x => x.report_id);
                    table.ForeignKey(
                        name: "FK_hardware_snapshots_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "report_import_conflicts",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    received_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    original_bytes = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_report_import_conflicts", x => x.id);
                    table.ForeignKey(
                        name: "FK_report_import_conflicts_diagnostic_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "diagnostic_reports",
                        principalColumn: "report_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_benchmark_results_report_id",
                schema: "laptopdiagnostics",
                table: "benchmark_results",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "IX_device_identifiers_device_id",
                schema: "laptopdiagnostics",
                table: "device_identifiers",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_device_identifiers_kind_manufacturer_value",
                schema: "laptopdiagnostics",
                table: "device_identifiers",
                columns: new[] { "kind", "manufacturer", "value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_diagnostic_reports_device_id",
                schema: "laptopdiagnostics",
                table: "diagnostic_reports",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_diagnostic_reports_imported_at_utc",
                schema: "laptopdiagnostics",
                table: "diagnostic_reports",
                column: "imported_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_hardware_snapshots_manufacturer_model",
                schema: "laptopdiagnostics",
                table: "hardware_snapshots",
                columns: new[] { "manufacturer", "model" });

            migrationBuilder.CreateIndex(
                name: "IX_hardware_snapshots_model",
                schema: "laptopdiagnostics",
                table: "hardware_snapshots",
                column: "model");

            migrationBuilder.CreateIndex(
                name: "IX_report_import_conflicts_report_id",
                schema: "laptopdiagnostics",
                table: "report_import_conflicts",
                column: "report_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "benchmark_results",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "device_identifiers",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "hardware_snapshots",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "report_import_conflicts",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "diagnostic_reports",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "devices",
                schema: "laptopdiagnostics");
        }
    }
}
