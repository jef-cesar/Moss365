using Moss365.Core.Localization;

namespace Moss365.Core.Setup;

/// <summary>A part of Google Workspace (U40): a scope that not every tenant needs (it can also write, or belongs to an
/// API of its own), asked only for a tenant that turns the part on.</summary>
public sealed record GooglePart(string Key, IReadOnlyList<string> Scopes, params string[] Apis)
{
    public string Name => Texts.T[$"setup.part.{Key}"];

    public string Explanation => Texts.T[$"setup.part.{Key}.help"];
}

/// <summary>The scopes Moss365 asks Google for (G1): the reading scopes always, those of a part only when it is on.</summary>
public static class GoogleParts
{
    public const string Licences = "google-licences";
    public const string GroupSettings = "google-group-settings";
    public const string Alerts = "google-alerts";

    /// <summary>Gmail settings of someone else (U34): forwarding, automatic reply, delegation, filters, signature. Google
    /// only allows them through a service account with domain-wide delegation; its key is kept encrypted in the tenant
    /// database.</summary>
    public const string GmailSettings = "gmail-settings";

    /// <summary>Drive and Calendar of a leaver to a successor (G3, Data Transfer API).</summary>
    public const string DataTransfer = "google-data-transfer";

    /// <summary>The mailbox of a leaver as PST through Google Vault (G3): needs a Vault licence. The scope of Vault can
    /// reach the mail of everyone, so it is asked only with this part on.</summary>
    public const string Vault = "google-vault";

    /// <summary>The settings of the Admin console that matter for security (G4, Policy API of Cloud Identity), only read.</summary>
    public const string Policies = "google-policies";

    /// <summary>The devices of Google in the one device list (G4): phones, ChromeOS, and with the service account of the
    /// part Gmail settings the computers with endpoint verification; only read.</summary>
    public const string Devices = "google-devices";

    /// <summary>How much Gmail and Drive every user has (G5, the usage reports of the Reports API), for a migration; only
    /// read.</summary>
    public const string Usage = "google-usage";

    private const string Auth = "https://www.googleapis.com/auth/";

    /// <summary>
    /// The scopes of every sign-in (G2, as the base permissions of Microsoft 365): users (with their sessions and tokens),
    /// groups and calendar resources read and write, organisational units, admin roles and the logs only read, and who
    /// signed in. A change is always a plan with a confirmation, the role of the app and the change log.
    /// </summary>
    public static IReadOnlyList<string> BaseScopes { get; } = new[]
    {
        "openid", "email",
        Auth + "admin.directory.user",
        Auth + "admin.directory.user.security",
        Auth + "admin.directory.group",
        Auth + "admin.directory.orgunit.readonly",
        Auth + "admin.directory.resource.calendar",
        Auth + "admin.directory.rolemanagement.readonly",
        Auth + "admin.reports.audit.readonly",
    };

    /// <summary>The scopes the service account of the part Gmail settings gets in the domain-wide delegation (U34).</summary>
    public static IReadOnlyList<string> GmailScopes { get; } = new[] { Auth + "gmail.settings.basic", Auth + "gmail.settings.sharing" };

    /// <summary>The scope of the devices with endpoint verification: Google only gives them to a service account with
    /// domain-wide delegation, on behalf of an administrator.</summary>
    public const string DeviceScope = Auth + "cloud-identity.devices.readonly";

    /// <summary>What the domain-wide delegation of the service account needs: the Gmail scopes, and with the part Google
    /// devices its scope.</summary>
    public static IReadOnlyList<string> DelegationScopes(IEnumerable<string>? on)
        => IsOn(on, Devices) ? GmailScopes.Append(DeviceScope).ToList() : GmailScopes;

    public static IReadOnlyList<GooglePart> All { get; } = new GooglePart[]
    {
        new(Licences, new[] { Auth + "apps.licensing" }, "licensing.googleapis.com"),
        new(GroupSettings, new[] { Auth + "apps.groups.settings" }, "groupssettings.googleapis.com"),
        new(Alerts, new[] { Auth + "apps.alerts" }, "alertcenter.googleapis.com"),
        // The scopes of this part go to the service account, never to the sign-in of the administrator
        new(GmailSettings, Array.Empty<string>(), "gmail.googleapis.com"),
        new(DataTransfer, new[] { Auth + "admin.datatransfer" }, "admin.googleapis.com"),
        // Vault makes the export, Cloud Storage only gives its files
        new(Vault, new[] { Auth + "ediscovery", Auth + "devstorage.read_only" }, "vault.googleapis.com", "storage-api.googleapis.com"),
        new(Policies, new[] { Auth + "cloud-identity.policies.readonly" }, "cloudidentity.googleapis.com"),
        new(Devices, new[] { Auth + "admin.directory.device.mobile.readonly", Auth + "admin.directory.device.chromeos.readonly" }, "admin.googleapis.com", "cloudidentity.googleapis.com"),
        new(Usage, new[] { Auth + "admin.reports.usage.readonly" }, "admin.googleapis.com"),
    };

    /// <summary>The engine refuses a change of a Google part that is off (as U25), also when a plan was made by hand.</summary>
    public static string? Refusal(Changes.Change w, IEnumerable<string>? on)
    {
        var part = w.ChangeAction switch
        {
            Changes.ChangeAction.GoogleAssignLicence or Changes.ChangeAction.GoogleRemoveLicence => Licences,
            Changes.ChangeAction.GoogleUpdateGroupSettings => GroupSettings,
            Changes.ChangeAction.GoogleTransferData => DataTransfer,
            Changes.ChangeAction.GoogleExportMailbox or Changes.ChangeAction.GoogleRemoveExport => Vault,
            _ when w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal) => GmailSettings,
            _ => null,
        };
        return part is not null && !IsOn(on, part) ? Texts.T.Format("advice.part-off", Texts.T[$"setup.part.{part}"]) : null;
    }

    /// <summary>The APIs the project needs (the script turns them all on; a part only uses its own when it is on).</summary>
    public static IReadOnlyList<string> Apis { get; } = new[] { "admin.googleapis.com" }.Concat(All.SelectMany(p => p.Apis)).Distinct().ToList();

    public static bool IsOn(IEnumerable<string>? on, string part) => PermissionParts.IsOn(on, part);

    /// <summary>The scopes for a tenant: the reading ones and those of the parts that are on, in a fixed order.</summary>
    public static IReadOnlyList<string> Scopes(IEnumerable<string>? on)
        => BaseScopes.Concat(All.Where(p => IsOn(on, p.Key)).SelectMany(p => p.Scopes)).Distinct(StringComparer.Ordinal).ToList();
}
