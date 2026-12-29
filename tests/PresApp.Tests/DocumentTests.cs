using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PresApp.Domain.Assets;
using PresApp.Domain.Security;
using PresApp.Tests.Support;

namespace PresApp.Tests;

/// <summary>Signed documents: stored on disk, linked to gates and assets, visible to every role that reads the registers.</summary>
public sealed class DocumentTests : IClassFixture<TestApp>
{
    private readonly TestApp app;
    public DocumentTests(TestApp app) => this.app = app;

    private static byte[] Pdf(string text) => Encoding.ASCII.GetBytes($"%PDF-1.7\n% {text}\n%%EOF\n");

    private async Task<string> CreateAssetAsync(string tag, string type = "Equipment", string discipline = "Static")
    {
        var unitId = await app.WithDbAsync(db => db.Units.Where(u => u.Name == "Unit 39").Select(u => u.Id).FirstAsync());
        var disciplineId = await app.WithDbAsync(async db =>
        {
            var d = await db.Disciplines.FirstAsync(x => x.Name == discipline);
            d.Prefix ??= "IN";
            await db.SaveChangesAsync();
            return d.Id;
        });
        var response = await app.ClientFor(TestApp.AdminEmail).PostAsJsonAsync("/api/assets", new { type, unitId, disciplineId, tag });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static MultipartFormDataContent Upload(byte[] content, string fileName, object links, string? note = null)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var form = new MultipartFormDataContent { { file, "file", fileName }, { new StringContent(JsonSerializer.Serialize(links)), "links" } };
        if (note is not null) form.Add(new StringContent(note), "note");
        return form;
    }

    private async Task<HttpClient> ClientWithRoleAsync(string email, string role)
    {
        if (!await app.WithDbAsync(db => db.Users.AnyAsync(u => u.Email == email))) await app.AddUserAsync(email, role);
        return app.ClientFor(email);
    }

    [Fact]
    public async Task Uploading_to_a_gate_marks_it_received_and_a_viewer_can_open_it()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer@enermech.com", RoleNames.Engineer);
        var viewer = await ClientWithRoleAsync("doc.viewer@enermech.com", RoleNames.Viewer);
        var id = await CreateAssetAsync("39-DOC-1");
        var content = Pdf("G1 signed");

