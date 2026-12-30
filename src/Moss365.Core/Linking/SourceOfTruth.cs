using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Storage;

namespace Moss365.Core.Linking;

/// <summary>The kinds of objects that have a source of truth (G0, U33).</summary>
public enum TruthKind
{
    Users,
    Groups,
}

/// <summary>Where Google Workspace gets its users and groups, which Moss365 cannot see (G0, U33).</summary>
public enum GoogleFeed
{
    /// <summary>Not chosen yet: asked on the page.</summary>
    Unknown,

    /// <summary>Managed in Google itself: Google is a source of its own.</summary>
    Itself,

    /// <summary>From Entra ID, by the provisioning of the enterprise app for Google.</summary>
    FromEntra,

    /// <summary>From AD, by Google Cloud Directory Sync.</summary>
    FromAd,
}

/// <summary>Where Entra ID gets its users when no AD is synchronised to it (G5): the automatic provisioning of Google
/// for Microsoft 365 makes and changes them, with Google as the sign-in.</summary>
public enum EntraFeed
{
    Unknown,
    Itself,
    FromGoogle,
}

/// <summary>Where people type their password for a platform (G5): with single sign-on that is another one.</summary>
public enum SignInPlace
{
    Unknown,
    Microsoft,
    Google,
    Elsewhere,
}

/// <summary>The choices of a tenant (document <c>bron</c>): what Moss365 cannot see.</summary>
public sealed record SourceSettings
{
    /// <summary>Where Google gets its users.</summary>
    public GoogleFeed GoogleUsers { get; init; } = GoogleFeed.Unknown;

    /// <summary>Where Google gets its groups.</summary>
    public GoogleFeed GoogleGroups { get; init; } = GoogleFeed.Unknown;

    /// <summary>Directory Sync also carries the passwords to Google (Password Sync).</summary>
    public bool? GooglePasswordSync { get; init; }

    /// <summary>Where Entra ID gets its users (G5), asked when AD is not synchronised to it.</summary>
    public EntraFeed EntraUsers { get; init; } = EntraFeed.Unknown;

    /// <summary>The fields the synchronisation to the platform that follows does not carry (G5): they are written on that
    /// platform itself. Only fields of <see cref="SourceOfTruth.OptionalFields"/>.</summary>
    public IReadOnlyList<string> NotCarried { get; init; } = Array.Empty<string>();

    /// <summary>Where people sign in for Google, and for Microsoft 365 (G5: single sign-on).</summary>
    public SignInPlace GoogleSignIn { get; init; } = SignInPlace.Unknown;
    public SignInPlace MicrosoftSignIn { get; init; } = SignInPlace.Unknown;
}

/// <summary>
/// The source of truth per tenant (G0, U33): per kind of object a chain from the source to what follows it. Moss365
/// proposes the chain from what it sees (Entra Connect marks what it synchronises) and asks what it cannot see (whether
/// Google gets its users from Entra, from AD or keeps them itself). A change goes to the source; the other platforms show
/// "follows from".
/// </summary>
public static class SourceOfTruth
{
    public const string Document = "bron";

    /// <summary>The fields a synchronisation between Google and another platform may leave out (the names of Google): names
    /// and whether the account is on always come along.</summary>
    public static IReadOnlyList<string> OptionalFields { get; } = new[] { Google.GooglePlans.Department, Google.GooglePlans.EmployeeId, Google.GooglePlans.OrgUnitPath };

    /// <summary>Entra ID follows from Google (G5): chosen for the tenant, and not contradicted by what Moss365 sees (Entra
    /// Connect synchronises from AD) or by Google following from Entra.</summary>
    public static bool EntraFollowsGoogle(TenantSystems systems, InventoryData data, SourceSettings settings)
        => systems.HasGoogle() && systems.HasMicrosoft365() && settings.EntraUsers == EntraFeed.FromGoogle
           && settings.GoogleUsers != GoogleFeed.FromEntra && !(systems.HasAd() && Synchronised(TruthKind.Users, data));

