using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Storage;

namespace Moss365.Core.Migration;

/// <summary>How a step stands: seen by Moss365, ticked by hand, not needed, or open.</summary>
public enum MigrationStatus
{
    Open,
    Ticked,
    Seen,
    NotNeeded,
}

/// <summary>A step of the whole tenant: how it stands, a number where there is one, and where to do it.</summary>
public sealed record TenantStep(string Key, MigrationStatus Status, MigrationTick? Tick, string Count, string? Link, bool ByHand)
{
    public string Name => Texts.T["migration.tenant." + Key];
}

/// <summary>One person in the migration: the steps, the sizes, and what comes next.</summary>
public sealed record MigrationRow
{
    public required Person Person { get; init; }
    public MigrationWave? Wave { get; init; }
    public bool Stays { get; init; }
    public required IReadOnlyDictionary<MigrationStep, MigrationStatus> Steps { get; init; }
    public MigrationSize? From { get; init; }
    public MigrationSize? To { get; init; }

    public bool Done => Steps.Values.All(s => s != MigrationStatus.Open);
    public MigrationStep? Next => Steps.Where(s => s.Value == MigrationStatus.Open).Select(s => (MigrationStep?)s.Key).FirstOrDefault();
    public int CountDone => Steps.Values.Count(s => s != MigrationStatus.Open);
}

/// <summary>A group of the old platform and whether the new one has one with the same address.</summary>
public sealed record MigrationGroup(string Name, string Address, bool There);

/// <summary>Everything the page of the migration shows.</summary>
public sealed record MigrationState(MigrationPlan Plan, IReadOnlyList<MigrationRow> Rows, IReadOnlyList<TenantStep> Tenant, IReadOnlyList<MigrationGroup> Groups)
{
    /// <summary>The persons that move.</summary>
    public IReadOnlyList<MigrationRow> Moving => Rows.Where(r => !r.Stays).ToList();
}

/// <summary>
/// Follows the move of a tenant between Google Workspace and Microsoft 365 (G5): what is seen in the reading, what was
/// ticked, and what is next, per person and for the tenant. Moss365 copies no mail and no files.
/// </summary>
public static class MigrationSteps
{
    /// <summary>The steps of the tenant, in order; the ones that Moss365 can see are ticked by itself.</summary>
    public static IReadOnlyList<string> Tenant { get; } = new[] { "domain", "accounts", "coexistence", "mail-tool", "groups", "files-tool", "mx", "default", "cleanup" };

    public static IReadOnlyList<MigrationStep> Person { get; } = Enum.GetValues<MigrationStep>();

    /// <summary>What a person can tick: what Moss365 cannot see for sure.</summary>
    public static bool ByHand(MigrationStep step) => step is not (MigrationStep.Account or MigrationStep.MailLocation);

    public static string Name(MigrationStep step) => Texts.T["migration.step." + step.ToString().ToLowerInvariant()];

    public static string Name(MigrationDirection direction) => Texts.T["migration.direction." + direction.ToString().ToLowerInvariant()];

    public static string Name(MigrationStatus status) => Texts.T["migration.status." + status.ToString().ToLowerInvariant()];

    /// <summary>What to do for a step of the tenant, in this direction.</summary>
    public static string Help(string key, MigrationDirection direction)
        => Texts.T.Text($"migration.tenant.{key}.help.{direction.ToString().ToLowerInvariant()}", Texts.T.Text($"migration.tenant.{key}.help", string.Empty));

    public static MailSystem Target(MigrationDirection direction) => direction == MigrationDirection.ToGoogle ? MailSystem.Gmail : MailSystem.ExchangeOnline;

    /// <summary>Where the mail of who has not moved counts at the start: the default as chosen, unless nothing was chosen or it
    /// was already the new platform (then everyone would seem to have moved).</summary>
    public static MailSystem StartDefault(MigrationDirection direction, MailLocationSettings mail)
        => mail.Default != MailSystem.Unknown && mail.Default != Target(direction) ? mail.Default
            : direction == MigrationDirection.ToGoogle ? MailSystem.ExchangeOnline : MailSystem.Gmail;

    public static Platform FromPlatform(MigrationDirection direction) => direction == MigrationDirection.ToGoogle ? Platform.EntraId : Platform.GoogleWorkspace;

    public static Platform ToPlatform(MigrationDirection direction) => direction == MigrationDirection.ToGoogle ? Platform.GoogleWorkspace : Platform.EntraId;

