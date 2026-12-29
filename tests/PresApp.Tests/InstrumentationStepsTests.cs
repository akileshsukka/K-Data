using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using PresApp.Domain.Assets;
using PresApp.Domain.Rules;
using PresApp.Infrastructure.Seeding;
using PresApp.Tests.Support;

namespace PresApp.Tests;

/// <summary>
/// The instruments of every unit have the 8 steps of Form Y3 (29-dec), with their own names, one signed ITR for all of them and
/// preserved only when the 8 are closed. Electrical items keep theirs. Simpro receives the steps of both.
/// </summary>
[Collection("Simpro")]   // one sync at a time in the process
public sealed class InstrumentationStepsTests : IClassFixture<TestApp>
{
    private readonly TestApp app;
    private readonly HttpClient admin;

    public InstrumentationStepsTests(TestApp app)
    {
        this.app = app;
        admin = app.ClientFor(TestApp.AdminEmail);
        app.Simpro.EnsureCreated(SeedData.Plants.SelectMany(p => p.Units.Select(u => (u.Id, u.Unit)).Prepend((p.PlantId, p.Plant))));
    }

    [Theory]
    [InlineData("Instrumentation", true)]
    [InlineData("instrumentation ", true)]
    [InlineData("Electrical", false)]
    [InlineData("E&I", false)]
    [InlineData("Static", false)]
    [InlineData(null, false)]
    public void Only_the_discipline_decides_who_has_the_instrumentation_steps(string? discipline, bool itr) =>
        Assert.Equal(itr, GateSteps.IsInstrumentationItr(discipline));

