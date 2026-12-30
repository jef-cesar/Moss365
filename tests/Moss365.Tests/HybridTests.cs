using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Security;
using Moss365.Core.Storage;
using Xunit;

namespace Moss365.Tests;

/// <summary>G5: in every hybrid environment of chapter 15 a field of a person is written once at each source, and never
/// where a synchronisation would overwrite it.</summary>
public class HybridTests
{
    private const TenantSystems All = TenantSystems.Both | TenantSystems.GoogleWorkspace;
    private const TenantSystems CloudAndGoogle = TenantSystems.Microsoft365 | TenantSystems.GoogleWorkspace;
    private const TenantSystems AdAndGoogle = TenantSystems.ActiveDirectory | TenantSystems.GoogleWorkspace;

    private static readonly OrganisationConfig Config = new();

    private static readonly GoogleUser Google = new()
    {
        Id = "g-an", PrimaryEmail = "an@contoso.com", GivenName = "An", FamilyName = "Maes", Name = "An Maes", Department = "Verkoop", EmployeeId = "7", OrgUnitPath = "/",
    };

    private static Person Person(TenantSystems systems) => new()
    {
        Key = systems.HasFlag(TenantSystems.ActiveDirectory) ? "ad:an" : "entra:e-an",
        Ad = systems.HasFlag(TenantSystems.ActiveDirectory)
            ? new AdUser { SamAccountName = "an", DisplayName = "An Maes", GivenName = "An", Surname = "Maes", Department = "Verkoop", EmployeeId = "7", DistinguishedName = "CN=An,OU=Users,DC=contoso,DC=com", Enabled = true }
            : null,
        Entra = systems.HasFlag(TenantSystems.Microsoft365)
            ? new EntraUser { Id = "e-an", UserPrincipalName = "an@contoso.com", DisplayName = "An Maes", GivenName = "An", Surname = "Maes", Department = "Verkoop", EmployeeId = "7", AccountEnabled = true, OnPremisesSyncEnabled = systems.HasFlag(TenantSystems.ActiveDirectory) }
            : null,
        Google = Google,
    };

    private static InventoryData Data(TenantSystems systems) => new()
    {
        AdUsers = Person(systems).Ad is { } a ? new[] { a } : Array.Empty<AdUser>(),
        EntraUsers = Person(systems).Entra is { } e ? new[] { e } : Array.Empty<EntraUser>(),
        GoogleUsers = new[] { Google },
    };

    private static HybridContext Context(TenantSystems systems, SourceSettings settings) => HybridContext.Of(systems, Data(systems), settings);

    private static PlanOutcome Edit(TenantSystems systems, SourceSettings settings, Action<UserDesired> change, bool alsoGoogle = true)
    {
        var p = Person(systems);
        var desired = UserDesired.Of(p);
        change(desired);
        return AttributePlans.User(Data(systems), Config, p, desired, Context(systems, settings) with { AlsoGoogle = alsoGoogle });
    }

