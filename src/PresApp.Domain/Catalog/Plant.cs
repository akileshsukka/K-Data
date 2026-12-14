namespace PresApp.Domain.Catalog;

public class Plant
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Simpro tbl_locationBreakdown.id of this plant.</summary>
    public Guid? SimproLocationId { get; set; }

    /// <summary>
    /// Project number printed on the forms of the plant's equipment (Shaft Rotation ITR), e.g. PE-113A for Habshan 5 and
    /// PE-113B for Habshan 0. Empty = printed blank. Admin → Gate forms.
    /// </summary>
    public string? ProjectNo { get; set; }

    public bool IsActive { get; set; } = true;
    public List<Unit> Units { get; set; } = [];
}

public static class PlantNames
{
    /// <summary>The plant as printed on the forms: "Habshan - 0" → "Habshan 0".</summary>
    public static string Printed(string name) => string.Join(" ", name.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries));
}

public class Unit
{
    public int Id { get; set; }
    public int PlantId { get; set; }
    public Plant Plant { get; set; } = null!;

    /// <summary>Full text as used everywhere, e.g. "Unit 541".</summary>
    public string Name { get; set; } = "";

    /// <summary>Number used in Equipment IDs and Excel (541 → "541", 39 → "039").</summary>
    public int Number { get; set; }

    /// <summary>Simpro tbl_locationBreakdown.id of this unit.</summary>
    public Guid? SimproLocationId { get; set; }

    /// <summary>
    /// The client accepts the instruments of this unit with Form Y3: they have 10 steps instead of 8
    /// (see <see cref="Assets.GateSteps"/>). Units 31, 32, 41 and 42.
    /// </summary>
    public bool HasInstrumentationItr { get; set; }
    public bool IsActive { get; set; } = true;
}
