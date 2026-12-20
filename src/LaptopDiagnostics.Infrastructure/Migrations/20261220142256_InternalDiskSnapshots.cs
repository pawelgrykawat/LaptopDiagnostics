using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LaptopDiagnostics.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InternalDiskSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE laptopdiagnostics.hardware_snapshots AS snapshot
                SET disks_json = COALESCE((
                    SELECT jsonb_agg(disk.item ORDER BY disk.position)
                    FROM jsonb_array_elements(report.content_json #> '{inventory,disks,disks,items}')
                         WITH ORDINALITY AS disk(item, position)
                    WHERE disk.item ->> 'role' = 'Internal'
                ), '[]'::jsonb)
                FROM laptopdiagnostics.diagnostic_reports AS report
                WHERE snapshot.report_id = report.report_id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE laptopdiagnostics.hardware_snapshots AS snapshot
                SET disks_json = report.content_json #> '{inventory,disks,disks,items}'
                FROM laptopdiagnostics.diagnostic_reports AS report
                WHERE snapshot.report_id = report.report_id;
                """);
        }
    }
}
