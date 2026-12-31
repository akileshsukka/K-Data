using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PresApp.Api.Assets;
using PresApp.Api.Auth;
using PresApp.Api.Hosting;
using PresApp.Domain.Assets;
using PresApp.Domain.Common;
using PresApp.Domain.Documents;
using PresApp.Domain.Rules;
using PresApp.Domain.Security;
using PresApp.Infrastructure.Auditing;
using PresApp.Infrastructure.Data;

namespace PresApp.Api.Documents;

public sealed record DocumentLinkDto(long LinkId, Guid AssetId, string AssetCode, string? AssetTag, int? Gate, bool SignedItr);
public sealed record DocumentDto(
    Guid Id, string FileName, string ContentType, long SizeBytes, string? Note, string UploadedBy, DateTime UploadedAtUtc,
    IReadOnlyList<DocumentLinkDto> Links);
/// <param name="SignedItr">
/// True: the signed ITR, which marks the documentation Received (an instrument: its 8 steps, whatever the gate says). False: an
/// additional document. Not given: a document of a gate is the signed ITR, a general one is additional.
/// </param>
public sealed record LinkTarget(Guid AssetId, int? Gate, bool? SignedItr = null)
{
    public bool IsItr => SignedItr ?? Gate is not null;
}
/// <param name="Gates">Gates the signed ITR covers; empty = the ones the document already has. Not used for instruments (all 8).</param>
public sealed record SetDocumentTypeRequest(bool SignedItr, IReadOnlyList<int>? Gates = null);
public sealed record AddLinksRequest(IReadOnlyList<LinkTarget> Links);

/// <summary>
/// Upload, link, list and remove documents. Each one is, for an asset, its signed ITR or an additional document:
/// <list type="bullet">
/// <item>The signed ITR marks the documentation of its gates as Received (date = today in Dubai); the user can still change the
/// status by hand afterwards. The ITR of an instrument covers its 8 steps.</item>
/// <item>An additional document (general or of a gate) never changes the documentation.</item>
/// <item>A gate that loses its only signed ITR (removed, deleted or changed to additional) goes back to Pending.</item>
/// </list>
/// Every link added or removed is written to the asset history.
/// </summary>
public sealed class DocumentService(PresAppDbContext db, DocumentStorage storage, AuditContext audit, TimeProvider clock)
{
    public const string HistoryEntity = "DocumentLink";

    public async Task<List<DocumentDto>> ListForAssetAsync(Guid assetId, CancellationToken ct)
    {
        if (!await db.Assets.AnyAsync(a => a.Id == assetId, ct)) throw ApiProblem.NotFound("The asset");
        var docs = await db.Documents.AsNoTracking()
            .Where(d => !d.IsDeleted && d.Links.Any(l => l.AssetId == assetId && l.RemovedAtUtc == null))
            .Include(d => d.Links.Where(l => l.RemovedAtUtc == null)).ThenInclude(l => l.Asset)
            .AsSplitQuery()
            .ToListAsync(ct);
        return docs.OrderByDescending(d => d.CreatedAtUtc).Select(ToDto).ToList();
    }

    /// <summary>
    /// Stores the file and links it. If exactly the same file (same SHA-256) is already in K Data, it is not stored
    /// twice: the links are added to the existing document.
    /// </summary>
    public async Task<DocumentDto> UploadAsync(IFormFile file, string? note, IReadOnlyList<LinkTarget> links, ClaimsPrincipal user, CancellationToken ct)
    {
        var targets = await ValidateTargetsAsync(links, user, ct);
        note = ValueNormalizer.CleanText(note);
        if (note?.Length > StoredDocument.NoteMaxLength) throw ApiProblem.Invalid("The note allows 1,000 characters.");
        var fileName = CleanFileName(file.FileName);

        var now = clock.GetUtcNow().UtcDateTime;
        var id = Guid.NewGuid();
        SavedFile saved;
        await using (var stream = file.OpenReadStream())
            saved = await storage.SaveAsync(stream, id, now, ct);

        var existing = await db.Documents.Include(d => d.Links)
            .FirstOrDefaultAsync(d => !d.IsDeleted && d.Sha256 == saved.Sha256, ct);
        StoredDocument doc;
        if (existing is not null)
        {
            storage.Discard(saved.RelativePath);
            doc = existing;
        }
        else
        {
            doc = new StoredDocument
            {
                Id = id, FileName = Path.GetFileNameWithoutExtension(fileName) + saved.Extension, ContentType = saved.ContentType,
                SizeBytes = saved.SizeBytes, Sha256 = saved.Sha256, StoragePath = saved.RelativePath, Note = note
            };
            db.Documents.Add(doc);
        }

        try
        {
            AddLinks(doc, targets, now);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (existing is null) storage.Discard(saved.RelativePath);
            throw;
        }
        return await GetAsync(doc.Id, ct);
    }

