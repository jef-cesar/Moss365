using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Localization;
using Moss365.Core.Storage;

namespace Moss365.Core.Changes;

/// <summary>
/// How the platforms of a tenant hang together for the fields of a person (G5, U33): what Google follows, whether Entra
/// follows from Google, and whether a change also goes to a Google account that is a source of its own.
/// </summary>
public sealed record HybridContext(GoogleSource Google, bool EntraFollowsGoogle, IReadOnlyCollection<string> NotCarried)
{
    /// <summary>Side by side: write a changed field in Google too (a choice on the page, on by default).</summary>
    public bool AlsoGoogle { get; init; } = true;

    public static HybridContext Of(TenantSystems systems, InventoryData data, SourceSettings settings)
        => new(GooglePlans.Source(systems, data, settings), SourceOfTruth.EntraFollowsGoogle(systems, data, settings), settings.NotCarried);
}

/// <summary>
/// The fields of a person over every platform, each written once at its source (G5). A person has one name and one
/// department: with AD as the source a change goes to AD and the rest follows; side by side it goes to both sources in
/// one plan; where Entra gets its users from Google it goes to Google. A field that the synchronisation leaves out is
/// written on the platform itself.
/// </summary>
public static class HybridPlans
{
    /// <summary>The fields a person has on every platform: the name in the form and in Google.</summary>
    public static IReadOnlyList<(string Field, string Google)> Shared { get; } = new[]
    {
        (nameof(UserDesired.GivenName), GooglePlans.GivenName),
        (nameof(UserDesired.Surname), GooglePlans.FamilyName),
        (nameof(UserDesired.Department), GooglePlans.Department),
        (nameof(UserDesired.EmployeeId), GooglePlans.EmployeeId),
    };

    /// <summary>The fields of the form that Entra gets from Google for this person: written in Google, never in Entra. The
    /// display name and the sign-in name follow too, and cannot be written on their own.</summary>
    public static IReadOnlyCollection<string> FromGoogle(Person p, HybridContext hybrid)
        => hybrid.EntraFollowsGoogle && p.Google is not null && p.Entra is not null && !AttributePlans.ViaAd(p)
            ? Shared.Where(s => !hybrid.NotCarried.Contains(s.Google)).Select(s => s.Field).ToList()
            : Array.Empty<string>();

    /// <summary>What Entra makes itself from the values of Google.</summary>
    public static IReadOnlyList<string> Derived { get; } = new[] { nameof(UserDesired.DisplayName), nameof(UserDesired.Upn) };

    /// <summary>The fields of the form that this person's Google account can take: what does not follow.</summary>
    public static IReadOnlyList<string> InGoogle(Person p, HybridContext hybrid)
        => p.Google is null ? Array.Empty<string>() : Shared.Where(s => !GooglePlans.Followed(hybrid.Google).Contains(s.Google)).Select(s => s.Field).ToList();

