using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;

namespace Moss365.Core.Changes;

/// <summary>What a new user needs to know of Google Workspace (G3): where its users and groups come from, the domains, the
/// parts that are on and the groups of the person to take over from.</summary>
public sealed record GoogleOnboardingContext
{
    public GoogleSource Source { get; init; } = GoogleSource.Itself;
    public Platform? GroupsFollow { get; init; }

    /// <summary>Entra gets its users from Google (G5): a new person is made there, never in Entra.</summary>
    public bool EntraFollows { get; init; }
    public IReadOnlyList<string> Domains { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Parts { get; init; } = Array.Empty<string>();
    public IReadOnlyList<GoogleMembership>? MirrorGroups { get; init; }
    public string? MirrorNote { get; init; }
}

/// <summary>
/// A new person over every platform in one plan (G3, U36): the account in the source (AD or Entra) as before, and in
/// Google Workspace too where Google keeps its own users. Where Google follows from another platform the synchronisation
/// makes the account, and Moss365 makes none. The same first password, only in the plan.
/// </summary>
public static class OnboardingPlans
{
    public static NewUserProposal WithGoogle(NewUserProposal proposal, InventoryData data, OrganisationConfig config, NewUserRequest request, GoogleOnboardingContext google)
    {
        if (google.EntraFollows && proposal.Now.Any(w => w.ChangeAction == ChangeAction.GraphCreateUser))
        {
            return proposal with { Errors = proposal.Errors.Append(Texts.T["new-user.entra.follows"]).ToList() };
        }

        if (google.Source.FollowsFrom is { } from)
        {
            return proposal with { Warnings = proposal.Warnings.Append(Texts.T.Format("new-user.google.follows", Platforms.Name(from))).ToList() };
        }

        var create = proposal.Now.FirstOrDefault(w => w.ChangeAction is ChangeAction.AdCreateUser or ChangeAction.GraphCreateUser);
        if (!request.InGoogle || create is null)
        {
            return proposal;
        }

        var profile = JobProfiles.Find(config, request.JobProfile);
        var department = string.IsNullOrWhiteSpace(request.Department) ? profile?.Department ?? string.Empty : request.Department;
        var made = GooglePlans.NewUser(data, config, new GoogleNewUserRequest
        {
            GivenName = request.GivenName,
            FamilyName = request.Surname,
            Domain = request.GoogleDomain ?? string.Empty,
            OrgUnitPath = !string.IsNullOrWhiteSpace(request.GoogleOrgUnit) ? request.GoogleOrgUnit : profile?.GoogleOrgUnit is { Length: > 0 } ou ? ou : "/",
            Department = config.SearchDepartment(department)?.Department ?? department,
        }, google.Domains, google.Source, proposal.Password, local: proposal.Upn.Split('@')[0], after: create.Id);
        var errors = proposal.Errors.Concat(made.Errors).ToList();
        var warnings = proposal.Warnings.Concat(made.Warnings).ToList();
        if (!made.CanBeExecuted)
        {
            return proposal with { Errors = errors, Warnings = warnings };
        }

        var now = proposal.Now.Concat(made.Plan).ToList();
        var account = made.Plan[0];
        void Add(PlanOutcome o)
        {
            now.AddRange(o.Plan.Select(w => w.After(account.Id)));
            warnings.AddRange(o.Errors);
        }

        Add(Groups(data, profile, request.Mirror, made.Email, google));

        if (request.GoogleLicence is { Length: > 0 } licence && licence.Split('|') is [var product, var sku])
        {
            Add(GoogleGroupPlans.AssignLicence(data, new GoogleUser { PrimaryEmail = made.Email }, product, sku, google.Parts));
        }

        return proposal with { Errors = errors, Warnings = warnings, Now = now };
    }

    /// <summary>The groups in Google of the job profile and of the person to take over from; always as an ordinary member.
    /// Also for a new user that only comes in Google (U46).</summary>
    public static PlanOutcome Groups(InventoryData data, JobProfile? profile, Person? mirror, string email, GoogleOnboardingContext google)
    {
        var plan = new List<Change>();
        var notes = new List<string>();
        var groups = new Dictionary<string, GoogleGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in profile?.GoogleGroups ?? new List<string>())
        {
            if (data.GoogleGroups.FirstOrDefault(g => string.Equals(g.Email, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } g)
            {
                groups[g.Email] = g;
            }
            else
            {
                notes.Add(Texts.T.Format("code.cloud-user-plans.group-not-found-skipped", name));
            }
        }

        foreach (var m in google.MirrorGroups ?? Array.Empty<GoogleMembership>())
        {
            groups[m.Group.Email] = m.Group;
        }

        if (mirror?.Google is not null && google.GroupsFollow is null && google.MirrorGroups is null)
        {
            notes.Add(Texts.T.Format("offboarding.google.groups-not-read", google.MirrorNote ?? Texts.T["google.not-available"]));
        }

        if (groups.Count > 0 && google.GroupsFollow is { } groupsFrom)
        {
            notes.Add(Texts.T.Format("google.group.members-follow", Platforms.Name(groupsFrom)));
            return PlanOutcome.Of(plan, notes);
        }

        foreach (var outcome in groups.Values.OrderBy(g => g.Email, StringComparer.OrdinalIgnoreCase)
                     .Select(g => GoogleGroupPlans.AddMember(data, g, email, GoogleGroupPlans.Member, null, google.Domains, null)))
        {
            plan.AddRange(outcome.Plan);
            notes.AddRange(outcome.Errors);
        }

        return PlanOutcome.Of(plan, notes);
    }
}
