using PresApp.Api.Piping;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PresApp.Api.Auth;
using PresApp.Api.Hosting;
using PresApp.Domain.Assets;
using PresApp.Domain.Catalog;
using PresApp.Domain.Common;
using PresApp.Domain.Monitoring;
using PresApp.Domain.Rules;
using PresApp.Domain.Security;
using PresApp.Infrastructure.Auditing;
using PresApp.Infrastructure.Data;

namespace PresApp.Api.Assets;

/// <summary>
/// Write side of assets. Every change is checked field by field: the value the user saw must still be
/// the stored value, otherwise the field is reported as a conflict and nothing is saved.
/// Audit rows are written by the save interceptor in the same transaction.
/// </summary>
public sealed class AssetEditor(PresAppDbContext db, AssetQueries queries, AuditContext audit, TimeProvider clock, CustomFields.CustomFieldService customFields)
{
    public const string PreservedAtField = "PreservedAt";
    /// <summary>Bulk edit of a custom field: "cf:" and the field key (e.g. cf:piping.cleaned).</summary>
    public const string CustomFieldPrefix = "cf:";
    /// <summary>Bulk edit pseudo-field: the dashboard category (value = category id, empty clears it).</summary>
    public const string CategoryField = "DashboardCategory";
    /// <summary>Bulk edit pseudo-field: the discipline (value = discipline id), within the asset's register.</summary>
    public const string DisciplineField = "Discipline";

    public async Task<PatchResponse> PatchAsync(Guid id, PatchRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        if (request.Changes is not { Count: > 0 } || request.Changes.Any(c => c?.Field is null)) throw ApiProblem.Invalid("No changes were sent.");
        var asset = await queries.LoadAsync(id, tracking: true, ct);
        var options = await ActiveOptionsAsync(ct);

        var conflicts = new List<FieldConflict>();
        var errors = new Dictionary<string, string[]>();
        var changed = new List<FieldDef>();
        var availabilityBefore = asset.Preservation?.AssetAvailability;

        foreach (var change in request.Changes)
        {
            var field = PreservationFields.Find(change.Field);
            if (field is null || !field.IsEditable || (field.OnlyFor is { } only && only != asset.Type)) { errors[change.Field] = ["This field cannot be edited."]; continue; }
            if (!user.HasPermission(field.Permission)) throw ApiProblem.Forbidden($"Your role cannot edit {field.Label}.");
            if (!asset.IsActive && !user.HasPermission(Permissions.AssetsManage))
                throw ApiProblem.Forbidden("The asset is inactive. Only an administrator can edit it.");

            var current = FieldValues.Read(field, asset);
            if (!FieldValues.Same(field, current, change.From))
            {
                conflicts.Add(new FieldConflict(field.Key, field.Label, change.From, current));
                continue;
            }
            var error = FieldValues.Prepare(field, asset.Type, change.To, options, out var value);
            if (error is not null) { errors[field.Key] = [error]; continue; }
            if (FieldValues.Same(field, current, FieldValues.Format(value))) continue;

            FieldValues.Write(field, asset, value);
            changed.Add(field);
        }

        if (conflicts.Count > 0)
        {
            throw ApiProblem.Conflict(
                $"Someone else changed {string.Join(", ", conflicts.Select(c => c.Label))} while you were editing. Nothing was saved; check the current values and try again.",
                conflicts);
        }
        // A new line number re-reads size, spec and service (unless they were edited in the same save) and the non-standard mark.
        // Only roles that may load non-standard numbers can give a line one.
        LineNumberReading? reading = null;
        if (asset.Type == AssetType.Pipeline && changed.Any(f => f.Key == "Tag"))
        {
            reading = (await LineNumberRules.LoadAsync(db, ct)).Read(asset.Tag);
            if (!reading.IsStandard && !user.HasPermission(Permissions.LinesNonStandard))
                errors["Tag"] = [$"{reading.Problem} Your role can only give a line a number in the standard format."];
            if (LineNumberRules.SizeProblem(reading) is { } size) errors["Tag"] = [size];
        }
        if (errors.Count > 0) throw ApiProblem.Invalid(errors.Values.First()[0], errors);
        if (asset.IsActive && changed.Any(f => f.Key == "Tag")) await EnsureTagsFreeAsync([asset], ct);

        if (reading is not null)
        {
            asset.Pipeline ??= new PipelineDetail { AssetId = asset.Id };
            asset.Pipeline.TakeFrom(reading,
                keepSize: changed.Any(f => f.Key == nameof(PipelineDetail.SizeIn)),
                keepSpec: changed.Any(f => f.Key == nameof(PipelineDetail.PipeSpec)),
                keepService: changed.Any(f => f.Key == nameof(PipelineDetail.Service)));
        }

        var outcome = PreservationRules.Apply(asset.Preservation!,
            gateStatusChanged: changed.Any(PreservationFields.IsGateStatus),
            fieldActionHappened: changed.Any(f => PreservationRules.IsFieldAction(f.Key)),
            SiteClock.Today(clock),
            availabilityChanged: changed.Any(IsAvailability), availabilityBefore, n2Blanket: asset.Type != AssetType.ElectricalInstrument);
        EnsureDocumentRows(asset);

        await db.SaveChangesAsync(ct);
        return new PatchResponse(await queries.ProfileAsync(id, ct), ToProposals(outcome));
    }

    /// <summary>Sets the Hold / N/A dashboard category of an asset (an active category of the asset's unit, or none).</summary>
    public async Task<AssetProfile> SetCategoryAsync(Guid id, SetCategoryRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        var asset = await queries.LoadAsync(id, tracking: true, ct);
        if (!asset.IsActive && !user.HasPermission(Permissions.AssetsManage))
            throw ApiProblem.Forbidden("The asset is inactive. Only an administrator can edit it.");
        var p = asset.Preservation!;
        if (p.DashboardCategoryId != request.Expected)
            throw ApiProblem.Conflict("Someone else changed the dashboard category while you were editing. Check it and try again.");
        var scope = Domain.Reporting.CategoryScopes.Of(asset.Type);
        if (request.CategoryId is { } categoryId
            && !await db.DashboardCategories.AnyAsync(c => c.Id == categoryId && c.UnitId == asset.UnitId && c.Scope == scope && c.IsActive && c.Code != null, ct))
            throw ApiProblem.Invalid(asset.Type == AssetType.Pipeline ? "Pipelines have no dashboard category." : $"That category is not an active {(asset.Type == AssetType.ElectricalInstrument ? "E&I" : "equipment")} category of this unit.");
        if (p.DashboardCategoryId == request.CategoryId) return await queries.ProfileAsync(id, ct);
        p.DashboardCategoryId = request.CategoryId;
        p.DashboardCategory = null;
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(id, ct);
    }

