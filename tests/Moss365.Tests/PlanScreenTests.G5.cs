using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Mail;
using Moss365.Core.Migration;
using Moss365.Core.Storage;
using Moss365.UI.Components;
using Moss365.UI.Pages;
using Moss365.UI.Services;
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

    // ------------------------------------------------------------------ following a migration

    private sealed partial class FakeFactory
    {
        public MigrationSizes? UserSizes { get; set; } = new(new[] { new MigrationSize("cas.vos@test.be", 2048, 0) }, new DateOnly(2026, 12, 27));
    }

    private sealed partial class FakeGoogleConnection
    {
        public MigrationSizes? Sizes { get; set; }

        public Task<MigrationSizes?> ReadUserSizesAsync(CancellationToken cancel) => Task.FromResult(Sizes);
    }

    [Fact]
    public void ATestUserIsFollowedFromMicrosoftToGoogleOnThePage()
    {
        // The test user has no account in Google yet
        var before = GoogleSample();
        var (hub, factory, s, ctx) = GoogleTenant("g5-migratie", before with { Users = before.Users.Where(u => u.Id != "g-cas").ToArray() });
        using var _1 = hub;
        using var _2 = ctx;
        var cut = ctx.RenderComponent<MigrationPage>();
        Do(cut, () => cut.FindAll("#begin input[type=radio]")[1].Change(true));
        Do(cut, () => cut.Find("#begin .kb-primair").Click());
        Assert.Equal(MigrationDirection.ToGoogle, s.Migration!.Direction);
        Assert.Equal(MailSystem.ExchangeOnline, s.MailSettings.Default); // fixed, so that new MX records do not move everyone
        Person Cas() => s.Data.Persons.First(p => p.Ad?.SamAccountName == "cas.vos");
        MigrationRow Row() => s.MigrationNow!.Rows.Single(r => r.Person.Key == Cas().Key);
        Assert.Equal(MigrationStep.Account, Row().Next);

        // A wave with the test user
        Do(cut, () => cut.Find("#golven input:not([type=date])").Input("Testgroep"));
        Do(cut, () => cut.Find("#golven input[type=date]").Change("2027-01-15"));
        Do(cut, () => cut.FindAll("#golven button").Last().Click());
        var wave = Assert.Single(s.Migration.Waves);
        Assert.Equal(("Testgroep", new DateOnly(2027, 1, 15)), (wave.Name, wave.Date!.Value));
        void Choose()
        {
            Do(cut, () => cut.Find("table[data-lijst='migratie']")); // the list is there
            Do(cut, () => cut.FindAll("table[data-lijst='migratie'] tbody tr").Single(r => r.QuerySelector("a")?.TextContent == Cas().Name).QuerySelector("input[type=checkbox]")!.Click());
        }

        void Press(string text) => Do(cut, () => cut.FindAll("#kies button, #bevestig button").First(b => b.TextContent.Trim() == text).Click());
        void Tick(MigrationStep step)
        {
            Choose();
            Do(cut, () => cut.Find("#kies select[aria-label='Stap afvinken']").Change(step.ToString()));
            Press("Stap afvinken");
        }

        Choose();
        Press("In golf zetten");
        Assert.Equal("Testgroep", Row().Wave?.Name);

        // The account appears in Google with the next reading: seen by itself
        factory.GoogleFake = new FakeGoogleConnection(before) { Writer = factory, Sizes = new MigrationSizes(new[] { new MigrationSize("cas.vos@test.be", 1900, 0) }, new DateOnly(2026, 12, 26)) };
        Assert.True(s.StartLoading(LoadKind.Google));
        Assert.True(SpinWait.SpinUntil(() => !s.TaskBusy, TimeSpan.FromSeconds(20)));
        Assert.Equal((MigrationStatus.Seen, MigrationStep.Licence), (Row().Steps[MigrationStep.Account], Row().Next!.Value));
        Tick(MigrationStep.Licence);

        // The sizes on both sides show that the copy is nearly complete; nothing in OneDrive, so no files to move
        Do(cut, () => cut.FindAll("#personen button").First(b => b.TextContent.Trim() == "Groottes lezen").Click());
        cut.WaitForAssertion(() => Assert.Contains("2,0 GB", cut.Markup.Replace("2.0 GB", "2,0 GB", StringComparison.Ordinal), StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Equal((2048L, 1900L), (Row().From!.MailMb!.Value, Row().To!.MailMb!.Value));
        Assert.Equal(MigrationStatus.NotNeeded, Row().Steps[MigrationStep.Files]);

        // Saying that the mail lives there warns while the copy is not ticked, and asks first
        Choose();
        Press("Mail zit nu in Gmail");
        Assert.NotEmpty(cut.FindAll("#bevestig .kb-waarschuwing"));
        Assert.Equal(MailSystem.ExchangeOnline, s.MailOf(Cas()).System);
        Press("Annuleren");
        Do(cut, () => cut.FindAll("table[data-lijst='migratie'] tbody tr").Single(r => r.QuerySelector("a")?.TextContent == Cas().Name).QuerySelector("input[type=checkbox]")!.Click());
        Tick(MigrationStep.Mail);
        Choose();
        Press("Mail zit nu in Gmail");
        Assert.Empty(cut.FindAll("#bevestig .kb-waarschuwing"));
        Press("Ja, vastleggen");
        Assert.Equal(MailSystem.Gmail, s.MailOf(Cas()).System);
        Assert.Equal(MigrationStep.Checked, Row().Next);

        // The last step on the page of the person
        var card = ctx.RenderComponent<MigrationCard>(p => p.Add(x => x.Person, Cas()));
        Do(card, () => card.FindAll("input[type=checkbox]").Last().Change(true));
        Assert.True(Row().Done);
        Assert.Contains("Deze persoon is verhuisd", card.Markup, StringComparison.Ordinal);

        // Every step a line in the change log with the person as target, and nothing written on a platform
        var log = s.ChangeLog.Recent(50).Where(l => l.ChangeAction == "Migration").ToList();
        Assert.Equal(new[] { "Licence", "Mail", "Checked" }.OrderBy(x => x), log.Where(l => l.Target == Cas().Key && l.Parameters.ContainsKey("stap")).Select(l => l.Parameters["stap"]).OrderBy(x => x));
        Assert.Empty(factory.Executed);

        // Kept in the database of the tenant
        Assert.Contains("Testgroep", s.Database.ReadDocument(MigrationPlan.Document), StringComparison.Ordinal);
        var kept = System.Text.Json.JsonSerializer.Deserialize<MigrationPlan>(s.Database.ReadDocument(MigrationPlan.Document)!, new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }.WithLegacyNames())!;
        Assert.Equal(3, kept.Persons.Single(p => p.Value.Wave == wave.Id).Value.Ticks.Count);
        Assert.Contains("1900", s.Database.ReadDocument(MigrationSizeReading.Document), StringComparison.Ordinal);
    }

    [Fact]
    public void AMigrationIsRefusedWithoutTheRoleAndAfterItsEnd()
    {
        var (hub, _, s, ctx) = GoogleTenant("g5-migratie-rol");
        using var _1 = hub;
        using var _2 = ctx;
        s.StartMigration(MigrationDirection.ToMicrosoft365);
        Assert.Throws<InvalidOperationException>(() => s.StartMigration(MigrationDirection.ToGoogle)); // one at a time
        var person = s.MigrationNow!.Rows[0].Person;
        Assert.Throws<InvalidOperationException>(() => s.TickMigration(new[] { person }, MigrationStep.Account, true)); // Moss365 sees that itself
        Assert.Throws<InvalidOperationException>(() => s.TickTenantStep("mx", true));
        s.TickTenantStep("coexistence", true);
        Assert.Equal(MigrationStatus.Ticked, s.MigrationNow.Tenant.Single(t => t.Key == "coexistence").Status);
        s.StayBehind(new[] { person }, true);
        Assert.DoesNotContain(s.MigrationNow.Moving, r => r.Person.Key == person.Key);

        // A wave taken away leaves its persons in the migration
        s.SaveWave(new MigrationWave("w1", " Golf 1 ", null));
        s.PutInWave(new[] { person }, "w1");
        Assert.False(s.Migration!.Of(person).Stays); // in a wave: moves after all
        s.RemoveWave("w1");
        Assert.Null(s.MigrationNow.Rows.Single(r => r.Person.Key == person.Key).Wave);

        s.EndMigration(true);
        Assert.False(s.Migrating);
        Assert.False(s.MailSettings.DomainsAside);
        Assert.Throws<InvalidOperationException>(() => s.TickMigration(new[] { person }, MigrationStep.Mail, true));
        var cut = ctx.RenderComponent<MigrationPage>();
        Assert.Contains("afgesloten op", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("#personen thead input[type=checkbox]"));
        s.EndMigration(false);
        Assert.True(s.Migrating);
    }
}
