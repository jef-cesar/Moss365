using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Localization;
using Moss365.Core.Storage;

namespace Moss365.Core.Inventory;

/// <summary>
/// A row of the one list of groups (U46): a group of AD and Microsoft 365, a group of Google, or both when they have the
/// same address (the same group on two platforms).
/// </summary>
public sealed record GroupRow(Group? Group, GoogleGroup? Google)
{
    /// <summary>The key of a group that only Google has; its page is google-groep/&lt;id&gt;.</summary>
    public const string GooglePrefix = "google:";

    public string Key => Group?.Key ?? GooglePrefix + Google!.Id;

    public string Name => Group?.Name ?? (Google!.Name.Length > 0 ? Google.Name : Google.Email);

    public string Mail => Group is { Mail.Length: > 0 } g ? g.Mail : Google?.Email ?? string.Empty;

    public string Description => Group is { Description.Length: > 0 } g ? g.Description : Google?.Description ?? string.Empty;

    public string KindText => Group?.KindText ?? Texts.T["group.kind.google"];

    public int? Members => Group is { } g ? g.Cloud?.CountMembers ?? g.Exo?.CountMembers ?? g.Ad?.CountMembers : Google?.CountMembers;

    public TenantSystems Systems => (Group is { } g ? SystemsOf(g) : TenantSystems.None) | (Google is null ? TenantSystems.None : TenantSystems.GoogleWorkspace);

    public string Route => Group is { } g ? g.Ref.Route! : GoogleRoute(Google!);

    public static TenantSystems SystemsOf(Group g) => (g.Ad is null ? TenantSystems.None : TenantSystems.ActiveDirectory)
        | (g.Cloud is null && g.Exo is null ? TenantSystems.None : TenantSystems.Microsoft365);

    /// <summary>A reference to a group of Google, for a picker and a link.</summary>
    public static ObjectRef GoogleRef(GoogleGroup g) => new(ObjectKind.Group, GooglePrefix + g.Id, g.Name.Length > 0 ? g.Name : g.Email, Texts.T["group.kind.google"]);

    public static string GoogleRoute(GoogleGroup g) => "google-groep/" + Uri.EscapeDataString(g.Id);

    /// <summary>The group of Google with the address of this group, or null.</summary>
    public static GoogleGroup? GoogleOf(InventoryData d, Group g) => g.Mail.Length == 0 ? null : d.GoogleGroups.FirstOrDefault(x => HasAddress(x, g.Mail));

    /// <summary>The group of AD or Microsoft 365 with the address of this group of Google, or null.</summary>
    public static Group? Counterpart(InventoryData d, GoogleGroup g) => d.Index.Groups.FirstOrDefault(x => x.Mail.Length > 0 && HasAddress(g, x.Mail));

    private static bool HasAddress(GoogleGroup g, string address)
        => string.Equals(g.Email, address, StringComparison.OrdinalIgnoreCase) || g.Aliases.Contains(address, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<GroupRow> All(InventoryData d) => Of(d, d.Index.Groups, withGoogleOnly: true);

    /// <summary>The rows for these groups, each with its counterpart in Google; and then the groups only Google has.</summary>
    public static IReadOnlyList<GroupRow> Of(InventoryData d, IEnumerable<Group> groups, bool withGoogleOnly)
    {
        if (d.GoogleGroups.Count == 0)
        {
            return groups.Select(g => new GroupRow(g, null)).ToList();
        }

        var onAddress = new Dictionary<string, GoogleGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in d.GoogleGroups)
        {
            foreach (var address in g.Aliases.Prepend(g.Email).Where(a => a.Length > 0))
            {
                onAddress.TryAdd(address, g);
            }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var rows = groups.Select(g =>
        {
            var google = g.Mail.Length > 0 && onAddress.TryGetValue(g.Mail, out var found) && used.Add(found.Id) ? found : null;
            return new GroupRow(g, google);
        }).ToList();
        if (withGoogleOnly)
        {
            rows.AddRange(d.GoogleGroups.Where(g => !used.Contains(g.Id)).Select(g => new GroupRow(null, g)));
        }

        return rows;
    }
}

/// <summary>A row of the one list of rooms (U46): a room of Exchange or a calendar resource of Google.</summary>
public sealed record RoomRow(Room? Room, GoogleResource? Google)
{
    public string Key => Room?.Smtp ?? GroupRow.GooglePrefix + Google!.Id;
    public string Name => Room?.DisplayName ?? Google!.Name;
    public string Address => Room?.Smtp ?? Google!.Email;
    public string Building => Room?.Building ?? Google!.Building;
    public string Floor => Room?.Floor ?? Google!.Floor;
    public int? Capacity => Room is { } r ? r.Capacity : Google!.Capacity;
    public TenantSystems Systems => Room is null ? TenantSystems.GoogleWorkspace : TenantSystems.Microsoft365;
    public string Route => Room is { } r ? "room/" + Uri.EscapeDataString(r.Smtp) : "google-bron/" + Uri.EscapeDataString(Google!.Id);

    public static IReadOnlyList<RoomRow> All(InventoryData d)
        => d.Rooms.Select(r => new RoomRow(r, null)).Concat(d.GoogleResources.Select(r => new RoomRow(null, r))).ToList();
}

/// <summary>A group somebody is a direct member of, and the systems where that is so (U46).</summary>
public sealed record PersonGroup(GroupRow Row, TenantSystems In, GoogleMembership? Google)
{
    /// <summary>The groups of a person in AD and Microsoft 365, with those of Google when they were read (they are only read
    /// on demand); a group with the same address in both is one row.</summary>
    public static IReadOnlyList<PersonGroup> Of(InventoryData d, Person person, IReadOnlyList<GoogleMembership>? google)
    {
        var ad = d.AdGroupsOf(person).Select(g => g.DistinguishedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cloud = d.CloudGroupsOf(person).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = (google ?? Array.Empty<GoogleMembership>()).ToList();
        var rows = new List<PersonGroup>();
        foreach (var g in d.Index.GroupsOf(person))
        {
            var inAd = g.Ad is not null && ad.Contains(g.Ad.DistinguishedName);
            var inCloud = (g.Cloud is not null && cloud.Contains(g.Cloud.Id)) || (g.Exo is not null && !inAd);
            var same = GroupRow.GoogleOf(d, g) is { } x ? left.FirstOrDefault(m => m.Group.Id == x.Id) : null;
            if (same is not null)
            {
                left.Remove(same);
            }

            rows.Add(new(new GroupRow(g, same?.Group), (inAd ? TenantSystems.ActiveDirectory : TenantSystems.None) | (inCloud ? TenantSystems.Microsoft365 : TenantSystems.None)
                | (same is null ? TenantSystems.None : TenantSystems.GoogleWorkspace), same));
        }

        return rows.Concat(left.Select(m => new PersonGroup(new GroupRow(null, m.Group), TenantSystems.GoogleWorkspace, m)))
            .OrderBy(r => r.Row.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