    /// <summary>The chain of a kind: the source first, then the platforms that follow it; a platform on its own is a
    /// chain of one.</summary>
    public static IReadOnlyList<IReadOnlyList<Platform>> Chains(TruthKind kind, TenantSystems systems, InventoryData data, SourceSettings settings)
    {
        var chains = new List<List<Platform>>();
        var adToEntra = systems.HasAd() && systems.HasMicrosoft365() && Synchronised(kind, data);
        var googleToEntra = kind == TruthKind.Users && EntraFollowsGoogle(systems, data, settings);
        if (adToEntra)
        {
            chains.Add(new List<Platform> { Platform.ActiveDirectory, Platform.EntraId });
        }
        else
        {
            if (systems.HasAd()) chains.Add(new List<Platform> { Platform.ActiveDirectory });
            if (systems.HasMicrosoft365() && !googleToEntra) chains.Add(new List<Platform> { Platform.EntraId });
        }

        if (systems.HasGoogle())
        {
            var feed = kind == TruthKind.Users ? settings.GoogleUsers : settings.GoogleGroups;
            var follows = feed switch
            {
                GoogleFeed.FromEntra when systems.HasMicrosoft365() => Platform.EntraId,
                GoogleFeed.FromAd when systems.HasAd() => Platform.ActiveDirectory,
                _ => (Platform?)null,
            };
            if (follows is { } after && chains.FirstOrDefault(c => c.Contains(after)) is { } chain)
            {
                chain.Add(Platform.GoogleWorkspace);
            }
            else
            {
                chains.Add(new List<Platform> { Platform.GoogleWorkspace });
            }

            if (googleToEntra)
            {
                chains.First(c => c.Contains(Platform.GoogleWorkspace)).Add(Platform.EntraId);
            }
        }

        return chains;
    }

    /// <summary>The platform a platform follows for a kind of object, or null when it is a source itself.</summary>
    public static Platform? FollowsFrom(Platform platform, TruthKind kind, TenantSystems systems, InventoryData data, SourceSettings settings)
        => Chains(kind, systems, data, settings).FirstOrDefault(c => c.Contains(platform)) is { } chain && chain[0] != platform
            ? chain[0]
            : null;

    /// <summary>What Moss365 cannot see and asks (the questions on the page that are still open).</summary>
    public static IReadOnlyList<TruthKind> OpenQuestions(TenantSystems systems, SourceSettings settings)
        => !systems.HasGoogle() || (!systems.HasAd() && !systems.HasMicrosoft365())
            ? Array.Empty<TruthKind>()
            : new[] { TruthKind.Users, TruthKind.Groups }.Where(k => (k == TruthKind.Users ? settings.GoogleUsers : settings.GoogleGroups) == GoogleFeed.Unknown).ToList();

    /// <summary>The choices Google can get for a tenant: from the systems it has.</summary>
    public static IReadOnlyList<GoogleFeed> Feeds(TenantSystems systems)
    {
        var list = new List<GoogleFeed> { GoogleFeed.Itself };
        if (systems.HasMicrosoft365()) list.Add(GoogleFeed.FromEntra);
        if (systems.HasAd()) list.Add(GoogleFeed.FromAd);
        return list;
    }

    public static string Name(GoogleFeed feed) => Texts.T["source.feed." + feed.ToString().ToLowerInvariant()];

    public static string Name(EntraFeed feed) => Texts.T["source.entra." + feed.ToString().ToLowerInvariant()];

    public static string Name(SignInPlace place) => Texts.T["source.sign-in." + place.ToString().ToLowerInvariant()];

    /// <summary>The question about Entra makes sense: a tenant with both, no synchronisation from AD, and Google does not
    /// follow from Entra.</summary>
    public static bool AsksEntra(TenantSystems systems, InventoryData data, GoogleFeed googleUsers)
        => systems.HasGoogle() && systems.HasMicrosoft365() && googleUsers != GoogleFeed.FromEntra && !(systems.HasAd() && Synchronised(TruthKind.Users, data));

    /// <summary>
    /// Entra Connect synchronises this kind: most accounts (or groups) in Entra that also exist in AD are marked as
    /// synchronised. Without data the answer is no (two sources, until a read says otherwise).
    /// </summary>
    public static bool Synchronised(TruthKind kind, InventoryData data)
        => kind == TruthKind.Users
            ? data.EntraUsers.Any(u => u.OnPremisesSyncEnabled)
            : data.CloudGroups.Values.Any(g => g.FromAd);
}