    public async Task<DocumentDto> LinkAsync(Guid id, AddLinksRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        var targets = await ValidateTargetsAsync(request.Links, user, ct);
        var doc = await db.Documents.Include(d => d.Links).FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct)
                  ?? throw ApiProblem.NotFound("The document");
        AddLinks(doc, targets, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Takes the document off one asset/gate. When nothing links to it any more, the document is removed too.</summary>
    public async Task UnlinkAsync(Guid id, long linkId, CancellationToken ct)
    {
        var doc = await db.Documents.Include(d => d.Links).FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct)
                  ?? throw ApiProblem.NotFound("The document");
        var link = doc.Links.FirstOrDefault(l => l.Id == linkId && l.IsActive) ?? throw ApiProblem.NotFound("The link");
        var now = clock.GetUtcNow().UtcDateTime;
        // The ITR of an instrument is one document for its 8 steps: it is taken off all of them.
        var assets = await AssetsOfAsync([link.AssetId], ct);
        var links = link.IsSignedItr && GateSteps.IsInstrumentationItr(assets[0])
            ? doc.Links.Where(l => l.IsActive && l.AssetId == link.AssetId && l.IsSignedItr).ToList() : [link];
        RemoveLinks(doc, links, assets, now);
        await ReleaseAsync(links, ct, assets);
        if (doc.Links.All(l => !l.IsActive)) MarkDeleted(doc, now);
        await SaveAndMoveAsync(doc, ct);
    }

