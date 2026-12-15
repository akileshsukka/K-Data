using PresApp.Domain.Assets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PresApp.Domain.Catalog;
using PresApp.Domain.GateForms;
using PresApp.Domain.Groups;
using PresApp.Domain.Security;
using PresApp.Infrastructure.Data;

namespace PresApp.Infrastructure.Seeding;

/// <summary>
/// Adds missing catalog rows at startup. Never changes or re-enables rows an admin already edited,
/// so it is safe to run on every start. One exception: the built-in roles always keep "assets.view"
/// (reading the registers and the Unit overview), because without it a role sees nothing at all.
/// </summary>
public sealed class DatabaseSeeder(PresAppDbContext db, ILogger<DatabaseSeeder> logger)
{
    public async Task SeedAsync(string? bootstrapAdminEmail, CancellationToken ct = default)
    {
        await SeedRolesAsync(ct);
        await SeedOptionSetsAsync(ct);
        await SeedDisciplinesAsync(ct);
        await SeedLineCodesAsync(ct);
        await SeedPlantsAsync(ct);
        await SeedMeasurementsAsync(ct);
        await SeedGroupTypesAsync(ct);
        await SeedSettingsAsync(ct);
        await db.SaveChangesAsync(ct);
        await SeedGateFormSettingsAsync(ct);
        await SeedPipingFieldsAsync(ct);
        await SeedBootstrapAdminAsync(bootstrapAdminEmail, ct);
    }