    // Every hybrid environment: what the tenant says, and where a new department is written
    public static TheoryData<string, TenantSystems, SourceSettings, string> Environments => new()
    {
        { "AD with Directory Sync, no Microsoft 365", AdAndGoogle, new SourceSettings { GoogleUsers = GoogleFeed.FromAd }, "AdSetAttributes" },
        { "AD, Entra and Directory Sync", All, new SourceSettings { GoogleUsers = GoogleFeed.FromAd }, "AdSetAttributes" },
        { "AD, Entra and provisioning from Entra", All, new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }, "AdSetAttributes" },
        { "Entra with provisioning to Google", CloudAndGoogle, new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }, "GraphSetAttributes" },
        { "Google with provisioning to Microsoft 365", CloudAndGoogle, new SourceSettings { GoogleUsers = GoogleFeed.Itself, EntraUsers = EntraFeed.FromGoogle }, "GoogleUpdateUser" },
        { "side by side in the cloud", CloudAndGoogle, new SourceSettings { GoogleUsers = GoogleFeed.Itself, EntraUsers = EntraFeed.Itself }, "GraphSetAttributes,GoogleUpdateUser" },
        { "AD and Entra with Google on its own", All, new SourceSettings { GoogleUsers = GoogleFeed.Itself }, "AdSetAttributes,GoogleUpdateUser" },
        { "nothing answered yet", All, new SourceSettings(), "AdSetAttributes,GoogleUpdateUser" },
    };

    [Theory]
    [MemberData(nameof(Environments))]
    public void ADepartmentIsWrittenOnceAtEachSource(string environment, TenantSystems systems, SourceSettings settings, string actions)
    {
        var outcome = Edit(systems, settings, d => d.Department = "Inkoop");
        Assert.True(actions == string.Join(",", outcome.Plan.Select(w => w.ChangeAction)), $"{environment}: {string.Join(",", outcome.Plan.Select(w => w.ChangeAction))}");
        Assert.All(outcome.Plan, w => Assert.Equal("Inkoop", w.Parameters["department"]));
        Assert.All(outcome.Plan, w => Assert.Equal("Verkoop", w.Previous!["department"])); // can be undone on every platform
        Assert.Empty(outcome.Errors);
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public void NoEnvironmentWritesWhereASynchronisationOverwritesIt(string environment, TenantSystems systems, SourceSettings settings, string actions)
    {
        var chains = SourceOfTruth.Chains(TruthKind.Users, systems, Data(systems), settings);
        var sources = chains.Select(c => c[0]).ToHashSet();
        var outcome = Edit(systems, settings, d => { d.GivenName = "Anna"; d.Surname = "Maas"; d.EmployeeId = "8"; });
        Assert.NotEmpty(outcome.Plan);
        Assert.True(outcome.Plan.All(w => sources.Contains(Platforms.Of(w))), $"{environment} ({actions})");
        Assert.Equal(sources.Count, outcome.Plan.Count);
    }

    [Fact]
    public void AFieldTheSynchronisationLeavesOutIsWrittenOnThePlatformItself()
    {
        var settings = new SourceSettings { GoogleUsers = GoogleFeed.FromEntra, NotCarried = new[] { GooglePlans.EmployeeId } };
        var outcome = Edit(All, settings, d => { d.EmployeeId = "8"; d.Department = "Inkoop"; });
        var google = Assert.Single(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleUpdateUser);
        Assert.Equal(new[] { GooglePlans.EmployeeId }, google.Parameters.Keys);
        Assert.Equal(2, outcome.Plan.First(w => w.ChangeAction == ChangeAction.AdSetAttributes).Parameters.Count(p => p.Key is "department" or "employeeID"));

        // From Google to Entra, without the department: that one goes to Entra
        settings = new SourceSettings { EntraUsers = EntraFeed.FromGoogle, NotCarried = new[] { GooglePlans.Department } };
        outcome = Edit(CloudAndGoogle, settings, d => { d.Department = "Inkoop"; d.Surname = "Maas"; });
        Assert.Equal(new[] { "department" }, outcome.Plan.First(w => w.ChangeAction == ChangeAction.GraphSetAttributes).Parameters.Keys);
        Assert.Contains(GooglePlans.FamilyName, outcome.Plan.First(w => w.ChangeAction == ChangeAction.GoogleUpdateUser).Parameters.Keys);
    }

    [Fact]
    public void SideBySideCanStayOnOnePlatformWhenChosen()
        => Assert.Equal(ChangeAction.GraphSetAttributes, Assert.Single(Edit(CloudAndGoogle, new SourceSettings(), d => d.Department = "Inkoop", alsoGoogle: false).Plan).ChangeAction);

    [Fact]
    public void WhatEntraMakesFromGoogleIsNotWrittenInEntra()
    {
        var outcome = Edit(CloudAndGoogle, new SourceSettings { EntraUsers = EntraFeed.FromGoogle }, d => { d.DisplayName = "Anna Maes"; d.JobTitle = "Chef"; });
        var entra = Assert.Single(outcome.Plan); // the job title does not follow
        Assert.Equal(ChangeAction.GraphSetAttributes, entra.ChangeAction);
        Assert.Equal(new[] { "jobTitle" }, entra.Parameters.Keys);
        Assert.Contains("Google Workspace", Assert.Single(outcome.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AnInvalidValueGoesNowhere()
    {
        var outcome = Edit(All, new SourceSettings(), d => d.EmployeeId = "12345678901234567");
        Assert.Empty(outcome.Plan);
        Assert.Single(outcome.Errors);
        outcome = Edit(CloudAndGoogle, new SourceSettings { EntraUsers = EntraFeed.FromGoogle }, d => d.EmployeeId = "12345678901234567");
        Assert.Empty(outcome.Plan);
        Assert.Single(outcome.Errors);
    }

    [Fact]
    public void WithoutAGoogleAccountNothingChanges()
    {
        var p = new Person { Key = "ad:an", Ad = Person(All).Ad, Entra = Person(All).Entra };
        var desired = UserDesired.Of(p);
        desired.Department = "Inkoop";
        Assert.Equal(ChangeAction.AdSetAttributes, Assert.Single(AttributePlans.User(Data(All), Config, p, desired, Context(All, new SourceSettings())).Plan).ChangeAction);
    }

    [Fact]
    public void EntraFollowsGoogleOnlyWhenNothingContradictsIt()
    {
        var fromGoogle = new SourceSettings { EntraUsers = EntraFeed.FromGoogle };
        Assert.True(SourceOfTruth.EntraFollowsGoogle(CloudAndGoogle, Data(CloudAndGoogle), fromGoogle));
        Assert.False(SourceOfTruth.EntraFollowsGoogle(All, Data(All), fromGoogle)); // Entra Connect is seen
        Assert.False(SourceOfTruth.EntraFollowsGoogle(CloudAndGoogle, Data(CloudAndGoogle), fromGoogle with { GoogleUsers = GoogleFeed.FromEntra }));
        Assert.False(SourceOfTruth.EntraFollowsGoogle(TenantSystems.Microsoft365, Data(TenantSystems.Microsoft365), fromGoogle));

        var chains = SourceOfTruth.Chains(TruthKind.Users, CloudAndGoogle, Data(CloudAndGoogle), fromGoogle);
        Assert.Equal(new[] { Platform.GoogleWorkspace, Platform.EntraId }, Assert.Single(chains));
        // The groups are not provisioned from Google
        Assert.Equal(2, SourceOfTruth.Chains(TruthKind.Groups, CloudAndGoogle, Data(CloudAndGoogle), fromGoogle).Count);

        // Directory Sync to Google, and from there to Entra
        var chain = Assert.Single(SourceOfTruth.Chains(TruthKind.Users, All, Data(CloudAndGoogle), new SourceSettings { GoogleUsers = GoogleFeed.FromAd, EntraUsers = EntraFeed.FromGoogle }));
        Assert.Equal(new[] { Platform.ActiveDirectory, Platform.GoogleWorkspace, Platform.EntraId }, chain);
    }

    [Fact]
    public void ACompromisedAccountIsAlsoClosedInGoogle()
    {
        var data = Data(CloudAndGoogle);
        var p = Person(CloudAndGoogle);
        var plan = CompromisedAccount.Plan(data, p, "Nieuw-Wachtwoord-1", GoogleSource.Itself).Plan;
        var google = plan.Where(w => w.TargetSystem == TargetSystem.Google).Select(w => w.ChangeAction).ToList();
        Assert.Equal(new[] { ChangeAction.GoogleSetPassword, ChangeAction.GoogleClearRecovery, ChangeAction.GoogleRevokeTokens, ChangeAction.GoogleSignOut, ChangeAction.GoogleUpdateUser }, google);
        Assert.All(plan, w => Assert.DoesNotContain("Nieuw-Wachtwoord-1", w.Description + w.NewValue + string.Join(";", w.Parameters.Values), StringComparison.Ordinal));

        // When Google follows from Entra the block reaches it with the synchronisation; signing out happens now
        var follows = new GoogleSource(Platform.EntraId, GoogleFeed.FromEntra, false);
        google = CompromisedAccount.Plan(data, p, "Nieuw-Wachtwoord-1", follows).Plan.Where(w => w.TargetSystem == TargetSystem.Google).Select(w => w.ChangeAction).ToList();
        Assert.DoesNotContain(ChangeAction.GoogleUpdateUser, google);
        Assert.Contains(ChangeAction.GoogleSignOut, google);

        // Only in Google
        var alone = new Person { Key = "google:g-an", Google = Google };
        Assert.All(CompromisedAccount.Plan(data, alone, "Nieuw-Wachtwoord-1").Plan, w => Assert.Equal(TargetSystem.Google, w.TargetSystem));
    }

    [Fact]
    public void APasswordOnTheWrongPlatformWarns()
    {
        Assert.Null(Assert.Single(GooglePlans.Password(Google, "Nieuw-Wachtwoord-1", true, GoogleSource.Itself).Plan).Warning);
        var warned = Assert.Single(GooglePlans.Password(Google, "Nieuw-Wachtwoord-1", true, GoogleSource.Itself with { SignIn = SignInPlace.Microsoft }).Plan);
        Assert.Contains("Microsoft", warned.Warning, StringComparison.Ordinal);
        var tap = Moss365.Core.Helpdesk.HelpdeskTools.TemporaryAccessPass(Person(CloudAndGoogle), 60, true, SignInPlace.Google).Plan.Last();
        Assert.Contains("Google", tap.Warning, StringComparison.Ordinal);
    }
}
