using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PresApp.Domain.Security;
using PresApp.Infrastructure.Data;
using PresApp.Tests.Support;
using Xunit.Abstractions;

namespace PresApp.Tests;

/// <summary>
/// Every endpoint of the API called with things nobody should send: broken bodies, missing properties, lists with holes,
/// very long text, extreme numbers and dates, ids that do not exist, files that are not what they say. The endpoints and the
/// type of their request are discovered, so a new endpoint is covered without writing anything. The answer may be a refusal,
/// never a 500, and nothing may be stored that SQL Server would refuse (SQLite does not enforce the column sizes).
/// </summary>
public sealed class RobustnessTests(ITestOutputHelper log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    private sealed record Target(string Method, RoutePattern Pattern, Type? Body, bool Form, IReadOnlyList<ParameterInfo> Query)
    {
        public override string ToString() => $"{Method} {Pattern.Raw}";
    }

    private sealed record RoutePattern(string Raw, IReadOnlyList<string> Parameters);

    private static List<Target> Targets(TestApp app) => app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .Where(e => e.RoutePattern.RawText is { } r && r.TrimStart('/').StartsWith("api/", StringComparison.Ordinal) && !r.Contains("**"))
        .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m =>
        {
            var pattern = new RoutePattern("/" + e.RoutePattern.RawText!.TrimStart('/'), e.RoutePattern.Parameters.Select(p => p.Name).ToList());
            var accepts = e.Metadata.GetMetadata<IAcceptsMetadata>();
            var form = accepts?.ContentTypes.Any(c => c.Contains("form")) == true;
            var query = (e.Metadata.GetMetadata<MethodInfo>()?.GetParameters() ?? [])
                .Where(p => !pattern.Parameters.Contains(p.Name!) && Simple(p.ParameterType)).ToList();
            return new Target(m, pattern, form ? null : accepts?.RequestType, form, query);
        }))
        .OrderBy(t => t.Pattern.Raw, StringComparer.Ordinal).ThenBy(t => Array.IndexOf(Methods, t.Method)).ToList();

    private static bool Simple(Type t) { t = Nullable.GetUnderlyingType(t) ?? t; return t.IsPrimitive || t == typeof(string) || t == typeof(DateOnly) || t == typeof(DateTime) || t == typeof(Guid) || t == typeof(decimal); }

    // ------------------------------------------------------------------ hostile values

    private static readonly string[] Texts = ["", "   ", new string('x', 6000), "a\u0000b", "😀 ñ Ω \u202e", "=HYPERLINK(\"http://x\")", "99", "-1", "NaN", "2026-02-31", "0001-01-01", "9999-12-31", "%_[']--", "{CODE}{UNIT}", "null"];

    private static IEnumerable<JsonNode?> Hostile(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        yield return null;
        if (type == typeof(string)) { foreach (var t in Texts) yield return t; yield break; }
        if (type == typeof(bool)) { yield return true; yield return false; yield break; }
        if (type == typeof(Guid)) { yield return Guid.Empty.ToString(); yield return Guid.NewGuid().ToString(); yield return "x"; yield break; }
        if (type == typeof(DateOnly)) { yield return "0001-01-01"; yield return "9999-12-31"; yield return "2026-02-31"; yield break; }
        if (type == typeof(DateTime)) { yield return "0001-01-01T00:00:00Z"; yield return "9999-12-31T23:59:59Z"; yield return "2026-06-01T10:00:00"; yield break; }
        if (type == typeof(decimal)) { yield return decimal.MaxValue; yield return decimal.MinValue; yield return 0.0000000001m; yield return 1e12m; yield break; }
        if (type.IsPrimitive) { yield return 0; yield return -1; yield return int.MaxValue; yield return 99999999999999L; yield return "1"; yield break; }
        if (type.IsEnum) { yield return 99; yield return "Nope"; yield return Enum.GetNames(type)[0]; yield break; }
        if (Dictionary(type) is { } d)
        {
            yield return new JsonObject();
            foreach (var v in Hostile(d).Take(5)) yield return new JsonObject { ["nope"] = v };
            yield break;
        }
        if (Element(type) is { } e)
        {
            yield return new JsonArray();
            yield return new JsonArray(null, null);
            foreach (var v in Hostile(e).Skip(1).Take(20)) yield return new JsonArray(v?.DeepClone());
            var p = Plausible(e, 0);
            yield return new JsonArray(p?.DeepClone(), p?.DeepClone());   // the same twice
            yield break;
        }
        yield return new JsonObject();
        foreach (var body in Bodies(type)) yield return body;
    }

    private static Type? Element(Type t) => t == typeof(string) ? null : t.IsArray ? t.GetElementType()
        : t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

    private static Type? Dictionary(Type t) => t.GetInterfaces().Append(t)
        .FirstOrDefault(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>) || i.GetGenericTypeDefinition() == typeof(IDictionary<,>)))?.GetGenericArguments()[1];

    private static readonly AsyncLocal<Dictionary<string, JsonNode?>> known = new();

    /// <summary>A value that could be right, with the real ids of the test data where the name says which.</summary>
    private static JsonNode? Plausible(Type type, int depth, string name = "")
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (known.Value!.TryGetValue(name.ToLowerInvariant(), out var real)) return real?.DeepClone();
        if (type == typeof(string)) return name.ToLowerInvariant() switch { "status" => "Completed", "field" => "G1Status", "text" => "Text", _ => "Text " + name };
        if (type == typeof(bool)) return true;
        if (type == typeof(Guid)) return known.Value!["assetid"]?.DeepClone();
        if (type == typeof(DateOnly)) return "2026-06-01";
        if (type == typeof(DateTime)) return "2026-06-01T08:00:00Z";
        if (type.IsPrimitive || type == typeof(decimal)) return 1;
        if (type.IsEnum) return Enum.GetNames(type)[0];
        if (Dictionary(type) is not null) return new JsonObject();
        if (Element(type) is { } e) return depth > 3 ? new JsonArray() : new JsonArray(Plausible(e, depth + 1, name.TrimEnd('s')));
        var o = new JsonObject();
        if (depth <= 3) foreach (var p in Properties(type)) o[JsonNamingPolicy.CamelCase.ConvertName(p.Name)] = Plausible(p.PropertyType, depth + 1, p.Name);
        return o;
    }

    private static IEnumerable<PropertyInfo> Properties(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0);

    /// <summary>A plausible body, and the same with one property at a time wrong or missing.</summary>
    private static IEnumerable<JsonNode?> Bodies(Type type)
    {
        if (Element(type) is not null || Simple(type)) { foreach (var v in Hostile(type)) yield return v; yield break; }
        yield return Plausible(type, 0);
        foreach (var p in Properties(type))
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(p.Name);
            var without = Plausible(type, 0)!.AsObject(); without.Remove(name); yield return without;
            foreach (var v in Hostile(p.PropertyType)) { var o = Plausible(type, 0)!.AsObject(); o[name] = v?.DeepClone(); yield return o; }
        }
    }

    // ------------------------------------------------------------------ the sweep

    private static async Task<Guid> SeedAsync(TestApp app, HttpClient admin)
    {
        await app.WithDbAsync(async db =>
        {
            foreach (var d in await db.Disciplines.Where(d => d.Prefix == null).ToListAsync()) d.Prefix = "T" + d.Id;
            return await db.SaveChangesAsync();
        });
        var ids = new List<Guid>();
        foreach (var (type, discipline, tag) in new[] { ("Equipment", "Static", "39-V-001"), ("Equipment", "Rotating", "39-P-001A/B"), ("ElectricalInstrument", "Electrical", "39-EM-001"),
                     ("ElectricalInstrument", "Instrumentation", "39-PT-001"), ("Pipeline", "", "39-0061-HC-16\"-13030-H") })
        {
            var (unitId, disciplineId) = await app.WithDbAsync(async db => (await db.Units.Where(u => u.Name == "Unit 39").Select(u => u.Id).FirstAsync(),
                await db.Disciplines.Where(d => discipline == "" ? d.AssetType == Domain.Assets.AssetType.Pipeline : d.Name == discipline).Select(d => d.Id).FirstAsync()));
            var r = await admin.PostAsJsonAsync("/api/assets", new { type, unitId, disciplineId, tag });
            Assert.True(r.IsSuccessStatusCode, $"{tag}: {await r.Content.ReadAsStringAsync()}");
            ids.Add((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }
        return ids[0];
    }

    private static string Url(Target t, Func<string, string> value, string query = "")
    {
        var url = System.Text.RegularExpressions.Regex.Replace(t.Pattern.Raw, @"\{(\w+)[^}]*\}", m => Uri.EscapeDataString(value(m.Groups[1].Value)));
        return query.Length > 0 ? $"{url}?{query}" : url;
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task No_endpoint_fails_with_input_nobody_should_send(int part)
    {
        using var app = new TestApp();
        var admin = app.ClientFor(TestApp.AdminEmail);
        var assetId = await SeedAsync(app, admin);
        var unitId = await app.WithDbAsync(db => db.Units.Where(u => u.Name == "Unit 39").Select(u => u.Id).FirstAsync());
        var stamp = (await admin.GetFromJsonAsync<JsonElement>($"/api/assets/{assetId}/split")).GetProperty("stamp").GetString();
        known.Value = new() { ["assetid"] = assetId.ToString(), ["assetids"] = new JsonArray(assetId.ToString()), ["unitid"] = unitId, ["disciplineid"] = 1, ["stamp"] = stamp, ["type"] = "Equipment", ["from"] = null, ["expected"] = null };
        var failures = new List<string>();
        var calls = 0;

        async Task SendAsync(Target t, string url, HttpContent? content, string what)
        {
            calls++;
            using var request = new HttpRequestMessage(new HttpMethod(t.Method), url) { Content = content };
            string? problem = null;
            try
            {
                using var response = await admin.SendAsync(request);
                if ((int)response.StatusCode >= 500) problem = $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
            }
            catch (Exception ex) { problem = ex.GetType().Name + ": " + ex.Message; }
            if (problem is not null) failures.Add($"{t} | {what} | {problem}");
        }

        // Left out: signing in, the calls to other systems (Cloudflare, EPCS) and switching the test's own user off.
        var targets = Targets(app).Where(t => !t.Pattern.Raw.Contains("/emergency/") && !t.Pattern.Raw.Contains("cloudflare") && !t.Pattern.Raw.Contains("daily-card")
            && !t.Pattern.Raw.Contains("/admin/roles")).ToList();
        Assert.True(targets.Count > 100, $"only {targets.Count} endpoints found");
        foreach (var t in targets.Where((_, i) => i % 4 == part))
        {
            string Real(string name) => name switch
            {
                "unitId" => unitId.ToString(),
                "id" => t.Pattern.Raw.Contains("{id:guid}") ? assetId.ToString() : t.Pattern.Raw.StartsWith("/api/units/") ? unitId.ToString() : "1",
                "assetId" => assetId.ToString(), "kind" => "Mechanical", "card" => "total", "key" => "Priority", "gate" => "1", _ => "1",
            };
            string Extreme(string name) => t.Pattern.Raw.Contains($"{{{name}:guid}}") ? Guid.Empty.ToString() : t.Pattern.Raw.Contains($"{{{name}:") ? int.MaxValue.ToString() : "no such ' \u00f1 %";
            string Negative(string name) => t.Pattern.Raw.Contains($"{{{name}:guid}}") ? Guid.NewGuid().ToString() : t.Pattern.Raw.Contains($"{{{name}:") ? "-1" : "0";

            // Query values, one at a time.
            foreach (var q in t.Query)
                foreach (var v in Hostile(q.ParameterType).Where(v => v is not null).Append("zzz"))
                    await SendAsync(t, Url(t, Real, $"{q.Name}={Uri.EscapeDataString(v!.ToString())}"), Empty(t), $"?{q.Name}={Short(v)}");

            if (t.Form)
            {
                foreach (var (what, bytes) in Files.Value)
                {
                    await SendAsync(t, Url(t, Real), Upload(bytes), what);
                    await SendAsync(t, Url(t, Extreme), Upload(bytes), what + " (ids that do not exist)");
                }
                continue;
            }
            foreach (var values in new[] { (Func<string, string>)Real, Extreme, Negative })
            {
                await SendAsync(t, Url(t, values), Empty(t), "no body");
                if (t.Body is not null) await SendAsync(t, Url(t, values), Content(Plausible(t.Body, 0)?.ToJsonString() ?? "null"), "plausible");
            }
            if (t.Body is null) continue;
            foreach (var raw in new[] { "", "null", "[]", "{}", "\"x\"", "5", "{", "[null]", "{\"a\":", new string('[', 200) })
                await SendAsync(t, Url(t, Real), Content(raw), Short(raw));
            foreach (var body in Bodies(t.Body))
                await SendAsync(t, Url(t, Real), Content(body?.ToJsonString() ?? "null"), Short(body));
            failures.AddRange((await TooLongAsync(app)).Select(x => $"{t} | stored | {x}"));
        }
        log.WriteLine($"{calls} calls, {failures.Count} failures");
        foreach (var g in failures.GroupBy(f => f[..f.IndexOf('|')])) log.WriteLine($"### {g.Key} x{g.Count()}\n   " + string.Join("\n   ", g.Take(6).Select(f => f.Length > 420 ? f[..420] : f)));
        Assert.True(failures.Count == 0, $"{failures.Count} failures:\n" + string.Join("\n", failures.GroupBy(f => f[..f.IndexOf('|')]).Select(g => g.First()).Take(40)));
    }

    private static HttpContent? Empty(Target t) => t.Body is null ? null : Content("{}");
    private static StringContent Content(string json) => new(json, Encoding.UTF8, "application/json");
    private static string Short(object? v) { var s = v is JsonNode n ? n.ToJsonString() : v?.ToString() ?? "null"; return s.Length > 230 ? s[..230] + "…" : s; }

    private static MultipartFormDataContent Upload(byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new MultipartFormDataContent { { file, "file", "file.xlsx" }, { new StringContent("[]"), "links" } };
    }

    private static readonly Lazy<List<(string, byte[])>> Files = new(() =>
    {
        static byte[] Book(Action<XLWorkbook> fill) { using var wb = new XLWorkbook(); fill(wb); using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray(); }
        using var zip = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true)) z.CreateEntry("hello.txt");
        var good = Book(wb => wb.AddWorksheet("Sheet1"));
        return
        [
            ("empty file", []), ("text file", "hello"u8.ToArray()), ("old xls", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]), ("zip that is not Excel", zip.ToArray()),
            ("cut in half", good[..(good.Length / 2)]), ("blank workbook", good),
            ("only a header", Book(wb => { var w = wb.AddWorksheet("Line List"); w.Cell("B2").SetValue("Tag No"); w.Range("B2:C3").CreateTable("Table1"); })),
            ("errors and dates", Book(wb => { var w = wb.AddWorksheet("Line List"); w.Cell("B2").SetValue("Tag No"); w.Cell("C2").SetValue("Current Activity"); w.Cell("B3").Value = XLError.DivisionByZero; w.Cell("C3").Value = new DateTime(2026, 1, 1); w.Range("B2:C3").CreateTable("Table1"); })),
            ("_meta that is not ours", Book(wb => { var w = wb.AddWorksheet("_meta"); w.Cell("A1").SetValue("SessionId"); w.Cell("B1").SetValue("not a guid"); wb.AddWorksheet("MasterList"); })),
        ];
    });

    /// <summary>Stored text longer than its column, or a number that does not fit its precision: SQL Server would have refused the save (500).</summary>
    private static Task<List<string>> TooLongAsync(TestApp app) => app.WithDbAsync(async db =>
    {
        var found = new List<string>();
        var c = db.Database.GetDbConnection();
        foreach (var e in db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null))
            foreach (var p in e.GetProperties())
            {
                var clr = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
                string? where = clr == typeof(string) && p.GetMaxLength() is { } max ? $"length(\"{p.GetColumnName()}\") > {max}"
                    : clr == typeof(decimal) && p.GetPrecision() is { } pr ? $"abs(cast(\"{p.GetColumnName()}\" as real)) >= 1e{pr - (p.GetScale() ?? 0)}" : null;
                if (where is null) continue;
                await using var cmd = c.CreateCommand();
                cmd.CommandText = $"select count(*) from \"{e.GetTableName()}\" where {where}";
                if (Convert.ToInt64(await cmd.ExecuteScalarAsync()) is > 0 and var n) found.Add($"{e.GetTableName()}.{p.GetColumnName()} ({n} rows over the size of the column)");
            }
        return found;
    });

    // ------------------------------------------------------------------ who may call what

    [Fact]
    public async Task Without_a_user_nothing_answers_and_a_viewer_changes_nothing()
    {
        using var app = new TestApp();
        var admin = app.ClientFor(TestApp.AdminEmail);
        var assetId = await SeedAsync(app, admin);
        await app.AddUserAsync("viewer@enermech.com", RoleNames.Viewer);
        var viewer = app.ClientFor("viewer@enermech.com");
        var nobody = app.CreateClient();
        var open = new List<string>(); var allowed = new List<string>();
        foreach (var t in Targets(app))
        {
            HttpRequestMessage Request() => new(new HttpMethod(t.Method), Url(t, n => t.Pattern.Raw.Contains($"{{{n}:guid}}") ? assetId.ToString() : "1")) { Content = t.Form ? Upload([1]) : t.Body is null ? null : Content("{}") };
            using var anonymous = await nobody.SendAsync(Request());
            if ((int)anonymous.StatusCode is not (401 or 403)) open.Add($"{t} -> {(int)anonymous.StatusCode}");
            if (t.Method == "GET") continue;
            using var asViewer = await viewer.SendAsync(Request());
            if ((int)asViewer.StatusCode is not (401 or 403)) allowed.Add($"{t} -> {(int)asViewer.StatusCode}");
        }
        // Open on purpose: health, and the emergency login (404 outside its local port).
        Assert.Equal(["GET /api/health -> 200", "POST /api/emergency/login -> 404", "POST /api/emergency/logout -> 204"], open.Where(o => !o.Contains("/integration/")).Order());
        // A viewer reaches only reports and files that change nothing, and the edit of an asset, which checks each field.
        var harmless = new[] { "PATCH /api/assets/{id:guid}", "/emergency/", "/electrical-tests/export", "/excel/inactive/export", "/gate-forms/documentation", "/gate-forms/generate", "/gate-forms/prepare" };
        Assert.DoesNotContain(allowed, x => !harmless.Any(x.Contains));
    }
}
