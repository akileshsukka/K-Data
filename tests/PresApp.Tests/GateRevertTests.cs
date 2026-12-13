using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PresApp.Domain.Assets;
using PresApp.Tests.Support;

namespace PresApp.Tests;

/// <summary>
/// A gate taken back from Completed: the asset leaves Preserved, and the gate stops asking for its documentation
/// (its Pending row goes; a Received one stays). Completed again, it asks again.
/// </summary>
public sealed class GateRevertTests : IClassFixture<TestApp>
{
    private readonly TestApp app;
    private readonly HttpClient admin;

    public GateRevertTests(TestApp app)
    {
        this.app = app;
        admin = app.ClientFor(TestApp.AdminEmail);
    }

    [Fact]
    public async Task A_mechanical_gate_taken_back_leaves_preserved_and_stops_asking_for_its_documentation()
    {
        var unitId = await UnitIdAsync("Unit 31");
        var vessel = await CreateAsync(unitId, "31-V-90", "Equipment", "Static");
        await PatchAsync(vessel, [("G1Status", "Completed"), ("G2Status", "Completed"), ("G3Status", "Completed"), ("G4Status", "Completed")]);
        var received = await admin.PutAsJsonAsync($"/api/assets/{vessel}/gates/3/documentation", new { status = "Received", receivedOn = (string?)null, reference = "G3 signed", note = (string?)null });
        Assert.True(received.IsSuccessStatusCode, await received.Content.ReadAsStringAsync());

        var before = await DashboardAsync(unitId, null);
        Assert.Equal(1, before.GetProperty("preserved").GetInt32());
        Assert.Equal(3, before.GetProperty("documentsPending").GetInt32());

        // G4 back to Ongoing, G3 (received) and G2 back to Hold.
        await PatchAsync(vessel, [("G4Status", "Ongoing"), ("G3Status", "Hold"), ("G2Status", "Hold")], "Completed");
        var after = await DashboardAsync(unitId, null);
        Assert.Equal(0, after.GetProperty("preserved").GetInt32());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard/cards/preserved")).GetProperty("assetIds").EnumerateArray());
        Assert.Equal(1, after.GetProperty("documentsPending").GetInt32());   // G1 only
        Assert.Equal([(1, DocumentationStatus.Pending), (3, DocumentationStatus.Received)], await DocsAsync(vessel));

        // Completed again: G4 asks for its documentation again.
        await PatchAsync(vessel, [("G4Status", "Completed")], "Ongoing");
        Assert.Equal([(1, DocumentationStatus.Pending), (3, DocumentationStatus.Received), (4, DocumentationStatus.Pending)], await DocsAsync(vessel));
        Assert.Equal(1, (await DashboardAsync(unitId, null)).GetProperty("preserved").GetInt32());
    }

    [Fact]
    public async Task An_ei_step_taken_back_leaves_preserved_and_stops_asking_for_its_documentation()
    {
        var unitId = await UnitIdAsync("Unit 32");
        var motor = await CreateAsync(unitId, "32-EM-90", "ElectricalInstrument", "Electrical");
        await PatchAsync(motor, [.. Enumerable.Range(1, 7).Select(g => ($"G{g}Status", "Completed"))]);
        Assert.Equal(1, (await DashboardAsync(unitId, "ei")).GetProperty("preserved").GetInt32());

        await PatchAsync(motor, [("G7Status", "")], "Completed");
        Assert.Equal(0, (await DashboardAsync(unitId, "ei")).GetProperty("preserved").GetInt32());
        Assert.DoesNotContain(await DocsAsync(motor), d => d.Gate == 7);
        Assert.Equal(6, (await DocsAsync(motor)).Count);
    }

    // ------------------------------------------------------------------ helpers

    private Task<int> UnitIdAsync(string unit) => app.WithDbAsync(db => db.Units.Where(u => u.Name == unit).Select(u => u.Id).FirstAsync());

    private async Task<JsonElement> DashboardAsync(int unitId, string? scope) =>
        await admin.GetFromJsonAsync<JsonElement>($"/api/units/{unitId}/dashboard{(scope is null ? "" : $"?scope={scope}")}");

    private Task<List<(int Gate, DocumentationStatus Status)>> DocsAsync(Guid asset) =>
        app.WithDbAsync(async db => (await db.GateDocuments.Where(d => d.AssetId == asset).OrderBy(d => d.Gate).Select(d => new { d.Gate, d.Status }).ToListAsync())
            .Select(d => (d.Gate, d.Status)).ToList());

    private async Task PatchAsync(Guid id, (string Field, string To)[] changes, string? from = null)
    {
        var response = await admin.PatchAsJsonAsync($"/api/assets/{id}", new { changes = changes.Select(c => new { field = c.Field, from, to = c.To }).ToArray() });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<Guid> CreateAsync(int unitId, string tag, string type, string discipline)
    {
        var disciplineId = await app.WithDbAsync(db => db.Disciplines.Where(d => d.Name == discipline).Select(d => d.Id).FirstAsync());
        var created = await admin.PostAsJsonAsync("/api/assets", new { type, unitId, disciplineId, tag, description = "Item " + tag });
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
