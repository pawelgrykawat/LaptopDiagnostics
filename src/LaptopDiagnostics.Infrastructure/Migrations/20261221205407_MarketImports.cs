using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MarketImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "market_import_batches",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: false),
                    parser_version = table.Column<string>(type: "text", nullable: false),
                    recognized = table.Column<int>(type: "integer", nullable: false),
                    skipped = table.Column<int>(type: "integer", nullable: false),
                    rejected = table.Column<int>(type: "integer", nullable: false),
                    withdrawn_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_import_batches", x => x.id);
                    table.ForeignKey(
                        name: "FK_market_import_batches_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "market_observations",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    observed = table.Column<DateOnly>(type: "date", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    market = table.Column<string>(type: "text", nullable: false),
                    price_kind = table.Column<string>(type: "text", nullable: false),
                    features = table.Column<string>(type: "jsonb", nullable: false),
                    is_synthetic = table.Column<bool>(type: "boolean", nullable: false),
                    fingerprint = table.Column<string>(type: "text", nullable: false),
                    offer_key = table.Column<string>(type: "text", nullable: false),
                    excluded = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_observations", x => x.id);
                    table.ForeignKey(
                        name: "FK_market_observations_market_import_batches_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "market_import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_market_import_batches_user_id",
                schema: "laptopdiagnostics",
                table: "market_import_batches",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_market_observations_batch_id",
                schema: "laptopdiagnostics",
                table: "market_observations",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "IX_market_observations_is_synthetic_fingerprint_observed",
                schema: "laptopdiagnostics",
                table: "market_observations",
                columns: new[] { "is_synthetic", "fingerprint", "observed" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "market_observations",
                schema: "laptopdiagnostics");

            migrationBuilder.DropTable(
                name: "market_import_batches",
                schema: "laptopdiagnostics");
        }
    }
}
