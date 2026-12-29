using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PresApp.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Instruments follow the Form Y3 of 29-Dec-2026, with 8 steps, in every unit.
    /// <list type="bullet">
    /// <item>Units 31, 32, 41 and 42 had an earlier Form Y3 with 10. Its steps 1, 2, 6, 7, 8 and 9 are now 1, 2, 4, 6, 7 and 8. An
    /// instrument with the 10 closed has the 8 closed (3 and 5, new, become Completed); any other keeps the equivalent ones and
    /// has 3 and 5 empty. Comments of the steps without an equivalent go to step 8, saying where they come from.</item>
    /// <item>Units 39 and 541 keep their 8 statuses; only the names of the steps change.</item>
    /// <item>Preservation dates, Record Nos. and files are not touched, every changed value is in the history, and the old columns
    /// G9 and G10 keep what they had.</item>
    /// <item>Documents: signed ITR or additional document. The files already in a gate count as signed ITR.</item>
    /// </list>
    /// </summary>
    public partial class Phase29InstrumentationEightSteps : Migration
    {
        private const string Convert = """
            SET NOCOUNT ON;
            DECLARE @now datetime2 = SYSUTCDATETIME(), @by nvarchar(256) = N'System (instrumentation ITR of 8 steps)', @batch uniqueidentifier = NEWID();

            -- Files already in a gate count as its signed ITR, as until now.
            UPDATE [DocumentLink] SET [IsSignedItr] = 1 WHERE [Gate] IS NOT NULL;

            -- ---- instruments that had the 10 steps
            SELECT p.[AssetId], p.[G1Status], p.[G2Status], p.[G3Status], p.[G4Status], p.[G5Status], p.[G6Status], p.[G7Status], p.[G8Status], p.[G9Status], p.[G10Status],
                   p.[G1Comments], p.[G2Comments], p.[G3Comments], p.[G4Comments], p.[G5Comments], p.[G6Comments], p.[G7Comments], p.[G8Comments], p.[G9Comments], p.[G10Comments], p.[CurrentGate],
                   CASE WHEN (LTRIM(RTRIM(p.G1Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G2Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G3Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G4Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G5Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G6Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G7Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G8Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G9Status)) IN (N'Completed', N'Not Applicable'))
                         AND (LTRIM(RTRIM(p.G10Status)) IN (N'Completed', N'Not Applicable'))
                         AND N'Completed' IN (LTRIM(RTRIM(p.G1Status)), LTRIM(RTRIM(p.G2Status)), LTRIM(RTRIM(p.G3Status)), LTRIM(RTRIM(p.G4Status)), LTRIM(RTRIM(p.G5Status)), LTRIM(RTRIM(p.G6Status)), LTRIM(RTRIM(p.G7Status)), LTRIM(RTRIM(p.G8Status)), LTRIM(RTRIM(p.G9Status)), LTRIM(RTRIM(p.G10Status))) THEN 1 ELSE 0 END AS [Closed]
            INTO #old
            FROM [AssetPreservation] p
            JOIN [Asset] a ON a.[Id] = p.[AssetId]
            JOIN [Unit] u ON u.[Id] = a.[UnitId]
            JOIN [Discipline] d ON d.[Id] = a.[DisciplineId]
            WHERE u.[HasInstrumentationItr] = 1 AND LTRIM(RTRIM(d.[Name])) = N'Instrumentation';

            SELECT o.[AssetId], o.[Closed],
                   o.[G1Status] AS S1, o.[G2Status] AS S2, CASE WHEN o.[Closed] = 1 THEN N'Completed' END AS S3, o.[G6Status] AS S4,
                   CASE WHEN o.[Closed] = 1 THEN N'Completed' END AS S5, o.[G7Status] AS S6, o.[G8Status] AS S7, o.[G9Status] AS S8,
                   o.[G1Comments] AS C1, o.[G2Comments] AS C2, o.[G6Comments] AS C4, o.[G7Comments] AS C6, o.[G8Comments] AS C7,
                   LEFT(STUFF(CAST(N'' AS nvarchar(max)) + ISNULL(NCHAR(10) + NULLIF(o.[G9Comments], N''), N'')
                        + ISNULL(NCHAR(10) + N'Previous step 3 (Pressure-retaining components inspected): ' + NULLIF(o.[G3Comments], N''), N'')
                        + ISNULL(NCHAR(10) + N'Previous step 4 (Preservation monitoring records reviewed): ' + NULLIF(o.[G4Comments], N''), N'')
                        + ISNULL(NCHAR(10) + N'Previous step 5 (Instruments restored to operational configuration): ' + NULLIF(o.[G5Comments], N''), N'')
                        + ISNULL(NCHAR(10) + N'Previous step 10 (Required inspections completed): ' + NULLIF(o.[G10Comments], N''), N''), 1, 1, N''), 4000) AS C8,
                   CAST(o.[CurrentGate] AS nvarchar(20)) AS [Gate]
            INTO #new
            FROM #old o;

            UPDATE n SET [Gate] = COALESCE(
                (SELECT TOP 1 N'G' + CAST(v.g AS nvarchar(2)) FROM (VALUES (1, n.S1), (2, n.S2), (3, n.S3), (4, n.S4), (5, n.S5), (6, n.S6), (7, n.S7), (8, n.S8)) v(g, s) WHERE LTRIM(RTRIM(v.s)) = N'Completed' ORDER BY v.g DESC), N'New')
            FROM #new n WHERE n.[Gate] NOT IN (N'New', N'RemovedFromSite');

            -- What changes goes to the history. Source Migration: it is not work done that day (daily report).
            INSERT INTO [ChangeLog] ([EntityType], [EntityKey], [AssetId], [Field], [OldValue], [NewValue], [ChangedAtUtc], [ChangedBy], [Source], [BatchId])
            SELECT N'AssetPreservation', LOWER(CONVERT(nvarchar(36), n.[AssetId])), n.[AssetId], v.f, v.o, v.n, @now, @by, N'Migration', @batch
            FROM #new n JOIN #old o ON o.[AssetId] = n.[AssetId]
            CROSS APPLY (VALUES
                (N'G1Status', CAST(o.[G1Status] AS nvarchar(max)), CAST(n.S1 AS nvarchar(max))),
                (N'G2Status', CAST(o.[G2Status] AS nvarchar(max)), CAST(n.S2 AS nvarchar(max))),
                (N'G3Status', CAST(o.[G3Status] AS nvarchar(max)), CAST(n.S3 AS nvarchar(max))),
                (N'G4Status', CAST(o.[G4Status] AS nvarchar(max)), CAST(n.S4 AS nvarchar(max))),
                (N'G5Status', CAST(o.[G5Status] AS nvarchar(max)), CAST(n.S5 AS nvarchar(max))),
                (N'G6Status', CAST(o.[G6Status] AS nvarchar(max)), CAST(n.S6 AS nvarchar(max))),
                (N'G7Status', CAST(o.[G7Status] AS nvarchar(max)), CAST(n.S7 AS nvarchar(max))),
                (N'G8Status', CAST(o.[G8Status] AS nvarchar(max)), CAST(n.S8 AS nvarchar(max))),
                (N'G1Comments', o.[G1Comments], n.C1),
                (N'G2Comments', o.[G2Comments], n.C2),
                (N'G3Comments', o.[G3Comments], NULL),
                (N'G4Comments', o.[G4Comments], n.C4),
                (N'G5Comments', o.[G5Comments], NULL),
                (N'G6Comments', o.[G6Comments], n.C6),
                (N'G7Comments', o.[G7Comments], n.C7),
                (N'G8Comments', o.[G8Comments], n.C8),
                (N'CurrentGate', CASE o.[CurrentGate] WHEN N'RemovedFromSite' THEN N'Removed from Site' ELSE o.[CurrentGate] END, CASE n.[Gate] WHEN N'RemovedFromSite' THEN N'Removed from Site' ELSE n.[Gate] END)) v(f, o, n)
            WHERE ISNULL(v.o, N'') <> ISNULL(v.n, N'');

            -- G9 and G10 stay as they were (not used any more).
            UPDATE p SET [G1Status] = n.S1, [G2Status] = n.S2, [G3Status] = n.S3, [G4Status] = n.S4, [G5Status] = n.S5, [G6Status] = n.S6, [G7Status] = n.S7, [G8Status] = n.S8,
                [G1Comments] = n.C1, [G2Comments] = n.C2, [G3Comments] = NULL, [G4Comments] = n.C4, [G5Comments] = NULL, [G6Comments] = n.C6, [G7Comments] = n.C7, [G8Comments] = n.C8,
                [CurrentGate] = n.[Gate], [UpdatedAtUtc] = @now, [UpdatedBy] = @by
            FROM [AssetPreservation] p JOIN #new n ON n.[AssetId] = p.[AssetId]
            WHERE EXISTS (SELECT 1 FROM [ChangeLog] c WHERE c.[BatchId] = @batch AND c.[AssetId] = p.[AssetId]);
            UPDATE [AssetPreservation] SET [CurrentGate] = N'G8' WHERE [CurrentGate] IN (N'G9', N'G10');

            -- ---- their files: old step -> new step; the steps without an equivalent go to 8. A file of the 10 steps covers the 8.
            SELECT l.[Id], l.[DocumentId], l.[AssetId], l.[Gate] AS o,
                   CASE WHEN f.[All10] = 1 AND l.[Gate] IN (3, 5) THEN l.[Gate]
                        ELSE CASE l.[Gate] WHEN 1 THEN 1 WHEN 2 THEN 2 WHEN 6 THEN 4 WHEN 7 THEN 6 WHEN 8 THEN 7 ELSE 8 END END AS n
            INTO #links
            FROM [DocumentLink] l
            JOIN #old i ON i.[AssetId] = l.[AssetId]
            CROSS APPLY (SELECT CASE WHEN COUNT(DISTINCT x.[Gate]) = 10 THEN 1 ELSE 0 END AS [All10] FROM [DocumentLink] x
                         WHERE x.[DocumentId] = l.[DocumentId] AND x.[AssetId] = l.[AssetId] AND x.[RemovedAtUtc] IS NULL AND x.[Gate] IS NOT NULL) f
            WHERE l.[RemovedAtUtc] IS NULL AND l.[Gate] IS NOT NULL;

            WITH r AS (SELECT [Id], n, ROW_NUMBER() OVER (PARTITION BY [DocumentId], [AssetId], n ORDER BY CASE o WHEN 9 THEN 0 ELSE 1 END, [Id]) AS k FROM #links)
            UPDATE l SET [Gate] = r.n, [RemovedAtUtc] = CASE WHEN r.k > 1 THEN @now END, [RemovedBy] = CASE WHEN r.k > 1 THEN @by END
            FROM [DocumentLink] l JOIN r ON r.[Id] = l.[Id];

            -- ---- their documentation: the same steps
            SELECT g.*, CASE WHEN f.[All10] = 1 AND g.[Gate] IN (3, 5) THEN g.[Gate]
                        ELSE CASE g.[Gate] WHEN 1 THEN 1 WHEN 2 THEN 2 WHEN 6 THEN 4 WHEN 7 THEN 6 WHEN 8 THEN 7 ELSE 8 END END AS n
            INTO #docs
            FROM (SELECT [Id], [AssetId], [Gate], [Status] FROM [GateDocumentation]) g
            JOIN #old i ON i.[AssetId] = g.[AssetId]
            CROSS APPLY (SELECT CASE WHEN COUNT(*) = 10 THEN 1 ELSE 0 END AS [All10] FROM [GateDocumentation] x WHERE x.[AssetId] = g.[AssetId] AND x.[Status] <> N'Pending') f;

            WITH r AS (SELECT [Id], ROW_NUMBER() OVER (PARTITION BY [AssetId], n ORDER BY CASE [Status] WHEN N'Pending' THEN 1 ELSE 0 END, CASE [Gate] WHEN 9 THEN 0 ELSE 1 END, [Id]) AS k FROM #docs)
            DELETE g FROM [GateDocumentation] g JOIN r ON r.[Id] = g.[Id] WHERE r.k > 1;
            UPDATE g SET [Gate] = d.n, [UpdatedAtUtc] = @now, [UpdatedBy] = @by FROM [GateDocumentation] g JOIN #docs d ON d.[Id] = g.[Id] WHERE g.[Gate] <> d.n;

            INSERT INTO [GateDocumentation] ([AssetId], [Gate], [Status], [CreatedAtUtc], [CreatedBy], [UpdatedAtUtc], [UpdatedBy])
            SELECT n.[AssetId], v.g, N'Pending', @now, @by, @now, @by
            FROM #new n CROSS APPLY (VALUES (1, n.S1), (2, n.S2), (3, n.S3), (4, n.S4), (5, n.S5), (6, n.S6), (7, n.S7), (8, n.S8)) v(g, s)
            WHERE n.[Closed] = 1 AND LTRIM(RTRIM(v.s)) = N'Completed'
              AND NOT EXISTS (SELECT 1 FROM [GateDocumentation] g WHERE g.[AssetId] = n.[AssetId] AND g.[Gate] = v.g);

            -- ---- every instrument (units 39 and 541 too): one signed document, asked for when the 8 steps are closed
            DELETE g
            FROM [GateDocumentation] g
            JOIN [Asset] a ON a.[Id] = g.[AssetId]
            JOIN [Discipline] d ON d.[Id] = a.[DisciplineId]
            JOIN [AssetPreservation] p ON p.[AssetId] = a.[Id]
            WHERE LTRIM(RTRIM(d.[Name])) = N'Instrumentation' AND g.[Status] = N'Pending'
              AND NOT (ISNULL(LTRIM(RTRIM(p.G1Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G2Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G3Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G4Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G5Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G6Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G7Status)), N'') IN (N'Completed', N'Not Applicable')
                   AND ISNULL(LTRIM(RTRIM(p.G8Status)), N'') IN (N'Completed', N'Not Applicable'));

            DROP TABLE #docs; DROP TABLE #links; DROP TABLE #new; DROP TABLE #old;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AssetPreservation_G10Status",
                table: "AssetPreservation");

            migrationBuilder.DropIndex(
                name: "IX_AssetPreservation_G9Status",
                table: "AssetPreservation");

            migrationBuilder.AddColumn<bool>(
                name: "IsSignedItr",
                table: "DocumentLink",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // EXEC: in a script the batch is compiled before the new column exists.
            migrationBuilder.Sql("EXEC(N'" + Convert.Replace("'", "''") + "')");

            migrationBuilder.DropColumn(
                name: "HasInstrumentationItr",
                table: "Unit");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSignedItr",
                table: "DocumentLink");

            migrationBuilder.AddColumn<bool>(
                name: "HasInstrumentationItr",
                table: "Unit",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // The steps are not converted back to 10 (restore the backup for that; the previous values are also in the history),
            // so no unit is marked again: its 8 steps would show under the names of the 10, and Up would convert them twice.

            migrationBuilder.CreateIndex(
                name: "IX_AssetPreservation_G10Status",
                table: "AssetPreservation",
                column: "G10Status");

            migrationBuilder.CreateIndex(
                name: "IX_AssetPreservation_G9Status",
                table: "AssetPreservation",
                column: "G9Status");
        }
    }
}
