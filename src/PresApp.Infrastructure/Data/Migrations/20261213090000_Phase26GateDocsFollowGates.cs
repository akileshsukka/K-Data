using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PresApp.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Gate documentation follows the gates: a gate taken back from Completed no longer asks for its paperwork. The app now
    /// removes the Pending row when a gate leaves Completed; this clears the Pending rows already left behind by gates that
    /// are no longer Completed. Received and N/A rows stay. No model change; nothing to restore on the way down (the app
    /// adds a Pending row again as soon as the gate is Completed).
    /// </summary>
    [DbContext(typeof(PresAppDbContext))]
    [Migration("20261213090000_Phase26GateDocsFollowGates")]
    public partial class Phase26GateDocsFollowGates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                DELETE d FROM [GateDocumentation] d
                LEFT JOIN [AssetPreservation] p ON p.[AssetId] = d.[AssetId]
                WHERE d.[Status] = 'Pending'
                  AND LTRIM(ISNULL(CASE d.[Gate]
                        WHEN 1 THEN p.[G1Status] WHEN 2 THEN p.[G2Status] WHEN 3 THEN p.[G3Status] WHEN 4 THEN p.[G4Status]
                        WHEN 5 THEN p.[G5Status] WHEN 6 THEN p.[G6Status] WHEN 7 THEN p.[G7Status] WHEN 8 THEN p.[G8Status] END, ''))
                      NOT LIKE 'Completed%'
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
