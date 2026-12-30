using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Security;

namespace Moss365.Core.Google;

/// <summary>
/// The advice of the Google checks that Google lets a program carry out (G4), as plans: a group no longer open to
/// everyone, forwarding outside off, an app that loses its access. 2-Step Verification, DKIM, admin roles and the settings
/// of the Admin console have no such way: their advice says where to change them.
/// </summary>
public static class GoogleAdvice
{
    public const string GroupJoin = "google-group-join";
    public const string GroupView = "google-group-view";
    public const string GroupExternal = "google-group-external";
    public const string ForwardOff = "google-forward-off";
    public const string FilterOff = "google-filter-off";
    public const string RevokeApp = "google-app-revoke";

    public static IReadOnlyList<string> Fixes { get; } = new[] { GroupJoin, GroupView, GroupExternal, ForwardOff, FilterOff, RevokeApp };

    /// <summary>The most people in one plan that takes back the access of an app.</summary>
    public const int MaxRevoke = 200;

    /// <summary>Guided (U16): what people notice right away is one line per plan. Closing a group to unknown people on the
    /// internet is not.</summary>
    public static bool Guided(string? fix) => fix is GroupExternal or ForwardOff or FilterOff or RevokeApp;

    /// <summary>The address a filter forwards to.</summary>
    public static string ForwardOf(GmailFilter filter)
    {
        try
        {
            using var json = JsonDocument.Parse(filter.Json);
            return json.RootElement.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("forward", out var f)
                ? f.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>The plan for one line with a fix of this class (null when the fix is not one of them).</summary>
    public static PlanOutcome? Plan(CheckRow row, InventoryData data, AdviceContext? context)
    {
        if (row.Fix is not { } fix || !Fixes.Contains(fix))
        {
            return null;
        }

        var parts = context?.Config.PermissionParts ?? new List<string>();
        string P(string k) => row.FixData?.GetValueOrDefault(k) ?? string.Empty;
        GoogleUser? User(string address) => data.GoogleUsers.FirstOrDefault(u => string.Equals(u.PrimaryEmail, address, StringComparison.OrdinalIgnoreCase));

        switch (fix)
        {
            case GroupJoin or GroupView or GroupExternal:
            {
                if (data.GoogleGroups.FirstOrDefault(g => string.Equals(g.Email, P("groep"), StringComparison.OrdinalIgnoreCase)) is not { } group)
                {
                    return PlanOutcome.Error(Texts.T.Format("advice.solve.not-found", P("groep")));
                }

                return GoogleGroupPlans.Settings(group, fix switch
                {
                    GroupJoin => new GoogleGroupSettingsDesired(WhoCanJoin: "CAN_REQUEST_TO_JOIN"),
                    GroupView => new GoogleGroupSettingsDesired(WhoCanView: "ALL_IN_DOMAIN_CAN_VIEW"),
                    _ => new GoogleGroupSettingsDesired(AllowExternalMembers: false),
                }, parts);
            }

            case ForwardOff:
                if (GmailPlans.PartOff(parts) is { } forwardOff)
                {
                    return PlanOutcome.Error(forwardOff);
                }

                return User(P("gebruiker")) is { } from
                    ? GmailPlans.Forwarding(from, new GmailSettings(new GmailForwarding(true, P("adres"), P("disposition")), new GmailVacation(false, string.Empty, string.Empty, false, null, null),
                        Array.Empty<string>(), Array.Empty<GmailFilter>(), string.Empty, Array.Empty<string>()), string.Empty, GmailPlans.Dispositions[0], Array.Empty<string>())
                    : PlanOutcome.Error(Texts.T.Format("advice.solve.not-found", P("gebruiker")));

            case FilterOff:
                if (GmailPlans.PartOff(parts) is { } filterOff)
                {
                    return PlanOutcome.Error(filterOff);
                }

                return User(P("gebruiker")) is { } owner
                    ? PlanOutcome.Of(new[] { GmailPlans.RemoveFilter(owner, new GmailFilter(P("id"), P("json"), P("filter"), true)) })
                    : PlanOutcome.Error(Texts.T.Format("advice.solve.not-found", P("gebruiker")));

            default:
                return PlanOutcome.Of(P("gebruikers").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(MaxRevoke)
                    .Select(user => new Change
                    {
                        TargetSystem = TargetSystem.Google,
                        ChangeAction = ChangeAction.GoogleRevokeAppToken,
                        Target = user,
                        TargetName = User(user) is { Name.Length: > 0 } u ? u.Name : user,
                        Parameters = new(StringComparer.OrdinalIgnoreCase) { ["clientId"] = P("client"), ["app"] = P("app") },
                        Description = Texts.T.Format("google.plan.revoke-app", P("app"), user),
                        Warning = Texts.T["google.plan.revoke-app.warning"],
                    }));
        }
    }
}
