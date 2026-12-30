using System.Text.Json;
using System.Text.Json.Serialization;
using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Migration;
using Moss365.Core.Permissions;
using Moss365.Core.Storage;

namespace Moss365.UI.Services;

/// <summary>
/// Following a migration between Google Workspace and Microsoft 365 (G5): the plan of the tenant, the steps ticked by
/// hand and the sizes. Nothing is copied or written on the platforms from here; what is ticked goes to the change log.
/// </summary>
public sealed partial class ManagementState
{
    private static readonly JsonSerializerOptions MigrationJson = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }.WithLegacyNames();
    private bool _migrationRead;
    private MigrationPlan? _migration;
    private MigrationSizeReading? _migrationSizes;
    private (InventoryData Data, MigrationPlan Plan, MailLocationSettings Mail, MigrationSizeReading? Sizes, MigrationState State)? _migrationState;

    /// <summary>The migration of this tenant (document <c>migratie</c>), or null when there is none.</summary>
    public MigrationPlan? Migration
    {
        get
        {
            ReadMigration();
            return _migration;
        }
    }

    /// <summary>The last sizes that were read (document <c>migratie-groottes</c>).</summary>
    public MigrationSizeReading? MigrationSizes
    {
        get
        {
            ReadMigration();
            return _migrationSizes;
        }
    }

    /// <summary>A tenant with both platforms.</summary>
    public bool CanMigrate => MigrationSteps.Fits(Systems);

    /// <summary>The migration runs: the card on the page of a person shows its steps.</summary>
    public bool Migrating => CanMigrate && Migration is { EndedAt: null };

    /// <summary>How the migration stands now, from the reading and what was ticked; null when there is none.</summary>
    public MigrationState? MigrationNow
    {
        get
        {
            if (!CanMigrate || Migration is not { } plan)
            {
                return null;
            }

            var data = Data;
            if (_migrationState is { } kept && ReferenceEquals(kept.Data, data) && ReferenceEquals(kept.Plan, plan) && ReferenceEquals(kept.Mail, MailSettings) && ReferenceEquals(kept.Sizes, _migrationSizes))
            {
                return kept.State;
            }

            var state = MigrationSteps.Compute(plan, data, Systems, MailSettings, _migrationSizes);
            _migrationState = (data, plan, MailSettings, _migrationSizes, state);
            return state;
        }
    }

    private void ReadMigration()
    {
        if (_migrationRead)
        {
            return;
        }

        _migrationRead = true;
        TDocument? Read<TDocument>(string name) where TDocument : class
        {
            try
            {
                return Database.ReadDocument(name) is { } json ? JsonSerializer.Deserialize<TDocument>(json, MigrationJson) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        _migration = Read<MigrationPlan>(MigrationPlan.Document) is { } plan
            ? plan with { Persons = new Dictionary<string, MigrationPerson>(plan.Persons.ToDictionary(x => x.Key, x => x.Value), StringComparer.OrdinalIgnoreCase) }
            : null;
        _migrationSizes = Read<MigrationSizeReading>(MigrationSizeReading.Document);
    }

    /// <summary>
    /// Starts following a migration (role Settings). Until it ends, the MX records no longer decide where the mail of a
    /// person lives (the mail of everyone comes in at one side), and the default is fixed on the old platform when it was
    /// only a proposal or already the new one: else everyone would seem to have moved.
    /// </summary>
    public void StartMigration(MigrationDirection direction)
    {
        RefuseMigration(Permission.Settings);
        if (!CanMigrate)
        {
            throw new InvalidOperationException(Texts.T["migration.needs"]);
        }

        if (Migrating)
        {
            throw new InvalidOperationException(Texts.T["migration.running"]);
        }

        if (MigrationSteps.StartDefault(direction, MailSettings) is var standard && standard != MailSettings.Default)
        {
            SetMailDefault(standard);
        }

        SaveMail(MailSettings with { DomainsAside = true });
        SaveMigration(new MigrationPlan { Direction = direction, StartedAt = DateTimeOffset.Now });
        LogMigration(Tenant.Id, Tenant.Name, Texts.T.Format("migration.log.start", MigrationSteps.Name(direction)), ("richting", direction.ToString()));
    }

    /// <summary>Ends the migration, or opens it again; the plan stays readable.</summary>
    public void EndMigration(bool end)
    {
        var plan = RunningPlan(Permission.Settings, ended: !end);
        SaveMail(MailSettings with { DomainsAside = !end });
        SaveMigration(plan with { EndedAt = end ? DateTimeOffset.Now : null });
        LogMigration(Tenant.Id, Tenant.Name, Texts.T[end ? "migration.log.end" : "migration.log.reopen"], ("gestopt", end.ToString()));
    }

    /// <summary>A wave: new, renamed or with another day.</summary>
    public void SaveWave(MigrationWave wave)
    {
        var plan = RunningPlan(Permission.Settings);
        if (string.IsNullOrWhiteSpace(wave.Name))
        {
            throw new InvalidOperationException(Texts.T["migration.wave.no-name"]);
        }

        wave = wave with { Name = wave.Name.Trim() };
        SaveMigration(plan with { Waves = plan.Waves.Where(w => w.Id != wave.Id).Append(wave).OrderBy(w => w.Date ?? DateOnly.MaxValue).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList() });
        LogMigration(Tenant.Id, Tenant.Name, Texts.T.Format("migration.log.wave", wave.Name, wave.Date?.ToString("d", System.Globalization.CultureInfo.CurrentCulture) ?? "-"), ("golf", wave.Name), ("datum", wave.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty));
    }

    /// <summary>A wave away; its persons stay in the migration, without a wave.</summary>
    public void RemoveWave(string id)
    {
        var plan = RunningPlan(Permission.Settings);
        if (plan.Waves.FirstOrDefault(w => w.Id == id) is not { } wave)
        {
            return;
        }

        SaveMigration(plan.WithoutWave(id));
        LogMigration(Tenant.Id, Tenant.Name, Texts.T.Format("migration.log.wave-gone", wave.Name), ("golf", wave.Name));
    }

    /// <summary>Persons in a wave, or in none with an empty id.</summary>
    public void PutInWave(IReadOnlyList<Person> persons, string id)
    {
        var plan = RunningPlan(Permission.Manage);
        var name = id.Length == 0 ? Texts.T["migration.wave.none"] : plan.Waves.First(w => w.Id == id).Name;
        ForEach(plan, persons, p => p with { Wave = id, Stays = id.Length == 0 && p.Stays }, Texts.T.Format("migration.log.in-wave", name), ("golf", name));
    }

    /// <summary>These persons do not move (or do after all).</summary>
    public void StayBehind(IReadOnlyList<Person> persons, bool stays)
        => ForEach(RunningPlan(Permission.Manage), persons, p => p with { Stays = stays, Wave = stays ? string.Empty : p.Wave }, Texts.T[stays ? "migration.log.stays" : "migration.log.moves"], ("blijft", stays.ToString()));

    /// <summary>Ticks a step for these persons, or takes the tick away. Only what Moss365 cannot see itself.</summary>
    public void TickMigration(IReadOnlyList<Person> persons, MigrationStep step, bool done)
    {
        if (!MigrationSteps.ByHand(step))
        {
            throw new InvalidOperationException(Texts.T["migration.not-by-hand"]);
        }

        var tick = new MigrationTick(User, DateTimeOffset.Now);
        ForEach(RunningPlan(Permission.Manage), persons, p =>
        {
            var ticks = new Dictionary<MigrationStep, MigrationTick>(p.Ticks);
            if (done)
            {
                ticks[step] = tick;
            }
            else
            {
                ticks.Remove(step);
            }

            return p with { Ticks = ticks };
        }, Texts.T.Format(done ? "migration.log.tick" : "migration.log.untick", MigrationSteps.Name(step)), ("stap", step.ToString()), ("klaar", done.ToString()));
    }

    /// <summary>Ticks a step of the tenant, or takes the tick away.</summary>
    public void TickTenantStep(string key, bool done)
    {
        var plan = RunningPlan(Permission.Settings);
        if (MigrationNow?.Tenant.FirstOrDefault(s => s.Key == key) is not { ByHand: true } step)
        {
            throw new InvalidOperationException(Texts.T["migration.not-by-hand"]);
        }

        var ticks = new Dictionary<string, MigrationTick>(plan.Tenant, StringComparer.Ordinal);
        if (done)
        {
            ticks[key] = new MigrationTick(User, DateTimeOffset.Now);
        }
        else
        {
            ticks.Remove(key);
        }

        SaveMigration(plan with { Tenant = ticks });
        LogMigration(Tenant.Id, Tenant.Name, Texts.T.Format(done ? "migration.log.tick" : "migration.log.untick", step.Name), ("stap", key), ("klaar", done.ToString()));
    }

    /// <summary>The mail of these persons lives on the new platform from now on (role Settings).</summary>
    public void MoveMail(IReadOnlyList<Person> persons) => SetMailOf(persons, MigrationSteps.Target(RunningPlan(Permission.Settings).Direction));

    /// <summary>
    /// Reads how big the mailboxes and files are on both platforms (usage reports, some days old). One platform that cannot
    /// be read leaves the other; returns what went wrong, or null.
    /// </summary>
    public async Task<string?> ReadMigrationSizesAsync(CancellationToken cancel = default)
    {
        RunningPlan(Permission.Manage);
        ReadMigration();
        var notes = new List<string>();
        async Task<MigrationSizes?> Read(string platform, Func<Task<MigrationSizes?>>? read, string notHere)
        {
            try
            {
                if (read is not null && await read() is { } sizes)
                {
                    if (sizes.Note is { } note)
                    {
                        notes.Add($"{platform}: {note}");
                    }

                    return sizes;
                }

                notes.Add($"{platform}: {notHere}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                notes.Add($"{platform}: {ex.Message}");
                Log.Warning("Groottes voor de migratie lezen mislukt: {Soort}", ex.GetType().Name);
            }

            return null;
        }

        var graph = Graph();
        var google = _factory?.Google(EffectiveSettings);
        var microsoft = Read(Platforms.Name(Platform.EntraId), graph is null ? null : () => graph.ReadUserSizesAsync(cancel), Texts.T["code.management-state-reporting.sign-in-to-microsoft-365"]);
        var workspace = Read(Platforms.Name(Platform.GoogleWorkspace), google is null ? null : () => google.ReadUserSizesAsync(cancel),
            Texts.T.Format("advice.part-off", Texts.T["setup.part.google-usage"]));
        var (m, g) = (await microsoft, await workspace);
        if (m is not null || g is not null)
        {
            _migrationSizes = new MigrationSizeReading(DateTimeOffset.Now, m ?? _migrationSizes?.Microsoft, g ?? _migrationSizes?.Google);
            Database.SaveDocument(MigrationSizeReading.Document, JsonSerializer.Serialize(_migrationSizes, MigrationJson));
        }

        Changed?.Invoke();
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private void RefuseMigration(Permission permission)
    {
        if (IsHistoric || !Can(permission))
        {
            throw new InvalidOperationException(Texts.T["migration.not-allowed"]);
        }
    }

    /// <summary>The running plan, for a change; refused without the role, on a date in the past, or when it has ended (then it
    /// can only be opened again).</summary>
    private MigrationPlan RunningPlan(Permission permission, bool ended = false)
    {
        RefuseMigration(permission);
        var plan = Migration ?? throw new InvalidOperationException(Texts.T["migration.none"]);
        return plan.EndedAt is null || ended ? plan : throw new InvalidOperationException(Texts.T["migration.ended"]);
    }

    private void ForEach(MigrationPlan plan, IReadOnlyList<Person> persons, Func<MigrationPerson, MigrationPerson> change, string description, params (string, string)[] parameters)
    {
        foreach (var p in persons)
        {
            plan = plan.With(p, change);
        }

        SaveMigration(plan);
        foreach (var p in persons)
        {
            LogMigration(p.Key, p.Name, description, tell: false, parameters);
        }

        Changed?.Invoke();
    }

    private void SaveMigration(MigrationPlan plan)
    {
        Database.SaveDocument(MigrationPlan.Document, JsonSerializer.Serialize(plan, MigrationJson));
        _migration = plan;
        _migrationRead = true;
    }

    private void LogMigration(string target, string name, string description, params (string Key, string Value)[] parameters) => LogMigration(target, name, description, tell: true, parameters);

    private void LogMigration(string target, string name, string description, bool tell, (string Key, string Value)[] parameters)
    {
        ChangeLog.Write(new LogEntry(DateTimeOffset.Now, User, Texts.T["menu.migratie"], "Moss365", "Migration", target, name, description,
            parameters.ToDictionary(p => p.Key, p => p.Value), nameof(ResultStatus.Succeeded), string.Empty));
        if (tell)
        {
            Changed?.Invoke();
        }
    }
}
