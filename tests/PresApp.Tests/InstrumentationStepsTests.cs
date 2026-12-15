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
/// Instruments of units 31, 32, 41 and 42 have the 10 steps of Form Y3. Everything else (the other disciplines of those
/// units, the instruments of 39 and 541) keeps 8, and Simpro never receives the gates of the 10-step instruments.
/// </summary>
[Collection("Simpro")]   // one sync at a time in the process
public sealed class InstrumentationStepsTests : IClassFixture<TestApp>
{
    private static readonly Guid Plant0 = SeedData.Plants[0].PlantId;
    private static readonly Guid Unit42 = SeedData.Plants[0].Units.First(u => u.Number == 42).Id;

    private readonly TestApp app;
    private readonly HttpClient admin;

    public InstrumentationStepsTests(TestApp app)
    {
        this.app = app;
        admin = app.ClientFor(TestApp.AdminEmail);
        app.Simpro.EnsureCreated(SeedData.Plants.SelectMany(p => p.Units.Select(u => (u.Id, u.Unit)).Prepend((p.PlantId, p.Plant))));
    }

    [Theory]
    [InlineData("Instrumentation", true, 10)]
    [InlineData("instrumentation ", true, 10)]
    [InlineData("Instrumentation", false, 8)]
    [InlineData("Electrical", true, 8)]
    [InlineData("E&I", true, 8)]
    [InlineData("Static", true, 8)]
    [InlineData("Piping", true, 8)]
    [InlineData(null, true, 8)]
    public void Only_the_instruments_of_the_marked_units_have_ten_steps(string? discipline, bool unit, int steps) =>
        Assert.Equal(steps, GateSteps.For(discipline, unit));

    [Fact]
    public async Task The_marked_units_are_31_32_41_and_42() =>
        Assert.Equal([31, 32, 41, 42], await app.WithDbAsync(db => db.Units.Where(u => u.HasInstrumentationItr).OrderBy(u => u.Number).Select(u => u.Number).ToListAsync()));

    [Fact]
    public void Steps_can_be_closed_in_any_order_and_all_ten_are_needed()
    {
        var p = new AssetPreservation();
        foreach (var g in new[] { 10, 3, 9, 1, 2, 5, 4, 8, 7 }) p.SetGateStatus(g, "Completed");
        Assert.False(PreservationRules.AllGatesClosed(p, GateSteps.Instrumentation));
        p.SetGateStatus(6, "Not Applicable");
        Assert.True(PreservationRules.AllGatesClosed(p, GateSteps.Instrumentation));
        Assert.Equal(CurrentGate.G10, PreservationRules.SuggestedCurrentGate(p));
    }

