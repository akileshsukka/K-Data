using System.Globalization;
using System.Text.RegularExpressions;

namespace PresApp.Domain.Rules;

/// <summary>
/// Normalisation rules shared by the app, the Excel import and the migration (handover 8.2,
/// plus the 24-Oct-2026 rule: N/A is written "Not Applicable").
/// </summary>
public static partial class ValueNormalizer
{
    public const string NotApplicable = "Not Applicable";

    private static readonly HashSet<string> NotApplicableVariants = new(StringComparer.OrdinalIgnoreCase)
    {
        "N/A", "NA", "N.A", "N.A.", "N / A", "Not Applicable", "Not Applicalbe", "Not Aplicable", "Not Appliable"
    };

    private static readonly Dictionary<string, string> GateStatusAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Complete"] = "Completed",
        ["DONE"] = "Completed",
        ["Completed - Documentation Pending"] = "Completed",
        ["HOLD"] = "Hold",
        ["On-going"] = "Ongoing",
        ["On going"] = "Ongoing",
        ["Not Started"] = "Ongoing",
        ["Not Verified"] = "Ongoing",
        ["Open"] = "Ongoing",
    };

    private static readonly Dictionary<string, string> CommonAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Complete"] = "Completed",
        ["DONE"] = "Completed",
        ["On-going"] = "Ongoing",
        ["On going"] = "Ongoing",
    };

    /// <summary>
    /// Trim, one space between words, line breaks kept, case kept. Empty → null. Control characters pasted from other programs
    /// are dropped (Word and Excel files cannot hold them); the line break of Word (vertical tab) is a line break.
    /// </summary>
    public static string? CleanText(string? value)
    {
        if (value is null) return null;
        var lines = ControlRegex().Replace(value.Replace('\v', '\n'), "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(l => SpacesRegex().Replace(l, " ").Trim());
        var text = string.Join("\n", lines).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Key used to compare list values: case and spaces ignored.</summary>
    public static string ListKey(string value) => SpacesRegex().Replace(value, "").ToLowerInvariant();

    public static bool IsNotApplicable(string value) => NotApplicableVariants.Contains(value.Trim());

    /// <summary>
    /// Maps a raw list value to the canonical option spelling. Returns the cleaned raw value and
    /// <c>matched = false</c> when no option fits (kept and flagged, never dropped).
    /// </summary>
    public static (string? Value, bool Matched) Canonical(string? raw, IEnumerable<string> options, bool isGateStatus = false)
    {
        var value = CleanText(raw);
        if (value is null) return (null, true);
        if (IsNotApplicable(value)) value = NotApplicable;
        if (isGateStatus && GateStatusAliases.TryGetValue(value, out var alias)) value = alias;

        var key = ListKey(value);
        var list = options as IReadOnlyCollection<string> ?? options.ToList();
        var match = list.FirstOrDefault(o => ListKey(o) == key);
        // Spelling variants valid in any list that has the target value (e.g. EM Walkdown "Complete").
        if (match is null && CommonAliases.TryGetValue(value, out var common)) match = list.FirstOrDefault(o => ListKey(o) == ListKey(common));
        return match is null ? (value, false) : (match, true);
    }

    /// <summary>
    /// A number as people type it: 42.5, 1,250.75 and 1,250 (comma between thousands), and 42,5 or 0,500 (decimal comma, as the
    /// app's own forms read it). A mix that is neither (1.234,5 or 1,2,3) is not a number.
    /// </summary>
    public static bool TryParseDecimal(string? raw, out decimal value)
    {
        var text = raw?.Trim() ?? "";
        if (text.Contains(','))
        {
            if (ThousandsRegex().IsMatch(text)) text = text.Replace(",", "");
            else if (text.IndexOf(',') == text.LastIndexOf(',') && !text.Contains('.')) text = text.Replace(',', '.');
            else { value = 0; return false; }
        }
        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture, out value);
    }

    [GeneratedRegex(@"^[+-]?[1-9]\d{0,2}(,\d{3})+(\.\d+)?$")]
    private static partial Regex ThousandsRegex();

    [GeneratedRegex(@"[\u0000-\u0008\u000C\u000E-\u001F\uFFFE\uFFFF]")]
    private static partial Regex ControlRegex();

    [GeneratedRegex(@"[ \t ]+")]
    private static partial Regex SpacesRegex();
}
