using System.Globalization;
using Moss365.Core.Configuration;
using Moss365.Core.Localization;
using Moss365.Core.Storage;

namespace Moss365.Core.Inventory;

/// <summary>A value of an attribute and the systems that have it ("" is empty there).</summary>
public sealed record PersonValue(string Text, TenantSystems Systems);

/// <summary>An attribute of a person over all systems (U46): an equal value is there once with the tags of its systems;
/// when the systems differ, every value is there with its own tag.</summary>
public sealed record PersonField(string Label, IReadOnlyList<PersonValue> Values, bool Different);

public static class PersonFields
{
    /// <summary>The attributes of a person that have a value somewhere. An attribute a system does not know is never a
    /// difference, and neither is what is different by nature (the OU, the last sign-in, the licences).</summary>
    public static IReadOnlyList<PersonField> Of(InventoryData data, OrganisationConfig config, Person person)
    {
        var (a, e, g) = (person.Ad, person.Entra, person.Google);
        var output = new List<PersonField>();
        void Add(string label, string? ad, string? entra, string? google = null, bool compare = true, bool address = false)
        {
            var values = new List<PersonValue>();
            var comparer = address ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            foreach (var (text, system) in new[] { (ad, TenantSystems.ActiveDirectory), (entra, TenantSystems.Microsoft365), (google, TenantSystems.GoogleWorkspace) })
            {
                if (text is null || (!compare && text.Trim().Length == 0))
                {
                    continue;
                }

                var at = values.FindIndex(v => comparer.Equals(v.Text, text.Trim()));
                if (at < 0)
                {
                    values.Add(new(text.Trim(), system));
                }
                else
                {
                    values[at] = values[at] with { Systems = values[at].Systems | system };
                }
            }

            if (values.Any(v => v.Text.Length > 0))
            {
                output.Add(new(label, values, compare && values.Count > 1));
            }
        }

        var t = Texts.T;
        string YesNo(bool value) => value ? t["compare.yes"] : t["compare.no"];

        Add("sAMAccountName", a?.SamAccountName, e?.OnPremisesSamAccountName is { Length: > 0 } onPremises ? onPremises : null);
        Add("UPN", a?.UserPrincipalName, e?.UserPrincipalName, address: true);
        Add(t["edit-user.display-name"], a?.DisplayName, e?.DisplayName, g?.Name);
        Add(t["edit-user.first-name"], a?.GivenName, e?.GivenName, g?.GivenName);
        Add(t["edit-user.last-name"], a?.Surname, e?.Surname, g?.FamilyName);
        Add(t["users.e-mail"], a?.EmailAddress, e?.Mail, g?.PrimaryEmail, address: true);
        Add(t["google.user.aliases"], null, null, g is null ? null : string.Join(", ", g.Aliases));
        Add(t["organisation.department"], a?.Department, e?.Department, g?.Department);
        Add(t["word.division-derived"], config.DivisionFor(a?.Department)?.Name, config.DivisionFor(e?.Department)?.Name, config.DivisionFor(g?.Department)?.Name, compare: false);
        Add(t["bulk-tasks.job-title"], a?.Title, e?.JobTitle);
        Add(t["organisation.company"], a?.Company, e?.CompanyName);
        Add(t["bulk-tasks.office"], a?.Office, e?.OfficeLocation);
        Add(t["bulk-tasks.city"], a?.City, e?.City);
        Add(t["edit-user.phone"], a?.Phone, e?.Phone);
        Add(t["edit-user.mobile"], a?.Mobile, e?.Mobile);
        Add(t["reports.manager"], a is null ? null : Manager(data, a.Manager, null), e is null ? null : Manager(data, null, e.ManagerId));
        Add(t["edit-user.description"], a?.Description, null);
        Add(a is null && e is null ? t["google.user.org-unit"] : "OU", a?.OuPath, e is null ? null : DnHelp.OuPathOfObject(e.OnPremisesDistinguishedName), g?.OrgUnitPath, compare: false);
        Add(t["word.enabled-2"], a is null ? null : YesNo(a.Enabled), e is null ? null : YesNo(e.AccountEnabled), g is null ? null : YesNo(!g.Suspended && !g.Archived));
        Add(t["google.user.status"], null, null, g is null ? null : g.Archived ? t["google.user.archived"] : g.Suspended ? t["google.user.suspended"] : t["google.user.active"]);
        Add(t["google.user.two-step"], null, null, g is null ? null : g.TwoStepEnforced ? t["google.user.two-step.enforced"] : g.TwoStepEnrolled ? t["google.user.two-step.on"] : t["google.user.two-step.off"]);
        Add(t["google.user.admin"], null, null, g is { IsAdmin: true } ? t["word.yes"] : null);
        Add(t["google.user.roles"], null, null, g is null ? null : string.Join(", ", data.GoogleRoles.Where(r => r.UserId == g.Id).Select(r => $"{r.Role} ({(r.Scope == "CUSTOMER" ? t["google.role.customer"] : r.Scope)})")));
        Add(t["statistics.last-sign-in"], a?.LastLogonDate, e?.LastSignIn, g is null ? null : g.LastLogin.Length > 0 ? Moment(g.LastLogin) : t["google.user.never"], compare: false);
        Add(t["cleanup.created"], a?.WhenCreated, e?.CreatedDateTime, g is null ? null : Moment(g.CreationTime), compare: false);
        Add(t["word.password-never-expires"], a is null ? null : YesNo(a.PasswordNeverExpires), null);
        Add(t["edit-user.logon-script"], a?.ScriptPath, null);
        Add(t["job-profile-editor.licences"], null, e is null ? null : string.Join(", ", e.Licences), g is null ? null
            : string.Join(", ", data.GoogleLicences.Where(l => string.Equals(l.UserEmail, g.PrimaryEmail, StringComparison.OrdinalIgnoreCase)).Select(l => l.SkuName.Length > 0 ? l.SkuName : l.SkuId)), compare: false);
        Add(t["word.kind-of-account"], null, e?.UserType);
        return output;
    }

    /// <summary>A moment of Google (UTC, ISO) as the other systems are shown.</summary>
    private static string Moment(string text)
        => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : text;

    private static string Manager(InventoryData data, string? dn, string? id)
    {
        if (!string.IsNullOrEmpty(dn))
        {
            return data.Persons.FirstOrDefault(x => string.Equals(x.Ad?.DistinguishedName, dn, StringComparison.OrdinalIgnoreCase))?.Name ?? DnHelp.Name(dn);
        }

        return string.IsNullOrEmpty(id) ? string.Empty : data.Persons.FirstOrDefault(x => string.Equals(x.Entra?.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;
    }
}
