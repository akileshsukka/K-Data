using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using PresApp.Domain.Assets;
using PresApp.Tests.Support;

namespace PresApp.Tests;

/// <summary>The engineers' piping line list: onboarding, piping lists per asset type, export and import of the K Data file.</summary>
public sealed class PipingListTests : IClassFixture<TestApp>
{
    private readonly TestApp app;
    private readonly HttpClient admin;

    public PipingListTests(TestApp app)
    {
        this.app = app;
        admin = app.ClientFor(TestApp.AdminEmail);
    }

    private static readonly string[] Headers =
        ["Sr. No.", "Tag No", "P&ID Number", "Process Code", "Process Description", "Current Activity", "EM Walkdown Status", "Bulk liquid drained", "Inspection Done ?", "Cleaning Required ?", "Cleaned?"];

    /// <summary>Same layout as "U39 ALL PIPING LINES 27 OCT": table Table1 from B2, plus a Summary sheet.</summary>
    private static byte[] EngineerList(params object?[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Line List");
        for (var c = 0; c < Headers.Length; c++) ws.Cell(2, c + 2).SetValue(Headers[c]);
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++) ws.Cell(3 + r, c + 2).SetValue(XLCellValue.FromObject(rows[r][c]));
        ws.Range(2, 2, 2 + rows.Length, 1 + Headers.Length).CreateTable("Table1");
        wb.AddWorksheet("Summary").Cell("B2").SetValue("UNIT 39 PIPING STATUS SUMMARY");
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static MultipartFormDataContent File(byte[] bytes, string name)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new MultipartFormDataContent { { file, "file", name } };
    }

    private Task<int> UnitIdAsync(string unit) => app.WithDbAsync(db => db.Units.Where(u => u.Name == unit).Select(u => u.Id).FirstAsync());

