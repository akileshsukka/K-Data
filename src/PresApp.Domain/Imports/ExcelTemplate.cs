using PresApp.Domain.Catalog;

namespace PresApp.Domain.Imports;

/// <summary>
/// The client "Master Equipment List – Preservation" workbook of one unit, uploaded by an administrator.
/// Every export starts from a copy of it.
/// </summary>
public class ExcelTemplate
{
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public string FileName { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public DateTime UploadedAtUtc { get; set; }
    public string UploadedBy { get; set; } = "";
}

/// <summary>The uploaded workbook of an import, kept so a preview can be applied later and audited.</summary>
public class ImportFile
{
    public long ImportRunId { get; set; }
    public ImportRun ImportRun { get; set; } = null!;
    public byte[] Content { get; set; } = [];
}

/// <summary>
/// Template of the piping line list: the shared one (key "Piping") or the one of a single unit (key "Piping:{unit id}"),
/// which replaces the shared one for that unit. Without any, the app uses its built-in default.
/// </summary>
public class WorkbookTemplate
{
    public const string PipingKey = "Piping";

    /// <summary>Key of the piping template of one unit; the shared one when no unit is given.</summary>
    public static string PipingKeyFor(int? unitId) =>
        unitId is { } id ? $"{PipingKey}:{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : PipingKey;

    public string Key { get; set; } = "";
    public string FileName { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public DateTime UploadedAtUtc { get; set; }
    public string UploadedBy { get; set; } = "";
}
