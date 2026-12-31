using PresApp.Domain.Rules;
using System.Security.Claims;
using PresApp.Api.Assets;
using PresApp.Api.Auth;
using PresApp.Api.Hosting;
using PresApp.Api.Reporting;
using PresApp.Domain.Assets;
using PresApp.Domain.Security;

namespace PresApp.Api.Endpoints;

public static class AssetEndpoints
{
    public static void MapAssetEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api").RequirePermission(Permissions.AssetsView);

        // inactiveOnly=true: only the deactivated assets (the register's "Inactive only"); otherwise only the active ones.
        view.MapGet("/units/{unitId:int}/assets", (int unitId, string? type, bool? inactiveOnly, AssetQueries q, CancellationToken ct) =>
            q.RegisterAsync(unitId, ParseType(type) ?? AssetType.Equipment, inactiveOnly ?? false, ct));

        view.MapGet("/units/{unitId:int}/summary", (int unitId, AssetQueries q, CancellationToken ct) => q.SummaryAsync(unitId, ct));

        view.MapGet("/units/{unitId:int}/history", async (int unitId, DateTime? before, int? take, ClaimsPrincipal user, AssetQueries q, CancellationToken ct) =>
            WithSource(await q.HistoryAsync(null, unitId, before, take ?? 200, ct, ReadingCorrections(user)), user)).RequirePermission(Permissions.HistoryView);

        view.MapGet("/assets/search", (string q, int? unitId, string? type, int? take, AssetQueries queries, CancellationToken ct) =>
            queries.SearchAsync(q, unitId, ParseType(type), take ?? 20, ct));

        view.MapGet("/assets/{id:guid}", (Guid id, AssetQueries q, CancellationToken ct) => q.ProfileAsync(id, ct));

        view.MapGet("/assets/{id:guid}/history", async (Guid id, DateTime? before, int? take, ClaimsPrincipal user, AssetQueries q, CancellationToken ct) =>
            WithSource(await q.HistoryAsync(id, null, before, take ?? 300, ct, ReadingCorrections(user)), user)).RequirePermission(Permissions.HistoryView);

        view.MapGet("/assets/{id:guid}/readings", (Guid id, AssetEditor e, CancellationToken ct) => e.ReadingsAsync(id, ct));

