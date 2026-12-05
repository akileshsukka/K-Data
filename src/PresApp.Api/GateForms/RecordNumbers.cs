using Microsoft.EntityFrameworkCore;
using PresApp.Api.Hosting;
using PresApp.Domain.Catalog;
using PresApp.Domain.GateForms;
using PresApp.Infrastructure.Data;

namespace PresApp.Api.GateForms;

public sealed record RecordNoCodeDto(int DisciplineId, string Discipline, string Register, string? Code, bool HasShaftRotation);
public sealed record RecordNoCounterDto(int UnitNumber, string Code, int LastNumber, string Next);
/// <param name="ShaftRotationCode">Code of the Shaft Rotation ITR (ROT): of the form, not of a discipline.</param>
public sealed record RecordNoSettingsDto(List<RecordNoCodeDto> Codes, List<RecordNoCounterDto> Counters, string? ShaftRotationCode);
/// <param name="HasShaftRotation">Null: unchanged.</param>
public sealed record SaveRecordNoCode(string? Code, bool? HasShaftRotation = null);
public sealed record SaveFormRecordNoCode(string? Code);

/// <summary>
/// Record No. of the gate forms (ITR): <c>ITR-{unit}-{discipline code}-{number}</c>, e.g. ITR-541-STAT-001.
/// <list type="bullet">
/// <item>Each discipline has its code (Admin → Gate forms); without one, the Record No. of its assets is typed by hand.</item>
/// <item>The Shaft Rotation ITR has its own code (ROT), of the form: a rotating asset has its gate form Record No. (RTM) and its
/// SR1 ITR No. (ROT) at the same time, each counted on its own.</item>
/// <item>One counter per code and unit. Printing an asset with no Record No. gives it the next number; reprints keep it.</item>
/// <item>A Record No. can always be typed by hand (forms made outside the app). It may not be another asset's, and when it
/// follows the pattern above the counter, the counter moves up so the next automatic one follows it.</item>
/// </list>
/// </summary>
public sealed class RecordNumbers(PresAppDbContext db)
{
    public async Task<RecordNoSettingsDto> SettingsAsync(CancellationToken ct)
    {
        var codes = await db.Disciplines.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.SortOrder)
            .Select(d => new RecordNoCodeDto(d.Id, d.Name, d.AssetType.ToString(), d.RecordNoCode, d.HasShaftRotation)).ToListAsync(ct);
        var counter = await CounterAsync(tracking: false, ct);
        var counters = counter.Keys
            .Select(k => new RecordNoCounterDto(k.Unit, k.Code, counter.Last(k.Code, k.Unit), counter.Peek(k.Code, k.Unit)))
            .OrderBy(c => c.UnitNumber).ThenBy(c => c.Code).ToList();
        return new RecordNoSettingsDto(codes, counters, await ShaftRotationCodeAsync(ct));
    }

    /// <summary>Code of the Shaft Rotation ITR; null = typed by hand.</summary>
    public async Task<string?> ShaftRotationCodeAsync(CancellationToken ct)
    {
        var value = await db.Settings.AsNoTracking().Where(s => s.Key == AppSettingKeys.ShaftRotationRecordNoCode).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    }

    public async Task<string?> SaveShaftRotationCodeAsync(SaveFormRecordNoCode request, CancellationToken ct)
    {
        var code = ParseCode(request.Code);
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == AppSettingKeys.ShaftRotationRecordNoCode, ct);
        if (s is null) db.Settings.Add(s = new AppSetting { Key = AppSettingKeys.ShaftRotationRecordNoCode, Description = "Record No. code of the Shaft Rotation ITR" });
        s.Value = code ?? "";
        await db.SaveChangesAsync(ct);
        return code;
    }

    private static string? ParseCode(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code)) return null;
        if (!RecordNoFormat.IsCode(code)) throw ApiProblem.Invalid($"The code is letters and digits, at most {RecordNoFormat.CodeMaxLength}.");
        return code;
    }

    public async Task<RecordNoCodeDto> SaveCodeAsync(int disciplineId, SaveRecordNoCode request, CancellationToken ct)
    {
        var d = await db.Disciplines.FirstOrDefaultAsync(x => x.Id == disciplineId, ct) ?? throw ApiProblem.NotFound("Discipline");
        d.RecordNoCode = ParseCode(request.Code);
        if (request.HasShaftRotation is { } has)
        {
            if (has && d.AssetType != Domain.Assets.AssetType.Equipment) throw ApiProblem.Invalid("Only equipment disciplines can have the shaft rotation ITR.");
            d.HasShaftRotation = has;
        }
        await db.SaveChangesAsync(ct);
        return new RecordNoCodeDto(d.Id, d.Name, d.AssetType.ToString(), d.RecordNoCode, d.HasShaftRotation);
    }

    /// <summary>The Record Nos. in use and the counters. <paramref name="tracking"/>: numbers taken are saved with the next SaveChanges.</summary>
    internal async Task<RecordNoCounter> CounterAsync(bool tracking, CancellationToken ct)
    {
        var used = await db.GateFormEntries.AsNoTracking().Where(e => e.RecordNo != null).Select(e => new { e.AssetId, e.RecordNo }).ToListAsync(ct);
        var forms = await db.AssetFormRecords.AsNoTracking().Where(e => e.RecordNo != null).Select(e => new { e.AssetId, e.Kind, e.RecordNo }).ToListAsync(ct);
        var sequences = await (tracking ? db.RecordNoSequences : db.RecordNoSequences.AsNoTracking()).ToListAsync(ct);
        return new RecordNoCounter(tracking ? db : null, sequences,
            used.Select(u => (new RecordSlot(u.AssetId), u.RecordNo!)).Concat(forms.Select(f => (new RecordSlot(f.AssetId, f.Kind), f.RecordNo!))));
    }
}