    [Fact]
    public void The_steps_are_the_eight_of_the_form()
    {
        Assert.Equal(8, GateSteps.InstrumentationNames.Count());
        Assert.Equal(8, GateSteps.InstrumentationShortNames.Count());
    }

    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(39)]
    [InlineData(41)]
    [InlineData(42)]
    [InlineData(541)]
    public async Task An_instrument_closes_with_eight_steps_and_only_then_asks_for_its_signed_document(int unit)
    {
        var id = await CreateAsync(unit, $"{unit}-PT-1001", "ElectricalInstrument", "Instrumentation");
        await PatchAsync(id, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        Assert.Null((await PreservationAsync(id)).PreservationDate);
        Assert.Empty(await DocsAsync(id));

        await PatchAsync(id, [("G8Status", null, "Completed"), ("G8Comments", null, "Loop checked")]);
        Assert.NotNull((await PreservationAsync(id)).PreservationDate);
        Assert.Equal(Enumerable.Range(1, 8), (await DocsAsync(id)).Select(d => d.Gate));

        // A received step stays; the pending ones go when a step is opened again.
        var received = await admin.PutAsJsonAsync($"/api/assets/{id}/gates/8/documentation", new { status = "Received", receivedOn = (string?)null, reference = "Y3 signed", note = (string?)null });
        Assert.True(received.IsSuccessStatusCode, await received.Content.ReadAsStringAsync());
        await PatchAsync(id, [("G2Status", "Completed", "Ongoing")]);
        Assert.Equal([(8, DocumentationStatus.Received)], await DocsAsync(id));
    }

    [Theory]
    [InlineData(541, "541-PT-1002", "ElectricalInstrument", "Instrumentation", false)]
    [InlineData(31, "31-PT-1002", "ElectricalInstrument", "Instrumentation", false)]
    [InlineData(31, "31-EM-1001", "ElectricalInstrument", "Electrical", true)]
    [InlineData(31, "31-V-1001", "Equipment", "Static", true)]
    public async Task Nobody_has_a_step_nine(int unit, string tag, string type, string discipline, bool eachGateAsks)
    {
        var id = await CreateAsync(unit, tag, type, discipline);
        await PatchAsync(id, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        Assert.Equal(eachGateAsks ? 7 : 0, (await DocsAsync(id)).Count);

        var patch = await admin.PatchAsJsonAsync($"/api/assets/{id}", new { changes = new[] { new { field = "G9Status", from = (string?)null, to = "Completed" } } });
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        var doc = await admin.PutAsJsonAsync($"/api/assets/{id}/gates/9/documentation", new { status = "Received", receivedOn = (string?)null, reference = (string?)null, note = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, doc.StatusCode);
        var values = (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{id}")).GetProperty("values");
        Assert.False(values.TryGetProperty("G9Status", out _));
        Assert.False(values.TryGetProperty("g9Status", out _));
    }

    [Fact]
    public async Task Changing_the_discipline_changes_when_the_document_is_asked_for()
    {
        var item = await CreateAsync(32, "32-EM-1003", "ElectricalInstrument", "Electrical");
        await PatchAsync(item, [("G1Status", null, "Completed")]);
        Assert.Single(await DocsAsync(item));
        Assert.Equal(0, (await BulkAsync([item], "Discipline", (await DisciplineIdAsync("Instrumentation")).ToString())).GetProperty("skipped").GetInt32());
        Assert.Empty(await DocsAsync(item));
        Assert.Equal(0, (await BulkAsync([item], "Discipline", (await DisciplineIdAsync("Electrical")).ToString())).GetProperty("skipped").GetInt32());
        Assert.Single(await DocsAsync(item));
    }

    [Fact]
    public async Task The_register_and_the_asset_page_show_the_steps_each_item_has()
    {
        var instrument = await CreateAsync(41, "41-PT-1005", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(41, "41-EM-1005", "ElectricalInstrument", "Electrical");
        await PatchAsync(instrument, Enumerable.Range(1, 8).Select(g => ($"G{g}Status", (string?)null, g == 7 ? "Not Applicable" : "Completed")));

        var unitId = await UnitIdAsync(41);
        var rows = (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/assets?type=ElectricalInstrument")).EnumerateArray().ToList();
        JsonElement Row(Guid id) => rows.Single(r => r.GetProperty("id").GetGuid() == id);
        foreach (var id in new[] { instrument, motor })
        {
            Assert.Equal(8, Row(id).GetProperty("gates").GetArrayLength());
            Assert.Equal(8, Row(id).GetProperty("gateDocuments").GetArrayLength());
            Assert.Equal(8, (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{id}")).GetProperty("steps").GetInt32());
        }
        var docs = Row(instrument).GetProperty("gateDocuments").EnumerateArray().Select(g => g.GetString()).ToList();
        Assert.Null(docs[6]);
        Assert.Equal("Pending", docs[7]);
        Assert.Equal(GateSteps.InstrumentationNames, await admin.GetFromJsonAsync<string[]>("/api/catalog/instrumentation-steps"));
    }

    [Theory]
    [InlineData(0, 42)]
    [InlineData(0, 39)]
    [InlineData(1, 541)]
    public async Task Simpro_receives_the_steps_of_the_instruments(int plant, int number)
    {
        var (plantId, unitGuid) = (SeedData.Plants[plant].PlantId, SeedData.Plants[plant].Units.First(u => u.Number == number).Id);
        var tag = $"{number}-PT-1003";
        var id = await CreateAsync(number, tag, "ElectricalInstrument", "Instrumentation");
        var code = await app.WithDbAsync(db => db.Assets.Where(a => a.Id == id).Select(a => a.Code).FirstAsync());
        app.Simpro.AddFlange(id, code, tag, "Instrumentation", plantId, unitGuid, 1, new() { ["G1S"] = "Ongoing" });
        await PatchAsync(id, [.. Enumerable.Range(1, 8).Select(g => ($"G{g}Status", (string?)null, "Completed")), ("G1Comments", null, "Own step 1")]);
        var gate = await admin.PostAsJsonAsync($"/api/assets/{id}/current-gate", new { value = "G8", expected = (string?)null });
        Assert.True(gate.IsSuccessStatusCode, await gate.Content.ReadAsStringAsync());

        var run = await admin.PostAsync("/api/simpro/apply", null);
        Assert.True(run.IsSuccessStatusCode, await run.Content.ReadAsStringAsync());
        foreach (var g in Enumerable.Range(1, 8)) Assert.Equal("Completed", app.Simpro.Custom(id, $"G{g}S"));
        Assert.Equal("Own step 1", app.Simpro.Custom(id, "G1C"));
        Assert.NotEqual(1L, app.Simpro.Header(id, "flangeStatusId"));   // not New any more
    }

    [Fact]
    public async Task The_dashboard_and_the_daily_report_count_an_instrument_as_preserved_only_with_its_eight_steps()
    {
        var unitId = await UnitIdAsync(32);
        var closed = await CreateAsync(32, "32-PT-2001", "ElectricalInstrument", "Instrumentation");
        var seven = await CreateAsync(32, "32-PT-2002", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(32, "32-EM-2001", "ElectricalInstrument", "Electrical");
        var before = await DashboardAsync(unitId, "instrumentation");
        await PatchAsync(closed, Enumerable.Range(1, 8).Select(g => ($"G{g}Status", (string?)null, g == 6 ? "Not Applicable" : "Completed")));
        await PatchAsync(seven, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        await PatchAsync(motor, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));

        var instruments = await DashboardAsync(unitId, "instrumentation");
        Assert.Equal(before.GetProperty("preserved").GetInt32() + 1, instruments.GetProperty("preserved").GetInt32());
        var card = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard/cards/ei-preserved?part=instrumentation");
        var ids = card.GetProperty("assetIds").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Contains(closed, ids);
        Assert.DoesNotContain(seven, ids);
        var steps = instruments.GetProperty("activities").EnumerateArray().ToList();
        Assert.Equal(9, steps.Count);
        Assert.Equal("E1 - Visual Inspection", steps[1].GetProperty("label").GetString());
        Assert.Equal("E8 - Functional Test & Covering", steps[8].GetProperty("label").GetString());

        // The electrical items keep their names, and E1–E7 are enough.
        var electrical = await DashboardAsync(unitId, "electrical");
        Assert.Equal("E1 - Tag & Nameplate Check", electrical.GetProperty("activities")[1].GetProperty("label").GetString());
        var motors = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard/cards/ei-preserved?part=electrical");
        Assert.Contains(motor, motors.GetProperty("assetIds").EnumerateArray().Select(x => x.GetGuid()));

        var all = await DashboardAsync(unitId, null);
        Assert.Equal(9, all.GetProperty("activities").GetArrayLength());
        Assert.Equal("E1 - Tag & Nameplate Check / Instruments: Visual Inspection", all.GetProperty("activities")[1].GetProperty("label").GetString());

        // Daily report (when the unit counts its instruments): the same rule, and its work is done today.
        var settings = await admin.PutAsJsonAsync($"/api/units/{unitId}/ei-settings", new { electricalWeight = 60, instrumentationInReport = true });
        Assert.True(settings.IsSuccessStatusCode, await settings.Content.ReadAsStringAsync());
        var today = PresApp.Domain.Rules.SiteClock.Today(TimeProvider.System);
        var report = await admin.GetFromJsonAsync<JsonElement>($"/api/reports/daily?date={today:yyyy-MM-dd}&unitId={unitId}");
        var reported = report.GetProperty("units")[0].GetProperty("disciplines").EnumerateArray().Single(d => d.GetProperty("discipline").GetString() == "Instrumentation");
        Assert.Equal(instruments.GetProperty("preserved").GetInt32(), reported.GetProperty("preserved").GetInt32());
    }

    [Fact]
    public async Task An_old_template_still_exports_with_e9_and_e10_as_not_applicable_and_ignores_what_is_typed_there()
    {
        var (instrument, motor, rows) = await RoundTripAsync(42, "Template_Unit_42_v7.xlsx", r => r.Field("E9-Status").SetValue("Completed"));
        foreach (var r in rows)
        {
            Assert.Equal("N/A", r["E9-Status"]);
            Assert.Equal("N/A", r["E10-Status"]);
        }
        Assert.Equal("Completed", (await PreservationAsync(instrument)).G8Status);
        Assert.Null((await PreservationAsync(instrument)).G9Status);
        Assert.Null((await PreservationAsync(motor)).G9Status);
    }

    [Fact]
    public async Task The_new_template_has_eight_steps_and_is_read_back()
    {
        var (instrument, _, rows) = await RoundTripAsync(41, "Template_Unit_41_v10.xlsx", _ => { });
        Assert.All(rows, r => Assert.DoesNotContain("E9-Status", r.Keys));
        Assert.All(rows, r => Assert.Contains("E8-Status", r.Keys));
        var p = await PreservationAsync(instrument);
        Assert.Equal("Completed", p.G8Status);
        Assert.NotNull(p.PreservationDate);
    }

    [Fact]
    public async Task A_file_downloaded_with_ten_steps_cannot_change_the_steps_of_an_instrument()
    {
        // As exported before the change: the values kept on the server had G9 and G10.
        var (instrument, _, _) = await RoundTripAsync(39, "Template_Unit_42_v7.xlsx", _ => { }, () => app.WithDbAsync(async db =>
        {
            var session = await db.ExcelSessions.OrderByDescending(s => s.ExportedAtUtc).FirstAsync();
            var json = session.BaseJson.Replace("\"G8Status\":", "\"G9Status\":null,\"G8Status\":");
            Assert.NotEqual(session.BaseJson, json);
            session.BaseJson = json;
            return await db.SaveChangesAsync();
        }));
        Assert.Null((await PreservationAsync(instrument)).G8Status);
        var change = await app.WithDbAsync(db => db.ImportChanges.AsNoTracking().SingleAsync(c => c.AssetId == instrument && c.Field == "G8Status"));
        Assert.Contains("Download a new file", change.Reason);
    }

    /// <summary>Uploads the template, exports an instrument with 7 steps and a motor, completes E8 of the instrument in the file and applies it.</summary>
    private async Task<(Guid Instrument, Guid Motor, List<Dictionary<string, string>> Rows)> RoundTripAsync(int unit, string templateName, Action<IXLTableRow> alsoOnBoth, Func<Task>? afterExport = null)
    {
        var unitId = await UnitIdAsync(unit);
        var template = await System.IO.File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Support", templateName));
        var upload = await admin.PutAsync($"/api/excel-templates/{unitId}", Xlsx(template));
        Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        var (tag, motorTag) = ($"{unit}-PT-2001", $"{unit}-EM-2001");
        var instrument = await CreateAsync(unit, tag, "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(unit, motorTag, "ElectricalInstrument", "Electrical");
        await PatchAsync(instrument, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));

        var exported = new List<Dictionary<string, string>>();
        var file = await admin.GetByteArrayAsync($"/api/units/{unitId}/excel/export");
        if (afterExport is not null) await afterExport();
        var edited = TestWorkbooks.Edit(file, wb =>
        {
            var table = wb.Worksheets.SelectMany(w => w.Tables).First(t => t.Name == "EIList");
            var rows = table.DataRange.Rows().Where(r => r.Field("EQUIP NO").GetString() is var t && (t == tag || t == motorTag)).ToList();
            Assert.Equal(2, rows.Count);
            foreach (var r in rows)
            {
                exported.Add(table.Fields.ToDictionary(f => f.Name, f => r.Field(f.Name).GetString()));
                alsoOnBoth(r);
            }
            rows.Single(r => r.Field("EQUIP NO").GetString() == tag).Field("E8-Status").SetValue("Completed");
        });
        var preview = await admin.PostAsync($"/api/units/{unitId}/excel/import", Xlsx(edited));
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var run = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("run").GetProperty("id").GetInt64();
        var applied = await admin.PostAsync($"/api/imports/{run}/apply", null);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync());
        return (instrument, motor, exported);
    }

    // ------------------------------------------------------------------ helpers

    private Task<int> UnitIdAsync(int number) => app.WithDbAsync(db => db.Units.Where(u => u.Number == number).Select(u => u.Id).FirstAsync());

    private Task<JsonElement> DashboardAsync(int unitId, string? part) =>
        admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard?scope=ei{(part is null ? "" : $"&part={part}")}");

    private static MultipartFormDataContent Xlsx(byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new MultipartFormDataContent { { file, "file", "unit.xlsx" } };
    }

    private Task<int> DisciplineIdAsync(string name) => app.WithDbAsync(db => db.Disciplines.Where(d => d.Name == name).Select(d => d.Id).FirstAsync());

    private Task<AssetPreservation> PreservationAsync(Guid id) => app.WithDbAsync(db => db.Preservations.AsNoTracking().SingleAsync(p => p.AssetId == id));

    private Task<List<(int Gate, DocumentationStatus Status)>> DocsAsync(Guid asset) =>
        app.WithDbAsync(async db => (await db.GateDocuments.Where(d => d.AssetId == asset).OrderBy(d => d.Gate).Select(d => new { d.Gate, d.Status }).ToListAsync())
            .Select(d => (d.Gate, d.Status)).ToList());

    private async Task<JsonElement> BulkAsync(Guid[] assetIds, string field, string value)
    {
        var response = await admin.PostAsJsonAsync("/api/bulk/apply", new { assetIds, field, value });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task PatchAsync(Guid id, IEnumerable<(string Field, string? From, string To)> changes)
    {
        var response = await admin.PatchAsJsonAsync($"/api/assets/{id}", new { changes = changes.Select(c => new { field = c.Field, from = c.From, to = c.To }).ToArray() });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<Guid> CreateAsync(int unitNumber, string tag, string type, string discipline)
    {
        // Instrumentation has no Equipment ID prefix until an administrator gives it one.
        var disciplineId = await app.WithDbAsync(async db =>
        {
            var d = await db.Disciplines.FirstAsync(x => x.Name == discipline);
            d.Prefix ??= "IN";
            await db.SaveChangesAsync();
            return d.Id;
        });
        var unitId = await app.WithDbAsync(db => db.Units.Where(u => u.Number == unitNumber).Select(u => u.Id).FirstAsync());
        var created = await admin.PostAsJsonAsync("/api/assets", new { type, unitId, disciplineId, tag, description = "Item " + tag });
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
