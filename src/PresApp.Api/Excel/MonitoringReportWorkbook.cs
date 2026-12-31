using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using PresApp.Api.Assets;
using PresApp.Api.Hosting;
using PresApp.Api.Monitoring;
using PresApp.Domain.Monitoring;
using PresApp.Domain.Rules;
using PresApp.Infrastructure.Data;

namespace PresApp.Api.Excel;

/// <summary>
/// Monitoring report of a unit (or one of its groups), to read and share with the client; readings are loaded with <see cref="ReadingsWorkbook"/>.
/// E&amp;I assets are left out: they are reported in their own way.
/// <list type="number">
/// <item><b>Post-preservation</b>: preserved assets with at least one reading since they were preserved. One row per asset and measurement
/// type, one column per week. Week 1 starts on the day of the first reading after preservation (the day it is preserved, by the protocol);
/// every reading goes in the week it was taken, counted by date, so a week without a reading stays empty. Month 1 (weeks 1-4) is weekly for
/// every measurement; from month 2 the pressure stays weekly and the rest are monthly (the weeks they are not due are grey).
/// The pressure is one row, G4 - Pressure (barg), whether it was saved as G4 - N2 Blanket or as Pressure (barg).</item>
/// <item><b>Readings</b>: every reading of every type, one per row, for filters and pivot tables.</item>
/// </list>
/// Days are in Dubai time. Assets removed from site only appear in Readings.
/// </summary>
public sealed class MonitoringReportWorkbook(PresAppDbContext db, MonitoringService monitoring, TimeProvider clock)
{
    private const int HeaderRow = 4;
    private const int MonthRow = HeaderRow - 1;
    private const int WeeksPerMonth = 4;
    private const string ElectricalInstrument = "ElectricalInstrument";
    private const string PressureRow = "Pressure";
    private const string PressureLabel = "G4 - Pressure (barg)";
    private static readonly XLColor HeaderFill = XLColor.FromHtml("#E8E3F5");
    private static readonly XLColor MonthFill = XLColor.FromHtml("#D9D1F0");
    private static readonly XLColor Low = XLColor.FromHtml("#FCE3C4");
    private static readonly XLColor NotDue = XLColor.FromHtml("#EEEEEE");
    private static readonly XLColor Separator = XLColor.FromHtml("#8A80A8");

    private sealed record Item(long Id, Guid AssetId, string Key, string Label, string? Unit, int SortOrder, decimal Value,
        DateTime MeasuredAtUtc, MonitoringPhase Phase)
    {
        public DateTime Local => TimeZoneInfo.ConvertTimeFromUtc(MeasuredAtUtc, SiteClock.Dubai);
        public DateOnly Day => DateOnly.FromDateTime(Local);
        public bool IsPressure => Key is MonitoringService.N2Key or MonitoringService.PressureKey;
    }

    /// <summary>One row of the Post-preservation sheet: the readings of one measurement of an asset, by week (1 = first).</summary>
    private sealed record Line(MonitoringRow Asset, DateOnly Start, string Label, bool Weekly, ILookup<int, Item> ByWeek);