/// <summary>Where a Record No. is kept: the asset's gate form (<see cref="Form"/> null) or another form of the asset (shaft rotation).</summary>
internal readonly record struct RecordSlot(Guid AssetId, GateFormKind? Form = null);

/// <summary>Record Nos. in use (by asset and form) and the counters, while one print is prepared or saved.</summary>
internal sealed class RecordNoCounter
{
    private readonly PresAppDbContext? db;
    private readonly Dictionary<(string Code, int Unit), RecordNoSequence> sequences = [];
    private readonly Dictionary<(string Code, int Unit), int> highestUsed = [];
    private readonly Dictionary<string, HashSet<RecordSlot>> holders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<RecordSlot, string> bySlot = [];

    /// <param name="db">Context the new counters are added to; null = nothing is saved (preview).</param>
    public RecordNoCounter(PresAppDbContext? db, IEnumerable<RecordNoSequence> sequences, IEnumerable<(RecordSlot Slot, string RecordNo)> used)
    {
        this.db = db;
        foreach (var s in sequences) this.sequences[(s.Code, s.UnitNumber)] = s;
        foreach (var (slot, recordNo) in used) Hold(slot, recordNo);
    }

    public IEnumerable<(string Code, int Unit)> Keys => sequences.Keys.Union(highestUsed.Keys);

    /// <summary>Highest number given by the counter or found on an asset.</summary>
    public int Last(string code, int unit) =>
        Math.Max(sequences.GetValueOrDefault((code, unit))?.LastNumber ?? 0, highestUsed.GetValueOrDefault((code, unit)));

    /// <summary>What <see cref="Next"/> would give, without taking it.</summary>
    public string Peek(string code, int unit)
    {
        code = code.Trim().ToUpperInvariant();
        var n = Last(code, unit);
        string value;
        do value = RecordNoFormat.Build(code, unit, ++n);
        while (holders.ContainsKey(value));
        return value;
    }

    /// <summary>Takes the next number of the code and unit (never below one already used) for the asset's gate form.</summary>
    public string Next(string code, int unit, Guid assetId) => Next(code, unit, new RecordSlot(assetId));

    /// <summary>Takes the next number of the code and unit (never below one already used) for the slot.</summary>
    public string Next(string code, int unit, RecordSlot slot)
    {
        code = code.Trim().ToUpperInvariant();
        var value = Peek(code, unit);
        RecordNoFormat.TryParse(value, out _, out _, out var number);
        Sequence(code, unit).LastNumber = number;
        Hold(slot, value);
        return value;
    }

    /// <summary>The asset whose gate form (other than <paramref name="assetId"/>'s) or other form already has this Record No., if any.</summary>
    public Guid? HolderOtherThan(string recordNo, Guid assetId) => HolderOtherThan(recordNo, new RecordSlot(assetId));

    /// <summary>The asset holding this Record No. in another slot than <paramref name="slot"/>, if any (the same asset when its other form has it).</summary>
    public Guid? HolderOtherThan(string recordNo, RecordSlot slot) =>
        holders.TryGetValue(recordNo.Trim(), out var set) ? set.Where(s => s != slot).Select(s => (Guid?)s.AssetId).FirstOrDefault() : null;

    /// <summary>The asset's gate form now has this Record No. (typed by hand): it is taken, and the counter moves up to it.</summary>
    public void Use(Guid assetId, string recordNo) => Use(new RecordSlot(assetId), recordNo);

    /// <summary>The slot now has this Record No. (typed by hand): it is taken, and the counter moves up to it.</summary>
    public void Use(RecordSlot slot, string recordNo)
    {
        Hold(slot, recordNo);
        if (!RecordNoFormat.TryParse(recordNo, out var code, out var unit, out var number)) return;
        var s = Sequence(code, unit);
        if (s.LastNumber < number) s.LastNumber = number;
    }

    private void Hold(RecordSlot slot, string recordNo)
    {
        recordNo = recordNo.Trim();
        if (bySlot.TryGetValue(slot, out var old) && holders.TryGetValue(old, out var oldSet)) oldSet.Remove(slot);
        bySlot[slot] = recordNo;
        if (!holders.TryGetValue(recordNo, out var set)) holders[recordNo] = set = [];
        set.Add(slot);
        if (RecordNoFormat.TryParse(recordNo, out var code, out var unit, out var number) && highestUsed.GetValueOrDefault((code, unit)) < number)
            highestUsed[(code, unit)] = number;
    }

    private RecordNoSequence Sequence(string code, int unit)
    {
        if (sequences.TryGetValue((code, unit), out var s)) return s;
        s = new RecordNoSequence { Code = code, UnitNumber = unit };
        sequences[(code, unit)] = s;
        db?.RecordNoSequences.Add(s);
        return s;
    }
}
