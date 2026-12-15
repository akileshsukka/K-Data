using Microsoft.EntityFrameworkCore;
using PresApp.Api.Assets;
using PresApp.Api.Hosting;
using PresApp.Domain.Assets;
using PresApp.Domain.Reporting;
using PresApp.Domain.Rules;
using PresApp.Infrastructure.Data;

namespace PresApp.Api.Reporting;

/// <summary>One discipline of a unit in the daily report. <see cref="GateProgressPct"/> null: every tag is not applicable.</summary>
public sealed record DailyDisciplineRow(string Discipline, int Tags, int NotApplicable, int Preserved, int Hold, decimal? GateProgressPct);

/// <summary>Tags completed on the day of one discipline row (same name as in <see cref="DailyUnitDto.Disciplines"/>).</summary>
public sealed record DailyCompletedGroup(string Discipline, List<string> Tags);

/// <summary>A preserved tag and the discipline row it is counted in.</summary>
internal sealed record PreservedTag(string Tag, string Discipline);

/// <summary>Figures of one scope (mechanical or E&amp;I) of a unit at a moment; <see cref="PreservedTags"/> by first asset id;
/// <see cref="Steps"/> / <see cref="StepsDone"/> = the gate steps counted in the gate progress and those completed.</summary>
internal sealed record ReportFigures(int Tags, int NotApplicable, int Preserved, int Hold, List<DailyDisciplineRow> Disciplines, Dictionary<Guid, PreservedTag> PreservedTags,
    int Steps, int StepsDone);

/// <summary>
/// One unit in the daily report, at the end of the day (and, for the change, at the end of the day before).
/// <see cref="PreservedPct"/> = preserved ÷ (tags − not applicable). Piping lines are apart and never in these figures.
/// <see cref="CompletedByDiscipline"/> = the same tags as <see cref="CompletedTags"/>, by discipline in the order of the
/// table (24-nov; <see cref="CompletedTags"/> stays for readers that do not know the groups).
/// <see cref="GateProgressPct"/> (26-nov) = the % the reports show: gate steps completed ÷ gate steps
/// (<see cref="GateStepsDone"/> ÷ <see cref="GateSteps"/>), the same counting as the "Overall progress" of the Unit overview,
/// so the daily report and the unit PDF agree; the steps let EPCS add units together.
/// </summary>
public sealed record DailyUnitDto(
    int UnitId, int UnitNumber, string UnitName, string PlantName, bool Grouped,
    int Tags, int NotApplicable, int Applicable, int Preserved, int Hold, decimal PreservedPct,
    int PreservedDayBefore, decimal PreservedPctDayBefore,
    List<DailyDisciplineRow> Disciplines, List<string> CompletedTags,
    int Lines, int LinesPreserved, List<UnitHighlightDto> Highlights, List<DailyCompletedGroup> CompletedByDiscipline,
    int GateSteps, int GateStepsDone, int GateStepsDoneDayBefore, decimal GateProgressPct, decimal GateProgressPctDayBefore);

/// <summary>Sum of the units, counted by tag and by gate step (never an average of the unit %).</summary>
public sealed record DailyTotalsDto(int Tags, int NotApplicable, int Applicable, int Preserved, int Hold, decimal PreservedPct, int CompletedOnDay,
    int Lines, int LinesPreserved, int GateSteps, int GateStepsDone, int GateStepsDoneDayBefore, decimal GateProgressPct, decimal GateProgressPctDayBefore);

/// <summary>One unit's daily card: its figures and its activities from EPCS (<see cref="ActivitiesError"/> when they could not be read).</summary>
public sealed record DailyCardDto(DateOnly Date, DailyUnitDto Unit, List<EpcsActivity> Activities, string? ActivitiesError);

/// <summary>The daily report of one site day: the day ends at midnight UAE time (<see cref="CutoffUtc"/>).</summary>
public sealed record DailySummaryDto(DateOnly Date, DateTime CutoffUtc, DateTime GeneratedAtUtc, List<DailyUnitDto> Units, DailyTotalsDto Totals);

