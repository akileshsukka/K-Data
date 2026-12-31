using PresApp.Api.Hosting;
using System.Security.Claims;
using PresApp.Api.Assets;
using PresApp.Api.Auth;
using PresApp.Api.GateForms;
using PresApp.Domain.Security;

namespace PresApp.Api.Endpoints;

public static class GateFormEndpoints
{
    public static void MapGateFormEndpoints(this IEndpointRouteBuilder app)
    {
        // ---------------------------------------------------------------- forms of the assets chosen in a register
        // Values saved before for each asset, the defaults and the fields of the template in use.
        app.MapPost("/api/units/{unitId:int}/gate-forms/prepare", (int unitId, GateFormPrepareRequest request, ClaimsPrincipal user, GateFormService s, CancellationToken ct) =>
            s.PrepareAsync(unitId, request, user.HasPermission(Permissions.AssetsEdit), ct)).RequirePermission(Permissions.ExcelExport);

        // The Word file, one page per asset. The values typed are saved with the assets when the role may edit them.
        app.MapPost("/api/units/{unitId:int}/gate-forms/generate", async (int unitId, GateFormGenerateRequest request, ClaimsPrincipal user, GateFormService s, CancellationToken ct) =>
        {
            var (name, content) = await OneAtATime.RecordNosAsync(() =>
                s.GenerateAsync(unitId, request, user.HasPermission(Permissions.AssetsEdit), user.Identity?.Name ?? "unknown", ct), ct);
            return Results.File(content, GateFormService.DocxType, name);
        }).RequirePermission(Permissions.ExcelExport);

        // The values typed, saved without printing (forms made outside the app: their Record No. typed by hand).
        app.MapPost("/api/units/{unitId:int}/gate-forms/save", async (int unitId, GateFormGenerateRequest request, ClaimsPrincipal user, GateFormService s, CancellationToken ct) =>
        {
            await OneAtATime.RecordNosAsync(async () => { await s.SaveAsync(unitId, request, user.Identity?.Name ?? "unknown", ct); return true; }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.AssetsEdit);

        // Excel of the assets on screen (e.g. "Documentation ready"): tag, description, date and work pack of the last gate form
        // printed, and whether the G8 / E8 signed file is uploaded.
        app.MapPost("/api/units/{unitId:int}/gate-forms/documentation", async (int unitId, GateFormDocumentationRequest request, GateFormDocumentationList list, CancellationToken ct) =>
        {
            var (name, content) = await list.ExportAsync(unitId, request, ct);
            return Results.File(content, GateFormDocumentationList.XlsxType, name);
        }).RequirePermission(Permissions.ExcelExport);

        // ---------------------------------------------------------------- administration
        var admin = app.MapGroup("/api/gate-forms").RequirePermission(Permissions.CatalogManage);

        admin.MapGet("/settings", (GateFormService s, CancellationToken ct) => s.SettingsAsync(ct));
        admin.MapPut("/settings/{unitId:int}", (int unitId, SaveGateFormUnitSetting request, GateFormService s, CancellationToken ct) =>
            s.SaveSettingAsync(unitId, request, ct));

        // Values of each plant: project number of the shaft rotation ITR.
        admin.MapGet("/plants", (GateFormService s, CancellationToken ct) => s.PlantSettingsAsync(ct));
        admin.MapPut("/plants/{plantId:int}", (int plantId, SaveGateFormPlantSetting request, GateFormService s, CancellationToken ct) =>
            s.SavePlantSettingAsync(plantId, request, ct));

        // Record No. (ITR): code of each discipline and the counters per code and unit.
        admin.MapGet("/record-numbers", (RecordNumbers r, CancellationToken ct) => r.SettingsAsync(ct));
        admin.MapPut("/record-numbers/disciplines/{id:int}", (int id, SaveRecordNoCode request, RecordNumbers r, CancellationToken ct) =>
            r.SaveCodeAsync(id, request, ct));
        // Code of the shaft rotation ITR (of the form, not of a discipline).
        admin.MapPut("/record-numbers/shaft-rotation", async (SaveFormRecordNoCode request, RecordNumbers r, CancellationToken ct) =>
            Results.Ok(new { code = await r.SaveShaftRotationCodeAsync(request, ct) }));

        admin.MapGet("/templates", (GateFormService s, CancellationToken ct) => s.TemplatesAsync(ct));

        admin.MapPost("/templates/{plantId:int}/{kind}", async (int plantId, string kind, IFormFile file, ClaimsPrincipal user, GateFormService s, CancellationToken ct) =>
        {
            await using var stream = file.OpenReadStream();
            return await s.UploadAsync(plantId, GateFormService.ParseKind(kind), stream, file.FileName, user.Identity?.Name ?? "unknown", ct);
        }).DisableAntiforgery();

        admin.MapGet("/templates/{plantId:int}/{kind}/file", async (int plantId, string kind, int? version, GateFormService s, CancellationToken ct) =>
        {
            var (name, content) = await s.TemplateFileAsync(plantId, GateFormService.ParseKind(kind), version, ct);
            return Results.File(content, GateFormService.DocxType, name);
        });

        admin.MapGet("/templates/{plantId:int}/{kind}/sample", async (int plantId, string kind, int? version, GateFormService s, CancellationToken ct) =>
        {
            var (name, content) = await s.SampleAsync(plantId, GateFormService.ParseKind(kind), version, ct);
            return Results.File(content, GateFormService.DocxType, name);
        });

        admin.MapPost("/templates/{plantId:int}/{kind}/versions/{id:int}/activate", async (int plantId, string kind, int id, GateFormService s, CancellationToken ct) =>
        {
            await s.ActivateAsync(plantId, GateFormService.ParseKind(kind), id, ct);
            return Results.NoContent();
        });

        admin.MapDelete("/templates/{plantId:int}/{kind}/versions/{id:int}", async (int plantId, string kind, int id, GateFormService s, CancellationToken ct) =>
        {
            await s.DeleteVersionAsync(plantId, GateFormService.ParseKind(kind), id, ct);
            return Results.NoContent();
        });

        admin.MapPost("/templates/{plantId:int}/{kind}/built-in", async (int plantId, string kind, GateFormService s, CancellationToken ct) =>
        {
            await s.UseBuiltInAsync(plantId, GateFormService.ParseKind(kind), ct);
            return Results.NoContent();
        });
    }
}