    public async Task<AssetProfile> SetCurrentGateAsync(Guid id, SetCurrentGateRequest request, CancellationToken ct)
    {
        if (!FieldValues.TryParseCurrentGate(request.Value, out var gate)) throw ApiProblem.Invalid($"\"{request.Value}\" is not a gate.");
        var asset = await queries.LoadAsync(id, tracking: true, ct);
        var p = asset.Preservation!;
        if (request.Expected is not null && FieldValues.TryParseCurrentGate(request.Expected, out var expected) && expected != p.CurrentGate)
        {
            throw ApiProblem.Conflict($"Current Gate was changed to {FieldValues.CurrentGateText(p.CurrentGate)} by someone else. Check it and try again.");
        }
        // Current Gate follows the gates and Asset Availability: only the value the rules suggest can be approved.
        var suggested = PreservationRules.SuggestedCurrentGate(p);
        if (gate != suggested)
        {
            throw ApiProblem.Invalid(
                $"Current Gate follows the gate statuses and Asset Availability; it can only be set to {FieldValues.CurrentGateText(suggested)} now.");
        }
        if (p.CurrentGate == gate) return await queries.ProfileAsync(id, ct);
        p.CurrentGate = gate;
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(id, ct);
    }

    public async Task<AssetProfile> MarkPreservedAsync(Guid id, DateOnly? preservedOn, ClaimsPrincipal user, CancellationToken ct)
    {
        var asset = await queries.LoadAsync(id, tracking: true, ct);
        await ApplyPreservedAsync(asset, preservedOn, user.Identity?.Name ?? "", ct);
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(id, ct);
    }

    /// <summary>Sets (or clears) the official start of POST monitoring and reclassifies the asset's readings.</summary>
    private async Task ApplyPreservedAsync(Asset asset, DateOnly? preservedOn, string by, CancellationToken ct)
    {
        var p = asset.Preservation!;
        if (preservedOn is { } day && day > SiteClock.Today(clock)) throw ApiProblem.Invalid("The preservation date cannot be in the future.");
        p.PreservedAtUtc = preservedOn is { } d
            ? TimeZoneInfo.ConvertTimeToUtc(d.ToDateTime(TimeOnly.MinValue), SiteClock.Dubai)
            : null;
        p.PreservedBy = preservedOn is null ? null : by;

        var readings = await db.Readings.Where(r => r.AssetId == asset.Id).ToListAsync(ct);
        foreach (var r in readings)
        {
            r.Phase = p.PreservedAtUtc is { } start && r.MeasuredAtUtc >= start ? MonitoringPhase.Post : MonitoringPhase.During;
        }
    }

    public async Task<AssetProfile> SetGateDocumentAsync(Guid id, int gate, GateDocRequest request, CancellationToken ct)
    {
        if (!EnumText.TryParse<DocumentationStatus>(request.Status, out var status, ignoreCase: true)) throw ApiProblem.Invalid($"\"{request.Status}\" is not a documentation status.");
        var reference = ValueNormalizer.CleanText(request.Reference);
        var note = ValueNormalizer.CleanText(request.Note);
        if (reference?.Length > 255 || note?.Length > 1000) throw ApiProblem.Invalid("Reference allows 255 characters and note 1,000.");

        var asset = await queries.LoadAsync(id, tracking: true, ct);
        if (GateSteps.Refusal(gate) is { } noGate) throw ApiProblem.Invalid(noGate);
        var doc = asset.GateDocuments.FirstOrDefault(d => d.Gate == gate);
        if (doc is null)
        {
            doc = new GateDocumentation { AssetId = id, Gate = gate };
            asset.GateDocuments.Add(doc);
        }
        doc.Status = status;
        doc.ReceivedOn = status == DocumentationStatus.Received ? request.ReceivedOn ?? SiteClock.Today(clock) : null;
        doc.Reference = reference;
        doc.Note = note;
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(id, ct);
    }

    private sealed record SimilarLine(Guid Id, string Code, string? Tag, string? Pid);

    /// <summary>"is the same line written differently." for two standard numbers; softer when one of them is not standard.</summary>
    internal static string SameLineText(LineNumberReading a, LineNumberReading b) => a.IsStandard && b.IsStandard
        ? "is the same line written differently."
        : "may be the same line: same unit and sequence, and nothing else in the two numbers contradicts it.";

    public async Task<AssetProfile> CreateAsync(CreateAssetRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!EnumText.TryParse<AssetType>(request.Type, out var type, ignoreCase: true)) throw ApiProblem.Invalid("Unknown asset type.");
        var unit = await db.Units.FirstOrDefaultAsync(u => u.Id == request.UnitId && u.IsActive, ct) ?? throw ApiProblem.Invalid("Choose a valid unit.");
        var discipline = await db.Disciplines.FirstOrDefaultAsync(d => d.Id == request.DisciplineId && d.IsActive, ct)
                         ?? throw ApiProblem.Invalid("Choose a valid discipline.");
        if (string.IsNullOrWhiteSpace(discipline.Prefix))
            throw ApiProblem.Invalid($"The discipline {discipline.Name} has no Equipment ID prefix yet. An administrator must set it first.");