        var response = await engineer.PostAsync("/api/documents", Upload(content, "G1 certificate.pdf", new[] { new { assetId = id, gate = 1 } }, "Signed by PF"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        var docId = doc.GetProperty("id").GetString();
        Assert.Equal("G1 certificate.pdf", doc.GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", doc.GetProperty("contentType").GetString());

        // The file is on disk under the documents folder, not in the database.
        var stored = await app.WithDbAsync(db => db.Documents.FirstAsync(d => d.Id == Guid.Parse(docId!)));
        Assert.True(File.Exists(Path.Combine(app.DocumentsRoot, stored.StoragePath)));

        var profile = await viewer.GetFromJsonAsync<JsonElement>($"/api/assets/{id}");
        var g1 = profile.GetProperty("gateDocuments").EnumerateArray().Single(d => d.GetProperty("gate").GetInt32() == 1);
        Assert.Equal("Received", g1.GetProperty("status").GetString());
        Assert.Equal("G1 certificate.pdf", g1.GetProperty("reference").GetString());

        var list = await viewer.GetFromJsonAsync<JsonElement>($"/api/assets/{id}/documents");
        Assert.Equal(docId, list.EnumerateArray().Single().GetProperty("id").GetString());

        var file = await viewer.GetAsync($"/api/documents/{docId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("inline", file.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(content, await file.Content.ReadAsByteArrayAsync());
        var download = await viewer.GetAsync($"/api/documents/{docId}/file?download=1");
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);

        // The viewer reads but cannot upload; the status can still be changed by hand.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/documents", Upload(Pdf("x"), "x.pdf", new[] { new { assetId = id, gate = 2 } }))).StatusCode);
        var manual = await engineer.PutAsJsonAsync($"/api/assets/{id}/gates/1/documentation", new { status = "Pending", receivedOn = (string?)null, reference = "G1 certificate.pdf", note = (string?)null });
        manual.EnsureSuccessStatusCode();
        Assert.Equal("Pending", (await manual.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("gateDocuments").EnumerateArray()
            .Single(d => d.GetProperty("gate").GetInt32() == 1).GetProperty("status").GetString());

        var history = await app.ClientFor(TestApp.AdminEmail).GetFromJsonAsync<JsonElement>($"/api/assets/{id}/history");
        Assert.Contains(history.EnumerateArray(), h => h.GetProperty("label").GetString() == "G1 signed document" && h.GetProperty("newValue").GetString() == "G1 certificate.pdf");
    }

    [Fact]
    public async Task One_document_covers_several_gates_and_assets_and_the_same_file_is_stored_once()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer2@enermech.com", RoleNames.Engineer);
        var a = await CreateAssetAsync("39-DOC-2A");
        var b = await CreateAssetAsync("39-DOC-2B");
        var content = Pdf("G2 and G3 for two pumps");

        var first = await (await engineer.PostAsync("/api/documents", Upload(content, "pumps.pdf",
            new object[] { new { assetId = a, gate = 2 }, new { assetId = a, gate = 3 }, new { assetId = b, gate = (int?)null } }))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, first.GetProperty("links").GetArrayLength());

        // Same bytes again for asset B gate 2: no second copy. It was a general document of B and now it is its signed ITR.
        var again = await (await engineer.PostAsync("/api/documents", Upload(content, "copy.pdf", new[] { new { assetId = b, gate = 2 } })))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.GetProperty("id").GetString(), again.GetProperty("id").GetString());
        Assert.Equal(3, again.GetProperty("links").GetArrayLength());
        Assert.Equal(1, await app.WithDbAsync(db => db.Documents.CountAsync(d => d.Sha256 == db.Documents.First(x => x.Id == Guid.Parse(first.GetProperty("id").GetString()!)).Sha256)));

        var gatesOfB = await app.WithDbAsync(db => db.GateDocuments.Where(d => d.AssetId == Guid.Parse(b)).ToListAsync());
        Assert.Equal(DocumentationStatus.Received, Assert.Single(gatesOfB).Status);
        Assert.Single((await engineer.GetFromJsonAsync<JsonElement>($"/api/assets/{b}/documents")).EnumerateArray());
    }

    [Fact]
    public async Task An_additional_document_never_changes_the_documentation_and_its_type_can_be_corrected()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer5@enermech.com", RoleNames.Engineer);
        var id = await CreateAssetAsync("39-DOC-5");
        await CompleteAsync(engineer, id, 2, 3);
        Assert.Equal("2:Pending 3:Pending", await DocumentationAsync(id));

        // A photo of gate 2: shown there, and the documentation is still pending.
        var photo = await UploadAsync(engineer, Pdf("photo"), "photo.pdf", new { assetId = id, gate = (int?)2, signedItr = false });
        Assert.False(photo.GetProperty("links")[0].GetProperty("signedItr").GetBoolean());
        Assert.Equal("2:Pending 3:Pending", await DocumentationAsync(id));

        // It was the signed ITR of gates 2 and 3 after all, and then it was not.
        var docId = photo.GetProperty("id").GetString()!;
        var asItr = await SetTypeAsync(engineer, docId, id, new { signedItr = true, gates = new[] { 2, 3 } });
        Assert.Equal(["2 True", "3 True"], Links(asItr));
        Assert.Equal("2:Received 3:Received", await DocumentationAsync(id));
        var back = await SetTypeAsync(engineer, docId, id, new { signedItr = false });
        Assert.Equal(["2 False", "3 False"], Links(back));
        Assert.Equal("2:Pending 3:Pending", await DocumentationAsync(id));

        // A general document needs gates to become the signed ITR; the same file cannot be both.
        var general = await UploadAsync(engineer, Pdf("general"), "general.pdf", new { assetId = id, gate = (int?)null, signedItr = false });
        var noGates = await engineer.PutAsJsonAsync($"/api/documents/{general.GetProperty("id").GetString()}/assets/{id}/type", new { signedItr = true });
        Assert.Equal(HttpStatusCode.BadRequest, noGates.StatusCode);
        var both = await engineer.PostAsync("/api/documents", Upload(Pdf("both"), "both.pdf", new object[] { new { assetId = id, gate = 2, signedItr = true }, new { assetId = id, gate = 3, signedItr = false } }));
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        var itrWithoutGate = await engineer.PostAsync("/api/documents", Upload(Pdf("no gate"), "nogate.pdf", new[] { new { assetId = id, gate = (int?)null, signedItr = true } }));
        Assert.Equal(HttpStatusCode.BadRequest, itrWithoutGate.StatusCode);
    }

