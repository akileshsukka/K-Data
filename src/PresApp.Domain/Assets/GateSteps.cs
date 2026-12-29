namespace PresApp.Domain.Assets;

/// <summary>
/// The gates (steps) of an asset: 8 for every one of them (G1–G8, E1–E8). The instruments (discipline
/// <see cref="InstrumentationDiscipline"/>, in every unit) are accepted with Form Y3 of 29-Dec-2026, so their 8 steps have
/// their own meaning and names, count as preserved only with the 8 closed, and have one signed document for the whole form.
/// (From 14 to 29-Dec-2026 the instruments of units 31, 32, 41 and 42 had the 10 steps of an earlier Form Y3; migration
/// Phase29 converted them.)
/// </summary>
public static class GateSteps
{
    public const int Count = 8;

    public const string InstrumentationDiscipline = "Instrumentation";

    /// <summary>The 8 verification items of Form Y3, in order and with the wording of the form: step 1 is the first one.</summary>
    public static readonly IReadOnlyList<string> InstrumentationNames =
    [
        "Visual inspection completed.",
        "No evidence of corrosion, deterioration, or any physical damage.",
        "Verify the wiring connections, cable glands, unused cable entries are blanked off with correct type of plugs and ensures IP rating is maintained.",
        "Verify the Impulse line tubing and connectors.",
        "Power up the instruments, Verify and confirm proper corresponding between the simulated transmitter signal and the corresponding DCS indication.",
        "Review and check the control and ESD valves and observe open & close limit, Stroking times.",
        "Verify the Alarm and trip set points as applicable.",
        "Functional testing completed satisfactorily. Finally, Instrument protected and covered with suitable fire-retardant tarpaulin for preservation until plant start-up and commencement of operation."
    ];

    /// <summary>The same 8 items in a few words, for the dashboards, the PDF and the unit Excel.</summary>
    public static readonly IReadOnlyList<string> InstrumentationShortNames =
    [
        "Visual Inspection", "Corrosion & Damage Check", "Wiring, Glands & IP Rating", "Impulse Line Tubing",
        "Power Up & DCS Signal", "Control & ESD Valves", "Alarm & Trip Set Points", "Functional Test & Covering"
    ];

    /// <summary>The asset follows the instrumentation ITR (Form Y3): an E&amp;I item of discipline Instrumentation.</summary>
    public static bool IsInstrumentationItr(string? discipline) =>
        string.Equals(discipline?.Trim(), InstrumentationDiscipline, StringComparison.OrdinalIgnoreCase);

    /// <summary>Same, for a loaded asset. Its discipline must be loaded: guessing would ask for the wrong documents.</summary>
    public static bool IsInstrumentationItr(Asset asset) =>
        asset.Discipline is null
            ? throw new InvalidOperationException($"Load the discipline of {asset.Code} to know its form.")
            : IsInstrumentationItr(asset.Discipline.Name);

    /// <summary>Why a gate cannot be used; null when it can.</summary>
    public static string? Refusal(int? gate) =>
        gate is { } g && (g < 1 || g > Count) ? $"Assets have {Count} gates: there is no gate {g}." : null;
}