        if (discipline.AssetType != type) throw ApiProblem.Invalid($"{discipline.Name} is not a discipline for this kind of asset.");
        var tag = ValueNormalizer.CleanText(request.Tag);
        var description = ValueNormalizer.CleanText(request.Description);
        if (tag is null) throw ApiProblem.Invalid(type == AssetType.Pipeline ? "Enter the line number." : "Enter the equipment tag.");
        LineNumberRules? rules = null;
        LineNumberReading? line = null;
        if (type == AssetType.Pipeline)
        {
            var mayTurnOff = user.HasPermission(Permissions.LinesNonStandard);
            if (!request.CheckFormat && !mayTurnOff) throw ApiProblem.Forbidden("Your role cannot turn off the line number format check.");
            rules = await LineNumberRules.LoadAsync(db, ct);
            line = rules.Read(tag);
            if (LineNumberRules.Refusal(line, unit.Number, unit.Name, request.CheckFormat, mayTurnOff) is { } refusal) throw ApiProblem.Invalid(refusal);
        }
        if (request.LengthM is < 0) throw ApiProblem.Invalid("The length cannot be negative.");
        if (request.LengthM is > PipelineDetail.MaxLengthM) throw ApiProblem.Invalid($"The length cannot be more than {PipelineDetail.MaxLengthM:N0} m.");
        var pid = ValueNormalizer.CleanText(request.PidNumber);
        if (pid?.Length > PipelineDetail.PidLength) throw ApiProblem.Invalid($"The P&ID number allows at most {PipelineDetail.PidLength} characters.");
        if (tag.Length > 55 || description?.Length > 255) throw ApiProblem.Invalid("Tag allows 55 characters and description 255.");
        string? priority = null;
        if (request.Priority is not null)
        {
            var (value, matched) = ValueNormalizer.Canonical(request.Priority, (await ActiveOptionsAsync(ct)).GetValueOrDefault(OptionSetKeys.Priority) ?? []);
            if (!matched) throw ApiProblem.Invalid($"\"{request.Priority}\" is not a priority.");
            priority = value;
        }
        if (await db.Assets.AnyAsync(a => a.UnitId == unit.Id && a.Tag == tag && a.IsActive, ct))
            throw ApiProblem.Conflict($"An active asset with tag {tag} already exists in {unit.Name}.");
        if (line is not null && rules is not null && !request.AllowSimilar)
        {
            var matcher = new LineMatcher<SimilarLine>();
            foreach (var a in await db.Assets.AsNoTracking().Where(a => a.UnitId == unit.Id && a.IsActive && a.Type == AssetType.Pipeline)
                         .Select(a => new SimilarLine(a.Id, a.Code, a.Tag, a.Pipeline!.PidNumber)).ToListAsync(ct))
                matcher.Add(rules.Read(a.Tag), a);
            if (matcher.Find(line) is { } similar)
                throw new ApiProblem(409, "Possible duplicate",
                    $"{similar.Tag} ({similar.Code}, P&ID {similar.Pid ?? "not given"}) {SameLineText(line, rules.Read(similar.Tag))} Create it anyway only if it is really a different line.",
                    new { similar = new { similar.Id, similar.Code, similar.Tag, similar.Pid } });
        }