    [Fact]
    public async Task Removing_the_only_signed_itr_returns_the_gate_to_pending_but_not_while_another_one_covers_it()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer6@enermech.com", RoleNames.Engineer);
        var id = await CreateAssetAsync("39-DOC-6");
        await CompleteAsync(engineer, id, 1);
        var first = await UploadAsync(engineer, Pdf("first"), "first.pdf", new { assetId = id, gate = (int?)1, signedItr = true });
        var second = await UploadAsync(engineer, Pdf("second"), "second.pdf", new { assetId = id, gate = (int?)1, signedItr = true });
        // Gate 4 is not completed: without its ITR it does not ask for one.
        var early = await UploadAsync(engineer, Pdf("early"), "early.pdf", new { assetId = id, gate = (int?)4, signedItr = true });
        Assert.Equal("1:Received 4:Received", await DocumentationAsync(id));

        await UnlinkAsync(engineer, first);
        Assert.Equal("1:Received 4:Received", await DocumentationAsync(id));
        await UnlinkAsync(engineer, second);
        await UnlinkAsync(engineer, early);
        Assert.Equal("1:Pending", await DocumentationAsync(id));
        Assert.Null(await app.WithDbAsync(db => db.GateDocuments.Where(d => d.AssetId == Guid.Parse(id)).Select(d => d.Reference).SingleAsync()));