/// <summary>
/// Preservation figures of every unit for the daily report, the same counting as the Unit overview (Preserved = G4 N2
/// blanketing completed, E&amp;I = E1–E7 closed (the 10 steps for an instrument with Form Y3), electrical items only unless the unit's E&amp;I settings count the instruments
/// (<see cref="EiSettings"/>); categories for hold and not applicable; always as the client, a split
/// item being one tag). Statuses are those at the end of the day, rebuilt from the change log, so the
/// report of a past day does not move when work continues; "completed on the day" = tags preserved at the end of the
/// day that were not at its start.
/// </summary>
public sealed class DailySummary(PresAppDbContext db, UnitDashboard dashboard, UnitHighlightService highlights, TimeProvider clock)
{
    /// <param name="unitId">Only this unit (its panel in the Unit overview); null = every unit with active equipment.</param>
    public async Task<DailySummaryDto> GetAsync(DateOnly? date, CancellationToken ct, int? unitId = null)
    {
        var today = SiteClock.Today(clock);
        var day = date ?? today.AddDays(-1);
        if (day > today) throw ApiProblem.Invalid("The daily report cannot be for a day that has not started.");
        var startUtc = SiteClock.StartOfDayUtc(day);
        var endUtc = SiteClock.StartOfDayUtc(day.AddDays(1));

        var units = await db.Units.AsNoTracking().Include(u => u.Plant)
            .Where(u => unitId == null ? u.IsActive && db.Assets.Any(a => a.UnitId == u.Id && a.IsActive) : u.Id == unitId)
            .OrderBy(u => u.Number).ToListAsync(ct);
        var notes = await highlights.ForDayAsync(day, ct);

        var result = new List<DailyUnitDto>();
        foreach (var unit in units)
        {
            var history = await StatusHistory.LoadAsync(db, unit.Id, startUtc, ct);
            string? AtEnd(Guid id, string field, string? current) => history.ValueAt(id, field, current, endUtc);
            string? AtStart(Guid id, string field, string? current) => history.ValueAt(id, field, current, startUtc);
            // Always as the client: a split item is one tag (its client tag), preserved once any part has G4 / E1–E7 closed,
            // so splitting never raises the counts the client already had.
            const bool grouped = true;

            // E&I: electrical only unless the unit counts its instruments too (24-nov: the instrument lists are far larger).
            var part = await EiSettings.ReportPartAsync(db, unit.Id, ct);
            var mechanical = await dashboard.ReportFiguresAsync(unit.Id, CategoryScope.Mechanical, grouped, AtEnd, ct);
            var ei = await dashboard.ReportFiguresAsync(unit.Id, CategoryScope.ElectricalInstrument, grouped, AtEnd, ct, part);
            var mechanicalBefore = await dashboard.ReportFiguresAsync(unit.Id, CategoryScope.Mechanical, grouped, AtStart, ct);
            var eiBefore = await dashboard.ReportFiguresAsync(unit.Id, CategoryScope.ElectricalInstrument, grouped, AtStart, ct, part);

            var before = mechanicalBefore.PreservedTags.Keys.Concat(eiBefore.PreservedTags.Keys).ToHashSet();
            var completedNow = mechanical.PreservedTags.Concat(ei.PreservedTags).Where(p => !before.Contains(p.Key)).Select(p => p.Value).ToList();
            var completed = completedNow.Select(p => p.Tag).Order(NaturalComparer.Instance).ToList();
            // By discipline, in the order of the "Status by discipline" table.
            var order = mechanical.Disciplines.Concat(ei.Disciplines).Select(r => r.Discipline).ToList();
            var byDiscipline = completedNow.GroupBy(p => p.Discipline)
                .OrderBy(g => order.IndexOf(g.Key) is var i and >= 0 ? i : int.MaxValue)
                .Select(g => new DailyCompletedGroup(g.Key, [.. g.Select(p => p.Tag).Order(NaturalComparer.Instance)])).ToList();

            var tags = mechanical.Tags + ei.Tags;
            var na = mechanical.NotApplicable + ei.NotApplicable;
            var preserved = mechanical.Preserved + ei.Preserved;
            var preservedBefore = mechanicalBefore.Preserved + eiBefore.Preserved;
            // Categories are the current ones at both moments; the day before is measured over the steps of the end of the day.
            var steps = mechanical.Steps + ei.Steps;
            var stepsDone = mechanical.StepsDone + ei.StepsDone;
            var stepsDoneBefore = mechanicalBefore.StepsDone + eiBefore.StepsDone;

            var lines = await db.Assets.AsNoTracking().Where(a => a.UnitId == unit.Id && a.IsActive && a.Type == AssetType.Pipeline)
                .Select(a => new { a.Id, a.Preservation!.G4Status }).ToListAsync(ct);
            var g4 = nameof(AssetPreservation.G4Status);
            var linesPreserved = lines.Count(l => IsCompleted(AtEnd(l.Id, g4, l.G4Status)));

            result.Add(new DailyUnitDto(unit.Id, unit.Number, unit.Name, unit.Plant.Name, grouped,
                tags, na, tags - na, preserved, mechanical.Hold + ei.Hold, Pct(preserved, tags - na),
                preservedBefore, Pct(preservedBefore, tags - na),
                [.. mechanical.Disciplines, .. ei.Disciplines], completed,
                lines.Count, linesPreserved, notes.GetValueOrDefault(unit.Id) ?? [], byDiscipline,
                steps, stepsDone, stepsDoneBefore, Pct(stepsDone, steps), Pct(stepsDoneBefore, steps)));
        }

        var t = new DailyTotalsDto(result.Sum(u => u.Tags), result.Sum(u => u.NotApplicable), result.Sum(u => u.Applicable), result.Sum(u => u.Preserved),
            result.Sum(u => u.Hold), Pct(result.Sum(u => u.Preserved), result.Sum(u => u.Applicable)), result.Sum(u => u.CompletedTags.Count),
            result.Sum(u => u.Lines), result.Sum(u => u.LinesPreserved),
            result.Sum(u => u.GateSteps), result.Sum(u => u.GateStepsDone), result.Sum(u => u.GateStepsDoneDayBefore),
            Pct(result.Sum(u => u.GateStepsDone), result.Sum(u => u.GateSteps)), Pct(result.Sum(u => u.GateStepsDoneDayBefore), result.Sum(u => u.GateSteps)));
        return new DailySummaryDto(day, endUtc, clock.GetUtcNow().UtcDateTime, result, t);
    }

    private static bool IsCompleted(string? v) => v is not null && v.TrimStart().StartsWith("Completed", StringComparison.OrdinalIgnoreCase);
    private static decimal Pct(int part, int whole) => whole <= 0 ? 0 : Math.Round(100m * part / whole, 1);
}
