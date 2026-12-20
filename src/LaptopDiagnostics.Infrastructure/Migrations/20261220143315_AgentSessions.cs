using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgentSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agent_sessions",
                schema: "laptopdiagnostics",
                columns: table => new
                {
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "text", nullable: false),
                    expires_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    security_stamp = table.Column<string>(type: "text", nullable: false),
                    pin_changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_sessions", x => x.token_hash);
                    table.ForeignKey(
                        name: "FK_agent_sessions_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "laptopdiagnostics",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_sessions_expires_utc",
                schema: "laptopdiagnostics",
                table: "agent_sessions",
                column: "expires_utc");

            migrationBuilder.CreateIndex(
                name: "IX_agent_sessions_user_id",
                schema: "laptopdiagnostics",
                table: "agent_sessions",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_sessions",
                schema: "laptopdiagnostics");
        }
    }
}