        // Deleting it everywhere is the same; Not Applicable by hand stays.
        var third = await UploadAsync(engineer, Pdf("third"), "third.pdf", new { assetId = id, gate = (int?)1, signedItr = true });
        (await engineer.PutAsJsonAsync($"/api/assets/{id}/gates/1/documentation", new { status = "NotApplicable", receivedOn = (string?)null, reference = (string?)null, note = (string?)null })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await app.ClientFor(TestApp.AdminEmail).DeleteAsync($"/api/documents/{third.GetProperty("id").GetString()}")).StatusCode);
        Assert.Equal("1:NotApplicable", await DocumentationAsync(id));
    }

    [Fact]
    public async Task The_signed_itr_of_an_instrument_covers_its_eight_steps_and_comes_off_all_of_them()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer7@enermech.com", RoleNames.Engineer);
        var id = await CreateAssetAsync("39-DOC-PT-7", "ElectricalInstrument", "Instrumentation");
        await CompleteAsync(engineer, id, 1, 2, 3, 4, 5, 6, 7, 8);
        const string Received = "1:Received 2:Received 3:Received 4:Received 5:Received 6:Received 7:Received 8:Received";
        var pending = Received.Replace("Received", "Pending");
        Assert.Equal(pending, await DocumentationAsync(id));

        // Whatever step it is uploaded from.
        var itr = await UploadAsync(engineer, Pdf("Y3"), "Y3.pdf", new { assetId = id, gate = (int?)5, signedItr = true });
        Assert.Equal(8, itr.GetProperty("links").GetArrayLength());
        Assert.Equal(Received, await DocumentationAsync(id));
        var history = await app.ClientFor(TestApp.AdminEmail).GetFromJsonAsync<JsonElement>($"/api/assets/{id}/history");
        Assert.Single(history.EnumerateArray(), h => h.GetProperty("label").GetString() == "Signed ITR");

        // Changed to additional: one general document. And back.
        var docId = itr.GetProperty("id").GetString()!;
        Assert.Equal([" False"], Links(await SetTypeAsync(engineer, docId, id, new { signedItr = false })));
        Assert.Equal(pending, await DocumentationAsync(id));
        var again = await SetTypeAsync(engineer, docId, id, new { signedItr = true });
        Assert.Equal(8, again.GetProperty("links").GetArrayLength());
        Assert.Equal(Received, await DocumentationAsync(id));

        await UnlinkAsync(engineer, again);
        Assert.Equal(pending, await DocumentationAsync(id));
        Assert.Empty((await engineer.GetFromJsonAsync<JsonElement>($"/api/assets/{id}/documents")).EnumerateArray());
    }

    private static List<string> Links(JsonElement doc) => doc.GetProperty("links").EnumerateArray()
        .Select(l => $"{(l.GetProperty("gate").ValueKind == JsonValueKind.Null ? "" : l.GetProperty("gate").GetInt32())} {l.GetProperty("signedItr").GetBoolean()}").Order().ToList();

    private static async Task<JsonElement> UploadAsync(HttpClient client, byte[] content, string name, object link)
    {
        var response = await client.PostAsync("/api/documents", Upload(content, name, new[] { link }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> SetTypeAsync(HttpClient client, string docId, string assetId, object body)
    {
        var response = await client.PutAsJsonAsync($"/api/documents/{docId}/assets/{assetId}/type", body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task UnlinkAsync(HttpClient client, JsonElement doc) =>
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/documents/{doc.GetProperty("id").GetString()}/links/{doc.GetProperty("links")[0].GetProperty("linkId").GetInt64()}")).StatusCode);

    private static async Task CompleteAsync(HttpClient client, string id, params int[] gates)
    {
        var response = await client.PatchAsJsonAsync($"/api/assets/{id}", new { changes = gates.Select(g => new { field = $"G{g}Status", from = (string?)null, to = "Completed" }) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<string> DocumentationAsync(string id) => app.WithDbAsync(async db =>
        string.Join(" ", (await db.GateDocuments.AsNoTracking().Where(d => d.AssetId == Guid.Parse(id)).OrderBy(d => d.Gate).ToListAsync()).Select(d => $"{d.Gate}:{d.Status}")));

    [Fact]
    public async Task Only_pdf_and_photos_are_accepted()
    {
        var engineer = await ClientWithRoleAsync("doc.engineer3@enermech.com", RoleNames.Engineer);
        var id = await CreateAssetAsync("39-DOC-3");
        var links = new[] { new { assetId = id, gate = 1 } };

        var text = await engineer.PostAsync("/api/documents", Upload(Encoding.UTF8.GetBytes("not a pdf"), "fake.pdf", links));
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
        var photo = await engineer.PostAsync("/api/documents", Upload(png, "IMG_0042.PNG", links));
        Assert.Equal(HttpStatusCode.Created, photo.StatusCode);
        Assert.Equal("image/png", (await photo.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("contentType").GetString());
        byte[] heic = [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0];
        Assert.Equal(HttpStatusCode.Created, (await engineer.PostAsync("/api/documents", Upload(heic, "IMG_0043.HEIC", links))).StatusCode);

        // Nothing is left behind for the rejected file.
        var incoming = Path.Combine(app.DocumentsRoot, "_incoming");
        Assert.True(!Directory.Exists(incoming) || Directory.GetFiles(incoming).Length == 0);
    }

    [Fact]
    public async Task Removing_the_last_link_moves_the_file_to_deleted_and_only_admin_deletes_outright()
    {
        var technician = await ClientWithRoleAsync("doc.tech@enermech.com", RoleNames.FieldTechnician);
        var admin = app.ClientFor(TestApp.AdminEmail);
        var id = await CreateAssetAsync("39-DOC-4");

        var doc = await (await technician.PostAsync("/api/documents", Upload(Pdf("to unlink"), "g4.pdf", new[] { new { assetId = id, gate = 4 } })))
            .Content.ReadFromJsonAsync<JsonElement>();
        var docId = doc.GetProperty("id").GetString()!;
        var linkId = doc.GetProperty("links")[0].GetProperty("linkId").GetInt64();

        Assert.Equal(HttpStatusCode.Forbidden, (await technician.DeleteAsync($"/api/documents/{docId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await technician.DeleteAsync($"/api/documents/{docId}/links/{linkId}")).StatusCode);

        var stored = await app.WithDbAsync(db => db.Documents.FirstAsync(d => d.Id == Guid.Parse(docId)));
        Assert.True(stored.IsDeleted);
        Assert.StartsWith("_deleted/", stored.StoragePath);
        Assert.True(File.Exists(Path.Combine(app.DocumentsRoot, stored.StoragePath)));
        Assert.Equal(HttpStatusCode.NotFound, (await technician.GetAsync($"/api/documents/{docId}/file")).StatusCode);
        Assert.Empty((await technician.GetFromJsonAsync<JsonElement>($"/api/assets/{id}/documents")).EnumerateArray());

        var other = await (await technician.PostAsync("/api/documents", Upload(Pdf("to delete"), "g5.pdf", new[] { new { assetId = id, gate = 5 } })))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/documents/{other.GetProperty("id").GetString()}")).StatusCode);
    }

    [Fact]
    public async Task Viewer_role_gets_document_view_but_not_upload()
    {
        var me = await (await ClientWithRoleAsync("doc.viewer2@enermech.com", RoleNames.Viewer)).GetFromJsonAsync<JsonElement>("/api/me");
        var permissions = me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.DocumentsView, permissions);
        Assert.DoesNotContain(Permissions.DocumentsUpload, permissions);
        Assert.DoesNotContain(Permissions.DocumentsDelete, permissions);
    }
}