    [Fact]
    public async Task An_instrument_closes_with_ten_steps_and_only_then_asks_for_its_signed_document()
    {
        var id = await CreateAsync(31, "31-PT-1001", "ElectricalInstrument", "Instrumentation");
        await PatchAsync(id, Enumerable.Range(1, 8).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        Assert.Null((await PreservationAsync(id)).PreservationDate);
        Assert.Empty(await DocsAsync(id));

        await PatchAsync(id, [("G10Status", null, "Completed"), ("G9Status", null, "Completed"), ("G9Comments", null, "Loop checked")]);
        var p = await PreservationAsync(id);
        Assert.NotNull(p.PreservationDate);
        Assert.Equal("Loop checked", p.G9Comments);
        Assert.Equal(Enumerable.Range(1, 10), (await DocsAsync(id)).Select(d => d.Gate));

        var gate = await admin.PostAsJsonAsync($"/api/assets/{id}/current-gate", new { value = "G10", expected = (string?)null });
        Assert.True(gate.IsSuccessStatusCode, await gate.Content.ReadAsStringAsync());
        Assert.Equal(CurrentGate.G10, (await PreservationAsync(id)).CurrentGate);

        // A received step stays; the pending ones go when a step is opened again.
        var received = await admin.PutAsJsonAsync($"/api/assets/{id}/gates/10/documentation", new { status = "Received", receivedOn = (string?)null, reference = "Y3 signed", note = (string?)null });
        Assert.True(received.IsSuccessStatusCode, await received.Content.ReadAsStringAsync());
        await PatchAsync(id, [("G2Status", "Completed", "Ongoing")]);
        Assert.Equal([(10, DocumentationStatus.Received)], await DocsAsync(id));
    }

    [Theory]
    [InlineData(541, "541-PT-1001", "ElectricalInstrument", "Instrumentation")]
    [InlineData(39, "39-PT-1001", "ElectricalInstrument", "Instrumentation")]
    [InlineData(31, "31-EM-1001", "ElectricalInstrument", "Electrical")]
    [InlineData(31, "31-V-1001", "Equipment", "Static")]
    public async Task The_others_close_with_eight_and_have_no_step_nine(int unit, string tag, string type, string discipline)
    {
        var id = await CreateAsync(unit, tag, type, discipline);
        await PatchAsync(id, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        Assert.Equal(7, (await DocsAsync(id)).Count);   // each gate asks for its document as soon as it is completed
        Assert.Null((await PreservationAsync(id)).PreservationDate);
        await PatchAsync(id, [("G8Status", null, "Completed")]);
        Assert.NotNull((await PreservationAsync(id)).PreservationDate);

        var patch = await admin.PatchAsJsonAsync($"/api/assets/{id}", new { changes = new[] { new { field = "G9Status", from = (string?)null, to = "Completed" } } });
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        Assert.Contains("8 gates", await patch.Content.ReadAsStringAsync());
        var doc = await admin.PutAsJsonAsync($"/api/assets/{id}/gates/9/documentation", new { status = "Received", receivedOn = (string?)null, reference = (string?)null, note = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, doc.StatusCode);
        var values = (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{id}")).GetProperty("values");
        Assert.False(values.TryGetProperty("G9Status", out _));
        Assert.False(values.TryGetProperty("g9Status", out _));
    }

    [Fact]
    public async Task Bulk_edit_fills_step_nine_of_the_instruments_and_skips_the_rest()
    {
        var instrument = await CreateAsync(32, "32-PT-1002", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(32, "32-EM-1002", "ElectricalInstrument", "Electrical");
        var body = await BulkAsync([instrument, motor], "G9Status", "Completed");
        Assert.Equal(1, body.GetProperty("skipped").GetInt32());
        Assert.Equal("Completed", (await PreservationAsync(instrument)).G9Status);
        Assert.Null((await PreservationAsync(motor)).G9Status);

        // Its discipline cannot change to one without step 9 while the step is filled.
        var electrical = await DisciplineIdAsync("Electrical");
        var move = await BulkAsync([instrument], "Discipline", electrical.ToString());
        Assert.Equal(1, move.GetProperty("skipped").GetInt32());
        await PatchAsync(instrument, [("G9Status", "Completed", "")]);
        Assert.Equal(0, (await BulkAsync([instrument], "Discipline", electrical.ToString())).GetProperty("skipped").GetInt32());
    }

    [Fact]
    public async Task The_register_and_the_asset_page_show_the_steps_each_item_has()
    {
        var instrument = await CreateAsync(41, "41-PT-1005", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(41, "41-EM-1005", "ElectricalInstrument", "Electrical");
        await PatchAsync(instrument, Enumerable.Range(1, 10).Select(g => ($"G{g}Status", (string?)null, g == 9 ? "Not Applicable" : "Completed")));

        var unitId = await app.WithDbAsync(db => db.Units.Where(u => u.Number == 41).Select(u => u.Id).FirstAsync());
        var rows = (await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/assets?type=ElectricalInstrument")).EnumerateArray().ToList();
        JsonElement Row(Guid id) => rows.Single(r => r.GetProperty("id").GetGuid() == id);
        var gates = Row(instrument).GetProperty("gates").EnumerateArray().Select(g => g.GetString()).ToList();
        Assert.Equal(10, gates.Count);
        Assert.Equal("Not Applicable", gates[8]);
        Assert.Equal("Completed", gates[9]);
        var docs = Row(instrument).GetProperty("gateDocuments").EnumerateArray().Select(g => g.GetString()).ToList();
        Assert.Equal(10, docs.Count);
        Assert.Null(docs[8]);
        Assert.Equal("Pending", docs[9]);
        Assert.Equal(8, Row(motor).GetProperty("gates").GetArrayLength());
        Assert.Equal(8, Row(motor).GetProperty("gateDocuments").GetArrayLength());

        Assert.Equal(10, (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{instrument}")).GetProperty("steps").GetInt32());
        Assert.Equal(8, (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{motor}")).GetProperty("steps").GetInt32());
        var names = await admin.GetFromJsonAsync<string[]>("/api/catalog/instrumentation-steps");
        Assert.Equal(GateSteps.Instrumentation, names!.Length);
        Assert.Equal("Functional testing completed", names[8]);
    }

    [Fact]
    public async Task Simpro_receives_the_other_data_of_the_instrument_but_never_its_gates()
    {
        var id = await CreateAsync(42, "42-PT-1003", "ElectricalInstrument", "Instrumentation");
        var code = await app.WithDbAsync(db => db.Assets.Where(a => a.Id == id).Select(a => a.Code).FirstAsync());
        app.Simpro.AddFlange(id, code, "42-PT-1003", "Instrumentation", Plant0, Unit42, 10, new() { ["G1S"] = "Ongoing" });
        await PatchAsync(id, [.. Enumerable.Range(1, 10).Select(g => ($"G{g}Status", (string?)null, "Completed")), ("G1Comments", null, "Own step 1"), ("RemarksAdnoc", null, "Checked on site")]);
        await app.WithDbAsync(async db =>
        {
            (await db.Preservations.SingleAsync(p => p.AssetId == id)).CurrentGate = CurrentGate.G10;
            return await db.SaveChangesAsync();
        });
        var created = await CreateAsync(42, "42-PT-1004", "ElectricalInstrument", "Instrumentation");
        await PatchAsync(created, [("G1Status", null, "Completed")]);

        var run = await admin.PostAsync("/api/simpro/apply", null);
        Assert.True(run.IsSuccessStatusCode, await run.Content.ReadAsStringAsync());
        Assert.Equal("Checked on site", app.Simpro.Header(id, "WorkInstructions"));
        Assert.Equal("Ongoing", app.Simpro.Custom(id, "G1S"));
        Assert.Equal(10L, app.Simpro.Header(id, "flangeStatusId"));
        Assert.Equal(1L, app.Simpro.Header(created, "flangeStatusId"));   // New
        Assert.Null(app.Simpro.Custom(created, "G1S"));

        // Removed from Site is not a gate: it is sent, and taken back when the instrument returns.
        await PatchAsync(id, [("AssetAvailability", null, "Removed from Site")]);
        await admin.PostAsync("/api/simpro/apply", null);
        Assert.Equal(2L, app.Simpro.Header(id, "flangeStatusId"));
        await PatchAsync(id, [("AssetAvailability", "Removed from Site", "")]);
        await admin.PostAsync("/api/simpro/apply", null);
        Assert.Equal(1L, app.Simpro.Header(id, "flangeStatusId"));
    }

    [Fact]
    public async Task The_dashboard_and_the_daily_report_count_an_instrument_as_preserved_only_with_its_ten_steps()
    {
        var unitId = await UnitIdAsync(32);
        var closed = await CreateAsync(32, "32-PT-2001", "ElectricalInstrument", "Instrumentation");
        var eight = await CreateAsync(32, "32-PT-2002", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(32, "32-EM-2001", "ElectricalInstrument", "Electrical");
        var before = await DashboardAsync(unitId, "instrumentation");
        await PatchAsync(closed, Enumerable.Range(1, 10).Select(g => ($"G{g}Status", (string?)null, g == 9 ? "Not Applicable" : "Completed")));
        await PatchAsync(eight, Enumerable.Range(1, 8).Select(g => ($"G{g}Status", (string?)null, "Completed")));
        await PatchAsync(motor, Enumerable.Range(1, 7).Select(g => ($"G{g}Status", (string?)null, "Completed")));

        var instruments = await DashboardAsync(unitId, "instrumentation");
        Assert.Equal(before.GetProperty("preserved").GetInt32() + 1, instruments.GetProperty("preserved").GetInt32());
        var card = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard/cards/ei-preserved?part=instrumentation");
        var ids = card.GetProperty("assetIds").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Contains(closed, ids);
        Assert.DoesNotContain(eight, ids);
        var steps = instruments.GetProperty("activities").EnumerateArray().ToList();
        Assert.Equal(11, steps.Count);
        Assert.Equal("E9 - Functional testing completed", steps[9].GetProperty("label").GetString());
        Assert.Equal(11, instruments.GetProperty("disciplines")[0].GetProperty("done").GetArrayLength());

        // The electrical items keep their 8 steps, and E1–E7 are enough.
        var electrical = await DashboardAsync(unitId, "electrical");
        Assert.Equal(9, electrical.GetProperty("activities").GetArrayLength());
        Assert.Equal("E1 - Tag & Nameplate Check", electrical.GetProperty("activities")[1].GetProperty("label").GetString());
        var motors = await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard/cards/ei-preserved?part=electrical");
        Assert.Contains(motor, motors.GetProperty("assetIds").EnumerateArray().Select(x => x.GetGuid()));

        // Both together: E9 and E10 count the instruments only, and the electrical row does not have them.
        var all = await DashboardAsync(unitId, null);
        var tags = instruments.GetProperty("totalTags").GetInt32();
        Assert.Equal(tags + electrical.GetProperty("totalTags").GetInt32(), all.GetProperty("activities")[8].GetProperty("total").GetInt32());
        Assert.Equal(tags, all.GetProperty("activities")[10].GetProperty("total").GetInt32());
        var row = all.GetProperty("disciplines").EnumerateArray().Single(d => d.GetProperty("discipline").GetString() == "Electrical");
        Assert.Equal(JsonValueKind.Null, row.GetProperty("done")[9].ValueKind);

        // Daily report (when the unit counts its instruments): the same rule, and its work is done today.
        var settings = await admin.PutAsJsonAsync($"/api/units/{unitId}/ei-settings", new { electricalWeight = 60, instrumentationInReport = true });
        Assert.True(settings.IsSuccessStatusCode, await settings.Content.ReadAsStringAsync());
        var today = PresApp.Domain.Rules.SiteClock.Today(TimeProvider.System);
        var report = await admin.GetFromJsonAsync<JsonElement>($"/api/reports/daily?date={today:yyyy-MM-dd}&unitId={unitId}");
        var reported = report.GetProperty("units")[0].GetProperty("disciplines").EnumerateArray().Single(d => d.GetProperty("discipline").GetString() == "Instrumentation");
        Assert.Equal(instruments.GetProperty("preserved").GetInt32(), reported.GetProperty("preserved").GetInt32());
    }

    [Fact]
    public async Task The_unit_excel_with_e9_and_e10_is_exported_and_read_back_and_refuses_them_on_a_motor()
    {
        var unitId = await UnitIdAsync(42);
        var template = await System.IO.File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Support", "Template_Unit_42_v7.xlsx"));
        var upload = await admin.PutAsync($"/api/excel-templates/{unitId}", Xlsx(template));
        Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        var instrument = await CreateAsync(42, "42-PT-2001", "ElectricalInstrument", "Instrumentation");
        var motor = await CreateAsync(42, "42-EM-2001", "ElectricalInstrument", "Electrical");
        await PatchAsync(instrument, Enumerable.Range(1, 9).Select(g => ($"G{g}Status", (string?)null, "Completed")));

        var file = await admin.GetByteArrayAsync($"/api/units/{unitId}/excel/export");
        var edited = TestWorkbooks.Edit(file, wb =>
        {
            var rows = wb.Worksheets.SelectMany(w => w.Tables).First(t => t.Name == "EIList").DataRange.Rows().ToList();
            var i = rows.First(r => r.Field("EQUIP NO").GetString() == "42-PT-2001");
            Assert.Equal("Completed", i.Field("E9-Status").GetString());
            Assert.Equal("", i.Field("E10-Status").GetString());
            i.Field("E10-Status").SetValue("Completed");
            // The motor has 8 steps: its E9 and E10 say N/A, in grey. N/A left as it is is no change.
            var m = rows.First(r => r.Field("EQUIP NO").GetString() == "42-EM-2001");
            Assert.Equal("N/A", m.Field("E9-Status").GetString());
            Assert.Equal("N/A", m.Field("E10-Status").GetString());
            Assert.Equal(XLColor.FromHtml("#D9D9D9"), m.Field("E10-Status").Style.Fill.BackgroundColor);
            m.Field("E9-Status").SetValue("Completed");
        });
        var preview = await admin.PostAsync($"/api/units/{unitId}/excel/import", Xlsx(edited));
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var run = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("run").GetProperty("id").GetInt64();
        var applied = await admin.PostAsync($"/api/imports/{run}/apply", null);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync());
        var changes = (await applied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changes").EnumerateArray()
            .Select(c => (c.GetProperty("assetTag").GetString(), c.GetProperty("field").GetString(), c.GetProperty("outcome").GetString())).ToList();
        Assert.Contains(("42-PT-2001", "G10Status", "Applied"), changes);
        Assert.Contains(("42-EM-2001", "G9Status", "Invalid"), changes);
        Assert.DoesNotContain(changes, c => c.Item1 == "42-EM-2001" && c.Item2 == "G10Status");

        var p = await PreservationAsync(instrument);
        Assert.Equal("Completed", p.G10Status);
        Assert.NotNull(p.PreservationDate);
        Assert.Null((await PreservationAsync(motor)).G9Status);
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
