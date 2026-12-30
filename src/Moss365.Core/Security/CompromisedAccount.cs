using Moss365.Core.Analysis;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;

namespace Moss365.Core.Security;

/// <summary>What to look at next to the plan of a compromised account (read only).</summary>
public sealed record CompromisedFindings(IReadOnlyList<string> MfaMethods, IReadOnlyList<string> AdminRoles, bool Synced);

/// <summary>
/// A compromised account (R16): one plan that blocks the account in AD and in Entra, sets a new random password in AD
/// (change at the next sign-in; the password is kept nowhere and shown nowhere), revokes every sign-in session and
/// removes the account from privileged AD groups. A Google account (G5) is signed out everywhere, loses the access of
/// its apps and its recovery address and phone, gets a new password, and is suspended where Google keeps its own users;
/// where it follows from another platform the block above reaches it with the synchronisation. Nothing is deleted; you
/// choose the steps in the preview, and blocking and the groups can be undone from the change log.
/// </summary>
public static class CompromisedAccount
{
    public static PlanOutcome Plan(InventoryData data, Person person, string newPassword, GoogleSource? source = null)
    {
        var plan = new List<Change>();
        var name = person.Name;
        if (person.Ad is { } ad)
        {
            plan.Add(new Change
            {
                TargetSystem = TargetSystem.ActiveDirectory,
                ChangeAction = ChangeAction.AdDisableAccount,
                Target = ad.DistinguishedName,
                TargetName = name,
                Description = Texts.T["code.plan-builder.disable-ad-account"],
                CurrentValue = ad.Enabled ? Texts.T["device.enabled"] : Texts.T["code.plan-builder.already-disabled"],
                NewValue = Texts.T["device.disabled"],
                Selected = ad.Enabled,
            });
            plan.Add(new Change
            {
                TargetSystem = TargetSystem.ActiveDirectory,
                ChangeAction = ChangeAction.AdSetPassword,
                Target = ad.DistinguishedName,
                TargetName = name,
                Parameters = new(StringComparer.OrdinalIgnoreCase) { ["wijzigenBijAanmelding"] = "True" },
                Description = Texts.T["compromised.password"],
                Secret = newPassword,
            });
            foreach (var g in data.AdGroupsOf(person).Where(MirrorUser.IsPrivileged).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            {
                plan.Add(new Change
                {
                    TargetSystem = TargetSystem.ActiveDirectory,
                    ChangeAction = ChangeAction.AdRemoveGroupMember,
                    Target = ad.DistinguishedName,
                    TargetName = name,
                    Parameters = new(StringComparer.OrdinalIgnoreCase) { ["groepDn"] = g.DistinguishedName, ["groep"] = g.Name },
                    Description = Texts.T.Format("code.plan-builder.remove-from-ad-group", g.Name) + " " + Texts.T["code.plan-builder.privileged"],
                });
            }
        }

        if (person.Entra is { } entra)
        {
            // A synchronised account follows AD (blocked above, in Entra after the next synchronisation); a cloud account
            // is blocked in Entra itself
            if (!entra.OnPremisesSyncEnabled)
            {
                plan.Add(BlockInEntra(person));
            }

            plan.Add(new Change
            {
                TargetSystem = TargetSystem.Graph,
                ChangeAction = ChangeAction.GraphRevokeSessions,
                Target = entra.Id,
                TargetName = name,
                Description = Texts.T["code.plan-builder.revoke-all-sign-in-sessions"],
            });
        }

        if (person.Google is { } google)
        {
            var from = source ?? GoogleSource.Itself;
            // First what keeps the attacker out now, then the suspension; a suspended account can still change
            if (!from.PasswordFollows)
            {
                plan.AddRange(GooglePlans.Password(google, newPassword, changeAtNextLogin: true, from).Plan);
            }

            plan.Add(GoogleLeaver.ClearRecovery(google));
            plan.Add(GooglePlans.RevokeTokens(google));
            plan.Add(GooglePlans.SignOut(google));
            if (!google.Suspended)
            {
                plan.AddRange(GooglePlans.Edit(data, google, new GoogleUserDesired(Suspended: true), from).Plan);
            }
        }

        return PlanOutcome.Of(plan, plan.Count == 0 ? new[] { Texts.T["compromised.nothing"] } : Array.Empty<string>());
    }

    /// <summary>The MFA methods and admin roles of the person, from what was read: to check after blocking.</summary>
    public static CompromisedFindings Findings(InventoryData data, Person person)
    {
        var methods = data.Security?.MfaOf(person.Entra?.Id)?.Methods.Where(m => !m.Equals("password", StringComparison.OrdinalIgnoreCase)).ToList() ?? new List<string>();
        var roles = data.Security?.RolesOf(person.Entra?.Id).Select(r => r.Role).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
        return new CompromisedFindings(methods, roles, person.Entra?.OnPremisesSyncEnabled ?? false);
    }

    /// <summary>Blocks the sign-in of a cloud account in Entra; undone with the previous value.</summary>
    public static Change BlockInEntra(Person person)
    {
        var entra = person.Entra!;
        return new Change
        {
            TargetSystem = TargetSystem.Graph,
            ChangeAction = ChangeAction.GraphSetAttributes,
            Target = entra.Id,
            TargetName = person.Name,
            Parameters = new(StringComparer.OrdinalIgnoreCase) { ["accountEnabled"] = "false" },
            Previous = new(StringComparer.OrdinalIgnoreCase) { ["accountEnabled"] = entra.AccountEnabled ? "true" : "false" },
            Description = Texts.T["code.plan-builder.disable-cloud-account-block-sign"],
            CurrentValue = entra.AccountEnabled ? Texts.T["device.enabled"] : Texts.T["code.plan-builder.already-disabled"],
            NewValue = Texts.T["device.disabled"],
            Selected = entra.AccountEnabled,
        };
    }
}