    /// <summary>The page of the maker for a step of the tenant, or a page of Moss365.</summary>
    public static string? Link(string key, MigrationDirection direction) => (key, direction) switch
    {
        ("domain", MigrationDirection.ToMicrosoft365) => "https://learn.microsoft.com/en-us/microsoft-365/domains/add-domain",
        ("domain", _) => "https://knowledge.workspace.google.com/admin/domains/verify-your-domain-for-google-workspace",
        ("coexistence" or "mail-tool", MigrationDirection.ToMicrosoft365) => "https://learn.microsoft.com/en-us/exchange/mailbox-migration/perform-g-suite-migration",
        ("coexistence", _) => "https://knowledge.workspace.google.com/admin/gmail/advanced/email-routing-and-delivery-options-for-google-workspace",
        ("mail-tool", _) => "https://knowledge.workspace.google.com/admin/migrate/use-default-data-import-for-exchange-online",
        ("files-tool", MigrationDirection.ToMicrosoft365) => "https://learn.microsoft.com/en-us/sharepointmigration/mm-google-overview",
        ("files-tool", _) => "https://knowledge.workspace.google.com/admin/migrate/about-migrating-files-from-onedrive",
        ("accounts", _) => "vergelijk",
        ("mx" or "default", _) => "postlocatie",
        ("groups", MigrationDirection.ToMicrosoft365) => "groepen/nieuw",
        ("groups", _) => "google-groepen",
        _ => null,
    };

    /// <summary>The tenant has both platforms.</summary>
    public static bool Fits(TenantSystems systems) => systems.HasMicrosoft365() && systems.HasGoogle();

    public static MigrationState Compute(MigrationPlan plan, InventoryData data, TenantSystems systems, MailLocationSettings mail, MigrationSizeReading? sizes)
    {
        var toGoogle = plan.Direction == MigrationDirection.ToGoogle;
        var target = Target(plan.Direction);
        var from = Index(toGoogle ? sizes?.Microsoft : sizes?.Google);
        var to = Index(toGoogle ? sizes?.Google : sizes?.Microsoft);
        var waves = plan.Waves.ToDictionary(w => w.Id, StringComparer.Ordinal);
        // The licences of Google are only known with their part on; those of Entra come with the users
        var googleLicences = data.GoogleLicences.Select(l => l.UserEmail).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entraLicences = data.EntraUsers.Any(u => u.Licences.Count > 0);
        var rows = new List<MigrationRow>();
        foreach (var p in data.Persons)
        {
            var kept = plan.Of(p);
            if (p.IsGuest || !(PersonDifferences.IsActive(p, FromPlatform(plan.Direction)) || kept.Wave.Length > 0 || kept.Ticks.Count > 0 || kept.Stays))
            {
                continue;
            }

            var size = Size(p, from, !toGoogle);
            bool Seen(MigrationStep step) => step switch
            {
                MigrationStep.Account => PersonDifferences.IsActive(p, ToPlatform(plan.Direction)),
                MigrationStep.Licence => toGoogle ? p.Google is { } g && googleLicences.Contains(g.PrimaryEmail) : entraLicences && p.Entra?.Licences.Count > 0,
                MigrationStep.MailLocation => MailLocations.Of(p, mail, systems).System == target,
                _ => false,
            };
            rows.Add(new MigrationRow
            {
                Person = p,
                Wave = waves.GetValueOrDefault(kept.Wave),
                Stays = kept.Stays,
                From = size,
                To = Size(p, to, toGoogle),
                Steps = Person.ToDictionary(s => s, s => Seen(s) ? MigrationStatus.Seen
                    : s == MigrationStep.Files && size?.FilesMb == 0 ? MigrationStatus.NotNeeded
                    : ByHand(s) && kept.Ticks.ContainsKey(s) ? MigrationStatus.Ticked
                    : MigrationStatus.Open),
            });
        }

        rows = rows.OrderBy(r => r.Person.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var groups = Groups(plan.Direction, data);
        return new MigrationState(plan, rows, TenantSteps(plan, rows.Where(r => !r.Stays).ToList(), groups, data, systems, mail), groups);
    }

    private static Dictionary<string, MigrationSize> Index(MigrationSizes? sizes)
    {
        var index = new Dictionary<string, MigrationSize>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sizes?.Sizes ?? Array.Empty<MigrationSize>())
        {
            index[s.Address] = s;
        }

        return index;
    }

    private static MigrationSize? Size(Person p, Dictionary<string, MigrationSize> index, bool inGoogle)
        => (inGoogle ? new[] { p.Google?.PrimaryEmail } : new[] { p.Entra?.UserPrincipalName, p.Entra?.Mail })
            .Where(a => !string.IsNullOrEmpty(a)).Select(a => index.GetValueOrDefault(a!)).FirstOrDefault(s => s is not null);

