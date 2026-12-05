using Microsoft.EntityFrameworkCore;
using PresApp.Api.Hosting;
using PresApp.Domain.Catalog;
using PresApp.Domain.GateForms;

namespace PresApp.Api.GateForms;

/// <summary>
/// Shaft Rotation ITR (Form SR1) of the equipment whose discipline has it (Rotating, Package Mechanical; Admin → Gate forms):
/// <list type="bullet">
/// <item>Only the header is filled: tag, tag description, ITR No., project number (of the plant), location (plant / unit) and the
/// DNV document (the unit's mechanical source). Date, drawing, driver tag, data sheet and the checklist are written by hand.</item>
/// <item>One page per tag. An A/B equipment kept as one tag prints one form; split in the register, one per part.</item>
/// <item>The ITR No. (ITR-541-ROT-001) is the asset's own for this form, kept apart from its gate form Record No. (RTM): the
/// code is the form's (ROT), not the discipline's. It is given at the first print, like the gate form Record No.</item>
/// <item>The SR1 is filled again at every rotation. "New rotation" prints the next one (ITR-541-ROT-001-01, then -02…) and
/// keeps it with who printed it and when; "reprint" prints the last one again without taking a new one.</item>
/// <item>"Save without printing" keeps an ITR No. and a rotation count typed for forms made outside the app.</item>
/// </list>
/// </summary>
public sealed partial class GateFormService
{
    private const GateFormKind Rotation = GateFormKind.ShaftRotation;

    private async Task<GateFormPrepareDto> PrepareShaftRotationAsync(int unitId, GateFormPrepareRequest request, bool canSave, CancellationToken ct)
    {
        var unit = await UnitAsync(unitId, ct);
        var setting = await db.GateFormUnitSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UnitId == unitId, ct);
        var (assets, skipped) = await AssetsAsync(unitId, Rotation, request.AssetIds, ct);
        var (isBuiltIn, templateName, content) = await TemplateAsync(unit.PlantId, Rotation, null, ct);
        var code = await recordNumbers.ShaftRotationCodeAsync(ct);
        var counter = canSave && code is not null ? await recordNumbers.CounterAsync(tracking: false, ct) : null;

