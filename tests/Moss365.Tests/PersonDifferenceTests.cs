using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Mail;
using Moss365.Core.Storage;
using Xunit;

namespace Moss365.Tests;

/// <summary>G5: one person over AD, Entra ID and Google Workspace: who is where, and what differs.</summary>
public class PersonDifferenceTests
{
    private const TenantSystems All = TenantSystems.Both | TenantSystems.GoogleWorkspace;
    private const TenantSystems CloudAndGoogle = TenantSystems.Microsoft365 | TenantSystems.GoogleWorkspace;
    private static readonly OrganisationConfig Config = new();

    private static AdUser Ad(string name, bool on = true, string department = "Zorg") => new()
    {
        SamAccountName = name, UserPrincipalName = name + "@contoso.com", DisplayName = name, GivenName = name, Surname = "Test", Department = department, Enabled = on,
        DistinguishedName = $"CN={name},OU=Users,DC=contoso,DC=com",
    };

    private static EntraUser Entra(string name, bool on = true, string department = "Zorg", bool synced = true) => new()
    {
        Id = "e-" + name, UserPrincipalName = name + "@contoso.com", DisplayName = name, GivenName = name, Surname = "Test", Department = department, AccountEnabled = on,
        OnPremisesSyncEnabled = synced, OnPremisesSamAccountName = synced ? name : string.Empty, Licences = new[] { "SPE_E3" },
    };

    private static GoogleUser Google(string name, bool on = true, string department = "Zorg") => new()
    {
        Id = "g-" + name, PrimaryEmail = name + "@contoso.com", Name = name + " Test", GivenName = name, FamilyName = "Test", Department = department, Suspended = !on, OrgUnitPath = "/",
    };

    private static InventoryData Data(IEnumerable<AdUser>? ad, IEnumerable<EntraUser>? entra, IEnumerable<GoogleUser> google)
    {
        var data = new InventoryData { AdUsers = ad?.ToArray() ?? Array.Empty<AdUser>(), EntraUsers = entra?.ToArray() ?? Array.Empty<EntraUser>(), GoogleUsers = google.ToArray() };
        return data with { Persons = PersonLinks.Attach(InventoryLoader.LinkPersons(data.AdUsers, data.EntraUsers), data.GoogleUsers, new LinkSettings()).Persons };
    }

    private static IReadOnlyList<PersonDifference> Compare(InventoryData data, TenantSystems systems, SourceSettings? settings = null, MailLocationSettings? mail = null)
        => PersonDifferences.Compare(data, Config, systems, settings ?? new SourceSettings(), mail ?? new MailLocationSettings());

    [Fact]
    public void EveryPersonIsCountedOnceByPlatforms()
    {
        var data = Data(new[] { Ad("an"), Ad("bo") }, new[] { Entra("an"), Entra("cas", synced: false) }, new[] { Google("an"), Google("dirk") });
        var presence = PersonDifferences.Presence(data);
        Assert.Equal(4, presence.Sum(p => p.Count));
        Assert.Equal(new[] { "AD", "AD + Entra + Google", "Entra", "Google" }.OrderBy(x => x), presence.Select(p => p.Presence.Replace("Entra ID", "Entra").Replace("Google Workspace", "Google")).OrderBy(x => x));
    }

