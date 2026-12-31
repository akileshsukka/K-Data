using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PresApp.Domain.Assets;
using PresApp.Domain.Rules;
using PresApp.Tests.Support;

namespace PresApp.Tests;

/// <summary>What the review of 31-Dec-2026 found: decimal commas, repeated tags, impossible numbers and dates, pasted control characters.</summary>
public sealed class UnexpectedUseTests : IClassFixture<TestApp>
{
    private readonly TestApp app;
    private readonly HttpClient admin;

    public UnexpectedUseTests(TestApp app)
    {
        this.app = app;
        admin = app.ClientFor(TestApp.AdminEmail);
    }

    [Theory]
    [InlineData("42.5", 42.5)] [InlineData("42,5", 42.5)] [InlineData("0,5", 0.5)] [InlineData("0,500", 0.5)] [InlineData("-3,25", -3.25)]
    [InlineData("1,250", 1250)] [InlineData("1,250.75", 1250.75)] [InlineData("1,234,567", 1234567)] [InlineData(" 7 ", 7)]
    public void Numbers_are_read_with_a_decimal_comma_or_with_thousands(string text, double expected)
    {
        Assert.True(ValueNormalizer.TryParseDecimal(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("1.234,5")] [InlineData("1,2,3")] [InlineData("12,34,567")] [InlineData(",")] [InlineData("abc")] [InlineData("")] [InlineData(null)]
    public void What_is_not_clearly_a_number_is_refused(string? text) => Assert.False(ValueNormalizer.TryParseDecimal(text, out _));

    [Fact]
    public void Pasted_control_characters_are_dropped_and_the_Word_line_break_is_a_line_break() =>
        Assert.Equal("one\ntwo three", ValueNormalizer.CleanText("one\vtwo \u0000\u0007three\uffff"));

    [Fact]
    public async Task A_tag_in_use_is_refused_when_renaming_and_when_reactivating()
    {
        var a = await CreateAsync("39-V-801");
        var b = await CreateAsync("39-V-802");
        var rename = await PatchAsync(b, "Tag", "39-V-802", "39-v-801");
        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        Assert.Contains("already the tag of", await rename.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(b, "Tag", "39-V-802", "39-V-802A")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(b, "Tag", "39-V-802A", "39-v-802a")).StatusCode);   // its own tag, written differently

        // Deactivated, its tag taken by a new asset: it cannot come back with it, alone or in a selection.
        await ActiveAsync(a, false, HttpStatusCode.OK);
        var second = await CreateAsync("39-V-801");
        await ActiveAsync(a, true, HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/assets/active", new { assetIds = new[] { a }, active = true })).StatusCode);
        await ActiveAsync(second, false, HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/assets/active", new { assetIds = new[] { a, second }, active = true })).StatusCode);
        await ActiveAsync(a, true, HttpStatusCode.OK);
        Assert.Equal(1, await app.WithDbAsync(db => db.Assets.CountAsync(x => x.Tag == "39-V-801" && x.IsActive)));
    }

    [Fact]
    public async Task An_asset_that_already_shares_its_tag_can_still_be_edited()
    {
        var a = await CreateAsync("39-V-811");
        var b = await CreateAsync("39-V-812");
        await app.WithDbAsync(db => db.Assets.Where(x => x.Id == b).ExecuteUpdateAsync(s => s.SetProperty(x => x.Tag, "39-V-811")));   // old data
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(b, "G1Status", null, "Completed")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(b, "Tag", "39-V-811", "39-V-812")).StatusCode);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task Impossible_values_are_refused_with_a_message()
    {
        var a = await CreateAsync("39-V-821");
        foreach (var date in new[] { "0001-01-01", "1999-12-31", "9999-12-31" })
            Assert.Equal(HttpStatusCode.BadRequest, (await PatchAsync(a, "LastFieldActionDate", null, date)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(a, "LastFieldActionDate", null, "2026-06-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/assets/{a}/gates/1/documentation", new { status = "99" })).StatusCode);

        var pressure = await app.WithDbAsync(db => db.MeasurementTypes.Where(t => t.Key == "PressureBarg").Select(t => t.Id).FirstAsync());
        async Task<HttpResponseMessage> Reading(double value) => await admin.PostAsJsonAsync($"/api/assets/{a}/readings",
            new { measuredAtUtc = DateTime.UtcNow.AddMinutes(-5), values = new[] { new { measurementTypeId = pressure, value } } });
        Assert.Equal(HttpStatusCode.BadRequest, (await Reading(1e15)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Reading(4.8)).StatusCode);
    }

    [Fact]
    public async Task The_length_of_a_line_takes_a_decimal_comma_and_has_a_maximum()
    {
        var unitId = await UnitAsync();
        async Task<List<(string Outcome, decimal? Length)>> Bulk(string text) => (await (await admin.PostAsJsonAsync($"/api/units/{unitId}/lines/bulk", new { text })).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("outcome").GetString()!,
                r.GetProperty("lengthM").ValueKind == JsonValueKind.Null ? (decimal?)null : r.GetProperty("lengthM").GetDecimal())).ToList();
        const string line = "39-0801-HC-4\"-77010-P";
        Assert.Equal(("New", 42.5m), Assert.Single(await Bulk($"{line},42,5")));
        Assert.Equal(("New", 42.5m), Assert.Single(await Bulk($"{line}\t42,5")));
        Assert.Equal(("New", 42.5m), Assert.Single(await Bulk($"{line},42.5")));
        Assert.Equal("Invalid", Assert.Single(await Bulk($"{line}\t999999999999")).Outcome);

        // A size that no pipe has, inside the number: refused when loading, creating and renaming.
        const string huge = "39-0801-HC-9999999\"-77010-P";
        Assert.Equal("Invalid", Assert.Single(await Bulk(huge)).Outcome);
        var disciplineId = await app.WithDbAsync(db => db.Disciplines.Where(d => d.AssetType == AssetType.Pipeline).Select(d => d.Id).FirstAsync());
        Task<HttpResponseMessage> Create(string tag) => admin.PostAsJsonAsync("/api/assets", new { type = "Pipeline", unitId, disciplineId, tag });
        Assert.Equal(HttpStatusCode.BadRequest, (await Create(huge)).StatusCode);
        var created = await Create(line);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await PatchAsync(id, "Tag", line, huge)).StatusCode);
    }

    private Task<int> UnitAsync() => app.WithDbAsync(db => db.Units.Where(u => u.Name == "Unit 39").Select(u => u.Id).FirstAsync());

    private async Task<Guid> CreateAsync(string tag)
    {
        var unitId = await UnitAsync();
        var disciplineId = await app.WithDbAsync(db => db.Disciplines.Where(d => d.Name == "Static").Select(d => d.Id).FirstAsync());
        var response = await admin.PostAsJsonAsync("/api/assets", new { type = "Equipment", unitId, disciplineId, tag });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PatchAsync(Guid id, string field, string? from, string? to) =>
        admin.PatchAsJsonAsync($"/api/assets/{id}", new { changes = new[] { new { field, from, to } } });

    private async Task ActiveAsync(Guid id, bool active, HttpStatusCode expected) =>
        Assert.Equal(expected, (await admin.PostAsync($"/api/assets/{id}/active?active={active}", null)).StatusCode);
}
