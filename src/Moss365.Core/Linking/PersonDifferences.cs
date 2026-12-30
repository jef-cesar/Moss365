using Moss365.Core.Analysis;
using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Security;
using Moss365.Core.Storage;

namespace Moss365.Core.Linking;

public enum PersonDifferenceKind
{
    /// <summary>Off at the source and still on elsewhere, or the other way round.</summary>
    Status,

    /// <summary>An account that should have a counterpart by the synchronisation and has none.</summary>
    NoCounterpart,

    /// <summary>The mail is said to live where the person has no working account.</summary>
    Mailbox,

    /// <summary>Another name, department, ...</summary>
    Field,
}

/// <summary>One difference of a person between the platforms (G5).</summary>
public sealed record PersonDifference
{
    public required Person Person { get; init; }
    public required PersonDifferenceKind Kind { get; init; }

    /// <summary>A fixed name, the same in every language: the field of <see cref="UserDesired"/> where there is one.</summary>
    public required string Field { get; init; }

    /// <summary>The value per platform, only for the platforms where the person has an account.</summary>
    public required IReadOnlyDictionary<Platform, string> Values { get; init; }

    /// <summary>The platform whose value counts: the source, or the first one that has a value.</summary>
    public Platform? Right { get; init; }
    public string Explanation { get; init; } = string.Empty;

    /// <summary>Moss365 can put it right with a plan.</summary>
    public bool CanFix { get; init; }

    public string Key => $"{Person.Key}|{Kind}|{Field}";
    public string RightValue => Right is { } p ? Values.GetValueOrDefault(p, string.Empty) : string.Empty;
    public string FieldText => AdEntraComparison.AttributeText(Field);
    public string KindText => PersonDifferences.KindName(Kind);
}

/// <summary>
/// A person over every platform of the tenant (G5): who is where, off in one and still on in another, another name or
/// department, no counterpart where the synchronisation should have made one, and mail that is said to live where the
/// person has no account. The source of truth (U33) decides which value counts.
/// </summary>
public static class PersonDifferences
{
    private sealed record Compared(string Field, Func<AdUser, string>? Ad, Func<EntraUser, string>? Entra, Func<GoogleUser, string>? Google, bool Fixable = true);

    // The address and the sign-in name are not put right from here: they decide how someone signs in and gets mail
    private static readonly Compared[] Fields =
    {
        new(nameof(UserDesired.GivenName), a => a.GivenName, e => e.GivenName, g => g.GivenName),
        new(nameof(UserDesired.Surname), a => a.Surname, e => e.Surname, g => g.FamilyName),
        new(nameof(UserDesired.DisplayName), a => a.DisplayName, e => e.DisplayName, null),
        new(nameof(UserDesired.Department), a => a.Department, e => e.Department, g => g.Department),
        new(nameof(UserDesired.EmployeeId), a => a.EmployeeId, e => e.EmployeeId, g => g.EmployeeId),
        new(nameof(UserDesired.JobTitle), a => a.Title, e => e.JobTitle, null),
        new(nameof(UserDesired.Company), a => a.Company, e => e.CompanyName, null),
        new(nameof(UserDesired.Office), a => a.Office, e => e.OfficeLocation, null),
        new("UPN", a => a.UserPrincipalName, e => e.UserPrincipalName, null, Fixable: false),
        new("Mail", a => a.EmailAddress, e => e.Mail, null, Fixable: false),
    };

    public static string KindName(PersonDifferenceKind kind) => Texts.T["differences.kind." + kind.ToString().ToLowerInvariant()];

    /// <summary>The platforms where the person has an account.</summary>
    public static IReadOnlyList<Platform> PlatformsOf(Person p)
    {
        var list = new List<Platform>(3);
        if (p.Ad is not null) list.Add(Platform.ActiveDirectory);
        if (p.Entra is not null) list.Add(Platform.EntraId);
        if (p.Google is not null) list.Add(Platform.GoogleWorkspace);
        return list;
    }

