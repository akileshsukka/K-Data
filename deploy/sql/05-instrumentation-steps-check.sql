/*
  Instruments before and after the change to 8 steps (migration Phase29InstrumentationEightSteps). Only reads.

  Run it BEFORE deploying and AFTER, and compare per unit:
    - Closed before = Closed after (an instrument with its 10 steps closed has its 8 closed). In units 39 and 541 nothing changes.
    - In progress and Empty: the same numbers, except an instrument whose only progress was in steps that no longer exist
      and had no equivalent (old 3, 4, 5 and 10): it becomes Empty, and its values are in its history.
*/
SET NOCOUNT ON;

DECLARE @ten bit = CASE WHEN COL_LENGTH('dbo.Unit', 'HasInstrumentationItr') IS NULL THEN 0 ELSE 1 END;
DECLARE @sql nvarchar(max) = N'
SELECT u.Number AS Unit, ' + CASE @ten WHEN 1 THEN N'CASE WHEN u.HasInstrumentationItr = 1 THEN 10 ELSE 8 END' ELSE N'8' END + N' AS Steps, a.IsActive AS Active,
       COUNT(*) AS Instruments,
       SUM(CASE WHEN s.Filled > 0 AND s.Closed = s.Steps AND s.Completed > 0 THEN 1 ELSE 0 END) AS Closed,
       SUM(CASE WHEN s.Filled > 0 AND NOT (s.Closed = s.Steps AND s.Completed > 0) THEN 1 ELSE 0 END) AS InProgress,
       SUM(CASE WHEN s.Filled = 0 THEN 1 ELSE 0 END) AS Empty,
       SUM(f.HasFiles) AS WithStepFiles
FROM dbo.Asset a
JOIN dbo.Unit u ON u.Id = a.UnitId
JOIN dbo.Discipline d ON d.Id = a.DisciplineId
JOIN dbo.AssetPreservation p ON p.AssetId = a.Id
CROSS APPLY (
    SELECT COUNT(*) AS Steps, COUNT(v.S) AS Filled,
           COUNT(CASE WHEN v.S IN (N''Completed'', N''Not Applicable'') THEN 1 END) AS Closed,
           COUNT(CASE WHEN v.S = N''Completed'' THEN 1 END) AS Completed
    FROM (SELECT t.G, NULLIF(LTRIM(RTRIM(t.S)), N'''') AS S
          FROM (VALUES (1, p.G1Status), (2, p.G2Status), (3, p.G3Status), (4, p.G4Status), (5, p.G5Status),
                       (6, p.G6Status), (7, p.G7Status), (8, p.G8Status), (9, p.G9Status), (10, p.G10Status)) t(G, S)
          WHERE t.G <= ' + CASE @ten WHEN 1 THEN N'CASE WHEN u.HasInstrumentationItr = 1 THEN 10 ELSE 8 END' ELSE N'8' END + N') v) s
CROSS APPLY (SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.DocumentLink l WHERE l.AssetId = a.Id AND l.Gate IS NOT NULL AND l.RemovedAtUtc IS NULL) THEN 1 ELSE 0 END AS HasFiles) f
WHERE LTRIM(RTRIM(d.Name)) = N''Instrumentation''
GROUP BY u.Number, a.IsActive' + CASE @ten WHEN 1 THEN N', u.HasInstrumentationItr' ELSE N'' END + N'
ORDER BY u.Number, a.IsActive DESC;';
EXEC sys.sp_executesql @sql;