    private static IReadOnlyList<MigrationGroup> Groups(MigrationDirection direction, InventoryData data)
    {
        var microsoft = data.CloudGroups.Values.Where(g => !string.IsNullOrWhiteSpace(g.Mail)).Select(g => (g.DisplayName, Address: g.Mail))
            .Concat(data.ExoGroups.Select(g => (g.DisplayName, Address: g.Smtp))).Where(g => !string.IsNullOrWhiteSpace(g.Address))
            .DistinctBy(g => g.Address.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
        var google = data.GoogleGroups.Select(g => (DisplayName: g.Name, Address: g.Email)).ToList();
        var (from, to) = direction == MigrationDirection.ToGoogle ? (microsoft, google) : (google, microsoft);
        var there = to.Select(g => g.Address.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return from.Select(g => new MigrationGroup(g.DisplayName, g.Address, there.Contains(g.Address.Trim())))
            .OrderBy(g => g.There).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static IReadOnlyList<TenantStep> TenantSteps(MigrationPlan plan, IReadOnlyList<MigrationRow> moving, IReadOnlyList<MigrationGroup> groups, InventoryData data,
        TenantSystems systems, MailLocationSettings mail)
    {
        var toGoogle = plan.Direction == MigrationDirection.ToGoogle;
        var target = Target(plan.Direction);

        // The domains of who moves, and those the new platform already uses for an account
        static HashSet<string> Domains(IEnumerable<string?> addresses)
            => addresses.Select(MailLocations.DomainOf).Where(d => d is not null).Select(d => d!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needed = Domains(moving.Select(r => toGoogle ? MailLocations.AddressOf(r.Person) : r.Person.Google?.PrimaryEmail));
        needed.RemoveWhere(d => d.EndsWith(".onmicrosoft.com", StringComparison.OrdinalIgnoreCase));
        var used = Domains(toGoogle ? data.GoogleUsers.Select(u => (string?)u.PrimaryEmail) : data.EntraUsers.Where(u => !u.IsGuest).Select(u => (string?)u.UserPrincipalName));
        var accounts = moving.Count(r => r.Steps[MigrationStep.Account] == MigrationStatus.Seen);
        var routes = mail.Routes.Where(r => r.Error is null).ToList();
        var moved = routes.Count(r => r.System == target);
        var copied = groups.Count(g => g.There);
        var (mailDone, filesDone) = (moving.Count(r => r.Steps[MigrationStep.Mail] != MigrationStatus.Open), moving.Count(r => r.Steps[MigrationStep.Files] != MigrationStatus.Open));

        TenantStep Step(string key, bool seen, string count = "", bool byHand = true)
        {
            var tick = plan.Tenant.GetValueOrDefault(key);
            return new TenantStep(key, seen ? MigrationStatus.Seen : byHand && tick is not null ? MigrationStatus.Ticked : MigrationStatus.Open, seen || !byHand ? null : tick, count, Link(key, plan.Direction), byHand && !seen);
        }

        static string Of(int done, int all) => all == 0 ? string.Empty : $"{done} / {all}";
        return Tenant.Select(key => key switch
        {
            "domain" => Step(key, needed.Count > 0 && needed.IsSubsetOf(used), Of(needed.Count(used.Contains), needed.Count)),
            "accounts" => Step(key, moving.Count > 0 && accounts == moving.Count, Of(accounts, moving.Count), byHand: false),
            // Not every group moves: the rest can be ticked
            "groups" => Step(key, groups.Count > 0 && copied == groups.Count, Of(copied, groups.Count)),
            "mail-tool" => Step(key, moving.Count > 0 && mailDone == moving.Count, Of(mailDone, moving.Count)),
            "files-tool" => Step(key, moving.Count > 0 && filesDone == moving.Count, Of(filesDone, moving.Count)),
            "mx" => Step(key, routes.Count > 0 && moved == routes.Count, Of(moved, routes.Count), byHand: false),
            "default" => Step(key, mail.Default == target, MailLocations.Name(MailLocations.DefaultOf(mail, systems)), byHand: false),
            _ => Step(key, seen: false),
        }).ToList();
    }

    /// <summary>
    /// What is worth a warning before the mail of these persons is said to live on the new platform: no account there yet, or
    /// the mail was not copied.
    /// </summary>
    public static string? Warning(IEnumerable<MigrationRow> rows)
    {
        var list = rows.ToList();
        var noAccount = list.Count(r => r.Steps[MigrationStep.Account] == MigrationStatus.Open);
        var noMail = list.Count(r => r.Steps[MigrationStep.Mail] == MigrationStatus.Open);
        return noAccount + noMail == 0 ? null : Texts.T.Format("migration.warning", noAccount, noMail);
    }
}