    /// <summary>A person on a fixed set of platforms, as a key: "AD + Entra ID + Google Workspace".</summary>
    public static string PresenceOf(Person p) => string.Join(" + ", PlatformsOf(p).Select(Platforms.Short));

    /// <summary>How many persons are on which platforms (guests left out), the largest group first.</summary>
    public static IReadOnlyList<(string Presence, IReadOnlyList<Platform> Platforms, int Count, int Active)> Presence(InventoryData data)
        => data.Persons.Where(p => !p.IsGuest)
            .GroupBy(PresenceOf)
            .Select(g => (g.Key, PlatformsOf(g.First()), g.Count(), g.Count(Active)))
            .OrderByDescending(g => g.Item3)
            .ToList();

    /// <summary>The person can sign in on at least one platform.</summary>
    public static bool Active(Person p) => PlatformsOf(p).Any(x => IsActive(p, x));

    public static bool IsActive(Person p, Platform platform) => platform switch
    {
        Platform.ActiveDirectory => p.Ad?.Enabled == true,
        Platform.EntraId => p.Entra?.AccountEnabled == true,
        Platform.GoogleWorkspace => p.Google is { Suspended: false, Archived: false },
        _ => false,
    };

    /// <summary>Every difference, the riskiest kind first. Compared are only platforms that were read.</summary>
    public static IReadOnlyList<PersonDifference> Compare(InventoryData data, OrganisationConfig config, TenantSystems systems, SourceSettings settings, MailLocationSettings mail)
    {
        var read = new List<Platform>();
        if (systems.HasAd() && data.HasAd) read.Add(Platform.ActiveDirectory);
        if (systems.HasMicrosoft365() && data.HasEntra) read.Add(Platform.EntraId);
        if (systems.HasGoogle() && data.GoogleUsers.Count > 0) read.Add(Platform.GoogleWorkspace);
        if (read.Count < 2)
        {
            return Array.Empty<PersonDifference>();
        }

        var chains = SourceOfTruth.Chains(TruthKind.Users, systems, data, settings);
        var order = chains.SelectMany(c => c).ToList();
        var hybrid = HybridContext.Of(systems, data, settings);
        // A field that a platform never gave (not read yet in an older snapshot, or not used there) is no difference
        var known = Fields.ToDictionary(f => f.Field, f => new HashSet<Platform>(read.Where(p => p switch
        {
            Platform.ActiveDirectory => f.Ad is { } ad && data.AdUsers.Any(u => !string.IsNullOrWhiteSpace(ad(u))),
            Platform.EntraId => f.Entra is { } entra && data.EntraUsers.Any(u => !string.IsNullOrWhiteSpace(entra(u))),
            _ => f.Google is { } google && data.GoogleUsers.Any(u => !string.IsNullOrWhiteSpace(google(u))),
        })), StringComparer.Ordinal);
        var licencesKnown = data.EntraUsers.Any(u => u.Licences.Count > 0);
        var output = new List<PersonDifference>();
        foreach (var p in data.Persons)
        {
            if (p.IsGuest)
            {
                continue;
            }

            var on = order.Where(x => PlatformsOf(p).Contains(x)).ToList();
            if (on.Count > 1)
            {
                AddStatus(output, p, on, hybrid);
                AddFields(output, p, on, known, hybrid);
            }

            AddCounterpart(output, data, config, p, chains, read);
            AddMailbox(output, p, mail, systems, licencesKnown);
        }

        return output.OrderBy(d => d.Kind).ThenBy(d => d.Person.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void AddStatus(List<PersonDifference> output, Person p, List<Platform> on, HybridContext hybrid)
    {
        var active = on.Where(x => IsActive(p, x)).ToList();
        if (active.Count == 0 || active.Count == on.Count)
        {
            return;
        }

        var offAtSource = !IsActive(p, on[0]);
        output.Add(new PersonDifference
        {
            Person = p,
            Kind = PersonDifferenceKind.Status,
            Field = "Enabled",
            Values = on.ToDictionary(x => x, x => IsActive(p, x) ? Texts.T["device.enabled"] : Texts.T["device.disabled"]),
            Right = on[0],
            Explanation = offAtSource
                ? Texts.T.Format("differences.status.still-on", Platforms.Name(on[0]), string.Join(", ", active.Select(Platforms.Name)))
                : Texts.T.Format("differences.status.off", string.Join(", ", on.Except(active).Select(Platforms.Name)), Platforms.Name(on[0])),
            CanFix = offAtSource && active.Any(x => CanBlock(p, x, hybrid)),
        });
    }

    /// <summary>Blocking on this platform works: a cloud account in Entra or Google that does not follow another one.</summary>
    private static bool CanBlock(Person p, Platform platform, HybridContext hybrid) => platform switch
    {
        Platform.EntraId => p.Entra?.OnPremisesSyncEnabled == false && !(hybrid.EntraFollowsGoogle && p.Google is not null),
        Platform.GoogleWorkspace => p.Google is { Archived: false } && !GooglePlans.Followed(hybrid.Google).Contains(GooglePlans.Suspended),
        _ => false,
    };

    private static void AddFields(List<PersonDifference> output, Person p, List<Platform> on, IReadOnlyDictionary<string, HashSet<Platform>> known, HybridContext hybrid)
    {
        foreach (var f in Fields)
        {
            var values = new Dictionary<Platform, string>();
            foreach (var x in on.Where(known[f.Field].Contains))
            {
                values[x] = x switch
                {
                    Platform.ActiveDirectory => f.Ad!(p.Ad!),
                    Platform.EntraId => f.Entra!(p.Entra!),
                    _ => f.Google!(p.Google!),
                };
            }

            // Entra and Google drop spaces before and after: that is no real difference
            if (values.Values.Select(v => v.Trim()).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var right = values.Keys.FirstOrDefault(x => values[x].Trim().Length > 0);
            var fix = f.Fixable && HybridPlans.Writes(p, f.Field, values[right], hybrid).Count > 0;
            output.Add(new PersonDifference
            {
                Person = p,
                Kind = PersonDifferenceKind.Field,
                Field = f.Field,
                Values = values,
                Right = right,
                CanFix = fix,
                Explanation = values.Values.Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2 ? Texts.T["code.ad-entra-comparison.only-upper-and-lower-case"]
                    : f.Fixable && !fix ? Texts.T.Format("differences.field.follows", Platforms.Name(right))
                    : string.Empty,
            });
        }
    }

    private static void AddCounterpart(List<PersonDifference> output, InventoryData data, OrganisationConfig config, Person p, IReadOnlyList<IReadOnlyList<Platform>> chains, List<Platform> read)
    {
        foreach (var chain in chains.Where(c => c.Count > 1))
        {
            var source = chain[0];
            foreach (var follower in chain.Skip(1).Where(read.Contains))
            {
                var there = PlatformsOf(p);
                string? why = null;
                if (there.Contains(source) && !there.Contains(follower) && IsActive(p, source))
                {
                    if (follower == Platform.EntraId && source == Platform.ActiveDirectory)
                    {
                        why = config.SynchronisedOus.Count == 0 || DnHelp.FallsUnder(p.Ad!.OuPath, config.SynchronisedOus) ? AdEntraComparison.ReasonMissing(p.Ad!) : null;
                    }
                    else
                    {
                        why = Texts.T.Format("differences.missing", Platforms.Name(follower));
                    }
                }
                else if (!there.Contains(source) && there.Contains(follower) && IsActive(p, follower)
                         && (follower != Platform.EntraId || source != Platform.ActiveDirectory || p.Entra!.OnPremisesSyncEnabled))
                {
                    // A cloud account next to Entra Connect is normal; one that says it is synchronised and has no AD account is not
                    why = Texts.T.Format("differences.orphan", Platforms.Name(source));
                }

                if (why is not null && read.Contains(source))
                {
                    output.Add(new PersonDifference
                    {
                        Person = p,
                        Kind = PersonDifferenceKind.NoCounterpart,
                        Field = "Account:" + follower,
                        Values = there.ToDictionary(x => x, x => AccountName(p, x)),
                        Explanation = why,
                    });
                }
            }
        }
    }

    private static string AccountName(Person p, Platform platform) => platform switch
    {
        Platform.ActiveDirectory => p.Ad!.SamAccountName,
        Platform.EntraId => p.Entra!.UserPrincipalName,
        _ => p.Google!.PrimaryEmail,
    };

    private static void AddMailbox(List<PersonDifference> output, Person p, MailLocationSettings mail, TenantSystems systems, bool licencesKnown)
    {
        if (!Active(p) || (p.Entra is null && p.Google is null))
        {
            return;
        }

        var (system, _) = MailLocations.Of(p, mail, systems);
        Platform? needs = system switch
        {
            MailSystem.ExchangeOnline => Platform.EntraId,
            MailSystem.Gmail => Platform.GoogleWorkspace,
            MailSystem.ExchangeOnPremises => Platform.ActiveDirectory,
            _ => null,
        };
        if (needs is not { } platform)
        {
            return;
        }

        var why = !IsActive(p, platform) ? Texts.T.Format("differences.mailbox.no-account", MailLocations.Name(system), Platforms.Name(platform))
            : system == MailSystem.ExchangeOnline && licencesKnown && p.Entra!.Licences.Count == 0 && IsActive(p, Platform.GoogleWorkspace) ? Texts.T["differences.mailbox.no-licence"]
            : null;
        if (why is not null)
        {
            output.Add(new PersonDifference
            {
                Person = p,
                Kind = PersonDifferenceKind.Mailbox,
                Field = "Mailbox",
                Values = PlatformsOf(p).ToDictionary(x => x, x => IsActive(p, x) ? Texts.T["device.enabled"] : Texts.T["device.disabled"]),
                Explanation = why,
            });
        }
    }

    /// <summary>
    /// Puts a difference right: a field gets <paramref name="value"/> (the value that counts when null) at every source
    /// that has another one; an account that is off at its source is blocked where it is still on. Never unblocks.
    /// </summary>
    public static PlanOutcome Fix(InventoryData data, OrganisationConfig config, PersonDifference d, HybridContext hybrid, string? value = null)
    {
        if (d.Kind == PersonDifferenceKind.Field && Fields.Any(f => f.Field == d.Field && f.Fixable))
        {
            return HybridPlans.Align(data, config, d.Person, d.Field, value ?? d.RightValue, hybrid);
        }

        if (d.Kind == PersonDifferenceKind.Status && d.CanFix)
        {
            var plan = new List<Change>();
            if (IsActive(d.Person, Platform.EntraId) && CanBlock(d.Person, Platform.EntraId, hybrid))
            {
                plan.Add(CompromisedAccount.BlockInEntra(d.Person));
            }

            if (IsActive(d.Person, Platform.GoogleWorkspace) && CanBlock(d.Person, Platform.GoogleWorkspace, hybrid))
            {
                plan.AddRange(GooglePlans.Edit(data, d.Person.Google!, new GoogleUserDesired(Suspended: true), hybrid.Google).Plan);
            }

            return PlanOutcome.Of(plan);
        }

        return PlanOutcome.Error(Texts.T.Format("code.attribute-plans.the-app-cannot-correct", d.FieldText));
    }

    /// <summary>Several differences in one plan, each with the value that counts; two of the same account become two steps.</summary>
    public static PlanOutcome Fix(InventoryData data, OrganisationConfig config, IEnumerable<PersonDifference> differences, HybridContext hybrid)
    {
        var plan = new List<Change>();
        var errors = new List<string>();
        foreach (var d in differences)
        {
            var outcome = Fix(data, config, d, hybrid);
            plan.AddRange(outcome.Plan);
            errors.AddRange(outcome.Errors.Select(e => $"{d.Person.Name}: {e}"));
        }

        return new PlanOutcome(plan, errors);
    }
}
