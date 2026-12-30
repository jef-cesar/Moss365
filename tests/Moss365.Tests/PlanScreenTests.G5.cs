using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.UI.Components;
using Moss365.UI.Pages;
using Xunit;

namespace Moss365.Tests;

/// <summary>G5: hybrid environments: the questions about the source, writing once, and the differences between platforms.</summary>
public sealed partial class PlanScreenTests
{
    /// <summary>The sample with names and departments filled in, one department another one than in AD.</summary>
    private static GoogleData GoogleNamed() => GoogleSample() with
    {
        Users = new[]
        {
            new GoogleUser { Id = "g-cas", PrimaryEmail = "cas.vos@test.be", Name = "Kas Vos", GivenName = "Kas", FamilyName = "Vos", Department = "Thuiszorg", OrgUnitPath = "/Zorg", TwoStepEnrolled = true },
            new GoogleUser { Id = "g-nieuw", PrimaryEmail = "nieuw@test.be", Name = "Nieuw Persoon", GivenName = "Nieuw", FamilyName = "Persoon" },
        },
    };

    [Fact]
    public void TheSourcePageAsksWhatMoss365CannotSee()
    {
        var (hub, _, s, ctx) = GoogleTenant("g5-bron");
        using var _1 = hub;
        using var _2 = ctx;
        var cut = ctx.RenderComponent<SourcePage>();
        Assert.Contains("Waar mensen zich aanmelden", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("#velden")); // nothing synchronises yet
        Do(cut, () => cut.Find("#google select").Change(nameof(GoogleFeed.FromEntra)));
        Assert.Equal(2, cut.FindAll("#velden input").Count); // provisioning from Entra never carries the organisational unit
        Do(cut, () => cut.FindAll("#velden input")[1].Change(true));
        Do(cut, () => cut.FindAll("#aanmelden select")[0].Change(nameof(SignInPlace.Microsoft)));
        Do(cut, () => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Bewaren").Click());
        Assert.Equal((GoogleFeed.FromEntra, SignInPlace.Microsoft, GooglePlans.EmployeeId), (s.SourceSettings.GoogleUsers, s.SourceSettings.GoogleSignIn, Assert.Single(s.SourceSettings.NotCarried)));
        Assert.Equal("Microsoft", s.ChangeLog.Recent(3).First(r => r.ChangeAction == "SourceOfTruth").Parameters["aanmelden-google"]);

        // A circle is refused, on the page and when saving
        Do(cut, () => cut.FindAll("#aanmelden select")[1].Change(nameof(SignInPlace.Google)));
        Assert.True(cut.FindAll("button").Single(b => b.TextContent.Trim() == "Bewaren").HasAttribute("disabled"));
        Assert.Throws<InvalidOperationException>(() => s.SaveSource(new SourceSettings { GoogleUsers = GoogleFeed.FromEntra, EntraUsers = EntraFeed.FromGoogle }));
    }

    [Fact]
    public void AnEditGoesToBothSourcesWhenTheyStandSideBySide()
    {
        var (hub, factory, s, ctx) = GoogleTenant("g5-bewerken");
        using var _1 = hub;
        using var _2 = ctx;
        var person = s.Data.Persons.First(p => p.Google?.PrimaryEmail == "cas.vos@test.be" && p.Ad is not null);
        var cut = ctx.RenderComponent<EditUser>(p => p.Add(x => x.Person, person));
        Do(cut, () => cut.FindAll(".kb-sectie button")[0].Click());
        Assert.Contains("cas.vos@test.be", cut.Markup, StringComparison.Ordinal); // the choice names the Google account
        Do(cut, () => cut.Find("input[aria-label='Voornaam']").Input("Casper"));
        Do(cut, () => cut.FindAll("button").First(b => b.TextContent.Trim() == "Plan maken").Click());
        var plan = cut.FindComponent<PlanView>().Instance.Plan;
        Assert.Equal(new[] { ChangeAction.AdSetAttributes, ChangeAction.GoogleUpdateUser }, plan.Select(w => w.ChangeAction));

        // Only at the source when Google follows: no choice, no second step
        s.SaveSource(new SourceSettings { GoogleUsers = GoogleFeed.FromAd });
        cut = ctx.RenderComponent<EditUser>(p => p.Add(x => x.Person, person));
        Do(cut, () => cut.Find("input[aria-label='Voornaam']").Input("Casper"));
        Do(cut, () => cut.FindAll("button").First(b => b.TextContent.Trim() == "Plan maken").Click());
        Assert.Equal(ChangeAction.AdSetAttributes, Assert.Single(cut.FindComponent<PlanView>().Instance.Plan).ChangeAction);
        Assert.NotNull(factory);
    }

    [Fact]
    public void TheDifferencesPageShowsEveryPlatformAndPutsRightAtTheSource()
    {
        var (hub, factory, s, ctx) = GoogleTenant("g5-verschillen", GoogleNamed());
        using var _1 = hub;
        using var _2 = ctx;
        var cut = ctx.RenderComponent<Compare>();
        Assert.Contains("Wie zit waar", cut.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("#waar button"));
        var cas = PersonDifferences.Compare(s.Data, s.Config, s.Systems, s.SourceSettings, s.MailSettings).First(d => d.Person.Google?.Id == "g-cas" && d.Field == "Department");
        Assert.True(cas.CanFix, cas.Explanation);

        // The value of the source is proposed; the person can choose another one
        Do(cut, () => cut.Find("input[placeholder='Filter op naam of kenmerk']").Input(cas.Person.Name));
        Do(cut, () => cut.FindAll("table[data-lijst='vergelijk'] tbody tr").First(r => r.TextContent.Contains("Dienst", StringComparison.Ordinal)).QuerySelector("button")!.Click());
        ConfirmSteady(cut, () => { if (cut.FindAll("#kiezen .kb-primair") is { Count: > 0 } b) b[0].Click(); });
        cut.WaitForAssertion(() => Assert.NotEmpty(factory.Executed), TimeSpan.FromSeconds(20));
        Assert.Contains(factory.Executed, w => w.ChangeAction == ChangeAction.GoogleUpdateUser && w.Target == "g-cas" && w.P("department") == "gezinszorg");
    }

    [Fact]
    public void WhoIsOnWhichPlatformsCanBeListed()
    {
        var (hub, _, s, ctx) = GoogleTenant("g5-waar");
        using var _1 = hub;
        using var _2 = ctx;
        var cut = ctx.RenderComponent<Compare>();
        var alone = PersonDifferences.Presence(s.Data).First(p => p.Platforms.Count == 1 && p.Platforms[0] == Platform.GoogleWorkspace);
        Do(cut, () => cut.FindAll("#waar button").First(b => b.TextContent.Contains("Google", StringComparison.Ordinal) && b.QuerySelectorAll(".kb-platform").Length == 1).Click());
        Assert.Equal(alone.Count, cut.FindAll("table[data-lijst='vergelijk-waar'] tbody tr").Count);
        Assert.Empty(cut.FindAll("table[data-lijst='vergelijk']"));
    }
}