        // Field-level permissions are checked inside (gate fields vs other fields).
        view.MapPatch("/assets/{id:guid}", (Guid id, PatchRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
            e.PatchAsync(id, request, user, ct));

        app.MapPut("/api/assets/{id:guid}/dashboard-category", (Guid id, SetCategoryRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
            e.SetCategoryAsync(id, request, user, ct)).RequirePermission(Permissions.AssetsEdit);

        app.MapPut("/api/assets/{id:guid}/electrical-test", (Guid id, SaveElectricalTestRequest request, ClaimsPrincipal user, ElectricalTestService s, CancellationToken ct) =>
            s.SaveAsync(id, request, user, ct)).RequirePermission(Permissions.GatesEdit);

        app.MapPost("/api/assets/{id:guid}/current-gate", (Guid id, SetCurrentGateRequest request, AssetEditor e, CancellationToken ct) =>
            e.SetCurrentGateAsync(id, request, ct)).RequirePermission(Permissions.GatesEdit);

        app.MapPost("/api/assets/{id:guid}/preserved", (Guid id, MarkPreservedRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
            e.MarkPreservedAsync(id, request.PreservedOn, user, ct)).RequirePermission(Permissions.AssetsMarkPreserved);

        app.MapPut("/api/assets/{id:guid}/gates/{gate:int}/documentation", (Guid id, int gate, GateDocRequest request, AssetEditor e, CancellationToken ct) =>
            e.SetGateDocumentAsync(id, gate, request, ct)).RequirePermission(Permissions.AssetsEdit);

        app.MapPost("/api/assets/{id:guid}/readings", (Guid id, AddReadingsRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
            e.AddReadingsAsync(id, request, user, ct)).RequirePermission(Permissions.ReadingsWrite);

        // Correction of a reading entered with a wrong date or value, or removal of one entered by mistake (Admin only by default).
        app.MapPut("/api/assets/{id:guid}/readings/{readingId:long}", (Guid id, long readingId, CorrectReadingRequest request, ReadingCorrection c, CancellationToken ct) =>
            c.CorrectAsync(id, readingId, request, ct)).RequirePermission(Permissions.ReadingsCorrect);
        app.MapPost("/api/assets/{id:guid}/readings/{readingId:long}/remove", (Guid id, long readingId, RemoveReadingRequest request, ReadingCorrection c, CancellationToken ct) =>
            c.RemoveAsync(id, readingId, request, ct)).RequirePermission(Permissions.ReadingsCorrect);

        app.MapPost("/api/assets", async (CreateAssetRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
        {
            var created = await OneAtATime.EquipmentIdsAsync(() => e.CreateAsync(request, user, ct), ct);
            return Results.Created($"/api/assets/{created.Id}", created);
        }).RequirePermission(Permissions.AssetsManage);

        app.MapPost("/api/assets/{id:guid}/active", (Guid id, bool active, AssetEditor e, CancellationToken ct) =>
            e.SetActiveAsync(id, active, ct)).RequirePermission(Permissions.AssetsManage);

        // Deactivate or reactivate several assets at once (register selection). Nothing is deleted.
        app.MapPost("/api/assets/active", (SetActiveRequest request, AssetEditor e, CancellationToken ct) =>
            e.SetActiveManyAsync(request, ct)).RequirePermission(Permissions.AssetsManage);

        // Permanent deletion of assets created by mistake: preview (what can go and why not), then delete with the typed word.
        app.MapPost("/api/assets/delete/preview", (DeleteAssetsRequest request, AssetDeletion d, CancellationToken ct) =>
            d.PreviewAsync(request.AssetIds, ct)).RequirePermission(Permissions.AssetsDelete);
        app.MapPost("/api/assets/delete", (DeleteAssetsRequest request, AssetDeletion d, CancellationToken ct) =>
            d.DeleteAsync(request, ct)).RequirePermission(Permissions.AssetsDelete);

        // Split an asset the client lists under one grouped tag (P-101A/B) into separate assets: preview, then split.
        app.MapGet("/api/assets/{id:guid}/split", (Guid id, AssetSplit s, CancellationToken ct) =>
            s.PreviewAsync(id, ct)).RequirePermission(Permissions.AssetsManage);
        app.MapPost("/api/assets/{id:guid}/split", (Guid id, SplitAssetRequest request, ClaimsPrincipal user, AssetSplit s, CancellationToken ct) =>
            OneAtATime.EquipmentIdsAsync(() => s.SplitAsync(id, request, user.Identity?.Name ?? "", ct), ct)).RequirePermission(Permissions.AssetsManage);

        // Effective on: today's gate changes of the asset count in yesterday's daily report (or back to today).
        app.MapGet("/api/assets/{id:guid}/effective-on", (Guid id, EffectiveOnService s, CancellationToken ct) =>
            s.GetAsync(id, ct)).RequirePermission(Permissions.AssetsEffectiveOn);
        app.MapPut("/api/assets/{id:guid}/effective-on", (Guid id, SetEffectiveOnRequest request, EffectiveOnService s, CancellationToken ct) =>
            s.SetAsync(id, request, ct)).RequirePermission(Permissions.AssetsEffectiveOn);

        app.MapPost("/api/bulk/preview", (BulkRequest request, ClaimsPrincipal user, AssetEditor e, EffectiveOnService s, CancellationToken ct) =>
            Bulk(request, apply: false, user, e, s, ct)).RequirePermission(Permissions.BulkEdit);

        app.MapPost("/api/bulk/apply", (BulkRequest request, ClaimsPrincipal user, AssetEditor e, EffectiveOnService s, CancellationToken ct) =>
            Bulk(request, apply: true, user, e, s, ct)).RequirePermission(Permissions.BulkEdit);

        app.MapPost("/api/units/{id:int}/lines/bulk", (int id, bool? apply, BulkLinesRequest request, ClaimsPrincipal user, AssetEditor e, CancellationToken ct) =>
            apply == true ? OneAtATime.EquipmentIdsAsync(() => e.BulkLinesAsync(id, request.Text, true, ct, request.CheckFormat, user), ct)
                : e.BulkLinesAsync(id, request.Text, false, ct, request.CheckFormat, user)).RequirePermission(Permissions.AssetsManage);

        // Non-standard line numbers read again (after pipe specs or line codes were added): fills only empty fields.
        app.MapPost("/api/units/{id:int}/lines/reread", (int id, AssetEditor e, CancellationToken ct) =>
            e.ReReadNonStandardLinesAsync(id, ct)).RequirePermission(Permissions.LinesNonStandard).RequirePermission(Permissions.AssetsEdit);
    }

    private static Task<BulkResult> Bulk(BulkRequest request, bool apply, ClaimsPrincipal user, AssetEditor e, EffectiveOnService s, CancellationToken ct)
    {
        if (request.Field?.Equals(EffectiveOnService.BulkField, StringComparison.OrdinalIgnoreCase) != true) return e.BulkAsync(request, apply, user, ct);
        if (!user.HasPermission(Permissions.AssetsEffectiveOn)) throw ApiProblem.Forbidden("Your role cannot change Effective on.");
        return s.BulkAsync(request, apply, ct);
    }

    private static AssetType? ParseType(string? type) =>
        EnumText.TryParse<AssetType>(type, out var t, ignoreCase: true) ? t : null;

    /// <summary>
    /// Where a change came from is shown only to roles with history.source; changes of the internal non-standard line number mark
    /// only to roles with lines.nonStandard.
    /// </summary>
    private static List<HistoryEntry> WithSource(List<HistoryEntry> entries, ClaimsPrincipal user) =>
        WithSourceOnly(user.HasPermission(Permissions.LinesNonStandard) ? entries
            : entries.Where(e => e.Field is not (nameof(PipelineDetail.NonStandardNumber) or nameof(PipelineDetail.NumberNote))).ToList(), user);

    /// <summary>Reading corrections are internal: only roles with readings.correctionsView (Engineer, Admin) see them in the history.</summary>
    private static bool ReadingCorrections(ClaimsPrincipal user) => user.HasPermission(Permissions.ReadingsCorrectionsView);

    private static List<HistoryEntry> WithSourceOnly(List<HistoryEntry> entries, ClaimsPrincipal user) =>
        user.HasPermission(Permissions.HistorySource) ? entries : entries.Select(e => e with { Source = null }).ToList();
}