    private async Task<JsonElement> PostAsync(string url, byte[] bytes)
    {
        var response = await admin.PostAsync(url, File(bytes, "list.xlsx"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> ApplyAsync(JsonElement preview)
    {
        var response = await admin.PostAsync($"/api/imports/{preview.GetProperty("run").GetProperty("id").GetInt64()}/apply", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<(string Tag, string Field, string Outcome, string? NewValue, string? Reason)> Changes(JsonElement detail) =>
        detail.GetProperty("changes").EnumerateArray().Select(c => (
            c.GetProperty("assetTag").GetString() ?? "", c.GetProperty("field").GetString()!, c.GetProperty("outcome").GetString()!,
            c.GetProperty("newValue").GetString(), c.GetProperty("reason").GetString())).ToList();

    private async Task<JsonElement> RowAsync(int unitId, string tag) =>
        (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/assets?type=Pipeline")).EnumerateArray()
        .Single(r => r.GetProperty("tag").GetString() == tag);

    private const string Two = "39-0061-RSX-16\"-13030-H\n39-0061-RSX-12\"-13030-H";

    [Fact]
    public async Task The_engineers_line_list_creates_lines_and_a_second_load_only_replaces_new_values()
    {
        var unitId = await UnitIdAsync("Unit 39");
        var list = EngineerList(
            [1, "39-0001-HCX-18\"-61055-N", "39-00-30001\n39-00-30002", "HCX", "HYDROCARBON, SOUR", "Line cut\ndebris inside; jetting required.\n", "Completed", "Yes", "Yes", "Hydromilling", null],
            [2, Two, "39-00-30010", "RSX", "X", "Line Cut", "Completed", "Yes", "No", "TBC", null],
            [3, "39-0204-SCH-2\"-61011-N", "39-00-30020", "SC", "STEAM CONDENSATE", null, "Completed", "Yes", "No", "TBC", null],
            [4, "39-0300-HC-2\"-61055-N", null, "HC", "HYDROCARBON", "Draining", "Completed", "Ongoing", "Maybe", "TBC", null]);

        var preview = await PostAsync($"/api/units/{unitId}/excel/onboarding", list);
        var changes = Changes(preview);
        Assert.Equal("Previewed", preview.GetProperty("run").GetProperty("status").GetString());
        Assert.Contains(changes, c => c is { Tag: Two, Field: "(asset)", Outcome: "Created" });
        Assert.Contains(changes, c => c is { Tag: "39-0204-SCH-2\"-61011-N", Field: "Process Code", Outcome: "Warning" } && c.Reason!.Contains("K Data keeps SCH"));
        Assert.Contains(changes, c => c is { Tag: "39-0300-HC-2\"-61055-N", Field: "CurrentActivity", Outcome: "Invalid" } && c.Reason!.Contains("for lines"));
        Assert.Contains(changes, c => c is { Tag: "39-0300-HC-2\"-61055-N", Field: "G1BulkLiquidDrained", Outcome: "Invalid" });
        Assert.Contains(changes, c => c is { Tag: "39-0300-HC-2\"-61055-N", Field: "Inspection Done", Outcome: "Invalid" });
        Assert.Null(preview.GetProperty("run").GetProperty("message").GetString());   // Process Code/Description are not "not loaded"

        await ApplyAsync(preview);
        var first = await RowAsync(unitId, "39-0001-HCX-18\"-61055-N");
        Assert.Equal("Line cut\nDebris inside; jetting required", first.GetProperty("currentActivity").GetString());
        Assert.Equal("Completed", first.GetProperty("bulkLiquidDrained").GetString());
        Assert.Equal("Yes", first.GetProperty("custom").GetProperty("InspectionDone").GetString());
        Assert.Equal("Hydromilling", first.GetProperty("custom").GetProperty("CleaningRequired").GetString());
        var two = await RowAsync(unitId, Two);
        Assert.Equal(16m, two.GetProperty("line").GetProperty("sizeIn").GetDecimal());
        Assert.Equal("RSX", two.GetProperty("line").GetProperty("service").GetString());
        Assert.Equal("Line cut", two.GetProperty("currentActivity").GetString());
        Assert.Equal("SCH", (await RowAsync(unitId, "39-0204-SCH-2\"-61011-N")).GetProperty("line").GetProperty("service").GetString());

        // Second load of the same list (one value changed): nothing is created again, only the new value is applied.
        var again = EngineerList(
            [1, "39-0001-HCX-18\"-61055-N", "39-00-30001\n39-00-30002", "HCX", "HYDROCARBON, SOUR", "Line cut\ndebris inside; jetting required.\n", "Completed", "Yes", "Yes", "Hydromilling", "Yes"],
            [2, Two, "39-00-30010", "RSX", "X", "Line Cut", "Completed", "Yes", "No", "TBC", null]);
        var second = Changes(await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", again)));
        Assert.DoesNotContain(second, c => c.Outcome == "Created");
        Assert.Single(second, c => c.Outcome == "Applied");
        Assert.Contains(second, c => c is { Tag: "39-0001-HCX-18\"-61055-N", Field: "Cleaned", Outcome: "Applied", NewValue: "Yes" });
        Assert.Equal(1, await app.WithDbAsync(db => db.Assets.CountAsync(a => a.Tag == Two)));
    }

    [Fact]
    public async Task Lines_and_equipment_use_their_own_current_activity_list()
    {
        var unitId = await UnitIdAsync("Unit 32");
        var piping = await app.WithDbAsync(db => db.Disciplines.Where(d => d.AssetType == AssetType.Pipeline).Select(d => d.Id).FirstAsync());
        var line = await (await admin.PostAsJsonAsync("/api/assets", new { type = "Pipeline", unitId, disciplineId = piping, tag = "32-0001-HC-2\"-61055-N" })).Content.ReadFromJsonAsync<JsonElement>();
        var lineId = line.GetProperty("id").GetString();

        var bad = await admin.PatchAsJsonAsync($"/api/assets/{lineId}", new { changes = new[] { new { field = "CurrentActivity", from = (string?)null, to = "Draining" } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var good = await admin.PatchAsJsonAsync($"/api/assets/{lineId}", new { changes = new[] { new { field = "CurrentActivity", from = (string?)null, to = "spool dropped\nLine Cut" } } });
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        var drained = await admin.PatchAsJsonAsync($"/api/assets/{lineId}", new { changes = new[] { new { field = "G1BulkLiquidDrained", from = (string?)null, to = "Yes" } } });
        Assert.Equal(HttpStatusCode.OK, drained.StatusCode);
        var values = (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{lineId}")).GetProperty("values");
        Assert.Equal("Spool dropped\nLine cut", values.GetProperty("CurrentActivity").GetString());
        Assert.Equal("Completed", values.GetProperty("G1BulkLiquidDrained").GetString());

        var staticId = await app.WithDbAsync(db => db.Disciplines.Where(d => d.Name == "Static").Select(d => d.Id).FirstAsync());
        var equipment = await (await admin.PostAsJsonAsync("/api/assets", new { type = "Equipment", unitId, disciplineId = staticId, tag = "32-V-900" })).Content.ReadFromJsonAsync<JsonElement>();
        var equipmentId = equipment.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/assets/{equipmentId}", new { changes = new[] { new { field = "CurrentActivity", from = (string?)null, to = "Line cut" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/assets/{equipmentId}", new { changes = new[] { new { field = "CurrentActivity", from = (string?)null, to = "Draining" } } })).StatusCode);

        var fields = await admin.GetFromJsonAsync<JsonElement>("/api/catalog/fields");
        var activity = fields.EnumerateArray().Single(f => f.GetProperty("key").GetString() == "CurrentActivity");
        Assert.Equal("PipingCurrentActivity", activity.GetProperty("pipelineOptionSet").GetString());
        Assert.True(activity.GetProperty("pipelineMultiple").GetBoolean());
    }

    [Fact]
    public async Task The_piping_file_keeps_the_engineers_layout_and_imports_only_what_changed()
    {
        var unitId = await UnitIdAsync("Unit 41");
        var list = EngineerList(
            [1, "41-0001-HCX-6\"-61055-N", "41-00-1", "HCX", "", "Line cut", "Completed", "Yes", "Yes", "Hydromilling", null],
            [2, "41-0002-LS-2\"-61055-N", "41-00-2", "LS", "", null, "Completed", "Yes", "No", "TBC", null],
            [3, "41-0003-LS-3\"-61055-N", "41-00-2", "LS", "", null, "Completed", null, null, "TBC", null]);
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", list));
        var line1 = await app.WithDbAsync(db => db.Assets.Where(a => a.Tag == "41-0001-HCX-6\"-61055-N").Select(a => a.Id).FirstAsync());
        (await admin.PatchAsJsonAsync($"/api/assets/{line1}", new { changes = new[] { new { field = "ActionBy", from = (string?)null, to = "Petrofac" } } })).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/assets/{line1}", new { changes = new[] { new { field = "PreservationRemarks", from = (string?)null, to = "Spool at workshop" } } })).EnsureSuccessStatusCode();

        var response = await admin.GetAsync($"/api/units/{unitId}/excel/piping/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            var table = wb.Worksheet("Line List").Table("Table1");
            // The default template: Action By between EM Walkdown Status and Bulk liquid drained.
            var exported = Headers.ToList();
            exported.Insert(exported.IndexOf("Bulk liquid drained"), "Action By");
            Assert.Equal(exported.Append("Nitrogen Blanket").Append("Preservation Remarks").Append("Key"), table.HeadersRow().Cells().Select(c => c.GetString()));
            Assert.Equal(2, table.HeadersRow().RowNumber());
            Assert.Equal(2, table.HeadersRow().FirstCell().Address.ColumnNumber);
            Assert.True(wb.Worksheet("Line List").Column(16).IsHidden);
            var rows = table.DataRange.Rows().ToList();
            Assert.Equal(3, rows.Count);
            Assert.Equal("LEAN SOLVENT (LEAN AMINE)", rows[1].Field("Process Description").GetString());
            Assert.Equal("Petrofac", rows[0].Field("Action By").GetString());
            Assert.Equal("", rows[1].Field("Action By").GetString());
            Assert.Equal("Spool at workshop", rows[0].Field("Preservation Remarks").GetString());
            Assert.Equal("", rows[1].Field("Preservation Remarks").GetString());
            Assert.Contains(wb.Worksheet("Line List").DataValidations, v => v.Ranges.Any(r => r.FirstCell().Address.ColumnNumber == 9));   // Action By list
            Assert.Equal("Yes", rows[0].Field("Bulk liquid drained").GetString());
            Assert.Equal("", rows[2].Field("Bulk liquid drained").GetString());
            Assert.Equal("No", rows[2].Field("Inspection Done ?").GetString());   // empty Inspection Done is No

            var summary = wb.Worksheet("Summary");
            Assert.Equal("UNIT 41 PIPING STATUS SUMMARY", summary.Cell("B2").GetString());
            Assert.Equal("All lines", summary.Cell("B5").GetString());
            Assert.Equal("HCX", summary.Cell("B6").GetString());
            Assert.Equal("LS", summary.Cell("B7").GetString());
            Assert.Equal("COUNTIFS(Table1[Tag No],\"<>\")", summary.Cell("D5").FormulaA1);
            Assert.Contains("Table1[Bulk liquid drained],G$4", summary.Cell("G7").FormulaA1);   // the criteria is the header cell ("Yes")
            Assert.Equal("Hydromilling", summary.Cell("K4").GetString());
            Assert.Equal("TBC", summary.Cell("L4").GetString());
            Assert.Equal("Cleaning Performed", summary.Cell("M3").GetString());
            Assert.Equal(XLWorksheetVisibility.VeryHidden, wb.Worksheet("_meta").Visibility);
            Assert.Equal("Piping", wb.Worksheet("_meta").Cell("B3").GetString());

            // The engineer: inspection done on line 2, line 3 drained, cleaning done on line 1; someone else changes line 2 P&ID meanwhile.
            rows[1].Field("Inspection Done ?").SetValue("Yes");
            rows[1].Field("P&ID Number").SetValue("41-00-9");
            rows[2].Field("Bulk liquid drained").SetValue("yes");
            rows[0].Field("Cleaned?").SetValue("Yes");
            rows[0].Field("Current Activity").SetValue("Line cut\nSpool dropped");
            rows[2].Field("Cleaning Required ?").SetValue("Sandblasting");
            rows[1].Field("Action By").SetValue("enermech");
            rows[2].Field("Action By").SetValue("Nobody");
            rows[0].Field("Preservation Remarks").SetValue("Edited in the file");
            rows[1].Field("Preservation Remarks").SetValue("Waiting for scaffolding");
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            bytes = ms.ToArray();
        }
        var line2 = await app.WithDbAsync(db => db.Assets.Where(a => a.Tag == "41-0002-LS-2\"-61055-N").Select(a => a.Id).FirstAsync());
        (await admin.PatchAsJsonAsync($"/api/assets/{line2}", new { changes = new[] { new { field = "PidNumber", from = "41-00-2", to = "41-00-7" } } })).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/assets/{line1}", new { changes = new[] { new { field = "PreservationRemarks", from = "Spool at workshop", to = "Edited in the app" } } })).EnsureSuccessStatusCode();

        var preview = await PostAsync($"/api/units/{unitId}/excel/import", bytes);
        Assert.Equal("Previewed", preview.GetProperty("run").GetProperty("status").GetString());
        var changes = Changes(preview);
        Assert.Contains(changes, c => c is { Tag: "41-0002-LS-2\"-61055-N", Field: "PidNumber", Outcome: "Conflict" });
        Assert.Contains(changes, c => c is { Tag: "41-0003-LS-3\"-61055-N", Field: "Cleaning Required", Outcome: "Invalid" });
        Assert.Contains(changes, c => c is { Tag: "41-0003-LS-3\"-61055-N", Field: "ActionBy", Outcome: "Invalid" });   // not in the K Data list
        Assert.Contains(changes, c => c is { Tag: "41-0002-LS-2\"-61055-N", Field: "ActionBy", Outcome: "Applied", NewValue: "Enermech" });
        Assert.Contains(changes, c => c is { Tag: "41-0001-HCX-6\"-61055-N", Field: "PreservationRemarks", Outcome: "Conflict" });
        Assert.Contains(changes, c => c is { Tag: "41-0002-LS-2\"-61055-N", Field: "PreservationRemarks", Outcome: "Applied", NewValue: "Waiting for scaffolding" });
        Assert.Equal(6, changes.Count(c => c.Outcome == "Applied"));

        await ApplyAsync(preview);
        var r1 = await RowAsync(unitId, "41-0001-HCX-6\"-61055-N");
        Assert.Equal("Yes", r1.GetProperty("custom").GetProperty("Cleaned").GetString());
        Assert.Equal("Edited in the app", r1.GetProperty("preservationRemarks").GetString());
        Assert.Equal("Waiting for scaffolding", (await RowAsync(unitId, "41-0002-LS-2\"-61055-N")).GetProperty("preservationRemarks").GetString());
        Assert.Equal("Line cut\nSpool dropped", r1.GetProperty("currentActivity").GetString());
        Assert.Equal("Yes", (await RowAsync(unitId, "41-0002-LS-2\"-61055-N")).GetProperty("custom").GetProperty("InspectionDone").GetString());
        var r3 = await RowAsync(unitId, "41-0003-LS-3\"-61055-N");
        Assert.Equal("Completed", r3.GetProperty("bulkLiquidDrained").GetString());
        Assert.Equal("TBC", r3.GetProperty("custom").GetProperty("CleaningRequired").GetString());
        Assert.Equal("41-00-7", (await RowAsync(unitId, "41-0002-LS-2\"-61055-N")).GetProperty("line").GetProperty("pidNumber").GetString());
        Assert.Equal("Enermech", (await RowAsync(unitId, "41-0002-LS-2\"-61055-N")).GetProperty("actionBy").GetString());
    }

    [Fact]
    public async Task A_pasted_list_of_line_numbers_goes_into_a_circuit_and_leaves_the_old_one()
    {
        var unitId = await UnitIdAsync("Unit 42");
        var list = EngineerList(
            [1, "42-0001-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "TBC", null],
            [2, "42-0002-HC-1-1/2\"-61055-N\n42-0002-HC-3/4\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "TBC", null],
            [3, "42-0003-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "TBC", null]);
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", list));

        var types = await admin.GetFromJsonAsync<JsonElement>("/api/group-types");
        var circuitType = types.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Circuit").GetProperty("id").GetInt32();
        async Task<int> CircuitAsync(string name)
        {
            var created = await (await admin.PostAsJsonAsync("/api/groups", new { typeId = circuitType, name, unitId })).Content.ReadFromJsonAsync<JsonElement>();
            return created.GetProperty("group").GetProperty("id").GetInt32();
        }
        var c1 = await CircuitAsync("Circuit one");
        var c2 = await CircuitAsync("Circuit two");

        // Copied from Excel: a multi-number cell comes quoted with doubled quotes; the size can be written 1.5".
        var text = "Tag No\n42-0001-HC-2\"-61055-N\n42-0002-HC-1.5\"-61055-N\n42-0099-HC-2\"-61055-N\n";
        var check = await (await admin.PostAsJsonAsync($"/api/groups/{c1}/members/paste", new { text, apply = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, check.GetProperty("toAdd").GetInt32());
        Assert.Equal(1, check.GetProperty("notFound").GetInt32());
        Assert.Equal(0, await app.WithDbAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == c1)));

        await admin.PostAsJsonAsync($"/api/groups/{c1}/members/paste", new { text, apply = true });
        Assert.Equal(2, await app.WithDbAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == c1)));

        var moved = await (await admin.PostAsJsonAsync($"/api/groups/{c2}/members/paste", new { text = "\"42-0002-HC-1-1/2\"\"-61055-N\n42-0002-HC-3/4\"\"-61055-N\"", apply = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, moved.GetProperty("toAdd").GetInt32());
        Assert.Contains(moved.GetProperty("rows").EnumerateArray(), r => r.GetProperty("note").GetString()?.StartsWith("Moved from") == true);
        Assert.Equal(1, await app.WithDbAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == c1)));
        Assert.Equal(await app.WithDbAsync(db => db.Groups.Where(g => g.Id == c2).Select(g => g.Code).FirstAsync()), (await RowAsync(unitId, "42-0002-HC-1-1/2\"-61055-N\n42-0002-HC-3/4\"-61055-N")).GetProperty("circuit").GetString());
    }

    [Fact]
    public async Task Summary_notes_come_from_the_list_go_to_the_file_and_come_back_by_date()
    {
        var unitId = await UnitIdAsync("Unit 31");
        byte[] list;
        using (var wb = new XLWorkbook(new MemoryStream(EngineerList(
                   [1, "31-0001-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "Yes", "Hydromilling", "Yes"],
                   [2, "31-0002-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "Hydromilling", null],
                   [3, "31-0003-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "TBC", null]))))
        {
            // Same layout as the engineers' Summary: table, an empty row, then the notes.
            var s = wb.Worksheet("Summary");
            s.Cell("B5").SetValue("All lines"); s.Cell("B6").SetValue("HC");
            s.Cell("B8").SetValue("Estimated date of Cleaning completion : 16 Nov 2026");
            s.Cell("B10").SetValue("26 Oct:"); s.Cell("B11").SetValue("Petrofac will raise FRA and PTW on 27 Oct to clean identified pipes.");
            s.Cell("B12").SetValue("27 Oct:"); s.Cell("B13").SetValue("FRA preparation started by PA"); s.Cell("B14").SetValue("Camera : CICPA sticker in progress.");
            using var ms = new MemoryStream(); wb.SaveAs(ms); list = ms.ToArray();
        }
        var onboarding = Changes(await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", list)));
        Assert.Equal(3, onboarding.Count(c => c.Field.StartsWith("Summary note") && c.Outcome == "Applied"));

        var notes = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-notes");
        Assert.Equal("Estimated date of Cleaning completion : 16 Nov 2026", notes[0].GetProperty("text").GetString());
        Assert.Equal("FRA preparation started by PA\nCamera : CICPA sticker in progress.", notes.EnumerateArray().Single(n => n.GetProperty("date").GetString()?.EndsWith("-10-27") == true).GetProperty("text").GetString());

        var bytes = await (await admin.GetAsync($"/api/units/{unitId}/excel/piping/export")).Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            var s = wb.Worksheet("Summary");
            Assert.Equal("% of scope", s.Cell("N4").GetString());
            Assert.Equal("IF(SUM(K5)>0,M5/SUM(K5),\"\")", s.Cell("N5").FormulaA1);   // cleaned / Hydromilling (TBC is not scope)
            var texts = Enumerable.Range(7, 12).Select(r => s.Cell(r, 2).GetString()).ToList();
            Assert.Contains("Estimated date of Cleaning completion : 16 Nov 2026", texts);
            Assert.Contains("27 Oct:", texts);

            // The engineer: changes the 27 Oct note and adds 28 Oct; someone changes 26 Oct in the app meanwhile.
            var row27 = texts.IndexOf("27 Oct:") + 7;
            s.Cell(row27 + 2, 2).SetValue("Camera : sticker received.");
            s.Cell(row27 + 3, 2).SetValue("28 Oct:");
            s.Cell(row27 + 4, 2).SetValue("Cleaning of 39-0001 started.");
            var row26 = texts.IndexOf("26 Oct:") + 7;
            s.Cell(row26 + 1, 2).SetValue("Edited in the file.");
            using var ms = new MemoryStream(); wb.SaveAs(ms); bytes = ms.ToArray();
        }
        var date26 = notes.EnumerateArray().Single(n => n.GetProperty("date").GetString()?.EndsWith("-10-26") == true);
        (await admin.PutAsJsonAsync($"/api/units/{unitId}/piping-notes", new { date = date26.GetProperty("date").GetString(), text = "Edited in the app.", expected = date26.GetProperty("text").GetString() })).EnsureSuccessStatusCode();

        var preview = await PostAsync($"/api/units/{unitId}/excel/import", bytes);
        Assert.Equal(0, await app.WithDbAsync(db => db.PipingNotes.CountAsync(n => n.Text.Contains("39-0001"))));   // preview writes nothing
        var changes = Changes(await ApplyAsync(preview));
        Assert.Contains(changes, c => c is { Field: "Summary note 27 Oct 2026", Outcome: "Applied" });
        Assert.Contains(changes, c => c is { Field: "Summary note 28 Oct 2026", Outcome: "Applied", NewValue: "Cleaning of 39-0001 started." });
        Assert.Contains(changes, c => c is { Field: "Summary note 26 Oct 2026", Outcome: "Conflict" });
        var after = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-notes");
        Assert.Equal(4, after.GetArrayLength());
        Assert.Contains(after.EnumerateArray(), n => n.GetProperty("text").GetString() == "Edited in the app.");
    }

    [Fact]
    public async Task One_piping_template_for_the_project_can_be_replaced_with_its_own_formulas()
    {
        var unitId = await UnitIdAsync("Unit 541");
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", EngineerList(
            [1, "541-0001-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "Yes", "Hydromilling", "Yes"],
            [2, "541-0002-LS-2\"-61055-N", null, "LS", "", null, null, null, "No", "TBC", null])));

        var sum = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary");
        Assert.Equal(2, sum.GetProperty("lines").GetInt32());
        Assert.Equal(1, sum.GetProperty("walkdown").GetProperty("done").GetInt32());
        Assert.Equal(1, sum.GetProperty("inspected").GetProperty("done").GetInt32());
        Assert.Equal(1, sum.GetProperty("cleaned").GetProperty("total").GetInt32());   // scope = Hydromilling only, TBC is not scope
        Assert.Contains(sum.GetProperty("cleaning").EnumerateArray(), c => c.GetProperty("value").GetString() == "TBC" && !c.GetProperty("inScope").GetBoolean());

        var info = await admin.GetFromJsonAsync<JsonElement>("/api/excel-templates/piping");
        Assert.True(info.GetProperty("isDefault").GetBoolean());

        // Start from the default, change it: a column of our own, another sheet name, a different % formula.
        var bytes = await (await admin.GetAsync("/api/excel-templates/piping/file")).Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            var table = wb.Worksheet("Line List").Table("Table1");
            table.InsertColumnsAfter(1);
            table.HeadersRow().LastCell().SetValue("Engineer remark");
            wb.Worksheet("Line List").Name = "Lines U{UNIT}";
            var summary = wb.Worksheet("Summary");
            Assert.Equal("{CODE}", summary.Cell("B6").GetString());
            summary.Cell("N6").FormulaA1 = "IF(D6>0,M6/D6,\"\")";
            using var ms = new MemoryStream(); wb.SaveAs(ms); bytes = ms.ToArray();
        }
        var file = new ByteArrayContent(bytes);
        var uploaded = await (await admin.PutAsync("/api/excel-templates/piping", new MultipartFormDataContent { { file, "file", "Piping v2.xlsx" } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(uploaded.GetProperty("isDefault").GetBoolean());
        Assert.Contains(uploaded.GetProperty("notes").EnumerateArray(), n => n.GetString()!.Contains("Engineer remark"));

        var export = await (await admin.GetAsync($"/api/units/{unitId}/excel/piping/export")).Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(export)))
        {
            Assert.True(wb.TryGetWorksheet("Lines U541", out _));
            var s = wb.Worksheet("Summary");
            Assert.Equal("UNIT 541 PIPING STATUS SUMMARY", s.Cell("B2").GetString());
            Assert.Equal("HC", s.Cell("B6").GetString());
            Assert.Equal("LS", s.Cell("B7").GetString());
            Assert.Equal("IF(D7>0,M7/D7,\"\")", s.Cell("N7").FormulaA1);   // the template's own formula, moved to each code row
            Assert.Equal(XLDataType.DateTime, s.Cell("B3").DataType);
        }
        // Editing and uploading back still works with the new layout.
        var preview = await PostAsync($"/api/units/{unitId}/excel/import", export);
        Assert.Equal("Previewed", preview.GetProperty("run").GetProperty("status").GetString());

        Assert.True((await (await admin.DeleteAsync("/api/excel-templates/piping")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task A_unit_with_its_own_piping_template_uses_it_and_the_others_keep_the_shared_one()
    {
        var own = await UnitIdAsync("Unit 541");
        var other = await UnitIdAsync("Unit 32");
        await ApplyAsync(await PostAsync($"/api/units/{own}/excel/onboarding", EngineerList(
            [1, "541-0301-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "Yes", "Hydromilling", null])));

        var bytes = await admin.GetByteArrayAsync("/api/excel-templates/piping/file");
        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            // The engineers' formulas: only the lines of EnerMech.
            var summary = wb.Worksheet("Summary");
            summary.Cell("D4").SetValue("Total lines [Enermech]");
            summary.Cell("D6").FormulaA1 = "COUNTIFS(Table1[Process Code],$B6,Table1[Action By],\"Enermech\")";
            using var ms = new MemoryStream(); wb.SaveAs(ms); bytes = ms.ToArray();
        }
        var url = $"/api/excel-templates/piping/units/{own}";
        async Task<string> HeaderAsync(int unit)
        {
            using var wb = new XLWorkbook(new MemoryStream(await admin.GetByteArrayAsync($"/api/units/{unit}/excel/piping/export")));
            return wb.Worksheet("Summary").Cell("D4").GetString();
        }
        async Task<string?> FileNameAsync(int unit) => (await admin.GetFromJsonAsync<JsonElement>("/api/excel-templates/piping/units")).EnumerateArray()
            .Single(u => u.GetProperty("unitId").GetInt32() == unit).GetProperty("fileName").GetString();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{url}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync(url, File(bytes, "Piping U541.xlsx"))).StatusCode);
        try
        {
            Assert.Equal("Piping U541.xlsx", await FileNameAsync(own));
            Assert.Null(await FileNameAsync(other));
            Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/excel-templates/piping")).GetProperty("isDefault").GetBoolean());   // the shared one is untouched
            Assert.Equal("Total lines [Enermech]", await HeaderAsync(own));
            Assert.Equal("Total lines", await HeaderAsync(other));

            var export = await admin.GetByteArrayAsync($"/api/units/{own}/excel/piping/export");
            using (var wb = new XLWorkbook(new MemoryStream(export)))
                Assert.Contains("\"Enermech\"", wb.Worksheet("Summary").Cell("D6").FormulaA1);
            Assert.Equal("Previewed", (await PostAsync($"/api/units/{own}/excel/import", export)).GetProperty("run").GetProperty("status").GetString());

            // Refused files change nothing.
            Assert.False((await admin.PutAsync(url, File([1, 2, 3], "bad.xlsx"))).IsSuccessStatusCode);
            Assert.Equal("Piping U541.xlsx", await FileNameAsync(own));
            Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync("/api/excel-templates/piping/units/9999", File(bytes, "x.xlsx"))).StatusCode);
        }
        finally
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(url)).StatusCode);
        }
        Assert.Null(await FileNameAsync(own));
        Assert.Equal("Total lines", await HeaderAsync(own));
    }

    [Fact]
    public async Task Line_custom_fields_go_in_the_template_by_their_name_and_nitrogen_blanket_comes_from_G4()
    {
        var unitId = await UnitIdAsync("Unit 32");
        (await admin.PostAsJsonAsync("/api/custom-fields", new { assetType = "Pipeline", label = "Line not replaced", dataType = "Text", sortOrder = 50, showInRegister = false })).EnsureSuccessStatusCode();
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", EngineerList(
            [1, "32-0101-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "Yes", "Hydromilling", null],
            [2, "32-0102-HC-2\"-61055-N", null, "HC", "", null, "Completed", "Yes", "No", "TBC", null])));
        var first = await app.WithDbAsync(db => db.Assets.Where(a => a.Tag == "32-0101-HC-2\"-61055-N").Select(a => a.Id).FirstAsync());
        (await admin.PatchAsJsonAsync($"/api/assets/{first}", new { changes = new[] { new { field = "G4Status", from = (string?)null, to = "Completed" } } })).EnsureSuccessStatusCode();

        // The engineers' new "Pipe Status" column, added to the template with the custom field's name.
        var bytes = await (await admin.GetAsync("/api/excel-templates/piping/file")).Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            var table = wb.Worksheet("Line List").Table("Table1");
            table.InsertColumnsAfter(1);
            table.HeadersRow().LastCell().SetValue("Line not replaced ");
            using var ms = new MemoryStream(); wb.SaveAs(ms); bytes = ms.ToArray();
        }
        var uploaded = await (await admin.PutAsync("/api/excel-templates/piping", new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "Piping.xlsx" } })).Content.ReadFromJsonAsync<JsonElement>();
        try
        {
            Assert.Contains(uploaded.GetProperty("notes").EnumerateArray(), n => n.GetString()!.StartsWith("Custom fields filled and imported: Line not replaced"));

            var export = await (await admin.GetAsync($"/api/units/{unitId}/excel/piping/export")).Content.ReadAsByteArrayAsync();
            using (var wb = new XLWorkbook(new MemoryStream(export)))
            {
                var rows = wb.Worksheet("Line List").Table("Table1").DataRange.Rows().ToDictionary(r => r.Field("Tag No").GetString());
                Assert.Equal("Yes", rows["32-0101-HC-2\"-61055-N"].Field("Nitrogen Blanket").GetString());
                var second = rows["32-0102-HC-2\"-61055-N"];
                Assert.Equal("", second.Field("Nitrogen Blanket").GetString());
                second.Field("Line not replaced ").SetValue("Original line kept");
                second.Field("Nitrogen Blanket").SetValue("Yes");   // derived from G4: not imported
                using var ms = new MemoryStream(); wb.SaveAs(ms); export = ms.ToArray();
            }
            var changes = Changes(await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/import", export)));
            var change = Assert.Single(changes);
            Assert.Equal(("32-0102-HC-2\"-61055-N", "Line not replaced", "Applied"), (change.Tag, change.Field, change.Outcome));
            Assert.Equal("Original line kept", await app.WithDbAsync(db => db.FieldValues
                .Where(v => v.Asset.Tag == "32-0102-HC-2\"-61055-N" && v.FieldDefinition.Label == "Line not replaced").Select(v => v.ValueText).FirstAsync()));
        }
        finally
        {
            await admin.DeleteAsync("/api/excel-templates/piping");   // back to the default for the other tests
        }
    }

    [Fact]
    public async Task Inspection_done_not_applicable_is_NA_in_the_excel_and_left_out_of_the_inspection_total()
    {
        var field = (await admin.GetFromJsonAsync<JsonElement>("/api/catalog/custom-fields?type=Pipeline")).EnumerateArray()
            .Single(f => f.GetProperty("key").GetString() == "InspectionDone");
        Assert.Equal("List", field.GetProperty("dataType").GetString());
        Assert.Equal(["Yes", "No", "Not Applicable"], field.GetProperty("options").EnumerateArray().Select(o => o.GetString()));

        var unitId = await UnitIdAsync("Unit 42");
        var before = (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary")).GetProperty("inspected");
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", EngineerList(
            [1, "42-0901-HC-2\"-61055-N", null, "HC", "", null, null, null, "Yes", null, null],
            [2, "42-0902-HC-2\"-61055-N", null, "HC", "", null, null, null, "No", null, null],
            [3, "42-0903-HC-2\"-61055-N", null, "HC", "", null, null, null, "n/a", null, null])));
        Assert.Equal("Not Applicable", (await RowAsync(unitId, "42-0903-HC-2\"-61055-N")).GetProperty("custom").GetProperty("InspectionDone").GetString());

        var after = (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary")).GetProperty("inspected");
        Assert.Equal(before.GetProperty("done").GetInt32() + 1, after.GetProperty("done").GetInt32());
        Assert.Equal(before.GetProperty("total").GetInt32() + 2, after.GetProperty("total").GetInt32());   // the N/A line is not counted

        var bytes = await admin.GetByteArrayAsync($"/api/units/{unitId}/excel/piping/export");
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var lists = wb.Worksheet("_lists");
        var column = lists.Row(1).CellsUsed().Single(c => c.GetString() == "InspectionDone").Address.ColumnNumber;
        Assert.Equal(["Yes", "No", "N/A"], Enumerable.Range(2, 3).Select(r => lists.Cell(r, column).GetString()));
        var summary = wb.Worksheet("Summary");
        Assert.Equal("Inspection", summary.Cell("I3").GetString());
        Assert.Contains("Table1[Inspection Done ?],\"N/A\"", summary.Cell("J5").FormulaA1);
        var line = wb.Worksheet("Line List").Table("Table1").DataRange.Rows().Single(r => r.Field("Tag No").GetString() == "42-0903-HC-2\"-61055-N");
        Assert.Equal("N/A", line.Field("Inspection Done ?").GetString());

        // The file back unchanged: N/A in the cell is the app's Not Applicable, nothing to apply.
        var back = Changes(await PostAsync($"/api/units/{unitId}/excel/import", bytes));
        Assert.DoesNotContain(back, c => c.Field == "Inspection Done");
    }

    [Fact]
    public async Task Each_piping_card_opens_exactly_the_lines_it_counts_grouped_or_not()
    {
        var unitId = await UnitIdAsync("Unit 42");
        // One line in three sizes (walkdown done on two only; all in scope, one cleaned), and one line on its own.
        const string a2 = "42-7701-HC-2\"-61055-N", a4 = "42-7701-HC-4\"-61055-N", a6 = "42-7701-HC-6\"-61055-N", alone = "42-7702-LS-2\"-61055-N";
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", EngineerList(
            [1, a2, null, "HC", "", null, "Completed", "Yes", "Yes", "Hydromilling", "Yes"],
            [2, a4, null, "HC", "", null, "Completed", "Yes", "Not Applicable", "Hydromilling", null],
            [3, a6, null, "HC", "", null, "Ongoing", "Yes", "No", "Hydromilling", null],
            [4, alone, null, "LS", "", null, "Completed", null, "Not Applicable", "TBC", null])));
        var register = (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/assets?type=Pipeline")).EnumerateArray().ToList();
        var tagOf = register.ToDictionary(r => r.GetProperty("id").GetGuid(), r => r.GetProperty("tag").GetString()!);
        var groupOf = register.ToDictionary(r => r.GetProperty("id").GetGuid(), r => r.GetProperty("line").GetProperty("groupKey").GetString() ?? r.GetProperty("id").GetString()!);

        async Task<(int Count, List<Guid> Ids)> Card(string card, bool grouped)
        {
            var c = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary/cards/{card}?grouped={grouped}");
            Assert.Equal("piping-" + card, c.GetProperty("card").GetString());
            return (c.GetProperty("count").GetInt32(), c.GetProperty("assetIds").EnumerateArray().Select(i => i.GetGuid()).ToList());
        }

        foreach (var grouped in new[] { false, true })
        {
            var s = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary?grouped={grouped}");
            var scope = s.GetProperty("cleaning").EnumerateArray().Where(c => c.GetProperty("inScope").GetBoolean()).Sum(c => c.GetProperty("lines").GetInt32());
            var expected = new (string Card, int Count)[]
            {
                ("walkdown", s.GetProperty("walkdown").GetProperty("done").GetInt32()),
                ("walkdown-pending", s.GetProperty("walkdown").GetProperty("total").GetInt32() - s.GetProperty("walkdown").GetProperty("done").GetInt32()),
                ("drained", s.GetProperty("drained").GetProperty("done").GetInt32()),
                ("drained-pending", s.GetProperty("drained").GetProperty("total").GetInt32() - s.GetProperty("drained").GetProperty("done").GetInt32()),
                ("inspected", s.GetProperty("inspected").GetProperty("done").GetInt32()),
                ("inspected-pending", s.GetProperty("inspected").GetProperty("total").GetInt32() - s.GetProperty("inspected").GetProperty("done").GetInt32()),
                ("scope", scope),
                ("cleaned", s.GetProperty("cleaned").GetProperty("done").GetInt32()),
                ("cleaned-pending", s.GetProperty("cleaned").GetProperty("total").GetInt32() - s.GetProperty("cleaned").GetProperty("done").GetInt32()),
            };
            Assert.Equal(scope, s.GetProperty("cleaned").GetProperty("total").GetInt32());
            foreach (var (card, count) in expected)
            {
                var (n, ids) = await Card(card, grouped);
                Assert.Equal(count, n);                                       // the number on the card
                Assert.All(ids, id => Assert.Contains(id, tagOf.Keys));       // only active lines of the register
                Assert.Equal(ids.Count, ids.Distinct().Count());
                if (!grouped) Assert.Equal(count, ids.Count);                 // one line per counted line
                else
                {
                    // The register's grouped rows: exactly Count groups, each with all its lines.
                    var groups = ids.Select(id => groupOf[id]).Distinct().ToList();
                    Assert.Equal(count, groups.Count);
                    Assert.Equal(groupOf.Where(g => groups.Contains(g.Value)).Select(g => g.Key).Order(), ids.Order());
                }
            }
            // Done and pending never overlap.
            foreach (var card in new[] { "walkdown", "drained", "inspected", "cleaned" })
                Assert.Empty((await Card(card, grouped)).Ids.Intersect((await Card(card + "-pending", grouped)).Ids));
        }

        async Task<string[]> Tags(string card, bool grouped) => (await Card(card, grouped)).Ids.Select(i => tagOf[i]).Where(t => t.StartsWith("42-770")).Order().ToArray();
        // One by one: each line on its own.
        Assert.Equal([a2, a4, alone], await Tags("walkdown", false));
        Assert.Equal([a6], await Tags("walkdown-pending", false));
        Assert.Equal([a2], await Tags("inspected", false));
        Assert.Equal([a6], await Tags("inspected-pending", false));          // N/A left out
        Assert.Equal([a2, a4, a6], await Tags("scope", false));                // TBC is not scope
        Assert.Equal([a4, a6], await Tags("cleaned-pending", false));
        // Grouped: the line is done only when all its sizes are, and then comes with all of them.
        Assert.Equal([alone], await Tags("walkdown", true));
        Assert.Equal([a2, a4, a6], await Tags("walkdown-pending", true));
        Assert.Equal([a2, a4, a6], await Tags("drained", true));
        Assert.Empty(await Tags("inspected", true));                           // Yes, N/A and No: not all Yes
        Assert.Equal([a2, a4, a6], await Tags("inspected-pending", true));
        Assert.Equal([a2, a4, a6], await Tags("cleaned-pending", true));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/units/{unitId}/piping-summary/cards/nothing")).StatusCode);
    }

    [Fact]
    public void Sections_of_one_line_share_a_group_key_by_unit_sequence_and_service()
    {
        var key = LineNumber.GroupKey("541-2089-RF-2\"-31376-C");
        Assert.NotNull(key);
        Assert.Equal(key, LineNumber.GroupKey("541-2089-RF-1-1/2\"-31376-C"));
        Assert.Equal(key, LineNumber.GroupKey("541-02089-RF-24\"-31376-C"));
        Assert.Equal(key, LineNumber.GroupKey("541-2089-RF-2\"-31376-N"));       // other insulation
        Assert.Equal(key, LineNumber.GroupKey("541-2089-rf-2\"-S60BS"));          // other spec, no insulation
        Assert.NotNull(LineNumber.GroupKey("541-7012-N2-3/4\"-S15BS"));
        Assert.Equal(LineNumber.GroupKey("541-7012-N2-3/4\"-S15BS"), LineNumber.GroupKey("541-7012-N2-3/4\"-S60BS-N"));
        Assert.Null(LineNumber.GroupKey("541-2089-RF"));                           // nothing after the service
        Assert.Null(LineNumber.GroupKey("541-2089-2\"-31376-C"));                 // no service
        Assert.NotEqual(key, LineNumber.GroupKey("541-2089-RG-2\"-31376-C"));    // other service
        Assert.NotEqual(key, LineNumber.GroupKey("541-2090-RF-2\"-31376-C"));    // other sequence
        Assert.Null(LineNumber.GroupKey("541-2089-RF-2\"-31376-C\n541-2089-RF-4\"-31376-C"));
        Assert.Null(LineNumber.GroupKey("not a line number"));
    }

    [Fact]
    public async Task A_grouped_line_list_shows_one_row_per_line_and_writes_each_section_on_its_own()
    {
        var unitId = await UnitIdAsync("Unit 39");
        const string s2 = "39-2089-HC-2\"-61055-N", s4 = "39-2089-HC-4\"-61055-N", s8 = "39-2089-HC-8\"-61055-N", alone = "39-2090-LS-2\"-61055-N";
        await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/onboarding", EngineerList(
            [1, s8, "39-00-30-195", "HC", "", null, "Completed", "Yes", "No", "TBC", null],
            [2, s2, "39-00-30-194", "HC", "", null, "Completed", "Yes", "No", "TBC", null],
            [3, s4, "39-00-30-194", "HC", "", null, "Completed", null, "No", "Hydromilling", null],
            [4, alone, "39-00-30-196", "LS", "", null, null, null, "No", "TBC", null])));
        var ids = await app.WithDbAsync(db => db.Assets.Where(a => a.Tag!.StartsWith("39-2089-")).ToDictionaryAsync(a => a.Tag!, a => a.Id));
        async Task RemarkAsync(string tag, string? from, string to) => (await admin.PatchAsJsonAsync($"/api/assets/{ids[tag]}",
            new { changes = new[] { new { field = "PreservationRemarks", from, to } } })).EnsureSuccessStatusCode();
        await RemarkAsync(s2, null, "Drained");
        await RemarkAsync(s8, null, "Cut at flange");

        // The register sends the same group key for the three sections.
        var keys = new[] { s2, s4, s8, alone }.Select(async t => (await RowAsync(unitId, t)).GetProperty("line").GetProperty("groupKey").GetString()).Select(t => t.Result).ToList();
        Assert.Single(keys.Take(3).Distinct());
        Assert.NotEqual(keys[0], keys[3]);

        var response = await admin.GetAsync($"/api/units/{unitId}/excel/piping/export?grouped=true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("GROUPED", response.Content.Headers.ContentDisposition!.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(bytes)))
        {
            var rows = wb.Worksheet("Line List").Table("Table1").DataRange.Rows().ToList();
            var group = rows.Single(r => r.Field("Tag No").GetString().Contains("39-2089"));
            Assert.Equal($"{s2}\n{s4}\n{s8}", group.Field("Tag No").GetString());   // by size
            Assert.Equal("39-00-30-194, 39-00-30-195", group.Field("P&ID Number").GetString());
            Assert.Equal("Mixed", group.Field("Cleaning Required ?").GetString());
            Assert.Equal("Mixed", group.Field("Bulk liquid drained").GetString());
            Assert.Equal("Completed", group.Field("EM Walkdown Status").GetString());
            Assert.Equal($"{s2}: Drained / {s8}: Cut at flange", group.Field("Preservation Remarks").GetString());   // each line's own, not Mixed
            Assert.Equal(3, group.Field("Key").GetString().Split(',').Length);
            Assert.Equal(Enumerable.Range(1, rows.Count).Select(i => (double)i), rows.Select(r => r.Field("Sr. No.").GetDouble()));   // counted 1, 2, 3…
            Assert.Equal("Yes", wb.Worksheet("_meta").Column(1).CellsUsed().Single(c => c.GetString() == "Grouped").CellRight().GetString());

            // The engineer: the whole line cleaned, the single line gets a cleaning scope; Mixed and the P&IDs left as they are.
            group.Field("Cleaned?").SetValue("Yes");
            rows.Single(r => r.Field("Tag No").GetString() == alone).Field("Cleaning Required ?").SetValue("Hydromilling");
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            bytes = ms.ToArray();
        }

        var changes = Changes(await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/import", bytes)));
        Assert.Equal([s2, s4, s8], changes.Where(c => c is { Field: "Cleaned", Outcome: "Applied" }).Select(c => c.Tag).Order());
        Assert.Contains(changes, c => c is { Tag: alone, Field: "Cleaning Required", Outcome: "Applied", NewValue: "Hydromilling" });
        Assert.DoesNotContain(changes, c => c.Tag.StartsWith("39-2089") && c.Field != "Cleaned");   // nothing else came from the group row
        Assert.Equal("39-00-30-195", (await RowAsync(unitId, s8)).GetProperty("line").GetProperty("pidNumber").GetString());
        Assert.Equal("Hydromilling", (await RowAsync(unitId, s4)).GetProperty("custom").GetProperty("CleaningRequired").GetString());

        // The remarks cell of the group changed: the new text is written to every line of the row.
        var again = await (await admin.GetAsync($"/api/units/{unitId}/excel/piping/export?grouped=true")).Content.ReadAsByteArrayAsync();
        using (var wb = new XLWorkbook(new MemoryStream(again)))
        {
            wb.Worksheet("Line List").Table("Table1").DataRange.Rows().Single(r => r.Field("Tag No").GetString().Contains("39-2089"))
                .Field("Preservation Remarks").SetValue("All drained");
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            again = ms.ToArray();
        }
        var remarks = Changes(await ApplyAsync(await PostAsync($"/api/units/{unitId}/excel/import", again)));
        Assert.Equal([s2, s4, s8], remarks.Where(c => c is { Field: "PreservationRemarks", Outcome: "Applied", NewValue: "All drained" }).Select(c => c.Tag).Order());
        Assert.Equal(3, remarks.Count);

        // A value set on the group in the app goes to each section (bulk edit of a custom field).
        var bulk = await admin.PostAsJsonAsync("/api/bulk/apply", new { assetIds = ids.Values, field = "cf:CleaningRequired", value = "hydromilling" });
        Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
        var result = await bulk.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("unchanged").GetInt32());
        foreach (var tag in ids.Keys) Assert.Equal("Hydromilling", (await RowAsync(unitId, tag)).GetProperty("custom").GetProperty("CleaningRequired").GetString());
        var bad = await admin.PostAsJsonAsync("/api/bulk/preview", new { assetIds = ids.Values, field = "cf:CleaningRequired", value = "Not an option" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // The cards count the group once: done only when all its sections are (the 4" section is not drained).
        var single = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary?grouped=false");
        var together = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary?grouped=true");
        Assert.False(single.GetProperty("grouped").GetBoolean());
        Assert.True(together.GetProperty("grouped").GetBoolean());
        Assert.Equal(single.GetProperty("lines").GetInt32() - 2, together.GetProperty("lines").GetInt32());
        Assert.Equal(single.GetProperty("lines").GetInt32(), together.GetProperty("sections").GetInt32());
        int Done(JsonElement s, string card) => s.GetProperty(card).GetProperty("done").GetInt32();
        Assert.Equal(Done(single, "drained") - 2, Done(together, "drained"));     // 2" and 8" drained, 4" not: the group is not
        Assert.Equal(Done(single, "walkdown") - 2, Done(together, "walkdown"));   // all three walked down: the group once
        Assert.Equal(Done(single, "cleaned") - 2, Done(together, "cleaned"));

        // The unit's default: the summary, the Unit overview, the PDF and the Excel follow it when nothing is asked.
        Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-view")).GetProperty("grouped").GetBoolean());
        Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary")).GetProperty("grouped").GetBoolean());
        (await admin.PutAsJsonAsync($"/api/units/{unitId}/piping-view", new { grouped = true })).EnsureSuccessStatusCode();
        try
        {
            Assert.True((await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/piping-summary")).GetProperty("grouped").GetBoolean());
            var byDefault = await admin.GetAsync($"/api/units/{unitId}/excel/piping/export");
            Assert.Contains("GROUPED", byDefault.Content.Headers.ContentDisposition!.FileNameStar ?? byDefault.Content.Headers.ContentDisposition.FileName);
            var asked = await admin.GetAsync($"/api/units/{unitId}/excel/piping/export?grouped=false");
            Assert.DoesNotContain("GROUPED", asked.Content.Headers.ContentDisposition!.FileNameStar ?? asked.Content.Headers.ContentDisposition.FileName);
            // Another unit keeps its own default.
            var other = await UnitIdAsync("Unit 41");
            Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/units/{other}/piping-view")).GetProperty("grouped").GetBoolean());
        }
        finally
        {
            (await admin.PutAsJsonAsync($"/api/units/{unitId}/piping-view", new { grouped = false })).EnsureSuccessStatusCode();
        }
    }
}
