using Moss365.Core.Storage;

namespace Moss365.Core.Inventory;

public sealed record AdUser
{
    public string SamAccountName { get; init; } = string.Empty;

    /// <summary>The employee id (employeeID), for linking persons (G0, U32) and editing (R21).</summary>
    public string EmployeeId { get; init; } = string.Empty;

    /// <summary>R21: the type of employment (employeeType), the address (streetAddress, postalCode, st) and the country
    /// (co); empty in data read before R21.</summary>
    public string EmployeeType { get; init; } = string.Empty;
    public string StreetAddress { get; init; } = string.Empty;
    public string PostalCode { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;

    /// <summary>R21: other phones (homePhone, facsimileTelephoneNumber, ipPhone) and when the account expires
    /// (accountExpires, local time "yyyy-MM-dd HH:mm:ss"; empty = never); empty in data read before.</summary>
    public string HomePhone { get; init; } = string.Empty;
    public string Fax { get; init; } = string.Empty;
    public string IpPhone { get; init; } = string.Empty;
    public string AccountExpires { get; init; } = string.Empty;

    /// <summary>R21: the mail addresses (proxyAddresses: "SMTP:" is the primary one, "smtp:" an alias); empty in data
    /// read before.</summary>
    public IReadOnlyList<string> ProxyAddresses { get; init; } = Array.Empty<string>();

    /// <summary>R21: extensionAttribute1 to 15 (index 0 is 1; the Exchange schema in AD); empty when not read.</summary>
    public IReadOnlyList<string> ExtensionAttributes { get; init; } = Array.Empty<string>();
    public string UserPrincipalName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string GivenName { get; init; } = string.Empty;
    public string Surname { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Company { get; init; } = string.Empty;
    public string Office { get; init; } = string.Empty;
    public string City { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string EmailAddress { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public string DistinguishedName { get; init; } = string.Empty;

    /// <summary>OU path of the container the account is in, e.g. "GEMEENTEBESTUUR/GEBRUIKERS".</summary>
    public string OuPath { get; init; } = string.Empty;

    public string WhenCreated { get; init; } = string.Empty;
    public string LastLogonDate { get; init; } = string.Empty;
    public string PasswordLastSet { get; init; } = string.Empty;
    public bool PasswordNeverExpires { get; init; }

    /// <summary>Locked after too many wrong passwords.</summary>
    public bool LockedOut { get; init; }

    public string ScriptPath { get; init; } = string.Empty;
    public IReadOnlyList<string> MemberOr { get; init; } = Array.Empty<string>();

    /// <summary>telephoneNumber (0.8.1).</summary>
    public string Phone { get; init; } = string.Empty;

    /// <summary>mobile (0.8.1).</summary>
    public string Mobile { get; init; } = string.Empty;

    /// <summary>DN of the manager (0.8.1).</summary>
    public string Manager { get; init; } = string.Empty;
}

public sealed record EntraUser
{
    public string Id { get; init; } = string.Empty;

    /// <summary>The employee id (employeeId), for linking persons (G0, U32) and editing (R21).</summary>
    public string EmployeeId { get; init; } = string.Empty;

    /// <summary>R21: the type of employment (employeeType), the address (streetAddress, postalCode, state) and the country
    /// (country); empty in data read before R21.</summary>
    public string EmployeeType { get; init; } = string.Empty;
    public string StreetAddress { get; init; } = string.Empty;
    public string PostalCode { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;

    /// <summary>R21: the fax number (faxNumber).</summary>
    public string Fax { get; init; } = string.Empty;

    /// <summary>R21: onPremisesExtensionAttributes 1 to 15 (index 0 is 1); empty when not read.</summary>
    public IReadOnlyList<string> ExtensionAttributes { get; init; } = Array.Empty<string>();
    public string UserPrincipalName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string GivenName { get; init; } = string.Empty;
    public string Surname { get; init; } = string.Empty;
    public string Mail { get; init; } = string.Empty;
    public string MailNickname { get; init; } = string.Empty;
    public bool AccountEnabled { get; init; }
    public string UserType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string JobTitle { get; init; } = string.Empty;
    public string OfficeLocation { get; init; } = string.Empty;
    public string CompanyName { get; init; } = string.Empty;
    public string City { get; init; } = string.Empty;
    public string UsageLocation { get; init; } = string.Empty;
    public string CreatedDateTime { get; init; } = string.Empty;

    /// <summary>The first number of businessPhones (0.8.1).</summary>
    public string Phone { get; init; } = string.Empty;

    /// <summary>mobilePhone (0.8.1).</summary>
    public string Mobile { get; init; } = string.Empty;

    /// <summary>Object ID of the manager (0.8.1); empty when unknown or none.</summary>
    public string ManagerId { get; init; } = string.Empty;
    public bool OnPremisesSyncEnabled { get; init; }
    public string OnPremisesSamAccountName { get; init; } = string.Empty;
    public string OnPremisesDistinguishedName { get; init; } = string.Empty;
    public IReadOnlyList<string> Licences { get; init; } = Array.Empty<string>();
    public string LastSignIn { get; init; } = string.Empty;

    public bool IsGuest => string.Equals(UserType, "Guest", StringComparison.OrdinalIgnoreCase)
                          || UserPrincipalName.Contains("#EXT#", StringComparison.OrdinalIgnoreCase);
}

public sealed record AdGroup
{
    public string Name { get; init; } = string.Empty;
    public string SamAccountName { get; init; } = string.Empty;
    public string DistinguishedName { get; init; } = string.Empty;
    public string OuPath { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Scope { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Mail { get; init; } = string.Empty;

    /// <summary>DN of the manager (managedBy), empty when there is none.</summary>
    public string ManagedBy { get; init; } = string.Empty;

    public int? CountMembers { get; init; }

    /// <summary>DNs of the direct members (users, groups, computers).</summary>
    public IReadOnlyList<string> Members { get; init; } = Array.Empty<string>();

    /// <summary>False when the member list was not read (then the app derives the users from memberOf).</summary>
    public bool MembersKnown { get; init; }
}

public enum CloudGroupType
{
    Microsoft365,
    Security,
    MailSecurity,
    Distribution,
    Unknown,
}

public sealed record CloudGroup
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Mail { get; init; } = string.Empty;

    /// <summary>sAMAccountName of the AD group when the group is synchronised from AD.</summary>
    public string OnPremisesSamAccountName { get; init; } = string.Empty;

    public CloudGroupType Type { get; init; }

    /// <summary>True when the group is synchronised from on-premises AD.</summary>
    public bool FromAd { get; init; }

    public bool Dynamic { get; init; }
    public string MembershipRule { get; init; } = string.Empty;
    public bool GroupLicence { get; init; }
    public int? CountMembers { get; init; }

    /// <summary>R21: a Microsoft 365 group is Public or Private (empty for other kinds or data read before R21).</summary>
    public string Visibility { get; init; } = string.Empty;

    public string TypeText => TypeTextOf(Type);

    /// <summary>The kind of a cloud group in the language of the interface.</summary>
    public static string TypeTextOf(CloudGroupType type) => type switch
    {
        CloudGroupType.Microsoft365 => Localization.Texts.T["group.kind.microsoft365"],
        CloudGroupType.Security => Localization.Texts.T["group.kind.security"],
        CloudGroupType.MailSecurity => Localization.Texts.T["group.kind.mail-security"],
        CloudGroupType.Distribution => Localization.Texts.T["group.kind.distribution"],
        _ => Localization.Texts.T["kpi.value.unknown"],
    };
}

/// <summary>A meeting room (room mailbox) with the settings the app manages.</summary>
public sealed record Room
{
    public string Smtp { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Alias { get; init; } = string.Empty;
    public string Building { get; init; } = string.Empty;
    public string Floor { get; init; } = string.Empty;
    public string FloorLabel { get; init; } = string.Empty;
    public int? Capacity { get; init; }

    // R21: the address and the equipment of the room (Get-Place); empty when not read
    public string City { get; init; } = string.Empty;
    public string Street { get; init; } = string.Empty;
    public string PostalCode { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;
    public string AudioDevice { get; init; } = string.Empty;
    public string VideoDevice { get; init; } = string.Empty;
    public string DisplayDevice { get; init; } = string.Empty;
    public bool? WheelchairAccessible { get; init; }

    // R21: the working hours (Get-MailboxCalendarConfiguration): days as Exchange names them ("Weekdays", "Monday,
    // Tuesday"), start and end "HH:mm", the Windows time zone; and whether it can only be booked in them. Empty or null
    // when not read.
    public string WorkDays { get; init; } = string.Empty;
    public string WorkStart { get; init; } = string.Empty;
    public string WorkEnd { get; init; } = string.Empty;
    public string WorkTimeZone { get; init; } = string.Empty;
    public bool? OnlyDuringWorkHours { get; init; }
    public bool Hidden { get; init; }
    public string AutomateProcessing { get; init; } = string.Empty;
    public bool AllBookInPolicy { get; init; }
    public bool AllRequestInPolicy { get; init; }
    public string BookInPolicy { get; init; } = string.Empty;
    public string ResourceDelegates { get; init; } = string.Empty;
    public int? BookingWindowInDays { get; init; }
    public int? MaximumDurationInMinutes { get; init; }
    public bool AllowConflicts { get; init; }
    public bool AllowRecurringMeetings { get; init; }
    public bool AddOrganizerToSubject { get; init; }
    public bool DeleteSubject { get; init; }

    /// <summary>All calendar permissions as text, e.g. "Default=Reviewer|Anonymous=None|(2 anderen)".</summary>
    public string CalendarPermissions { get; init; } = string.Empty;

    /// <summary>The permission of the user Default (everyone in the organisation) on the calendar.</summary>
    public string DefaultCalendarPermission
    {
        get
        {
            foreach (var part in CalendarPermissions.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var is_ = part.IndexOf('=');
                if (is_ > 0 && (part[..is_].Equals("Default", StringComparison.OrdinalIgnoreCase) || part[..is_].Equals("Standaard", StringComparison.OrdinalIgnoreCase)))
                {
                    return part[(is_ + 1)..];
                }
            }

            return string.Empty;
        }
    }
}

/// <summary>A licence (SKU) of the tenant with the number of assigned and available units.</summary>
public sealed record Licence(string SkuId, string SkuPartNumber, int Assigned, int Total)
{
    public int Free => Math.Max(0, Total - Assigned);
}

/// <summary>
/// A person or account: the link of an AD account and an Entra account (by the synchronisation anchor), and since G0 a
/// Google Workspace account (linked by <see cref="Linking.PersonLinks"/>). Any of them can be missing.
/// </summary>
public sealed class Person
{
    public required string Key { get; init; }
    public AdUser? Ad { get; init; }
    public EntraUser? Entra { get; init; }

    /// <summary>The Google Workspace account of the person (G0; read from G1 on).</summary>
    public GoogleUser? Google { get; init; }

    /// <summary>
    /// The key of the person first, then the keys the person had while there was only one of these accounts: a person of
    /// Google gets the key of Entra or AD as soon as that account is there (G5). What was kept by key is found with these.
    /// </summary>
    public IEnumerable<string> Keys => new[] { Key, Entra is { Id.Length: > 0 } e ? "entra:" + e.Id.ToLowerInvariant() : Key, Google is { Id.Length: > 0 } g ? "google:" + g.Id.ToLowerInvariant() : Key }
        .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>How the Google account was linked (G0, U32), when there is one.</summary>
    public Linking.LinkRule? GoogleLink { get; init; }

    public string Name => FirstNonEmpty(Entra?.DisplayName, Ad?.DisplayName, Google?.Name, Ad?.SamAccountName, Entra?.UserPrincipalName, Google?.PrimaryEmail);
    public string Upn => FirstNonEmpty(Ad?.UserPrincipalName, Entra?.UserPrincipalName, Google?.PrimaryEmail);
    public string Department => FirstNonEmpty(Ad?.Department, Entra?.Department, Google?.Department).Trim();
    public bool IsGuest => Entra?.IsGuest == true && Ad is null && Google is null;
    public bool Enabled => Ad?.Enabled ?? Entra?.AccountEnabled ?? (Google is { } g ? !g.Suspended : false);

    /// <summary>The systems this person has an account in (U46): what the coloured tags in the lists show.</summary>
    public TenantSystems Systems => (Ad is null ? TenantSystems.None : TenantSystems.ActiveDirectory)
        | (Entra is null ? TenantSystems.None : TenantSystems.Microsoft365)
        | (Google is null ? TenantSystems.None : TenantSystems.GoogleWorkspace);

    /// <summary>The systems where the account of this person is off (disabled, suspended or archived).</summary>
    public TenantSystems SystemsOff => (Ad is { Enabled: false } ? TenantSystems.ActiveDirectory : TenantSystems.None)
        | (Entra is { AccountEnabled: false } ? TenantSystems.Microsoft365 : TenantSystems.None)
        | (Google is { } g && (g.Suspended || g.Archived) ? TenantSystems.GoogleWorkspace : TenantSystems.None);

    /// <summary>A fixed key for where the person exists (KPIs and links); <see cref="SourceName"/> is what a screen shows.</summary>
    public string Source => Google is null
        ? (Ad, Entra) switch
        {
            (not null, not null) => "AD + Entra",
            (not null, null) => "Alleen AD",
            (null, not null) => Entra.IsGuest ? "Gast" : "Alleen Entra",
            _ => "?",
        }
        : (Ad, Entra) switch
        {
            (not null, not null) => "AD + Entra + Google",
            (not null, null) => "AD + Google",
            (null, not null) => "Entra + Google",
            _ => "Alleen Google",
        };

    /// <summary>A <see cref="Source"/> in the language of the interface, with the names of the tags (AD, 365, Google).</summary>
    public static string SourceName(string source)
    {
        if (source == "Gast")
        {
            return Localization.Texts.T["guest-renewal.guest"];
        }

        const string only = "Alleen ";
        var parts = (source.StartsWith(only, StringComparison.Ordinal) ? source[only.Length..] : source).Split(" + ").Select(p => p == "Entra" ? "365" : p).ToList();
        return parts.Count == 1 && source != "?" ? Localization.Texts.T.Format("systems.only", parts[0]) : string.Join(" + ", parts);
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w)) ?? string.Empty;
}

/// <summary>A user of Google Workspace (G0: the model; G1 reads it with the Directory API of Google).</summary>
public sealed record GoogleUser
{
    public string Id { get; init; } = string.Empty;
    public string PrimaryEmail { get; init; } = string.Empty;
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();
    public string Name { get; init; } = string.Empty;
    public string GivenName { get; init; } = string.Empty;
    public string FamilyName { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string OrgUnitPath { get; init; } = "/";
    public bool Suspended { get; init; }
    public string EmployeeId { get; init; } = string.Empty;
    public string LastLogin { get; init; } = string.Empty;

    // G1: read from the Directory API (projection full)
    public string CreationTime { get; init; } = string.Empty;
    public bool IsAdmin { get; init; }
    public bool TwoStepEnrolled { get; init; }
    public bool TwoStepEnforced { get; init; }
    public bool Archived { get; init; }
}

/// <summary>An organisational unit of Google Workspace (G1): the path ("/Sales/Gent") is the identity.</summary>
public sealed record GoogleOrgUnit
{
    public string Path { get; init; } = "/";
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string ParentPath { get; init; } = string.Empty;
}

/// <summary>A calendar resource of Google Workspace (G1): a meeting room or equipment to book.</summary>
public sealed record GoogleResource
{
    public string Id { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public int? Capacity { get; init; }
    public string Building { get; init; } = string.Empty;
    public string Floor { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}

/// <summary>An admin role of a user in Google Workspace (G1), for the whole customer or one organisational unit.</summary>
public sealed record GoogleRoleAssignment
{
    public string UserId { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public bool SuperAdmin { get; init; }

    /// <summary>"CUSTOMER" or the path of the organisational unit.</summary>
    public string Scope { get; init; } = "CUSTOMER";
}

/// <summary>A licence of Google Workspace (G1, part "Google licences"): who has which SKU of which product.</summary>
public sealed record GoogleLicence(string UserEmail, string ProductId, string SkuId, string SkuName);

/// <summary>A direct member of a Google group (G2): the address, the role (MEMBER, MANAGER, OWNER), the type (USER,
/// GROUP, CUSTOMER, EXTERNAL) and the status; read on demand, never in a snapshot.</summary>
public sealed record GoogleMember(string Email, string Role, string Type, string Status = "");

/// <summary>A group of Google Workspace (G1).</summary>
public sealed record GoogleGroup
{
    public string Id { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public int CountMembers { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();

    /// <summary>Made by an administrator (not by a user in Groups).</summary>
    public bool AdminCreated { get; init; }

    // G1, part "Google group settings" (Groups Settings API): who may join, post and see the members, and whether
    // people outside the organisation may be members; empty or null when not read
    public string WhoCanJoin { get; init; } = string.Empty;
    public string WhoCanPost { get; init; } = string.Empty;
    public string WhoCanViewMembership { get; init; } = string.Empty;

    /// <summary>Who may read the conversations (whoCanViewGroup, G4).</summary>
    public string WhoCanView { get; init; } = string.Empty;
    public bool? AllowExternalMembers { get; init; }

    /// <summary>Anyone on the internet may join (ANYONE_CAN_JOIN).</summary>
    public bool AnyoneCanJoin => WhoCanJoin == "ANYONE_CAN_JOIN";

    /// <summary>Anyone on the internet may read the conversations (ANYONE_CAN_VIEW).</summary>
    public bool AnyoneCanView => WhoCanView == "ANYONE_CAN_VIEW";

    /// <summary>Anyone, also outside the organisation, may post to the group (ANYONE_CAN_POST).</summary>
    public bool AnyoneCanPost => WhoCanPost == "ANYONE_CAN_POST";
}

/// <summary>Where each source file came from (the app chooses the newest inventory folder per file).</summary>
public sealed record SourceFile(string File, string? Folder, int Rows);

public sealed record InventoryData
{
    public IReadOnlyList<AdUser> AdUsers { get; init; } = Array.Empty<AdUser>();
    public IReadOnlyList<EntraUser> EntraUsers { get; init; } = Array.Empty<EntraUser>();

    /// <summary>The users of Google Workspace (G0; read from G1 on).</summary>
    public IReadOnlyList<GoogleUser> GoogleUsers { get; init; } = Array.Empty<GoogleUser>();

    /// <summary>The groups and organisational units of Google Workspace (G1).</summary>
    public IReadOnlyList<GoogleGroup> GoogleGroups { get; init; } = Array.Empty<GoogleGroup>();
    public IReadOnlyList<GoogleOrgUnit> GoogleOrgUnits { get; init; } = Array.Empty<GoogleOrgUnit>();

    /// <summary>The calendar resources and admin roles of Google Workspace (G1).</summary>
    public IReadOnlyList<GoogleResource> GoogleResources { get; init; } = Array.Empty<GoogleResource>();
    public IReadOnlyList<GoogleRoleAssignment> GoogleRoles { get; init; } = Array.Empty<GoogleRoleAssignment>();

    /// <summary>The licences of Google Workspace (G1, only with the part "Google licences").</summary>
    public IReadOnlyList<GoogleLicence> GoogleLicences { get; init; } = Array.Empty<GoogleLicence>();
    public IReadOnlyDictionary<string, AdGroup> AdGroupsByDn { get; init; } = new Dictionary<string, AdGroup>();
    public IReadOnlyDictionary<string, CloudGroup> CloudGroups { get; init; } = new Dictionary<string, CloudGroup>();

    /// <summary>Entra user id to the ids of the cloud groups it is a direct member of.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> CloudMembership { get; init; } = new Dictionary<string, IReadOnlySet<string>>();

    public IReadOnlyList<Person> Persons { get; init; } = Array.Empty<Person>();
    public IReadOnlyList<Room> Rooms { get; init; } = Array.Empty<Room>();
    public IReadOnlyList<Licence> Licences { get; init; } = Array.Empty<Licence>();
    public IReadOnlyList<SourceFile> Sources { get; init; } = Array.Empty<SourceFile>();

    /// <summary>Distribution lists, mail-enabled security groups and room lists from Exchange Online, with their
    /// members.</summary>
    public IReadOnlyList<ExoGroup> ExoGroups { get; init; } = Array.Empty<ExoGroup>();

    /// <summary>Mailboxes that are not user mailboxes (shared, scheduling, ...), without the rooms.</summary>
    public IReadOnlyList<Mailbox> Mailboxes { get; init; } = Array.Empty<Mailbox>();

    /// <summary>FullAccess and SendAs permissions on shared mailboxes.</summary>
    public IReadOnlyList<MailboxPermission> MailboxPermissions { get; init; } = Array.Empty<MailboxPermission>();

    /// <summary>The mail contacts of Exchange Online (R21).</summary>
    public IReadOnlyList<MailContact> Contacts { get; init; } = Array.Empty<MailContact>();

    /// <summary>Members of cloud groups that are not users (devices, contacts): id to (kind, name).</summary>
    public IReadOnlyDictionary<string, (string Kind, string Name)> CloudMemberNames { get; init; } = new Dictionary<string, (string, string)>();

    // An own index per instance (also after "with"); a field would be copied along with "with"
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<InventoryData, ObjectIndex> Indexes = new();

    /// <summary>Lookups and relations across AD, Entra and Exchange; built on first use.</summary>
    public ObjectIndex Index => Indexes.GetValue(this, d => new ObjectIndex(d));

    /// <summary>MFA registrations and admin roles from Entra; null when they are not loaded.</summary>
    public SecurityData? Security { get; init; }

    /// <summary>Conditional Access policies, named locations and strengths from Entra; null when they are not
    /// loaded.</summary>
    public CaData? ConditionalAccess { get; init; }

    /// <summary>"Inventaris" or "Live" (straight from AD, Graph and Exchange).</summary>
    public string Origin { get; init; } = "Inventaris";

    /// <summary>DN of the AD domain when it is known (live), otherwise empty.</summary>
    public string DomainDn { get; init; } = string.Empty;

    /// <summary>Finds the AD group with this sAMAccountName (for synchronised cloud groups).</summary>
    public AdGroup? FindAdGroupBySam(string sam)
        => AdGroupsByDn.Values.FirstOrDefault(g => string.Equals(g.SamAccountName, sam, StringComparison.OrdinalIgnoreCase));

    public AdGroup? FindAdGroupByName(string name)
        => AdGroupsByDn.Values.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)
                                                    || string.Equals(g.SamAccountName, name, StringComparison.OrdinalIgnoreCase));

    public CloudGroup? FindCloudGroupByName(string name)
        => CloudGroups.Values.FirstOrDefault(g => string.Equals(g.DisplayName, name, StringComparison.OrdinalIgnoreCase));

    public bool HasAd => AdUsers.Count > 0;
    public bool HasEntra => EntraUsers.Count > 0;

    /// <summary>
    /// The same data without anything from Active Directory, for a tenant that has only Microsoft 365 (0.21.1): an
    /// inventory or snapshot that still holds AD files then shows nothing of AD. People are linked again from Entra
    /// alone.
    /// </summary>
    public InventoryData WithoutAd()
        => AdUsers.Count == 0 && AdGroupsByDn.Count == 0 && DomainDn.Length == 0 && !Sources.Any(IsAdSource)
            ? this
            : this with
            {
                AdUsers = Array.Empty<AdUser>(),
                AdGroupsByDn = new Dictionary<string, AdGroup>(StringComparer.OrdinalIgnoreCase),
                Persons = InventoryLoader.LinkPersons(Array.Empty<AdUser>(), EntraUsers),
                DomainDn = string.Empty,
                Sources = Sources.Where(f => !IsAdSource(f)).ToList(),
            };

    private static bool IsAdSource(SourceFile f) => f.File.StartsWith("ad-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The data without anything of Microsoft 365 (G0): for a tenant that does not have it, whatever was imported. Entra
    /// ID and Exchange Online: users, groups and their members, rooms, licences, mailboxes, the security readings and
    /// Conditional Access.
    /// </summary>
    public InventoryData WithoutMicrosoft365()
        => EntraUsers.Count == 0 && CloudGroups.Count == 0 && CloudMembership.Count == 0 && Rooms.Count == 0 && Licences.Count == 0
           && ExoGroups.Count == 0 && Mailboxes.Count == 0 && MailboxPermissions.Count == 0 && Contacts.Count == 0 && Security is null && ConditionalAccess is null
           && !Sources.Any(IsMicrosoft365Source)
            ? this
            : this with
            {
                EntraUsers = Array.Empty<EntraUser>(),
                CloudGroups = new Dictionary<string, CloudGroup>(StringComparer.OrdinalIgnoreCase),
                CloudMembership = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase),
                CloudMemberNames = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase),
                Rooms = Array.Empty<Room>(),
                Licences = Array.Empty<Licence>(),
                ExoGroups = Array.Empty<ExoGroup>(),
                Mailboxes = Array.Empty<Mailbox>(),
                MailboxPermissions = Array.Empty<MailboxPermission>(),
                Contacts = Array.Empty<MailContact>(),
                Security = null,
                ConditionalAccess = null,
                Persons = InventoryLoader.LinkPersons(AdUsers, Array.Empty<EntraUser>()),
                Sources = Sources.Where(f => !IsMicrosoft365Source(f)).ToList(),
            };

    /// <summary>The data without anything of Google Workspace (G0): for a tenant that does not have it.</summary>
    public InventoryData WithoutGoogle()
        => GoogleUsers.Count == 0 && GoogleGroups.Count == 0 && GoogleOrgUnits.Count == 0 && GoogleResources.Count == 0 && GoogleRoles.Count == 0
           && GoogleLicences.Count == 0
           && !Persons.Any(p => p.Google is not null)
            ? this
            : this with
            {
                GoogleUsers = Array.Empty<GoogleUser>(),
                GoogleGroups = Array.Empty<GoogleGroup>(),
                GoogleOrgUnits = Array.Empty<GoogleOrgUnit>(),
                GoogleResources = Array.Empty<GoogleResource>(),
                GoogleRoles = Array.Empty<GoogleRoleAssignment>(),
                GoogleLicences = Array.Empty<GoogleLicence>(),
                Persons = InventoryLoader.LinkPersons(AdUsers, EntraUsers),
                Sources = Sources.Where(f => !f.File.StartsWith("google-", StringComparison.OrdinalIgnoreCase)).ToList(),
            };

    private static bool IsMicrosoft365Source(SourceFile f)
        => f.File.StartsWith("entra-", StringComparison.OrdinalIgnoreCase) || f.File.StartsWith("exo-", StringComparison.OrdinalIgnoreCase);

    public Person? SearchPerson(string key)
        => Persons.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<AdGroup> AdGroupsOf(Person person)
    {
        if (person.Ad is null)
        {
            yield break;
        }

        foreach (var dn in person.Ad.MemberOr)
        {
            if (AdGroupsByDn.TryGetValue(dn, out var groupValue))
            {
                yield return groupValue;
            }
            else
            {
                yield return new AdGroup { Name = DnHelp.Name(dn), DistinguishedName = dn, OuPath = DnHelp.OuPathOfObject(dn) };
            }
        }
    }

    public IEnumerable<CloudGroup> CloudGroupsOf(Person person)
    {
        if (person.Entra is null || !CloudMembership.TryGetValue(person.Entra.Id, out var ids))
        {
            yield break;
        }

        foreach (var id in ids)
        {
            if (CloudGroups.TryGetValue(id, out var groupValue))
            {
                yield return groupValue;
            }
        }
    }
}