    [Fact]
    public void NothingDiffersWhenThePlatformsAgree()
        => Assert.Empty(Compare(Data(new[] { Ad("an") }, new[] { Entra("an") }, new[] { Google("an") }), All, new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }));

    [Fact]
    public void OffAtTheSourceAndStillOnInGoogleIsBlockedThereWithAPlan()
    {
        var data = Data(new[] { Ad("an", on: false) }, new[] { Entra("an", on: false) }, new[] { Google("an") });
        var d = Assert.Single(Compare(data, All), x => x.Kind == PersonDifferenceKind.Status);
        Assert.True(d.CanFix);
        Assert.Equal(Platform.ActiveDirectory, d.Right);
        Assert.Contains("Google", d.Explanation, StringComparison.Ordinal);
        var step = Assert.Single(PersonDifferences.Fix(data, Config, d, HybridContext.Of(All, data, new SourceSettings())).Plan);
        Assert.Equal(ChangeAction.GoogleUpdateUser, step.ChangeAction);
        Assert.Equal("True", step.Parameters[GooglePlans.Suspended]);
        Assert.Equal("False", step.Previous![GooglePlans.Suspended]);

        // Google follows from Entra: the synchronisation does it, there is nothing to write
        Assert.False(Assert.Single(Compare(data, All, new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }), x => x.Kind == PersonDifferenceKind.Status).CanFix);
    }

    [Fact]
    public void AnAccountIsNeverSwitchedOnFromHere()
    {
        var data = Data(null, new[] { Entra("an", synced: false) }, new[] { Google("an", on: false) });
        var d = Assert.Single(Compare(data, CloudAndGoogle), x => x.Kind == PersonDifferenceKind.Status);
        Assert.False(d.CanFix);
        Assert.Empty(PersonDifferences.Fix(data, Config, d, HybridContext.Of(CloudAndGoogle, data, new SourceSettings())).Plan);

        // The other way round the cloud account is blocked in Entra
        data = Data(null, new[] { Entra("an", synced: false) }, new[] { Google("an", on: false) });
        var settings = new SourceSettings { EntraUsers = EntraFeed.FromGoogle };
        Assert.False(Assert.Single(Compare(data, CloudAndGoogle, settings), x => x.Kind == PersonDifferenceKind.Status).CanFix); // Entra follows Google by itself
    }

    [Fact]
    public void AnotherDepartmentIsPutRightAtTheSourceOnly()
    {
        var data = Data(new[] { Ad("an", department: "Inkoop") }, new[] { Entra("an", department: "Inkoop") }, new[] { Google("an") });
        var hybrid = HybridContext.Of(All, data, new SourceSettings());
        var d = Assert.Single(Compare(data, All));
        Assert.Equal((PersonDifferenceKind.Field, "Department", Platform.ActiveDirectory, "Inkoop"), (d.Kind, d.Field, d.Right, d.RightValue));
        var step = Assert.Single(PersonDifferences.Fix(data, Config, d, hybrid).Plan);
        Assert.Equal((ChangeAction.GoogleUpdateUser, "Inkoop"), (step.ChangeAction, step.Parameters["department"]));

        // Google was right: AD is changed, Entra follows, Google already has it
        step = Assert.Single(PersonDifferences.Fix(data, Config, d, hybrid, "Zorg").Plan);
        Assert.Equal((ChangeAction.AdSetAttributes, "Zorg"), (step.ChangeAction, step.Parameters["department"]));

        // Google follows: nothing to write for the value of the source
        var follows = new SourceSettings { GoogleUsers = GoogleFeed.FromAd };
        d = Assert.Single(Compare(data, All, follows));
        Assert.False(d.CanFix);
        var outcome = PersonDifferences.Fix(data, Config, d, HybridContext.Of(All, data, follows));
        Assert.Empty(outcome.Plan);
        Assert.Single(outcome.Errors);
    }

    [Fact]
    public void AnEmptyFieldTakesTheValueThatIsThere()
    {
        var data = Data(null, new[] { Entra("an", department: "", synced: false), Entra("bo", synced: false) }, new[] { Google("an") });
        var d = Assert.Single(Compare(data, CloudAndGoogle), x => x.Kind == PersonDifferenceKind.Field);
        Assert.Equal(Platform.GoogleWorkspace, d.Right);
        var step = Assert.Single(PersonDifferences.Fix(data, Config, d, HybridContext.Of(CloudAndGoogle, data, new SourceSettings())).Plan);
        Assert.Equal((ChangeAction.GraphSetAttributes, "Zorg"), (step.ChangeAction, step.Parameters["department"]));
    }

    [Fact]
    public void AFieldAPlatformNeverGaveIsNoDifference()
    {
        // No department at all in Google: not used there, or not read in an older snapshot
        var data = Data(null, new[] { Entra("an", synced: false) }, new[] { Google("an", department: "") });
        Assert.Empty(Compare(data, CloudAndGoogle));
    }

    [Fact]
    public void SeveralAtOnceBecomeOnePlan()
    {
        var data = Data(null, new[] { Entra("an", synced: false, department: "Inkoop"), Entra("bo", synced: false, department: "Verkoop") }, new[] { Google("an"), Google("bo") });
        var differences = Compare(data, CloudAndGoogle);
        var plan = PersonDifferences.Fix(data, Config, differences, HybridContext.Of(CloudAndGoogle, data, new SourceSettings())).Plan;
        Assert.Equal(new[] { "Inkoop", "Verkoop" }, plan.Select(w => w.Parameters["department"]));
    }

    [Fact]
    public void ACounterpartIsMissedOnlyAlongASynchronisation()
    {
        var data = Data(null, new[] { Entra("an", synced: false), Entra("off", on: false, synced: false) }, new[] { Google("dirk") });
        Assert.DoesNotContain(Compare(data, CloudAndGoogle), d => d.Kind == PersonDifferenceKind.NoCounterpart); // side by side: only counted
        var chain = Compare(data, CloudAndGoogle, new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }).Where(d => d.Kind == PersonDifferenceKind.NoCounterpart).ToList();
        Assert.Equal(new[] { "e-an", "g-dirk" }, chain.Select(d => d.Person.Entra?.Id ?? d.Person.Google!.Id).OrderBy(x => x)); // not the account that is off

        // A cloud account next to Entra Connect is normal, a synchronised one without its AD account is not
        data = Data(new[] { Ad("an") }, new[] { Entra("an"), Entra("cloud", synced: false), Entra("weg") }, Array.Empty<GoogleUser>());
        Assert.Equal("e-weg", Assert.Single(Compare(data, TenantSystems.Both), d => d.Kind == PersonDifferenceKind.NoCounterpart).Person.Entra!.Id);
    }

    [Fact]
    public void MailWhereThePersonHasNoAccountIsTold()
    {
        var data = Data(null, new[] { Entra("an", synced: false), Entra("bo", synced: false) with { Licences = Array.Empty<string>() } }, new[] { Google("bo"), Google("dirk") });
        var found = Compare(data, CloudAndGoogle, mail: new MailLocationSettings { Default = MailSystem.ExchangeOnline }).Where(d => d.Kind == PersonDifferenceKind.Mailbox).ToList();
        Assert.Equal(new[] { "bo", "dirk Test" }, found.Select(d => d.Person.Name).OrderBy(x => x)); // no licence with an active Google account; only in Google
        found = Compare(data, CloudAndGoogle, mail: new MailLocationSettings { Default = MailSystem.Gmail }).Where(d => d.Kind == PersonDifferenceKind.Mailbox).ToList();
        Assert.Equal("an", Assert.Single(found).Person.Name);
    }

    [Fact]
    public void OnePlatformHasNoDifferences()
        => Assert.Empty(Compare(Data(null, new[] { Entra("an", synced: false) }, Array.Empty<GoogleUser>()), CloudAndGoogle));
}