    public async Task<ExportResult> ExportAsync(int unitId, int? groupId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var unit = await db.Units.AsNoTracking().FirstOrDefaultAsync(u => u.Id == unitId, ct) ?? throw ApiProblem.NotFound("Unit not found.");
        if (from > to) throw ApiProblem.Invalid("The start date is after the end date.");
        if (from?.Year is < 2000 or > 2100 || to?.Year is < 2000 or > 2100) throw ApiProblem.Invalid("The dates of the report must be between 2000 and 2100.");
        var group = groupId is { } g
            ? await db.Groups.AsNoTracking().Where(x => x.Id == g).Select(x => x.Code + " — " + x.Name).FirstOrDefaultAsync(ct) ?? throw ApiProblem.NotFound("Group not found.")
            : null;

        var view = await monitoring.ViewAsync(unitId, groupId, ct);
        var assets = view.Rows.Where(r => r.Type != ElectricalInstrument).ToList();
        var ids = assets.Select(r => r.Id).ToList();

        var query = db.Readings.AsNoTracking().Where(r => ids.Contains(r.AssetId));
        if (from is { } f) query = query.Where(r => r.MeasuredAtUtc >= ToUtc(f));
        if (to is { } t) query = query.Where(r => r.MeasuredAtUtc < ToUtc(t.AddDays(1)));
        var items = (await query.Select(r => new
            {
                r.Id, r.AssetId, r.MeasurementType.Key, r.MeasurementType.Label, r.MeasurementType.UnitOfMeasure, r.MeasurementType.SortOrder,
                r.Value, r.MeasuredAtUtc, r.Phase
            }).ToListAsync(ct))
            .Select(r => new Item(r.Id, r.AssetId, r.Key, r.Label, r.UnitOfMeasure, r.SortOrder, r.Value, r.MeasuredAtUtc, r.Phase))
            .ToList();

        // Preserved assets with the readings taken since they were preserved; the ones without any are left out.
        var postReadings = items.Where(i => i.Phase == MonitoringPhase.Post).ToLookup(i => i.AssetId);
        var post = assets.Where(r => r.Status != MonitoringService.Removed && r.Phase == "Post" && postReadings[r.Id].Any()).ToList();

        using var wb = new XLWorkbook();
        var generated = TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, SiteClock.Dubai);
        var scope = group is null ? unit.Name : $"{unit.Name} · {group}";

        PostPreservation(wb.AddWorksheet("Post-preservation"), post, postReadings, view.Settings, $"Preservation monitoring — {scope}");
        Detail(wb.AddWorksheet("Readings"), assets, items, $"All readings — {scope}");