    /// <summary>Removes the document everywhere. The file is kept in the _deleted folder.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.Include(d => d.Links).FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct)
                  ?? throw ApiProblem.NotFound("The document");
        var now = clock.GetUtcNow().UtcDateTime;
        var links = doc.Links.Where(l => l.IsActive).ToList();
        var assets = await AssetsOfAsync(links.Select(l => l.AssetId), ct);
        RemoveLinks(doc, links, assets, now);
        await ReleaseAsync(links, ct, assets);
        MarkDeleted(doc, now);
        await SaveAndMoveAsync(doc, ct);
    }

    /// <summary>
    /// Changes what the document is for one asset. To signed ITR: its gates become Received (an instrument: all 8). To
    /// additional: its gates go back to Pending unless another signed ITR covers them; on an instrument it becomes a general document.
    /// </summary>
    public async Task<DocumentDto> SetTypeAsync(Guid id, Guid assetId, SetDocumentTypeRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        var doc = await db.Documents.Include(d => d.Links).FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct)
                  ?? throw ApiProblem.NotFound("The document");
        var mine = doc.Links.Where(l => l.IsActive && l.AssetId == assetId).OrderByDescending(l => l.IsSignedItr).ToList();
        if (mine.Count == 0) throw ApiProblem.NotFound("The link");
        if (mine[0].IsSignedItr == request.SignedItr && !(request.SignedItr && request.Gates is { Count: > 0 })) return await GetAsync(id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.SignedItr)
        {
            var gates = request.Gates is { Count: > 0 } given ? given.Select(g => (int?)g).ToList() : mine.Where(l => l.Gate is not null).Select(l => l.Gate).ToList();
            var links = gates.Count == 0 ? [new LinkTarget(assetId, null, true)] : gates.Select(g => new LinkTarget(assetId, g, true)).ToList();
            var targets = await ValidateTargetsAsync(links, user, ct);
            var dropped = mine.Where(l => l.IsSignedItr && targets.All(t => t.Gate != l.Gate)).ToList();
            RemoveLinks(doc, dropped, [targets[0].Asset], now);
            AddLinks(doc, targets, now);
            await ReleaseAsync(dropped, ct, [targets[0].Asset]);
        }
        else
        {
            var (asset, _, _) = (await ValidateTargetsAsync([new LinkTarget(assetId, null, false)], user, ct))[0];
            if (GateSteps.IsInstrumentationItr(asset))
            {
                foreach (var l in mine.Skip(1)) { l.RemovedAtUtc = now; l.RemovedBy = audit.UserName; }
                db.ChangeLogs.Add(History(doc, assetId, ItrField, doc.FileName, null, now));
                db.ChangeLogs.Add(History(doc, assetId, FieldOf(null, false), null, doc.FileName, now));
                var released = mine.Select(l => new DocumentLink { AssetId = assetId, Gate = l.Gate, IsSignedItr = true }).ToList();
                (mine[0].Gate, mine[0].IsSignedItr) = (null, false);
                await ReleaseAsync(released, ct, [asset]);
            }
            else
            {
                var released = mine.Select(l => new DocumentLink { AssetId = assetId, Gate = l.Gate, IsSignedItr = true }).ToList();
                foreach (var l in mine)
                {
                    db.ChangeLogs.Add(History(doc, assetId, FieldOf(l.Gate, true), doc.FileName, null, now));
                    db.ChangeLogs.Add(History(doc, assetId, FieldOf(l.Gate, false), null, doc.FileName, now));
                    l.IsSignedItr = false;
                }
                await ReleaseAsync(released, ct, [asset]);
            }
        }
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>The file to send to the browser.</summary>
    public async Task<(string Path, string ContentType, string FileName)> OpenAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct)
                  ?? throw ApiProblem.NotFound("The document");
        var path = storage.FullPath(doc.StoragePath);
        if (!File.Exists(path)) throw ApiProblem.NotFound("The file of this document");
        return (path, doc.ContentType, doc.FileName);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<DocumentDto> GetAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking()
            .Include(d => d.Links.Where(l => l.RemovedAtUtc == null)).ThenInclude(l => l.Asset)
            .AsSplitQuery()
            .FirstAsync(d => d.Id == id, ct);
        return ToDto(doc);
    }

    private static DocumentDto ToDto(StoredDocument d) => new(
        d.Id, d.FileName, d.ContentType, d.SizeBytes, d.Note, d.CreatedBy, d.CreatedAtUtc,
        d.Links.Where(l => l.IsActive)
            .OrderBy(l => l.Asset.Tag ?? l.Asset.Code, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Gate ?? 0)
            .Select(l => new DocumentLinkDto(l.Id, l.AssetId, l.Asset.Code, l.Asset.Tag, l.Gate, l.IsSignedItr)).ToList());

    /// <summary>The links to make, checked. The signed ITR of an instrument becomes one link per step.</summary>
    private async Task<List<(Asset Asset, int? Gate, bool Itr)>> ValidateTargetsAsync(IReadOnlyList<LinkTarget>? links, ClaimsPrincipal user, CancellationToken ct)
    {
        if (links is not { Count: > 0 } || links.Any(l => l is null)) throw ApiProblem.Invalid("Choose at least one gate or asset for the document.");
        if (links.Count > 200) throw ApiProblem.Invalid("A document can be linked to at most 200 gates at once.");
        var ids = links.Select(l => l.AssetId).Distinct().ToList();
        var assets = await AssetsOfAsync(ids, ct);
        if (assets.Count != ids.Count) throw ApiProblem.NotFound("One of the assets");
        foreach (var l in links)
        {
            var asset = assets.First(a => a.Id == l.AssetId);
            if (GateSteps.Refusal(l.Gate) is { } noGate) throw ApiProblem.Invalid($"{asset.Tag ?? asset.Code}: {noGate}");
            if (l.IsItr && l.Gate is null && !GateSteps.IsInstrumentationItr(asset)) throw ApiProblem.Invalid($"{asset.Tag ?? asset.Code}: choose the gates the signed ITR covers.");
            if (links.Any(o => o.AssetId == l.AssetId && o.IsItr != l.IsItr)) throw ApiProblem.Invalid($"{asset.Tag ?? asset.Code}: a document is the signed ITR or an additional document, not both.");
        }
        if (assets.Any(a => !a.IsActive) && !user.HasPermission(Permissions.AssetsManage))
            throw ApiProblem.Forbidden("One of the assets is inactive. Only an administrator can add documents to it.");
        return links.SelectMany(l => l.IsItr && GateSteps.IsInstrumentationItr(assets.First(a => a.Id == l.AssetId))
                ? Enumerable.Range(1, GateSteps.Count).Select(g => (l.AssetId, Gate: (int?)g, l.IsItr)) : [(l.AssetId, l.Gate, l.IsItr)])
            .Distinct().Select(l => (assets.First(a => a.Id == l.AssetId), l.Gate, l.IsItr)).ToList();
    }

    private void AddLinks(StoredDocument doc, List<(Asset Asset, int? Gate, bool Itr)> targets, DateTime now)
    {
        var today = SiteClock.Today(clock);
        foreach (var perAsset in targets.GroupBy(t => t.Asset))
        {
            var asset = perAsset.Key;
            var itr = perAsset.First().Itr;
            var mine = doc.Links.Where(l => l.IsActive && l.AssetId == asset.Id).ToList();
            if (!itr && mine.Any(l => l.IsSignedItr))
                throw ApiProblem.Invalid($"This file is already the signed ITR of {asset.Tag ?? asset.Code}. Change its type in the Documents tab of the asset if it is not.");
            // It was an additional document of the asset and now it is its signed ITR.
            if (itr) RemoveLinks(doc, mine.Where(l => !l.IsSignedItr).ToList(), [asset], now);
            var added = perAsset.Select(t => t.Gate).Where(g => !doc.Links.Any(l => l.IsActive && l.AssetId == asset.Id && l.Gate == g)).ToList();
            foreach (var gate in added)
                doc.Links.Add(new DocumentLink { AssetId = asset.Id, Gate = gate, IsSignedItr = itr, LinkedAtUtc = now, LinkedBy = audit.UserName });
            foreach (var field in added.Select(g => FieldOf(g, itr, asset)).Distinct())
                db.ChangeLogs.Add(History(doc, asset.Id, field, null, doc.FileName, now));
            if (itr) foreach (var g in added.OfType<int>()) Receive(g);

            // The signed ITR of the gate = its documentation is Received. The user can still change it by hand.
            void Receive(int g)
            {
                var gateDoc = asset.GateDocuments.FirstOrDefault(d => d.Gate == g);
                if (gateDoc is null)
                {
                    gateDoc = new GateDocumentation { AssetId = asset.Id, Gate = g };
                    asset.GateDocuments.Add(gateDoc);
                }
                if (gateDoc.Status != DocumentationStatus.Received)
                {
                    gateDoc.Status = DocumentationStatus.Received;
                    gateDoc.ReceivedOn = today;
                }
                gateDoc.Reference ??= doc.FileName.Length > 255 ? doc.FileName[..255] : doc.FileName;
            }
        }
    }

    /// <summary>The assets with what their documentation depends on.</summary>
    private async Task<List<Asset>> AssetsOfAsync(IEnumerable<Guid> assetIds, CancellationToken ct)
    {
        var ids = assetIds.Distinct().ToList();
        return await db.Assets.Include(a => a.GateDocuments).Include(a => a.Discipline).Include(a => a.Unit).Include(a => a.Preservation)
            .Where(a => ids.Contains(a.Id)).AsSplitQuery().ToListAsync(ct);
    }

    private void RemoveLinks(StoredDocument doc, List<DocumentLink> links, List<Asset> assets, DateTime now)
    {
        foreach (var link in links)
        {
            link.RemovedAtUtc = now;
            link.RemovedBy = audit.UserName;
        }
        foreach (var (assetId, field) in links.Select(l => (l.AssetId, FieldOf(l.Gate, l.IsSignedItr, assets.FirstOrDefault(a => a.Id == l.AssetId)))).Distinct())
            db.ChangeLogs.Add(History(doc, assetId, field, doc.FileName, null, now));
    }

    /// <summary>
    /// Gates whose signed ITR was taken off: without another one, a Received documentation goes back to Pending (or is no longer
    /// asked for, when the gate is not completed). One marked N/A by hand stays.
    /// </summary>
    private async Task ReleaseAsync(IReadOnlyList<DocumentLink> links, CancellationToken ct, List<Asset> assets)
    {
        var ids = assets.Select(a => a.Id).ToList();
        // Tracked, so the links taken off just now (not saved yet) are seen as they are.
        var others = (await db.DocumentLinks.Where(l => ids.Contains(l.AssetId) && l.IsSignedItr && l.RemovedAtUtc == null && !l.Document.IsDeleted).ToListAsync(ct))
            .Where(l => l.IsActive && l.IsSignedItr).ToList();
        foreach (var asset in assets)
        {
            var changed = false;
            foreach (var gate in links.Where(l => l.AssetId == asset.Id && l.IsSignedItr).Select(l => l.Gate).Distinct())
            {
                if (others.Any(l => l.AssetId == asset.Id && l.Gate == gate)) continue;
                if (asset.GateDocuments.FirstOrDefault(d => d.Gate == gate) is not { Status: DocumentationStatus.Received } row) continue;
                (row.Status, row.ReceivedOn, row.Reference) = (DocumentationStatus.Pending, null, null);
                changed = true;
            }
            if (changed && asset.Preservation is not null) AssetEditor.EnsureDocumentRows(asset);
        }
    }

    private const string ItrField = "Signed ITR";

    /// <summary>What the history says: "G2 signed document" (the ITR of a gate), "Signed ITR" (an instrument, all its steps), "G2 additional document"…</summary>
    private static string FieldOf(int? gate, bool itr, Asset? asset = null) =>
        itr && asset is not null && GateSteps.IsInstrumentationItr(asset) ? ItrField
        : itr ? $"G{gate} signed document"
        : gate is { } g ? $"G{g} additional document" : "Additional document";

    private void MarkDeleted(StoredDocument doc, DateTime now)
    {
        doc.IsDeleted = true;
        doc.DeletedAtUtc = now;
        doc.DeletedBy = audit.UserName;
    }

    /// <summary>Saves first, then moves the file: if the save fails, the file stays where it was.</summary>
    private async Task SaveAndMoveAsync(StoredDocument doc, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        if (!doc.IsDeleted) return;
        var moved = storage.MoveToDeleted(doc.StoragePath);
        if (moved == doc.StoragePath) return;
        doc.StoragePath = moved;
        await db.SaveChangesAsync(ct);
    }

    private ChangeLog History(StoredDocument doc, Guid assetId, string field, string? oldValue, string? newValue, DateTime now) => new()
    {
        EntityType = HistoryEntity,
        EntityKey = doc.Id.ToString(),
        AssetId = assetId,
        Field = field,
        OldValue = oldValue,
        NewValue = newValue,
        ChangedAtUtc = now,
        ChangedBy = audit.UserName,
        Source = audit.Source,
        BatchId = audit.BatchId
    };

    /// <summary>Only the name part, without folders or characters Windows does not accept.</summary>
    private static string CleanFileName(string? name)
    {
        var clean = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last()).Trim();
        foreach (var c in Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '|', '?', '*'])) clean = clean.Replace(c, '_');
        if (clean.Length == 0) clean = "document";
        return clean.Length > 200 ? clean[^200..] : clean;
    }
}