        var rows = assets.Select(a =>
        {
            var tag = TagOf(a);
            var next = counter is not null && a.Record?.RecordNo is null ? counter.Next(code!, unit.Number, new RecordSlot(a.Id, Rotation)) : null;
            return new GateFormRowDto(a.Id, a.Code, a.Tag, a.Description, a.Record?.RecordNo, null, tag, tag, null, null, next, a.Record?.LastRun ?? 0);
        }).ToList();
        return new GateFormPrepareDto(Rotation.ToString(), templateName, isBuiltIn, GateFormDocument.Inspect(content, Rotation).Fields, SourceOf(setting, Rotation),
            null, canSave, rows, skipped, unit.Plant.ProjectNo, LocationOf(unit));
    }

    /// <summary>
    /// The pages of the SR1 and, when <paramref name="save"/>, the ITR Nos. and rotations kept. <paramref name="printing"/>: a
    /// print (an empty ITR No. takes the next one, a new rotation is counted) rather than "save without printing".
    /// </summary>
    private async Task<(GateFormKind Kind, Unit Unit, GateFormUnitSetting? Setting, List<IReadOnlyDictionary<string, string?>> Pages)> ApplyShaftRotationAsync(
        int unitId, GateFormGenerateRequest request, bool save, bool printing, string user, CancellationToken ct)
    {
        var unit = await UnitAsync(unitId, ct);
        var rows = (request.Rows ?? []).GroupBy(r => r.AssetId).Select(g => g.First()).ToList();
        if (rows.Count == 0) throw ApiProblem.Invalid("Select at least one asset.");
        var (assets, _) = await AssetsAsync(unitId, Rotation, rows.Select(r => r.AssetId).ToList(), ct);
        var byId = assets.ToDictionary(a => a.Id);
        rows = rows.Where(r => byId.ContainsKey(r.AssetId)).ToList();
        if (rows.Count == 0) throw ApiProblem.Invalid("None of the selected assets has this form.");

        var setting = await db.GateFormUnitSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UnitId == unitId, ct);
        var code = await recordNumbers.ShaftRotationCodeAsync(ct);
        var rowIds = rows.Select(r => r.AssetId).ToList();
        var records = save
            ? await db.AssetFormRecords.Where(r => rowIds.Contains(r.AssetId) && r.Kind == Rotation).ToDictionaryAsync(r => r.AssetId, ct)
            : [];
        var counter = save ? await recordNumbers.CounterAsync(tracking: true, ct) : null;
        var newRotation = request.NewRotation ?? true;
        var now = clock.GetUtcNow().UtcDateTime;
        var pages = new List<IReadOnlyDictionary<string, string?>>();

        foreach (var r in rows)
        {
            var a = byId[r.AssetId];
            var slot = new RecordSlot(a.Id, Rotation);
            var saved = save ? records.GetValueOrDefault(a.Id) : a.Record;

            // A number typed with its rotation (ITR-541-ROT-001-02) is split into the ITR No. and the rotation.
            var typed = Clean(r.RecordNo, "ITR No.");
            int? typedRun = null;
            if (RecordNoFormat.TryParseRun(typed, out var withoutRun, out var run))
            {
                typed = withoutRun;
                typedRun = run;
            }
            if (r.LastRun is < 0 or > 99) throw ApiProblem.Invalid($"{TagOf(a)}: the rotations done are a number from 0 to 99.");
            var lastRun = typedRun ?? r.LastRun ?? saved?.LastRun ?? 0;

            var recordNo = typed;
            if (counter is not null) recordNo = await RotationRecordNoAsync(counter, a, slot, unit, typed, saved?.RecordNo, assign: printing ? code : null, ct);
            else if (recordNo is null) recordNo = saved?.RecordNo;
            else if (RecordNoFormat.TryParse(recordNo, out var c, out var u, out var n)) recordNo = RecordNoFormat.Build(c, u, n);

            // The rotation printed: the next one, or the last one again (the first one when there is none yet).
            var printed = newRotation || lastRun == 0 ? lastRun + 1 : lastRun;
            if (printing && printed > 99) throw ApiProblem.Invalid($"{TagOf(a)} already has 99 rotations: its ITR No. cannot take another one.");
            pages.Add(new Dictionary<string, string?>
            {
                [GateFormDocument.Tag] = TagOf(a),
                [GateFormDocument.Description] = a.Description,
                [GateFormDocument.RecordNo] = recordNo is null ? null : RecordNoFormat.WithRun(recordNo, printed),
            });
            if (!save) continue;

            var keptRun = printing ? printed : lastRun;
            if (saved is null)
            {
                if (recordNo is null && keptRun == 0) continue;
                db.AssetFormRecords.Add(saved = new AssetFormRecord { AssetId = a.Id, Kind = Rotation });
                records[a.Id] = saved;
            }
            saved.RecordNo = recordNo;
            saved.LastRun = keptRun;
            if (printing && printed > lastRun)
            {
                db.AssetFormRuns.Add(new AssetFormRun
                {
                    AssetId = a.Id, Kind = Rotation, Run = printed, RecordNo = recordNo is null ? null : RecordNoFormat.WithRun(recordNo, printed),
                    PrintedAtUtc = now, PrintedBy = user
                });
            }
        }
        if (save) await db.SaveChangesAsync(ct);
        return (Rotation, unit, setting, pages);
    }

    /// <summary>
    /// The ITR No. kept for the asset's SR1: the one typed (refused when another asset or form has it), else the one it has,
    /// else, with a code to <paramref name="assign"/>, the next one of the code and unit.
    /// </summary>
    private async Task<string?> RotationRecordNoAsync(RecordNoCounter counter, FormAsset a, RecordSlot slot, Unit unit, string? typed, string? saved,
        string? assign, CancellationToken ct)
    {
        if (typed is null) return saved ?? (assign is not null ? counter.Next(assign, unit.Number, slot) : null);
        if (RecordNoFormat.TryParse(typed, out var c, out var u, out var n)) typed = RecordNoFormat.Build(c, u, n);
        if (!string.Equals(typed, saved, StringComparison.OrdinalIgnoreCase) && counter.HolderOtherThan(typed, slot) is { } other)
        {
            var tag = await db.Assets.AsNoTracking().Where(x => x.Id == other).Select(x => x.Tag ?? x.Code).FirstOrDefaultAsync(ct);
            throw ApiProblem.Invalid(other == a.Id
                ? $"ITR No. {typed} is the gate form Record No. of {tag}. Leave it empty to give it the next number, or type another one."
                : $"ITR No. {typed} is already used by {tag}. Leave {TagOf(a)} empty to give it the next number, or type another one.");
        }
        counter.Use(slot, typed);
        return typed;
    }

    private static string TagOf(FormAsset a) => string.IsNullOrWhiteSpace(a.Tag) ? a.Code : a.Tag.Trim();
}
