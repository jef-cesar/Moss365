using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Inventory;
using Moss365.Core.Mail;
using Moss365.Core.Permissions;
using Moss365.Core.Setup;
using Moss365.UI.Components;
using Moss365.UI.Pages;
using Moss365.UI.Services;
using Xunit;

namespace Moss365.Tests;

/// <summary>G3: a leaver and a new person over AD, Microsoft 365 and Google from the screens.</summary>
public sealed partial class PlanScreenTests
{
    private static void Tick(IRenderedFragment cut, string label, bool on = true)
        => Do(cut, () => cut.FindAll("label").First(l => l.TextContent.TrimStart().StartsWith(label, StringComparison.Ordinal)).QuerySelector("input[type=checkbox]")!.Change(on));

    [Fact]
    public void ALeaverWithMailInGmailIsOnePlanAndTheSuspensionWaitsForTheLastDay()
    {
        var (hub, f, s, ctx) = GoogleTenant("g3-uitdienst", null, GoogleParts.GmailSettings, GoogleParts.DataTransfer, GoogleParts.Vault);
        using var _ = hub;
        using var __ = ctx;
        var cas = s.Data.Persons.Single(p => p.Ad?.SamAccountName == "cas.vos");
        var successor = s.Data.Persons.Single(p => p.Google?.Id == "g-nieuw");
        s.SetMailDefault(MailSystem.Gmail);

        var page = ctx.RenderComponent<Offboarding>(p => p.Add(x => x.Key, cas.Key));
        Assert.Contains("Gmail", page.Markup, StringComparison.Ordinal);
        Do(page, () => page.Find("#opvolger").QuerySelectorAll("button").FirstOrDefault()?.Click());
        Do(page, () => page.Find("#opvolger input").Input("nieuw"));
        Do(page, () => page.FindAll("#opvolger .kb-keuzes button").First(b => b.TextContent.Contains("nieuw@test.be", StringComparison.OrdinalIgnoreCase)).Click());
        Tick(page, "Automatisch antwoord");
        Assert.Contains(successor.Name, page.Find("textarea").GetAttribute("value") ?? page.Find("textarea").TextContent, StringComparison.Ordinal);
        Tick(page, "Nieuwe mail doorsturen");
        Tick(page, "Google Drive en agenda");
        Tick(page, "De mailbox bewaren als PST");
        Do(page, () => page.Find("input[aria-label='Tot en met']").Change("2030-01-31"));

        ConfirmSteady(page, () => page.FindAll("button").First(b => b.TextContent == "Plan maken").Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleExportMailbox), TimeSpan.FromSeconds(10));
        Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.AdDisableAccount);
        Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleTransferData && w.P("naarId") == "g-nieuw");
        Assert.Contains(f.Executed, w => w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal));
        Assert.DoesNotContain(f.Executed, w => w.ChangeAction == ChangeAction.GoogleUpdateUser);
        page.WaitForAssertion(() => Assert.Contains("Ingepland op 31", page.Markup, StringComparison.Ordinal));
        Assert.All(f.Executed.Where(w => w.ChangeAction == ChangeAction.GoogleSetPassword), w => Assert.Null(w.Secret));

        // The last day is ready under Scheduled and never runs by itself
        var later = Assert.Single(s.Scheduled.Read());
        Assert.Equal(("2030-01-31", ScheduledKind.Plan), (later.When.ToString("yyyy-MM-dd"), later.Kind));
        Assert.Equal("True", Assert.Single(later.Changes).P("suspended"));

        // What goes on at Google, on the same page: the export is saved in a folder of choice and then removed
        Assert.True(SpinWait.SpinUntil(() => !s.TaskBusy, TimeSpan.FromSeconds(20)));
        var folder = Directory.CreateTempSubdirectory("moss365-map").FullName;
        try
        {
            var jobs = ctx.RenderComponent<GoogleLeaverJobs>();
            Assert.Contains("Nog niet opgevraagd", jobs.Markup, StringComparison.Ordinal);
            Do(jobs, () => jobs.FindAll("button").First(b => b.TextContent == "Status opvragen bij Google").Click());
            jobs.WaitForAssertion(() => Assert.Contains("3 / 3", jobs.Markup, StringComparison.Ordinal));
            Do(jobs, () => jobs.FindAll("button").First(b => b.TextContent == "Opslaan").Click());
            Do(jobs, () => jobs.Find("input[aria-label='Map voor de mailbox']").Input(folder));
            Do(jobs, () => jobs.FindAll("button").Last(b => b.TextContent == "Opslaan").Click());
            jobs.WaitForAssertion(() => Assert.Contains("mailbox.zip", jobs.Markup, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
            Assert.Equal("pst", File.ReadAllText(Path.Combine(folder, "mailbox.zip")));
            var line = s.ChangeLog.Recent(5).Single(l => l.ChangeAction == "MailboxExport");
            Assert.Contains("mailbox.zip: ", line.Parameters["sha256"], StringComparison.Ordinal);

            Confirm(jobs);
            jobs.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleRemoveExport && w.Target == "m-1/e-1"));
            Assert.DoesNotContain(s.GoogleJobs(), j => j.Kind == Moss365.Core.Google.GoogleJobKind.Export);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ANewPersonGetsAnAccountInAdAndInGoogleWithOnePassword()
    {
        var (hub, f, s, ctx) = GoogleTenant("g3-indienst");
        using var _ = hub;
        using var __ = ctx;
        var page = ctx.RenderComponent<NewUser>();
        Do(page, () => Field(page, "Voornaam").Change("Lien"));
        Do(page, () => Field(page, "Achternaam").Change("Maes"));
        Do(page, () => Field(page, "Soort", "select").Change("Gemeente"));
        Do(page, () => Field(page, "Dienst", "select").Change("cultuur"));
        Do(page, () => Field(page, "Kantoor", "select").Change("gemeentehuis"));
        Tick(page, "Ook een account maken in Google Workspace");
        ConfirmSteady(page, () => page.FindAll("button").First(b => b.TextContent == "Voorbeeld").Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleCreateUser), TimeSpan.FromSeconds(10));
        var ad = f.Executed.Single(w => w.ChangeAction == ChangeAction.AdCreateUser);
        var google = f.Executed.Single(w => w.ChangeAction == ChangeAction.GoogleCreateUser);
        Assert.Equal(ad.Id, google.DependentOf);
        Assert.Equal("lien.maes@test.be", google.Target);

        // Where Google follows from Entra nothing is offered; the page says where the account comes from
        s.SaveSource(new Moss365.Core.Linking.SourceSettings { GoogleUsers = Moss365.Core.Linking.GoogleFeed.FromEntra });
        page = Settled(ctx, s, () => ctx.RenderComponent<NewUser>());
        Assert.Contains("synchronisatie", page.Find("#ook-in-google").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("#ook-in-google input"));
    }

    [Fact]
    public void AScheduledCloudUserShowsItsPasswordAndKeepsTheFollowUp()
    {
        // Until 0.44 only a user in AD was recognised here: the password of a cloud user was lost
        var proposal = CloudUserPlans.NewUser(State.Data, State.Config, new NewUserRequest { GivenName = "Nora", Surname = "Wolk", InCloud = true, Domain = "test.be" });
        var later = new Change { TargetSystem = TargetSystem.Exchange, ChangeAction = ChangeAction.ExchangeAddGroupMember, Target = "groep@test.be", Description = "later" };
        State.Schedule(ScheduledPlans.Onboarding(proposal with { AfterSynchronisation = new[] { later } }, DateTimeOffset.Now.AddMinutes(-5), "jan"));
        var page = RenderComponent<Scheduled>();
        page.FindAll("button").First(b => b.TextContent == "Plan tonen").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("section.kb-plan")));
        Confirm(page);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".kb-geheim input")));
        Assert.True(page.Find(".kb-geheim input").GetAttribute("value")!.Length >= 12);
        Assert.Equal(proposal.Upn, Assert.Single(State.FollowUp.Read()).Upn);
    }

    [Fact]
    public void TheMailOfALeaverIsOnlySavedByWhoMayManage()
    {
        var (hub, _, s, ctx) = GoogleTenant("g3-rechten", null, GoogleParts.Vault);
        using var __ = hub;
        using var ___ = ctx;
        var job = new Moss365.Core.Google.GoogleJob(Moss365.Core.Google.GoogleJobKind.Export, "m-1/e-1", "cas.vos@test.be", "", DateTimeOffset.Now);
        var files = new[] { new Moss365.Core.Google.GoogleExportFile("b", "x.zip", 3, "") };
        s.Config.Roles = RolesMode.Required;
        Assert.False(s.Can(Permission.Manage));
        var (saved, error) = s.SaveGoogleExportAsync(job, files, Path.GetTempPath(), null).GetAwaiter().GetResult();
        Assert.Null(saved);
        Assert.NotNull(error);
        Assert.DoesNotContain(s.ChangeLog.Recent(5), l => l.ChangeAction == "MailboxExport");
    }

    [Fact]
    public void AJobProfileKeepsItsGoogleGroups()
    {
        var (hub, _, s, ctx) = GoogleTenant("g3-profiel");
        using var __ = hub;
        using var ___ = ctx;
        s.Config.JobProfiles.Add(new JobProfile { Id = "zorg", Name = "Zorg" });
        var editor = ctx.RenderComponent<JobProfileEditor>();
        if (editor.FindAll("select[aria-label='Google-groep toevoegen']").Count == 0)
        {
            Do(editor, () => editor.FindAll("button").First(b => b.TextContent.Contains("Bewerken", StringComparison.Ordinal) || b.TextContent.Contains("Zorg", StringComparison.Ordinal)).Click());
        }

        Do(editor, () => editor.Find("select[aria-label='Google-groep toevoegen']").Change("team@test.be"));
        Assert.Equal(new[] { "team@test.be" }, s.Config.JobProfiles[^1].GoogleGroups);
    }
}
