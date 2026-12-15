namespace PresApp.Domain.Assets;

/// <summary>
/// How many gates (steps) an asset has. Every asset has <see cref="Standard"/> (G1–G8, E1–E8) except the instruments of the
/// units whose client accepts them with Form Y3 (<see cref="Catalog.Unit.HasInstrumentationItr"/>: 31, 32, 41 and 42), which
/// have <see cref="Instrumentation"/>. This is the only place that decides it: an asset that expected more steps than it has
/// would never close, so the rules always receive the number from here.
/// </summary>
public static class GateSteps
{
    public const int Standard = 8;

    /// <summary>Form Y3 "Integrity – Instrument and control verification" of 14-Dec-2026: items 01 to 10.</summary>
    public const int Instrumentation = 10;

    /// <summary>Most steps any asset can have (the G1…G10 fields).</summary>
    public const int Max = Instrumentation;

    public const string InstrumentationDiscipline = "Instrumentation";

    /// <summary>The 10 verification items of Form Y3, in order and with the client's wording: step 1 is the first one.</summary>
    public static readonly IReadOnlyList<string> InstrumentationNames =
    [
        "Visual inspection completed",
        "No evidence of corrosion, deterioration, or damage. Integrity concerns identified during preservation have been closed",
        "Pressure-retaining components inspected",
        "Preservation monitoring records reviewed",
        "Instruments restored to operational configuration",
        "Instrument impulse lines verified",
        "Control valves checked and available",
        "Alarms and trips verified as applicable",
        "Functional testing completed",
        "Required inspections have been completed. Inspection recommendations have been addressed"
    ];

    public static int For(string? discipline, bool unitHasInstrumentationItr) =>
        unitHasInstrumentationItr && string.Equals(discipline?.Trim(), InstrumentationDiscipline, StringComparison.OrdinalIgnoreCase)
            ? Instrumentation : Standard;

    /// <summary>Steps of a loaded asset. Its discipline and unit must be loaded: guessing 8 would close an instrument too early.</summary>
    public static int Of(Asset asset) =>
        asset.Discipline is null || asset.Unit is null
            ? throw new InvalidOperationException($"Load the discipline and the unit of {asset.Code} to know its gates.")
            : For(asset.Discipline.Name, asset.Unit.HasInstrumentationItr);

    /// <summary>The asset follows Form Y3: one signed document for all its steps, asked for when every step is closed.</summary>
    public static bool IsInstrumentationItr(int steps) => steps == Instrumentation;

    /// <summary>Why a gate cannot be used on an asset with these steps; null when it can.</summary>
    public static string? Refusal(int? gate, int steps) =>
        gate is { } g && (g < 1 || g > steps) ? $"This asset has {steps} gates: there is no gate {g}." : null;
}