    /// <summary>
    /// Splits the wanted values: what goes to AD or Entra, what goes to Google, and what cannot be written because it
    /// follows. Only what changes goes to Google.
    /// </summary>
    internal static (UserDesired Own, GoogleUserDesired? Google, IReadOnlyList<string> Notes) Split(Person p, UserDesired desired, HybridContext hybrid)
    {
        var now = UserDesired.Of(p);
        var own = desired.Copy();
        var notes = new List<string>();
        var fromGoogle = FromGoogle(p, hybrid);
        var takes = InGoogle(p, hybrid);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, name) in Shared)
        {
            if (AttributePlans.Value(desired, field) is not { } wanted || string.Equals(wanted.Trim(), (AttributePlans.Value(now, field) ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                continue;
            }

            // A value that cannot be: the planner of the own platform says so, and Google does not get it either
            if (!AttributePlans.ValidValue(field, wanted.Trim()))
            {
                if (fromGoogle.Contains(field))
                {
                    AttributePlans.SetValue(own, field, null);
                    notes.Add(Texts.T.Format("attribute.invalid", AttributePlans.FieldName(field)));
                }

                continue;
            }

            if (fromGoogle.Contains(field))
            {
                AttributePlans.SetValue(own, field, null);
                values[name] = wanted.Trim();
            }
            else if (takes.Contains(field) && (hybrid.AlsoGoogle || hybrid.Google.FollowsFrom is not null))
            {
                values[name] = wanted.Trim();
            }
        }

        if (fromGoogle.Count > 0)
        {
            foreach (var field in Derived)
            {
                if (AttributePlans.Value(desired, field) is { } wanted && !string.Equals(wanted.Trim(), (AttributePlans.Value(now, field) ?? string.Empty).Trim(), StringComparison.Ordinal))
                {
                    AttributePlans.SetValue(own, field, null);
                    notes.Add(Texts.T.Format("google.follows", AttributePlans.FieldName(field), Platforms.Name(Platform.GoogleWorkspace)));
                }
            }
        }

        string? V(string name) => values.GetValueOrDefault(name);
        return (own, values.Count == 0 ? null : new GoogleUserDesired(V(GooglePlans.GivenName), V(GooglePlans.FamilyName), Department: V(GooglePlans.Department), EmployeeId: V(GooglePlans.EmployeeId)), notes);
    }

    /// <summary>The platforms where a value for a field would be written now: every source of this person that has another
    /// one. A platform that follows gets it from its source.</summary>
    public static IReadOnlyList<Platform> Writes(Person p, string field, string value, HybridContext hybrid)
    {
        var list = new List<Platform>();
        var wanted = Spelled(value);
        var google = Shared.FirstOrDefault(s => s.Field == field).Google;
        var fromGoogle = FromGoogle(p, hybrid).Contains(field) || (Derived.Contains(field) && FromGoogle(p, hybrid).Count > 0);
        if (!fromGoogle && (p.Ad is not null || p.Entra is not null) && !string.Equals(wanted, AttributePlans.Value(UserDesired.Of(p), field) ?? string.Empty, StringComparison.Ordinal))
        {
            list.Add(AttributePlans.ViaAd(p) ? Platform.ActiveDirectory : Platform.EntraId);
        }

        if (google is not null && p.Google is { } g && InGoogle(p, hybrid).Contains(field) && !string.Equals(wanted, InGoogleNow(g, google), StringComparison.Ordinal))
        {
            list.Add(Platform.GoogleWorkspace);
        }

        return list;
    }

    /// <summary>One value for a field at every source of the person that has another one (G5: putting a difference right).</summary>
    public static PlanOutcome Align(InventoryData data, OrganisationConfig config, Person p, string field, string value, HybridContext hybrid)
    {
        var wanted = Spelled(value);
        if (field == nameof(UserDesired.Department) && config.SearchDepartment(wanted) is { } department)
        {
            wanted = department.Department;
        }

        var where = Writes(p, field, wanted, hybrid);
        if (where.Count == 0)
        {
            return PlanOutcome.Error(Texts.T.Format("differences.already", wanted));
        }

        var plan = new List<Change>();
        var errors = new List<string>();
        void Add(PlanOutcome o)
        {
            plan.AddRange(o.Plan);
            errors.AddRange(o.Errors);
        }

        if (where.Any(x => x != Platform.GoogleWorkspace))
        {
            var desired = new UserDesired();
            AttributePlans.SetValue(desired, field, wanted);
            Add(AttributePlans.User(data, config, p, desired));
        }

        if (where.Contains(Platform.GoogleWorkspace))
        {
            var name = Shared.First(s => s.Field == field).Google;
            string? V(string n) => n == name ? wanted : null;
            Add(GooglePlans.Edit(data, p.Google!, new GoogleUserDesired(V(GooglePlans.GivenName), V(GooglePlans.FamilyName), Department: V(GooglePlans.Department), EmployeeId: V(GooglePlans.EmployeeId)), hybrid.Google));
        }

        return new PlanOutcome(plan, errors);
    }

    /// <summary>Without superfluous spaces.</summary>
    private static string Spelled(string value) => string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string InGoogleNow(GoogleUser g, string name) => name switch
    {
        GooglePlans.GivenName => g.GivenName,
        GooglePlans.FamilyName => g.FamilyName,
        GooglePlans.Department => g.Department,
        _ => g.EmployeeId,
    };
}