        var fileName = $"Unit_{unit.Number}_Monitoring_Report_{generated.ToString("dd_MMM_yyyy_HHmm", CultureInfo.InvariantCulture)}.xlsx";
        using var output = new MemoryStream();
        wb.SaveAs(output);
        return new ExportResult(fileName, output.ToArray(), Guid.Empty, post.Count);
    }

    // ------------------------------------------------------------------ sheets

    private static void PostPreservation(IXLWorksheet ws, List<MonitoringRow> rows, ILookup<Guid, Item> readings, MonitoringSettingsDto settings, string title)
    {
        string[] fixedHeaders = ["Tag", "Equipment ID", "Description", "Type", "Measurement", "Preserved on", "Week 1 starts"];

        var lines = new List<Line>();
        foreach (var r in rows)
        {
            var all = readings[r.Id].ToList();
            var start = all.Min(i => i.Day);
            foreach (var m in ByMeasurement(all))
            {
                var pressure = m[0].IsPressure;
                lines.Add(new Line(r, start, pressure ? PressureLabel : m[0].Label, pressure, m.ToLookup(i => Week(start, i.Day))));
            }
        }
        var weeks = lines.Count == 0 ? 0 : lines.Max(l => l.ByWeek.Max(w => w.Key));

        ws.Cell(1, 1).SetValue(title).Style.Font.SetBold().Font.SetFontSize(14);
        Headers(ws, fixedHeaders, Enumerable.Range(1, weeks).Select(w => $"Week {w}").ToList());
        var first = fixedHeaders.Length + 1;
        for (var month = 0; month * WeeksPerMonth < weeks; month++)
        {
            var range = ws.Range(MonthRow, first + month * WeeksPerMonth, MonthRow, first + Math.Min(weeks, (month + 1) * WeeksPerMonth) - 1);
            range.Merge().SetValue($"Month {month + 1}");
            range.Style.Font.SetBold().Fill.SetBackgroundColor(MonthFill).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                .Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        }

        var row = HeaderRow + 1;
        var assetStarts = new List<int>();
        Guid? previous = null;
        foreach (var line in lines)
        {
            if (line.Asset.Id != previous) assetStarts.Add(row);
            previous = line.Asset.Id;
            Fixed(ws, row, line.Asset, line.Label);
            if (line.Asset.PreservedAtUtc is { } at) SetDate(ws.Cell(row, 6), SiteClock.DateOf(at));
            SetDate(ws.Cell(row, 7), line.Start);
            for (var w = 1; w <= weeks; w++)
            {
                var cell = ws.Cell(row, first + w - 1);
                var inWeek = line.ByWeek[w].ToList();
                if (inWeek.Count > 0) Reading(cell, inWeek, settings);
                // Monthly measurements from month 2: only the first week of each month is due.
                else if (!line.Weekly && w > WeeksPerMonth && (w - 1) % WeeksPerMonth != 0) cell.Style.Fill.SetBackgroundColor(NotDue);
            }
            row++;
        }
        Finish(ws, fixedHeaders.Length, weeks, row - 1, assetStarts);
    }

    /// <summary>The week of a reading, 1 for the 7 days from <paramref name="start"/>.</summary>
    private static int Week(DateOnly start, DateOnly day) => (day.DayNumber - start.DayNumber) / 7 + 1;

    /// <summary>The readings of a week: the last one, and its date in the note. More than one: bold, and the note lists them all.</summary>
    private static void Reading(IXLCell cell, List<Item> inWeek, MonitoringSettingsDto settings)
    {
        var last = inWeek[^1];
        SetNumber(cell, last.Value);
        cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        if (last.IsPressure && settings.MinPressureBarg is { } min && last.Value < min) cell.Style.Fill.SetBackgroundColor(Low);
        if (inWeek.Count == 1) { cell.CreateComment().AddText(Stamp(last)); return; }
        cell.Style.Font.SetBold();
        cell.CreateComment().AddText($"{inWeek.Count} readings this week, the last one is shown:\n" +
            string.Join("\n", inWeek.Select(i => $"{Stamp(i)}: {Num(i.Value)}")));
    }

    private static void Detail(IXLWorksheet ws, List<MonitoringRow> rows, List<Item> items, string title)
    {
        string[] headers = ["Tag", "Description", "Type", "Phase", "Measurement", "Value", "Unit", "Measured at"];
        ws.Cell(1, 1).SetValue(title).Style.Font.SetBold().Font.SetFontSize(14);
        Headers(ws, headers, []);
        var byId = rows.ToDictionary(r => r.Id);
        var row = HeaderRow + 1;
        foreach (var i in items.OrderBy(i => byId[i.AssetId].Tag ?? byId[i.AssetId].Code, NaturalComparer.Instance)
                     .ThenBy(i => i.MeasuredAtUtc).ThenBy(i => i.SortOrder).ThenBy(i => i.Id))
        {
            var a = byId[i.AssetId];
            ws.Cell(row, 1).SetValue(a.Tag ?? a.Code);
            ws.Cell(row, 2).SetValue(a.Description ?? "");
            ws.Cell(row, 3).SetValue(TypeText(a.Type));
            ws.Cell(row, 4).SetValue(i.Phase == MonitoringPhase.Post ? "POST" : "DURING");
            ws.Cell(row, 5).SetValue(i.Label);
            SetNumber(ws.Cell(row, 6), i.Value);
            ws.Cell(row, 7).SetValue(i.Unit ?? "");
            ws.Cell(row, 8).SetValue(i.Local);
            row++;
        }
        ws.Range(HeaderRow + 1, 8, Math.Max(row - 1, HeaderRow + 1), 8).Style.NumberFormat.SetFormat("dd-mmm-yy hh:mm");
        if (row > HeaderRow + 1) ws.Range(HeaderRow, 1, row - 1, headers.Length).SetAutoFilter();
        ws.Columns(1, headers.Length).AdjustToContents(HeaderRow, Math.Min(row, HeaderRow + 500), 8, 45);
        ws.SheetView.Freeze(HeaderRow, 1);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The readings of an asset by measurement type, in the catalog order, each one oldest first. G4 - N2 Blanket and Pressure (barg) are
    /// one measurement, in the place of G4.
    /// </summary>
    private static List<List<Item>> ByMeasurement(IEnumerable<Item> readings) =>
        readings.GroupBy(i => i.IsPressure ? PressureRow : i.Key)
            .Select(x => x.OrderBy(i => i.MeasuredAtUtc).ThenBy(i => i.Id).ToList())
            .OrderBy(x => x.Max(i => i.SortOrder)).ThenBy(x => x[0].Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void Headers(IXLWorksheet ws, string[] fixedHeaders, List<string> columns)
    {
        for (var c = 0; c < fixedHeaders.Length; c++) ws.Cell(HeaderRow, c + 1).SetValue(fixedHeaders[c]);
        for (var c = 0; c < columns.Count; c++)
            ws.Cell(HeaderRow, fixedHeaders.Length + 1 + c).SetValue(columns[c]).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        var header = ws.Range(HeaderRow, 1, HeaderRow, Math.Max(1, fixedHeaders.Length + columns.Count));
        header.Style.Font.SetBold().Fill.SetBackgroundColor(HeaderFill).Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center)
            .Border.SetBottomBorder(XLBorderStyleValues.Thin);
        ws.Row(HeaderRow).Height = 32;
    }

    /// <summary>Tag, Equipment ID, Description, Type and Measurement: repeated on every row of the asset, so filters keep them.</summary>
    private static void Fixed(IXLWorksheet ws, int row, MonitoringRow r, string measurement)
    {
        ws.Cell(row, 1).SetValue(r.Tag ?? r.Code).Style.Font.SetBold();
        ws.Cell(row, 2).SetValue(r.Code);
        ws.Cell(row, 3).SetValue(r.Description ?? "");
        ws.Cell(row, 4).SetValue(TypeText(r.Type));
        ws.Cell(row, 5).SetValue(measurement);
    }

    private static string TypeText(string type) => type switch { "Pipeline" => "Line", ElectricalInstrument => "E&I", _ => type };

    private static void Finish(IXLWorksheet ws, int fixedColumns, int dataColumns, int lastRow, List<int> assetStarts)
    {
        if (lastRow <= HeaderRow) ws.Cell(HeaderRow + 1, 1).SetValue("No preserved assets with readings.").Style.Font.SetItalic();
        ws.Column(1).Width = 30;
        ws.Column(2).Width = 16;
        ws.Column(3).Width = 34;
        ws.Column(4).Width = 10;
        ws.Column(5).Width = 24;
        for (var c = 6; c <= fixedColumns; c++) ws.Column(c).Width = 13;
        for (var c = fixedColumns + 1; c <= fixedColumns + dataColumns; c++) ws.Column(c).Width = 10;
        if (lastRow > HeaderRow)
        {
            var last = fixedColumns + dataColumns;
            var table = ws.Range(HeaderRow, 1, lastRow, last);
            table.Style.Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                .Border.SetInsideBorderColor(XLColor.FromHtml("#CCCCCC"));
            // A darker line where each asset starts, so its measurements read as one block.
            foreach (var start in assetStarts.Where(s => s > HeaderRow + 1))
                ws.Range(start, 1, start, last).Style.Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Separator);
            ws.Range(HeaderRow, 1, lastRow, fixedColumns).SetAutoFilter();
        }
        // Tag and measurement stay visible while scrolling to the right.
        ws.SheetView.Freeze(HeaderRow, 5);
    }

    /// <summary>A number as it was entered: 1 shows "1" (not "1."), 3.5 shows "3.5".</summary>
    private static void SetNumber(IXLCell cell, decimal value)
    {
        cell.SetValue(value);
        cell.Style.NumberFormat.SetFormat(value == decimal.Truncate(value) ? "0" : "0.###");
    }

    private static void SetDate(IXLCell cell, DateOnly day)
    {
        cell.SetValue(day.ToDateTime(TimeOnly.MinValue));
        cell.Style.NumberFormat.SetFormat("dd-mmm-yy");
    }

    private static DateTime ToUtc(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), SiteClock.Dubai);
    private static string Stamp(Item i) => i.Local.ToString("ddd dd-MMM-yy HH:mm", CultureInfo.InvariantCulture);
    private static string Num(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