    private async Task SeedRolesAsync(CancellationToken ct)
    {
        await MergeSpanishRolesAsync(ct);
        var existing = await db.Roles.Select(r => r.Name).ToListAsync(ct);
        foreach (var (name, description, permissions) in SeedData.Roles.Where(r => !existing.Contains(r.Role)))
        {
            db.Roles.Add(new Role
            {
                Name = name,
                Description = description,
                IsSystem = true,
                Permissions = permissions.Select(p => new RolePermission { Permission = p }).ToList()
            });
        }

        // Every built-in role can at least read: registers, the Unit overview (piping cards included), history and the PDF.
        var builtIn = SeedData.Roles.Select(r => r.Role).ToList();
        foreach (var role in await db.Roles.Include(r => r.Permissions).Where(r => builtIn.Contains(r.Name)).ToListAsync(ct))
        {
            if (role.Permissions.All(x => x.Permission != Permissions.AssetsView))
                role.Permissions.Add(new RolePermission { Permission = Permissions.AssetsView });
        }

        await GrantNewPermissionsOnceAsync(ct);

        // Admin always holds every permission, including ones added in later versions.
        var admin = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Name == RoleNames.Admin, ct);
        if (admin is not null)
        {
            foreach (var p in Permissions.All.Where(p => admin.Permissions.All(x => x.Permission != p.Key)))
            {
                admin.Permissions.Add(new RolePermission { Permission = p.Key });
            }
        }
    }

    /// <summary>
    /// Gives permissions added in a later version to the existing roles that should have them. Runs once per permission
    /// (when no role holds it yet); afterwards Admin always holds it, so an admin can untick it freely on any other role.
    /// <list type="bullet">
    /// <item>history.view and groups.view used to be part of assets.view: every role except Viewer keeps them.</item>
    /// <item>documents.view: every role that can read the registers, Viewer included.</item>
    /// <item>documents.upload: every role that can edit gates or other fields.</item>
    /// <item>documents.delete: Admin only (added by the Admin rule).</item>
    /// <item>lines.nonStandard: Engineer (Admin gets it by the Admin rule).</item>
    /// <item>report.highlights: every role that can edit gates or other fields.</item>
    /// <item>readings.correctionsView: Engineer (Admin gets it by the Admin rule); not Field Technician.</item>
    /// </list>
    /// </summary>
    private async Task GrantNewPermissionsOnceAsync(CancellationToken ct)
    {
        static bool Has(Role r, string p) => r.Permissions.Any(x => x.Permission == p);
        var grants = new (string Permission, Func<Role, bool> Gets)[]
        {
            (Permissions.HistoryView, r => r.Name != RoleNames.Viewer && Has(r, Permissions.AssetsView)),
            (Permissions.GroupsView, r => r.Name != RoleNames.Viewer && Has(r, Permissions.AssetsView)),
            (Permissions.DocumentsView, r => Has(r, Permissions.AssetsView)),
            (Permissions.DocumentsUpload, r => Has(r, Permissions.GatesEdit) || Has(r, Permissions.AssetsEdit)),
            (Permissions.LinesNonStandard, r => r.Name == RoleNames.Engineer),
            (Permissions.ReportHighlights, r => Has(r, Permissions.GatesEdit) || Has(r, Permissions.AssetsEdit)),
            (Permissions.ReadingsCorrectionsView, r => r.Name == RoleNames.Engineer),
        };
        var roles = await db.Roles.Include(r => r.Permissions).ToListAsync(ct);
        foreach (var (permission, gets) in grants)
        {
            if (roles.Any(r => Has(r, permission))) continue;
            foreach (var role in roles.Where(gets).ToList())
                role.Permissions.Add(new RolePermission { Permission = permission });
            logger.LogInformation("Granted the new permission {Permission} to the existing roles", permission);
        }
    }

    /// <summary>
    /// Databases created before the translation hold the Spanish system roles. If the English role does not
    /// exist yet the Spanish one is renamed (keeping its permissions); otherwise its users move to the
    /// English role and the Spanish one is removed.
    /// </summary>
    private async Task MergeSpanishRolesAsync(CancellationToken ct)
    {
        var spanish = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Consulta"] = RoleNames.Viewer,
            ["Técnico de campo"] = RoleNames.FieldTechnician,
            ["Tecnico de campo"] = RoleNames.FieldTechnician,
            ["Ingeniero"] = RoleNames.Engineer,
            ["Administrador"] = RoleNames.Admin,
        };
        var roles = await db.Roles.ToListAsync(ct);
        foreach (var old in roles.Where(r => spanish.ContainsKey(r.Name)).ToList())
        {
            var target = roles.FirstOrDefault(r => string.Equals(r.Name, spanish[old.Name], StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                old.Name = spanish[old.Name];
                old.IsSystem = true;
                await db.SaveChangesAsync(ct);
                continue;
            }
            await db.Users.Where(u => u.RoleId == old.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.RoleId, target.Id), ct);
            await db.Set<RolePermission>().Where(p => p.RoleId == old.Id).ExecuteDeleteAsync(ct);
            await db.Roles.Where(r => r.Id == old.Id).ExecuteDeleteAsync(ct);
            logger.LogInformation("Merged role {Old} into {New}", old.Name, target.Name);
        }
    }

    private async Task SeedOptionSetsAsync(CancellationToken ct)
    {
        var sets = await db.OptionSets.Include(s => s.Values).ToListAsync(ct);
        foreach (var (key, label, active, inactive) in SeedData.OptionSets)
        {
            var set = sets.FirstOrDefault(s => s.Key == key);
            if (set is null)
            {
                set = new OptionSet { Key = key, Label = label };
                db.OptionSets.Add(set);
            }

            var order = 10;
            foreach (var value in active)
            {
                AddValue(set, value, order, isActive: true);
                order += 10;
            }
            foreach (var value in inactive)
            {
                AddValue(set, value, order, isActive: false);
                order += 10;
            }
        }
    }

    private static void AddValue(OptionSet set, string value, int order, bool isActive)
    {
        if (set.Values.Any(v => string.Equals(v.Value, value, StringComparison.OrdinalIgnoreCase))) return;
        set.Values.Add(new OptionValue { Value = value, SortOrder = order, IsActive = isActive });
    }

    private async Task SeedDisciplinesAsync(CancellationToken ct)
    {
        var existing = await db.Disciplines.Select(d => d.Name).ToListAsync(ct);
        // Pipelines need an Equipment ID prefix (PL) where an older database has none.
        var piping = await db.Disciplines.FirstOrDefaultAsync(d => d.AssetType == AssetType.Pipeline && d.Prefix == null, ct);
        if (piping is not null) piping.Prefix = "PL";
        foreach (var d in SeedData.Disciplines.Where(d => !existing.Contains(d.Name)))
        {
            db.Disciplines.Add(new Discipline
            {
                Name = d.Name, AssetType = d.Type, Prefix = d.Prefix, SyncToSimpro = d.Simpro, SortOrder = d.Sort,
                RecordNoCode = SeedData.RecordNoCodes.GetValueOrDefault(d.Name),
                HasShaftRotation = SeedData.ShaftRotationDisciplines.Contains(d.Name)
            });
        }
    }

    private async Task SeedLineCodesAsync(CancellationToken ct)
    {
        var existing = (await db.LineCodes.Where(c => c.UnitId == null).Select(c => new { c.Kind, c.Code }).ToListAsync(ct)).Select(c => (c.Kind, c.Code)).ToHashSet();
        foreach (var c in SeedData.LineCodes.Where(c => !existing.Contains((c.Kind, c.Code))))
            db.LineCodes.Add(new LineCode { Kind = c.Kind, Code = c.Code, Description = c.Description });
    }

    private async Task SeedPlantsAsync(CancellationToken ct)
    {
        var plants = await db.Plants.Include(p => p.Units).ToListAsync(ct);
        var unitNames = await db.Units.Select(u => u.Name).ToListAsync(ct);
        foreach (var (plantName, plantId, units) in SeedData.Plants)
        {
            var plant = plants.FirstOrDefault(p => p.Name == plantName);
            if (plant is null)
            {
                plant = new Plant { Name = plantName, SimproLocationId = plantId, ProjectNo = SeedData.ProjectNumbers.GetValueOrDefault(plantName) };
                db.Plants.Add(plant);
            }
            foreach (var (unitName, number, unitId) in units.Where(u => !unitNames.Contains(u.Unit)))
            {
                plant.Units.Add(new Unit
                {
                    Name = unitName, Number = number, SimproLocationId = unitId,
                    HasInstrumentationItr = SeedData.InstrumentationItrUnits.Contains(number)
                });
            }
        }
    }

    /// <summary>Source references known when the gate forms were added; only for units without settings yet.</summary>
    private async Task SeedGateFormSettingsAsync(CancellationToken ct)
    {
        var withSettings = await db.GateFormUnitSettings.Select(s => s.UnitId).ToListAsync(ct);
        var units = await db.Units.Select(u => new { u.Id, u.Number }).ToListAsync(ct);
        foreach (var (number, source) in GateFormDefaults.Units)
        {
            var unit = units.FirstOrDefault(u => u.Number == number);
            if (unit is null || withSettings.Contains(unit.Id)) continue;
            db.GateFormUnitSettings.Add(new GateFormUnitSetting { UnitId = unit.Id, MechanicalSource = source });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedMeasurementsAsync(CancellationToken ct)
    {
        var existing = await db.MeasurementTypes.Select(m => m.Key).ToListAsync(ct);
        foreach (var m in SeedData.Measurements.Where(m => !existing.Contains(m.Key)))
        {
            db.MeasurementTypes.Add(new MeasurementType
            {
                Key = m.Key, Label = m.Label, UnitOfMeasure = m.UnitOfMeasure, Gate = m.Gate,
                EvidenceForGate = m.EvidenceForGate, MinValue = m.MinValue, MaxValue = m.MaxValue,
                AppliesTo = m.AppliesTo, SortOrder = m.SortOrder
            });
        }
    }

    private async Task SeedGroupTypesAsync(CancellationToken ct)
    {
        // An early version seeded Spanish names: their groups move to the English type and the Spanish type is removed.
        var spanish = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Paquete de trabajo"] = "Workpack", ["Paquete"] = "Workpack", ["Circuito"] = "Circuit", ["Sistema"] = "System"
        };
        var types = await db.GroupTypes.ToListAsync(ct);
        foreach (var name in SeedData.GroupTypes.Where(n => !types.Any(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase))))
        {
            var t = new GroupType { Name = name };
            db.GroupTypes.Add(t);
            types.Add(t);
        }
        await db.SaveChangesAsync(ct);
        foreach (var old in types.Where(t => spanish.ContainsKey(t.Name)).ToList())
        {
            var target = types.First(t => t.Name == spanish[old.Name]);
            await db.Groups.Where(g => g.GroupTypeId == old.Id).ExecuteUpdateAsync(u => u.SetProperty(g => g.GroupTypeId, target.Id), ct);
            db.GroupTypes.Remove(old);
        }
    }

    /// <summary>
    /// Custom fields of the Pipeline Register with a fixed key (Inspection Done, Cleaning Required, Cleaned).
    /// A field an admin already created with the same name is adopted (its key is fixed); existing ones are never changed,
    /// except Inspection Done: created as Yes/No it becomes the list Yes / No / Not Applicable, keeping its values (both kinds
    /// store the text), and an "N/A" option (first version of the list) becomes Not Applicable, with the lines that have it.
    /// </summary>
    private async Task SeedPipingFieldsAsync(CancellationToken ct)
    {
        var defs = await db.FieldDefinitions.Include(f => f.OptionSet).ThenInclude(o => o!.Values)
            .Where(f => f.AssetType == AssetType.Pipeline).ToListAsync(ct);
        static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        foreach (var (key, label, kind, options, sort) in SeedData.PipingFields)
        {
            var def = defs.FirstOrDefault(d => d.Key == key)
                      ?? defs.FirstOrDefault(d => Norm(d.Label) == Norm(label)
                          && (d.DataType == kind || (key == PipingFieldKeys.InspectionDone && d.DataType == FieldDataType.YesNo)));
            if (def is not null)
            {
                if (def.Key != key && !defs.Any(d => d.Key == key)) def.Key = key;
                if (def.Key == PipingFieldKeys.InspectionDone && def.DataType == FieldDataType.YesNo)
                {
                    def.DataType = FieldDataType.List;
                    def.OptionSet ??= new OptionSet { Key = $"CF.{AssetType.Pipeline}.{key}", Label = def.Label };
                    for (var i = 0; i < options.Length; i++)
                        if (!def.OptionSet.Values.Any(v => string.Equals(v.Value, options[i], StringComparison.OrdinalIgnoreCase)))
                            def.OptionSet.Values.Add(new OptionValue { Value = options[i], SortOrder = i, IsActive = true });
                }
                if (def.Key == PipingFieldKeys.InspectionDone && def.Id != 0
                    && def.OptionSet?.Values.FirstOrDefault(v => v.Value == PipingFieldKeys.InspectionNotApplicableInExcel) is { } na
                    && !def.OptionSet.Values.Any(v => v.Value == SeedData.NotApplicable))
                {
                    na.Value = SeedData.NotApplicable;
                    await db.FieldValues.Where(v => v.FieldDefinitionId == def.Id && v.ValueText == PipingFieldKeys.InspectionNotApplicableInExcel)
                        .ExecuteUpdateAsync(s => s.SetProperty(v => v.ValueText, SeedData.NotApplicable), ct);
                }
                continue;
            }
            def = new FieldDefinition
            {
                AssetType = AssetType.Pipeline, Key = key, Label = label, DataType = kind, Section = "Inspection and cleaning",
                SortOrder = sort, ShowInRegister = false, IsActive = true
            };
            if (kind == FieldDataType.List)
            {
                def.OptionSet = new OptionSet { Key = $"CF.{AssetType.Pipeline}.{key}", Label = label };
                for (var i = 0; i < options.Length; i++) def.OptionSet.Values.Add(new OptionValue { Value = options[i], SortOrder = i, IsActive = true });
            }
            db.FieldDefinitions.Add(def);
            defs.Add(def);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedSettingsAsync(CancellationToken ct)
    {
        var existing = await db.Settings.Select(s => s.Key).ToListAsync(ct);
        foreach (var (key, value, description) in SeedData.Settings.Where(s => !existing.Contains(s.Key)))
        {
            db.Settings.Add(new AppSetting { Key = key, Value = value, Description = description });
        }
    }

    /// <summary>Creates the first admin from configuration when no admin exists yet.</summary>
    private async Task SeedBootstrapAdminAsync(string? email, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email)) return;
        var adminRole = await db.Roles.FirstAsync(r => r.Name == RoleNames.Admin, ct);
        if (await db.Users.AnyAsync(u => u.RoleId == adminRole.Id && u.IsActive, ct)) return;

        var normalized = AppUser.NormalizeEmail(email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == normalized, ct);
        if (user is null)
        {
            db.Users.Add(new AppUser
            {
                Email = normalized,
                DisplayName = normalized,
                RoleId = adminRole.Id,
                CreatedAtUtc = DateTime.UtcNow,
                CreatedBy = "bootstrap"
            });
        }
        else
        {
            user.RoleId = adminRole.Id;
            user.IsActive = true;
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Bootstrap admin {Email} is ready", normalized);
    }
}
