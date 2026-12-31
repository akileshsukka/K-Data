using PresApp.Domain.Assets;

namespace PresApp.Domain.Catalog;

/// <summary>A kind of field reading (Pressure, Dew Point, O2…). E&amp;I can get its own later.</summary>
public class MeasurementType
{
    public int Id { get; set; }

    /// <summary>Stable key (e.g. "PressureBarg").</summary>
    public string Key { get; set; } = "";

    /// <summary>Label as used today, e.g. "G2 - Dew Point (C)".</summary>
    public string Label { get; set; } = "";
    public string? UnitOfMeasure { get; set; }

    /// <summary>Gate whose completion this reading proves (G2 Dew Point, G3 O2, G4 N2 Blanket).</summary>
    public int? EvidenceForGate { get; set; }

    /// <summary>Gate shown with the reading (null = General).</summary>
    public int? Gate { get; set; }
    public decimal? MinValue { get; set; }
    public decimal? MaxValue { get; set; }
    public AssetTypes AppliesTo { get; set; } = AssetTypes.Equipment | AssetTypes.Pipeline;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>No measurement of the catalogue gets near it; it stops a slip of the keyboard where there is no maximum.</summary>
    public const decimal Largest = 1_000_000;

    /// <summary>Why the value cannot be a reading of this measurement (without the final stop), or null.</summary>
    public string? Refusal(decimal value)
    {
        if (MinValue is { } min && value < min || MaxValue is { } max && value > max)
            return $"{Label} must be between {MinValue?.ToString() ?? "−∞"} and {MaxValue?.ToString() ?? "∞"}";
        return Math.Abs(value) > Largest ? $"{Label} is not a possible value: check the number" : null;
    }
}