        var code = await NextCodeAsync(db, discipline.Prefix, unit.Number, ct);
        var asset = new Asset
        {
            Id = Guid.NewGuid(), Type = type, Code = code, Tag = tag, Description = description,
            DisciplineId = discipline.Id, UnitId = unit.Id, Priority = priority,
            Preservation = new AssetPreservation(),
            Pipeline = type == AssetType.Pipeline ? new PipelineDetail { LengthM = request.LengthM, PidNumber = pid } : null
        };
        if (line is not null) asset.Pipeline!.TakeFrom(line);
        db.Assets.Add(asset);
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(asset.Id, ct);
    }

    /// <summary>Next free ID for (prefix, unit): e.g. ST-EMP-039-132. Skips numbers already taken.</summary>
    internal static async Task<string> NextCodeAsync(PresAppDbContext db, string prefix, int unitNumber, CancellationToken ct)
    {
        prefix = prefix.Trim().ToUpperInvariant();
        // Local first: several assets may be created in one save (onboarding).
        var seq = db.EquipmentIdSequences.Local.FirstOrDefault(s => s.Prefix == prefix && s.UnitNumber == unitNumber)
                  ?? await db.EquipmentIdSequences.FirstOrDefaultAsync(s => s.Prefix == prefix && s.UnitNumber == unitNumber, ct);
        if (seq is null)
        {
            seq = new EquipmentIdSequence { Prefix = prefix, UnitNumber = unitNumber };
            db.EquipmentIdSequences.Add(seq);
        }
        string code;
        do
        {
            seq.LastNumber++;
            code = EquipmentIdFormat.Build(prefix, unitNumber, seq.LastNumber);
        } while (db.Assets.Local.Any(a => a.Code == code) || await db.Assets.AnyAsync(a => a.Code == code, ct));
        return code;
    }

    public async Task<AssetProfile> SetActiveAsync(Guid id, bool active, CancellationToken ct)
    {
        var asset = await queries.LoadAsync(id, tracking: true, ct);
        if (active && !asset.IsActive) await EnsureTagsFreeAsync([asset], ct);
        asset.IsActive = active;
        await db.SaveChangesAsync(ct);
        return await queries.ProfileAsync(id, ct);
    }

    /// <summary>
    /// An active tag is used once per unit, also after a rename or a reactivation: with two, the Excel files cannot tell which
    /// asset a row is. Checks the given assets (as they will be) against the active ones and against each other.
    /// </summary>
    private async Task EnsureTagsFreeAsync(IReadOnlyList<Asset> assets, CancellationToken ct)
    {
        var mine = assets.Where(a => !string.IsNullOrWhiteSpace(a.Tag)).ToList();
        if (mine.GroupBy(a => (a.UnitId, a.Tag!.ToLowerInvariant())).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw ApiProblem.Conflict($"{twice.First().Tag} is the tag of two of the selected assets ({string.Join(", ", twice.Select(a => a.Code))}). Nothing was saved.");
        var ids = mine.Select(a => a.Id).ToList();
        foreach (var unit in mine.GroupBy(a => a.UnitId))
        {
            var tags = unit.Select(a => a.Tag!.ToLowerInvariant()).ToList();
            var taken = await db.Assets.AsNoTracking().Where(a => a.UnitId == unit.Key && a.IsActive && a.Tag != null && tags.Contains(a.Tag.ToLower()) && !ids.Contains(a.Id))
                .OrderBy(a => a.Code).Select(a => new { a.Tag, a.Code }).FirstOrDefaultAsync(ct);
            if (taken is not null) throw ApiProblem.Conflict($"{taken.Tag} is already the tag of {taken.Code}, an active asset of this unit. Nothing was saved.");
        }
    }

    public const int MaxSetActiveAssets = 1000;

    /// <summary>
    /// Deactivates (or reactivates) the selected assets at once, as the button of the asset page does one by one.
    /// Nothing is deleted: a deactivated asset keeps all its data and can be reactivated later. Assets already in the
    /// requested state are counted as unchanged. One save, so the change log rows share one batch.
    /// </summary>
    public async Task<SetActiveResult> SetActiveManyAsync(SetActiveRequest request, CancellationToken ct)
    {
        var ids = (request.AssetIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw ApiProblem.Invalid("Select at least one asset.");
        if (ids.Count > MaxSetActiveAssets) throw ApiProblem.Invalid($"At most {MaxSetActiveAssets} assets can be changed at once.");
        var assets = await db.Assets.Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (assets.Count != ids.Count) throw ApiProblem.NotFound("Some of the selected assets no longer exist. Reload the page.");

        var changing = assets.Where(a => a.IsActive != request.Active).ToList();
        if (request.Active) await EnsureTagsFreeAsync(changing, ct);
        foreach (var a in changing) a.IsActive = request.Active;
        await db.SaveChangesAsync(ct);
        return new SetActiveResult(changing.Count, assets.Count - changing.Count);
    }

    // ------------------------------------------------------------------ lines in bulk

    /// <summary>
    /// Pasted line list (one per row: line number, optionally a tab or comma and the length in metres).
    /// Preview shows what each row becomes; apply creates the new lines with their Equipment ID.
    /// </summary>
    public async Task<BulkLinesResult> BulkLinesAsync(int unitId, string text, bool apply, CancellationToken ct, bool checkFormat = true, ClaimsPrincipal? user = null)
    {
        var mayTurnOff = user?.HasPermission(Permissions.LinesNonStandard) == true;
        if (!checkFormat && !mayTurnOff) throw ApiProblem.Forbidden("Your role cannot turn off the line number format check.");
        var unit = await db.Units.FirstOrDefaultAsync(u => u.Id == unitId, ct) ?? throw ApiProblem.NotFound("Unit not found.");
        var discipline = await db.Disciplines.Where(d => d.AssetType == AssetType.Pipeline && d.IsActive && d.Prefix != null)
            .OrderBy(d => d.SortOrder).FirstOrDefaultAsync(ct) ?? throw ApiProblem.Invalid("There is no pipeline discipline with an ID prefix.");
        var existing = (await db.Assets.Where(a => a.UnitId == unitId && a.IsActive && a.Tag != null).Select(a => new { a.Id, a.Code, a.Tag }).ToListAsync(ct))
            .GroupBy(a => ValueNormalizer.ListKey(a.Tag!)).ToDictionary(g => g.Key, g => g.First());
        var rules = await LineNumberRules.LoadAsync(db, ct);
        var registered = new LineMatcher<SimilarLine>();
        foreach (var a in await db.Assets.Where(a => a.UnitId == unitId && a.IsActive && a.Type == AssetType.Pipeline)
                     .Select(a => new SimilarLine(a.Id, a.Code, a.Tag, a.Pipeline!.PidNumber)).ToListAsync(ct))
            registered.Add(rules.Read(a.Tag), a);
        var inList = new LineMatcher<string>();

        var codes = await LineCodeMeanings.LoadAsync(db, ct);
        var specs = await PipeSpecLookup.LoadAsync(db, ct);
        string? Unknown(LineNumberReading p)
        {
            var notes = new List<string>();
            if (p.Service is not null && codes.Service(p.Service, unit.Id) is null) notes.Add($"Service {p.Service} is not in the line codes for {unit.Name}.");
            if (p.Spec is not null && !specs.Has(p.Spec)) notes.Add($"Pipe spec {p.Spec} is not in the pipe spec list: rating, face and gasket stay empty until it is added.");
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
        BulkLineRow Row(int row, string tag, LineNumberReading? p, decimal? length, string outcome, string? reason, Guid? id, string? code, string? warning = null) =>
            new(row, tag, p?.SizeIn, p?.Spec, specs.Class(p?.Spec), specs.Flange(p?.Spec), p?.Service, length, outcome, reason, id, code, warning,
                p is { IsStandard: false } ? true : null, p?.Note);

        var rows = new List<BulkLineRow>();
        var seen = new HashSet<string>();
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        if (lines.Length > 3000) throw ApiProblem.Invalid("Paste at most 3,000 lines at a time.");
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i].Trim();
            if (raw.Length == 0) continue;
            var separator = raw.Contains('\t') ? '\t' : raw.Contains(';') ? ';' : ',';
            var cells = raw.Split(separator).Select(c => c.Trim()).ToArray();
            // "line,42,5" or "line,1,250": the last comma belongs to the length.
            if (separator == ',' && cells.Length == 3 && cells[1].Length > 0 && cells[2].Length > 0 && char.IsDigit(cells[2][0])) cells = [cells[0], $"{cells[1]},{cells[2]}"];
            var tag = ValueNormalizer.CleanText(cells[0]) ?? "";
            if (ExcelHeader(tag)) continue;
            decimal? length = null;
            string? problem = null;
            if (cells.Length > 1 && cells[1].Length > 0)
            {
                if (ValueNormalizer.TryParseDecimal(cells[1].Replace("m", "", StringComparison.OrdinalIgnoreCase), out var l) && l is >= 0 and <= PipelineDetail.MaxLengthM) length = l;
                else problem = $"Length \"{cells[1]}\" is not a number of metres.";
            }
            var parts = rules.Read(tag);
            var key = ValueNormalizer.ListKey(tag);
            problem ??= tag.Length > 55 ? "Longer than 55 characters."
                : LineNumberRules.Refusal(parts, unit.Number, unit.Name, checkFormat, mayTurnOff)
                ?? (!seen.Add(key) ? "Appears twice in the list." : null);
            if (problem is not null)
            {
                rows.Add(Row(i + 1, tag, parts, length, "Invalid", problem, null, null));
                continue;
            }
            if (existing.TryGetValue(key, out var found))
            {
                rows.Add(Row(i + 1, tag, parts, length, "Exists", "Already in the register.", found.Id, found.Code));
                continue;
            }
            if (registered.Find(parts) is { } like)
            {
                var same = rules.Read(like.Tag);
                rows.Add(Row(i + 1, tag, parts, length, "Possible match",
                    parts.IsStandard && same.IsStandard
                        ? $"Same line as {like.Tag} ({like.Code}, P&ID {like.Pid ?? "not given"}) written differently. Not created: check the drawing; create it from New line if it is really different."
                        : $"May be the same line as {like.Tag} ({like.Code}, P&ID {like.Pid ?? "not given"}): same unit and sequence, nothing else contradicts it. Not created: check the drawing; create it from New line if it is really different.",
                    like.Id, like.Code));
                continue;
            }
            if (inList.Find(parts) is { } earlier)
            {
                rows.Add(Row(i + 1, tag, parts, length, "Invalid",
                    parts.IsStandard && rules.Read(earlier).IsStandard
                        ? "The same line appears twice in the list, written differently."
                        : $"May be the same line as {earlier}, earlier in the list.", null, null));
                continue;
            }
            inList.Add(parts, tag);
            Guid? id = null;
            string? code = null;
            if (apply)
            {
                code = await NextCodeAsync(db, discipline.Prefix!, unit.Number, ct);
                var asset = new Asset
                {
                    Id = Guid.NewGuid(), Type = AssetType.Pipeline, Code = code, Tag = tag, DisciplineId = discipline.Id, UnitId = unit.Id,
                    Preservation = new AssetPreservation(),
                    Pipeline = new PipelineDetail { LengthM = length }
                };
                asset.Pipeline.TakeFrom(parts);
                db.Assets.Add(asset);
                id = asset.Id;
            }
            rows.Add(Row(i + 1, tag, parts, length, apply ? "Created" : "New", null, id, code, Unknown(parts)));
        }
        if (apply) await db.SaveChangesAsync(ct);
        return new BulkLinesResult(rows.Count(r => r.Outcome is "New" or "Created"), rows.Count(r => r.Outcome == "Exists"), rows.Count(r => r.Outcome == "Invalid"), rows);
    }

    /// <summary>
    /// Reads again the numbers of the unit's lines marked as non-standard (e.g. after pipe specs or line codes were added) and fills
    /// only the fields that are still empty; values entered by hand are never overwritten. A number that now reads as standard loses the mark.
    /// </summary>
    public async Task<ReReadLinesResult> ReReadNonStandardLinesAsync(int unitId, CancellationToken ct)
    {
        if (!await db.Units.AnyAsync(u => u.Id == unitId, ct)) throw ApiProblem.NotFound("Unit not found.");
        var rules = await LineNumberRules.LoadAsync(db, ct);
        var lines = await db.PipelineDetails.Include(p => p.Asset)
            .Where(p => p.NonStandardNumber && p.Asset.UnitId == unitId && p.Asset.IsActive).ToListAsync(ct);
        foreach (var line in lines) line.TakeFrom(rules.Read(line.Asset.Tag), onlyEmpty: true);
        db.ChangeTracker.DetectChanges();
        var updated = lines.Count(l => db.Entry(l).Properties.Any(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)));
        await db.SaveChangesAsync(ct);
        return new ReReadLinesResult(lines.Count, updated, lines.Count(l => l.NonStandardNumber));
    }

    private static bool ExcelHeader(string cell) => ValueNormalizer.ListKey(cell) is "lineno" or "linenumber" or "line" or "lineno." or "line#";

    // ------------------------------------------------------------------ bulk edit

    public async Task<BulkResult> BulkAsync(BulkRequest request, bool apply, ClaimsPrincipal user, CancellationToken ct)
    {
        if (request.AssetIds is not { Count: > 0 }) throw ApiProblem.Invalid("Select at least one asset.");
        if (request.AssetIds.Count > 2000) throw ApiProblem.Invalid("Select at most 2,000 assets at a time.");
        if (request.Field is null) throw ApiProblem.Invalid("Choose the field to change.");
        if (request.Field.Equals(CategoryField, StringComparison.OrdinalIgnoreCase)) return await BulkCategoryAsync(request, apply, user, ct);
        if (request.Field.Equals(DisciplineField, StringComparison.OrdinalIgnoreCase)) return await BulkDisciplineAsync(request, apply, user, ct);
        if (request.Field.StartsWith(CustomFieldPrefix, StringComparison.OrdinalIgnoreCase)) return await BulkCustomAsync(request, apply, user, ct);

        var isPreserved = request.Field.Equals(PreservedAtField, StringComparison.OrdinalIgnoreCase);
        var field = isPreserved ? null : PreservationFields.Find(request.Field);
        if (!isPreserved && (field is null || !field.IsEditable || !field.BulkEditable)) throw ApiProblem.Invalid("This field cannot be bulk edited.");
        var permission = isPreserved ? Permissions.AssetsMarkPreserved : field!.Permission;
        if (!user.HasPermission(permission)) throw ApiProblem.Forbidden("Your role cannot change this field.");

        object? newValue = null;
        DateOnly? preservedOn = null;
        if (isPreserved)
        {
            if (!string.IsNullOrWhiteSpace(request.Value))
            {
                if (!DateOnly.TryParse(request.Value, System.Globalization.CultureInfo.InvariantCulture, out var d))
                    throw ApiProblem.Invalid("The preservation date must be yyyy-MM-dd.");
                preservedOn = d;
            }
        }

        var ids = request.AssetIds.Distinct().ToList();
        var assets = await db.Assets.Include(a => a.Preservation).Include(a => a.GateDocuments).Include(a => a.Pipeline)
            .Include(a => a.Discipline).Include(a => a.Unit)
            .Where(a => ids.Contains(a.Id)).ToListAsync(ct);

        // Lines and equipment can use different lists: the value is checked against the list of each type.
        var prepared = new Dictionary<AssetType, (string? Error, object? Value)>();
        if (!isPreserved)
        {
            var options = await ActiveOptionsAsync(ct);
            foreach (var type in assets.Select(a => a.Type).Distinct().DefaultIfEmpty(AssetType.Equipment))
            {
                var error = FieldValues.Prepare(field!, type, request.Value, options, out var v);
                prepared[type] = (error, v);
            }
            if (prepared.Values.All(p => p.Error is not null)) throw ApiProblem.Invalid(prepared.Values.First().Error!);
            newValue = prepared.Values.First(p => p.Error is null).Value;
        }
        var newText = isPreserved ? preservedOn?.ToString("yyyy-MM-dd") : FieldValues.Format(newValue);
        var rows = new List<BulkRow>();
        var today = SiteClock.Today(clock);
        audit.Source = ChangeSource.Bulk;

        foreach (var asset in assets.OrderBy(a => a.Tag ?? a.Code, NaturalComparer.Instance))
        {
            asset.Preservation ??= new AssetPreservation { AssetId = asset.Id };
            var current = isPreserved
                ? (asset.Preservation.PreservedAtUtc is { } pu ? SiteClock.DateOf(pu).ToString("yyyy-MM-dd") : null)
                : FieldValues.Read(field!, asset);

            if (!asset.IsActive)
            {
                rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Skipped", "Inactive asset"));
                continue;
            }
            if (field?.OnlyFor is { } only && only != asset.Type)
            {
                rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, null, newText, "Skipped", "Only for pipelines"));
                continue;
            }
            if (!isPreserved && prepared.TryGetValue(asset.Type, out var forType))
            {
                if (forType.Error is not null)
                {
                    rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Skipped", forType.Error));
                    continue;
                }
                newValue = forType.Value;
            }
            var assetText = isPreserved ? newText : FieldValues.Format(newValue);
            var same = isPreserved ? current == newText : FieldValues.Same(field!, current, assetText);
            if (same)
            {
                rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, assetText, "No change", null));
                continue;
            }
            // Asset Availability moves Current Gate (Removed from Site and back): shown in the preview.
            var gateMove = field is not null && IsAvailability(field)
                ? PreservationRules.AvailabilityMove(asset.Preservation, asset.Preservation.AssetAvailability, assetText) : null;
            rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, assetText, "Change",
                gateMove is null ? null : $"Current Gate {FieldValues.CurrentGateText(gateMove.From)} → {FieldValues.CurrentGateText(gateMove.To)}"));
            if (!apply) continue;

            if (isPreserved) await ApplyPreservedAsync(asset, preservedOn, user.Identity?.Name ?? "", ct);
            else
            {
                var availabilityBefore = asset.Preservation.AssetAvailability;
                FieldValues.Write(field!, asset, newValue);
                // Bulk edit sets automatic milestones and the Asset Availability rule, but never proposes
                // the highest completed gate (as in the Power App).
                PreservationRules.Apply(asset.Preservation, PreservationFields.IsGateStatus(field!), PreservationRules.IsFieldAction(field!.Key), today,
                    availabilityChanged: IsAvailability(field!), availabilityBefore, n2Blanket: asset.Type != AssetType.ElectricalInstrument);
                EnsureDocumentRows(asset);
            }
        }

        foreach (var missing in ids.Except(assets.Select(a => a.Id)))
        {
            rows.Add(new BulkRow(missing, "?", null, null, newText, "Skipped", "Asset not found"));
        }

        if (apply) await db.SaveChangesAsync(ct);
        return new BulkResult(rows.Count(r => r.Outcome == "Change"), rows.Count(r => r.Outcome == "No change"),
            rows.Count(r => r.Outcome == "Skipped"), rows);
    }

    /// <summary>
    /// Bulk change of the discipline (24-nov: the instrument lists arrived as "E&amp;I" and belong to Instrumentation, which the
    /// E&amp;I dashboard counts apart). Only to a discipline of the asset's own register (an E&amp;I item never becomes equipment);
    /// the Equipment ID, gates, documents and Record No. stay as they are; only when the signed
    /// document is asked for follows the new discipline. Audited like any change.
    /// </summary>
    private async Task<BulkResult> BulkDisciplineAsync(BulkRequest request, bool apply, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.HasPermission(Permissions.AssetsManage)) throw ApiProblem.Forbidden("Your role cannot change the discipline.");
        if (!int.TryParse(request.Value, out var disciplineId)) throw ApiProblem.Invalid("Choose a discipline from the list.");
        var discipline = await db.Disciplines.AsNoTracking().FirstOrDefaultAsync(d => d.Id == disciplineId && d.IsActive, ct)
                         ?? throw ApiProblem.Invalid("That discipline is not active. Refresh the page and choose it again.");

        var ids = request.AssetIds.Distinct().ToList();
        var assets = await db.Assets.Include(a => a.Discipline).Include(a => a.Unit).Include(a => a.Preservation).Include(a => a.GateDocuments)
            .Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var rows = new List<BulkRow>();
        audit.Source = ChangeSource.Bulk;

        foreach (var asset in assets.OrderBy(a => a.Tag ?? a.Code, NaturalComparer.Instance))
        {
            var current = asset.Discipline.Name;
            string? skip = !asset.IsActive ? "Inactive asset"
                : asset.Type != discipline.AssetType ? $"{discipline.Name} is not a discipline of this register"
                : null;
            if (skip is not null) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, discipline.Name, "Skipped", skip)); continue; }
            if (asset.DisciplineId == discipline.Id) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, discipline.Name, "No change", null)); continue; }

            rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, discipline.Name, "Change", null));
            if (!apply) continue;
            asset.DisciplineId = discipline.Id;
            // When the signed document is asked for depends on the form of the discipline.
            if (GateSteps.IsInstrumentationItr(current) != GateSteps.IsInstrumentationItr(discipline.Name) && asset.Preservation is not null) EnsureDocumentRows(asset, discipline.Name);
        }
        foreach (var missing in ids.Except(assets.Select(a => a.Id)))
            rows.Add(new BulkRow(missing, "?", null, null, discipline.Name, "Skipped", "Asset not found"));

        if (apply) await db.SaveChangesAsync(ct);
        return new BulkResult(rows.Count(r => r.Outcome == "Change"), rows.Count(r => r.Outcome == "No change"),
            rows.Count(r => r.Outcome == "Skipped"), rows);
    }

    /// <summary>
    /// Bulk assignment of the dashboard category (Hold / N/A). The value is the category id, or empty to clear it.
    /// Same rules as the asset page: the category must be active, have a code and belong to the asset's unit;
    /// pipelines are not counted in the dashboard tables, so they are skipped.
    /// </summary>
    private async Task<BulkResult> BulkCategoryAsync(BulkRequest request, bool apply, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.HasPermission(Permissions.AssetsEdit)) throw ApiProblem.Forbidden("Your role cannot change the dashboard category.");

        Domain.Reporting.DashboardCategory? category = null;
        if (!string.IsNullOrWhiteSpace(request.Value))
        {
            if (!int.TryParse(request.Value, out var categoryId)) throw ApiProblem.Invalid("Choose a category from the list.");
            category = await db.DashboardCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == categoryId, ct);
            if (category is null || !category.IsActive || category.Code is null)
                throw ApiProblem.Invalid("That category is not active. Refresh the page and choose it again.");
        }

        var ids = request.AssetIds.Distinct().ToList();
        var assets = await db.Assets.Include(a => a.Preservation).ThenInclude(p => p!.DashboardCategory)
            .Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var newText = CategoryText(category);
        var rows = new List<BulkRow>();
        audit.Source = ChangeSource.Bulk;

        foreach (var asset in assets.OrderBy(a => a.Tag ?? a.Code, NaturalComparer.Instance))
        {
            asset.Preservation ??= new AssetPreservation { AssetId = asset.Id };
            var p = asset.Preservation;
            var current = CategoryText(p.DashboardCategory);
            string? skip = !asset.IsActive ? "Inactive asset"
                : asset.Type == AssetType.Pipeline ? "Pipelines have no dashboard category"
                : category is not null && category.UnitId != asset.UnitId ? "The category belongs to another unit"
                : category is not null && category.Scope != Domain.Reporting.CategoryScopes.Of(asset.Type) ? (category.Scope == Domain.Reporting.CategoryScope.ElectricalInstrument ? "E&I category: only for E&I items" : "Equipment category: not for E&I items")
                : null;
            if (skip is not null) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Skipped", skip)); continue; }
            if (p.DashboardCategoryId == category?.Id) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "No change", null)); continue; }

            rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Change", null));
            if (!apply) continue;
            p.DashboardCategoryId = category?.Id;
            p.DashboardCategory = null;
        }
        foreach (var missing in ids.Except(assets.Select(a => a.Id)))
        {
            rows.Add(new BulkRow(missing, "?", null, null, newText, "Skipped", "Asset not found"));
        }

        if (apply) await db.SaveChangesAsync(ct);
        return new BulkResult(rows.Count(r => r.Outcome == "Change"), rows.Count(r => r.Outcome == "No change"),
            rows.Count(r => r.Outcome == "Skipped"), rows);
    }

    /// <summary>
    /// Bulk edit of a custom field (Field = "cf:" + key), as on the asset page: the value is checked against the field
    /// (list options, Yes/No, number, date) and written to each asset of the field's register; others are skipped.
    /// </summary>
    private async Task<BulkResult> BulkCustomAsync(BulkRequest request, bool apply, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.HasPermission(Permissions.AssetsEdit)) throw ApiProblem.Forbidden("Your role cannot change this field.");
        var key = request.Field[CustomFieldPrefix.Length..];
        var ids = request.AssetIds.Distinct().ToList();
        var assets = await db.Assets.Include(a => a.FieldValues).Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var defs = await db.FieldDefinitions.Include(f => f.OptionSet).ThenInclude(o => o!.Values)
            .Where(f => f.Key == key && f.IsActive).ToListAsync(ct);
        if (defs.Count == 0) throw ApiProblem.Invalid("This field does not exist or is not active.");

        // Checked once on the side, so a wrong value is reported before anything is written.
        var probeDef = defs[0];
        var probe = new Asset { FieldValues = [] };
        if (customFields.Write(probeDef, probe, null, request.Value) is { } invalid) throw ApiProblem.Invalid(invalid);
        var newText = probe.FieldValues.FirstOrDefault() is { } pv ? CustomFields.CustomFieldService.Format(probeDef, pv) : null;

        var rows = new List<BulkRow>();
        audit.Source = ChangeSource.Bulk;
        foreach (var asset in assets.OrderBy(a => a.Tag ?? a.Code, NaturalComparer.Instance))
        {
            var def = defs.FirstOrDefault(d => d.AssetType == asset.Type);
            var row = def is null ? null : asset.FieldValues.FirstOrDefault(v => v.FieldDefinitionId == def.Id);
            var current = def is null || row is null ? null : CustomFields.CustomFieldService.Format(def, row);
            string? skip = !asset.IsActive ? "Inactive asset" : def is null ? "Not a field of this register" : null;
            if (skip is not null) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Skipped", skip)); continue; }
            if (string.Equals(current ?? "", newText ?? "", StringComparison.Ordinal)) { rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "No change", null)); continue; }
            rows.Add(new BulkRow(asset.Id, asset.Code, asset.Tag, current, newText, "Change", null));
            if (apply) customFields.Write(def!, asset, row, request.Value);
        }
        foreach (var missing in ids.Except(assets.Select(a => a.Id)))
        {
            rows.Add(new BulkRow(missing, "?", null, null, newText, "Skipped", "Asset not found"));
        }

        if (apply) await db.SaveChangesAsync(ct);
        return new BulkResult(rows.Count(r => r.Outcome == "Change"), rows.Count(r => r.Outcome == "No change"),
            rows.Count(r => r.Outcome == "Skipped"), rows);
    }

    private static string? CategoryText(Domain.Reporting.DashboardCategory? c) =>
        c is null ? null : $"{(c.Section == Domain.Reporting.CategorySection.Hold ? "Hold" : "N/A")} {c.Code} – {c.Label}";

    // ------------------------------------------------------------------ readings

    public async Task<AddReadingsResponse> AddReadingsAsync(Guid id, AddReadingsRequest request, ClaimsPrincipal user, CancellationToken ct,
        ChangeSource source = ChangeSource.App)
    {
        var values = request.Values?.Where(v => v is not null).ToList() ?? [];
        if (values.Count == 0) throw ApiProblem.Invalid("Enter and confirm at least one reading.");
        var now = clock.GetUtcNow().UtcDateTime;
        var measuredAt = DateTime.SpecifyKind(request.MeasuredAtUtc, DateTimeKind.Utc);
        if (measuredAt > now.AddMinutes(10)) throw ApiProblem.Invalid("The measurement time cannot be in the future.");
        if (measuredAt < now.AddYears(-2)) throw ApiProblem.Invalid("The measurement time is more than two years ago.");
        var note = ValueNormalizer.CleanText(request.Note);
        if (note?.Length > 4000) throw ApiProblem.Invalid("The note allows at most 4,000 characters.");

        var asset = await queries.LoadAsync(id, tracking: true, ct);
        if (!asset.IsActive) throw ApiProblem.Forbidden("The asset is inactive.");
        var types = await db.MeasurementTypes.Where(t => t.IsActive).ToDictionaryAsync(t => t.Id, ct);
        var p = asset.Preservation!;

        foreach (var v in values)
        {
            if (!types.TryGetValue(v.MeasurementTypeId, out var type)) throw ApiProblem.Invalid("Unknown measurement.");
            if (type.Refusal(v.Value) is { } refusal) throw ApiProblem.Invalid($"{refusal}.");

            db.Readings.Add(new Reading
            {
                AssetId = id, MeasurementTypeId = type.Id, Value = v.Value, MeasuredAtUtc = measuredAt, RecordedAtUtc = now,
                RecordedBy = user.Identity?.Name ?? "", Source = source, Note = note,
                Phase = p.PreservedAtUtc is { } start && measuredAt >= start ? MonitoringPhase.Post : MonitoringPhase.During
            });

            // The asset shows the reading with the latest measurement time, not the latest entered.
            var newer = await db.Readings.AnyAsync(r => r.AssetId == id && r.MeasurementTypeId == type.Id && r.MeasuredAtUtc > measuredAt, ct);
            if (!newer) SetLatest(p, type.Key, v.Value);
        }
        if (p.LastReadingAtUtc is null || measuredAt > p.LastReadingAtUtc) p.LastReadingAtUtc = measuredAt;

        var outcome = PreservationRules.Apply(p, gateStatusChanged: false, fieldActionHappened: true, SiteClock.DateOf(measuredAt));
        await db.SaveChangesAsync(ct);
        return new AddReadingsResponse(values.Count, ToProposals(outcome), await queries.ProfileAsync(id, ct));
    }

    public async Task<List<ReadingDto>> ReadingsAsync(Guid id, CancellationToken ct) =>
        (await db.Readings.AsNoTracking().Where(r => r.AssetId == id)
            .OrderByDescending(r => r.MeasuredAtUtc).ThenByDescending(r => r.Id)
            .Select(r => new { r, r.MeasurementType })
            .ToListAsync(ct))
        .Select(x => new ReadingDto(x.r.Id, x.MeasurementType.Key, x.MeasurementType.Label, x.r.Value, x.MeasurementType.UnitOfMeasure,
            x.r.MeasuredAtUtc, x.r.RecordedAtUtc, x.r.RecordedBy, x.r.Source.ToString(), x.r.Phase.ToString(), x.r.Note))
        .ToList();

    /// <summary>Writes the latest value of one measurement on the asset (null clears it).</summary>
    internal static void SetLatest(AssetPreservation p, string key, decimal? value)
    {
        switch (key)
        {
            case "PressureBarg": p.PressureBarg = value; break;
            case "G2DewPointC": p.G2DewPointC = value; break;
            case "G3O2Pct": p.G3O2Pct = value; break;
            case "G4N2BlanketBarg": p.G4N2BlanketBarg = value; break;
            case "G6H2S": p.G6H2S = value; break;
            case "G6LelPct": p.G6LelPct = value; break;
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Documentation follows the gates: every Completed gate gets a documentation row (Pending until the paperwork arrives),
    /// and a gate taken back from Completed (Ongoing, Hold, empty…) stops asking for it: its Pending row goes. A Received or
    /// N/A row stays (the paperwork exists or was waived); documents are linked by asset and gate, not to the row.
    /// An instrument is signed once for all its steps (Form Y3), so it asks for the document only when every step is closed.
    /// </summary>
    /// <param name="discipline">Name of its discipline when the one loaded is not the current one (or none is).</param>
    internal static void EnsureDocumentRows(Asset asset, string? discipline = null)
    {
        var itr = discipline is null ? GateSteps.IsInstrumentationItr(asset) : GateSteps.IsInstrumentationItr(discipline);
        var asks = !itr || PreservationRules.AllGatesClosed(asset.Preservation!);
        for (var g = 1; g <= GateSteps.Count; g++)
        {
            var completed = asks && AssetPreservation.IsCompleted(asset.Preservation!.GetGateStatus(g));
            var row = asset.GateDocuments.FirstOrDefault(d => d.Gate == g);
            if (completed && row is null)
                asset.GateDocuments.Add(new GateDocumentation { AssetId = asset.Id, Gate = g, Status = DocumentationStatus.Pending });
            else if (!completed && row is { Status: DocumentationStatus.Pending })
                asset.GateDocuments.Remove(row);
        }
    }

    private static bool IsAvailability(FieldDef f) => f.Key == nameof(AssetPreservation.AssetAvailability);

    private static Proposals ToProposals(DerivedOutcome o) => new(
        o.ProposedCurrentGate is { } g ? FieldValues.CurrentGateText(g) : null, o.ProposedLastFieldActionDate);

    private Task<Dictionary<string, List<string>>> ActiveOptionsAsync(CancellationToken ct) => LoadActiveOptionsAsync(db, ct);

    /// <summary>Active values of every option set, in display order.</summary>
    internal static async Task<Dictionary<string, List<string>>> LoadActiveOptionsAsync(PresAppDbContext db, CancellationToken ct) =>
        (await db.OptionSets.AsNoTracking()
            .Select(s => new { s.Key, Values = s.Values.Where(v => v.IsActive).OrderBy(v => v.SortOrder).Select(v => v.Value).ToList() })
            .ToListAsync(ct))
        .ToDictionary(s => s.Key, s => s.Values, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> OptionsFor(FieldDef field, Dictionary<string, List<string>> options, AssetType type = AssetType.Equipment) =>
        field.OptionSetFor(type) is { } key ? options.GetValueOrDefault(key) ?? [] : [];
}

public static class PrincipalExtensions
{
    public static bool HasPermission(this ClaimsPrincipal user, string permission) =>
        user.HasClaim(AuthConstants.PermissionClaim, permission);
}
