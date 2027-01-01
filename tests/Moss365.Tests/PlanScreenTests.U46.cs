using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Storage;
using Microsoft.Extensions.DependencyInjection;
using Moss365.UI.Components;
using Moss365.UI.Pages;
using Moss365.UI.Services;
using Xunit;

namespace Moss365.Tests;

/// <summary>U46: Google on every screen, and the coloured tags that say where somebody or something is.</summary>
public sealed partial class PlanScreenTests
{
    private static string[] TagsOf(AngleSharp.Dom.IElement e) => e.QuerySelectorAll(".kb-systeemtags .kb-platform").Select(t => t.TextContent).ToArray();

    [Fact]
    public void TheUsersListShowsWhereSomebodyIsAndFiltersOnIt()
    {
        var (hub, _, s, ctx) = GoogleTenant("u46-gebruikers");
        using var _ = hub;
        using var __ = ctx;
        var page = ctx.RenderComponent<Users>();
        AngleSharp.Dom.IElement Row(string name) => page.FindAll("tbody tr").First(r => r.QuerySelector("a")?.TextContent == name);

        var cas = s.Data.Persons.Single(p => p.Ad?.SamAccountName == "cas.vos");
        var tags = Platforms.Tags(cas.Systems).Split(", ");
        Assert.Contains("Google", tags);
        Assert.Equal(tags, TagsOf(Row(cas.Name)));
        var only = s.Data.Persons.First(p => p.Systems == TenantSystems.GoogleWorkspace);
        Assert.Equal(new[] { "Google" }, TagsOf(Row(only.Name)));

        void Filter(string value) => Do(page, () => page.Find("select.kb-systeemfilter").Change(value));
        int Rows() => page.FindAll("tbody tr").Count;
        var active = s.Data.Persons.Where(p => p.Enabled && !p.IsGuest).ToList();
        Filter(SystemFilter.In(TenantSystems.GoogleWorkspace));
        Assert.Equal(active.Count(p => p.Google is not null), Rows());
        Filter(SystemFilter.NotIn(TenantSystems.GoogleWorkspace));
        Assert.Equal(active.Count(p => p.Google is null), Rows());
        Filter(SystemFilter.Several);
        Assert.Equal(active.Count(p => p.Systems.Count() > 1), Rows());

        // An address of Google finds the person too
        Filter(string.Empty);
        Do(page, () => page.Find("input.kb-breed").Input(only.Google!.PrimaryEmail));
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void ATenantWithOneSystemHasNoTagsAndNoFilterOnThem()
    {
        var (hub, _, s, ctx) = GoogleTenantWith(TenantSystems.GoogleWorkspace, "u46-alleen");
        using var _ = hub;
        using var __ = ctx;
        Assert.False(s.SeveralSystems);
        foreach (var markup in new[] { ctx.RenderComponent<Users>().Markup, ctx.RenderComponent<Groups>().Markup, ctx.RenderComponent<Rooms>().Markup })
        {
            Assert.DoesNotContain("kb-systeemtags", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("kb-systeemfilter", markup, StringComparison.Ordinal);
        }

        // A new user can only come in Google: no choice, the form at once
        var page = ctx.RenderComponent<NewUser>();
        Assert.Empty(page.FindAll("input[name='waar']"));
        Assert.Contains(page.FindAll("label"), l => l.TextContent.TrimStart().StartsWith("Organisatie-eenheid", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAccountThatIsOffHasAnOpenTag()
    {
        var (hub, _, s, ctx) = GoogleTenant("u46-uit");
        using var _ = hub;
        using var __ = ctx;
        var tags = ctx.RenderComponent<SystemTags>(p => p.Add(x => x.Systems, TenantSystems.ActiveDirectory | TenantSystems.GoogleWorkspace).Add(x => x.Off, TenantSystems.GoogleWorkspace));
        Assert.Equal(new[] { "AD", "Google" }, tags.FindAll(".kb-platform").Select(t => t.TextContent));
        Assert.Equal("Google Workspace: uitgeschakeld", tags.Find(".kb-platform-uit").GetAttribute("title"));
    }

    [Fact]
    public void GroupsOfEverySystemAreInOneListAndTheSameAddressIsOneRow()
    {
        var sample = GoogleSample();
        var (hub, f, s, ctx) = GoogleTenant("u46-groepen");
        using var _ = hub;
        using var __ = ctx;
        var own = s.Data.Index.Groups.First(g => g.Mail.Length > 0 && g.Cloud is not null);
        var d = s.Data;
        var both = new GoogleGroup { Id = "gg-both", Name = "Zelfde adres", Email = own.Mail };
        var rows = GroupRow.Of(d with { GoogleGroups = sample.Groups.Append(both).ToList() }, d.Index.Groups, withGoogleOnly: true);
        Assert.Equal(d.Index.Groups.Count + sample.Groups.Count, rows.Count);
        var row = rows.Single(r => r.Google?.Id == "gg-both");
        Assert.Equal((own.Key, true), (row.Key, row.Systems.HasFlag(TenantSystems.GoogleWorkspace) && row.Systems.HasFlag(TenantSystems.Microsoft365)));

        var page = ctx.RenderComponent<Groups>();
        Do(page, () => page.Find("select.kb-systeemfilter").Change(SystemFilter.In(TenantSystems.GoogleWorkspace)));
        var line = Assert.Single(page.FindAll("tbody tr"));
        Assert.Equal("google-groep/gg-1", line.QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal(new[] { "Google" }, TagsOf(line));

        // A chosen Google group gets the person as an ordinary member, next to the other groups
        Do(page, () => page.Find("tbody tr input[type=checkbox]").Click());
        page = ctx.RenderComponent<Groups>();
        Do(page, () => page.Find(".kb-bulk input.kb-breed").Input("cas"));
        Do(page, () => page.Find(".kb-bulk .kb-treffers button").Click());
        Confirm(page);
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleAddGroupMember && w.Target == "cas.vos@test.be" && w.P("rol") == "MEMBER"));
    }

    [Fact]
    public void WhoOnlyWorksInGoogleIsNotInactive()
    {
        var p = new Person
        {
            Key = "ad:lien",
            Ad = new AdUser { SamAccountName = "lien", Enabled = true, LastLogonDate = "2026-01-05 08:00:00" },
            Google = new GoogleUser { Id = "g", PrimaryEmail = "lien@example.com", LastLogin = "2026-12-20T09:00:00.000Z" },
        };
        Assert.Equal(new DateTime(2026, 12, 20), Moss365.Core.Analysis.Statistic.LastSignIn(p)!.Value.Date);
        Assert.Equal(new DateTime(2026, 1, 5), Moss365.Core.Analysis.Statistic.LastMicrosoftSignIn(p)!.Value.Date);
    }

    [Fact]
    public void AnAttributeIsThereOnceAndADifferenceShowsEveryValueWithItsSystem()
    {
        var p = new Person
        {
            Key = "ad:lien",
            Ad = new AdUser { SamAccountName = "lien", DisplayName = "Lien Maes", Department = "Zorg", EmailAddress = "Lien@example.com", Enabled = true },
            Entra = new EntraUser { Id = "e", DisplayName = "Lien Maes", Department = "Zorg", Mail = "lien@example.com", AccountEnabled = true },
            Google = new GoogleUser { Id = "g", Name = "Lien Maes", Department = "IT", PrimaryEmail = "lien@example.com", Suspended = true },
        };
        var fields = PersonFields.Of(new InventoryData(), new Moss365.Core.Configuration.OrganisationConfig(), p);
        PersonField Field(string key) => fields.Single(f => f.Label == Moss365.Core.Localization.Texts.T[key]);
        const TenantSystems all = TenantSystems.Both | TenantSystems.GoogleWorkspace;
        Assert.Equal(new[] { new PersonValue("Lien Maes", all) }, Field("edit-user.display-name").Values);
        Assert.Equal(all, Assert.Single(Field("users.e-mail").Values).Systems); // an address does not differ by its capitals
        Assert.Equal((true, 2), (Field("organisation.department").Different, Field("organisation.department").Values.Count));
        Assert.Equal(new PersonValue("IT", TenantSystems.GoogleWorkspace), Field("organisation.department").Values[1]);
        Assert.True(Field("word.enabled-2").Different);
        // What a system does not know is never a difference, and an attribute nobody filled in is not there
        Assert.DoesNotContain(fields, f => f.Label == Moss365.Core.Localization.Texts.T["bulk-tasks.job-title"]);
        Assert.False(fields.First(f => f.Label == "Laatste aanmelding").Different);
    }

    [Fact]
    public void TheGroupsOfAPersonAreOneListWithGoogleOnDemand()
    {
        var (hub, f, s, ctx) = GoogleTenant("u46-persoon");
        using var _ = hub;
        using var __ = ctx;
        var cas = s.Data.Persons.Single(p => p.Ad?.SamAccountName == "cas.vos");
        var page = ctx.RenderComponent<UserDetail>(p => p.Add(x => x.Key, cas.Key));
        Assert.DoesNotContain("team@test.be", page.Find("#lidmaatschappen").InnerHtml.Split("datalist")[0], StringComparison.Ordinal);
        Do(page, () => page.FindAll("#groepen button").First(b => b.TextContent == "Google-groepen lezen").Click());
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("#groepen tbody tr"), r => TagsOf(r).SequenceEqual(new[] { "Google" })));

        // Ticked in the same list as the groups of AD and Microsoft 365, in one plan
        var address = s.Data.GoogleGroups[0].Email;
        Do(page, () => page.Find($"#lidmaatschappen input[aria-label='{address} weghalen']").Change(true));
        ConfirmSteady(page, () => page.Find("#lidmaatschappen").QuerySelectorAll("button").First(b => b.TextContent == "Plan maken").Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleRemoveGroupMember && w.Target == "cas.vos@test.be" && w.P("groep") == address));
    }

    [Fact]
    public void TheMirrorCopiesTheGroupsOfGoogleAlsoForWhoIsOnlyThere()
    {
        var (hub, f, s, ctx) = GoogleTenantWith(TenantSystems.GoogleWorkspace, "u46-spiegel");
        using var _ = hub;
        using var __ = ctx;
        var reference = s.Data.Persons[0];
        var target = s.Data.Persons[1];
        s.ReadGoogleGroupsAsync(target.Google!).GetAwaiter().GetResult(); // the fake puts everybody in every group
        ctx.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"spiegel?referentie={Uri.EscapeDataString(reference.Key)}&doel={Uri.EscapeDataString(target.Key)}");
        var page = ctx.RenderComponent<Mirror>();
        Assert.Empty(page.FindAll("#spiegel-ad"));
        Do(page, () => page.Find("#spiegel-google button").Click());
        page.WaitForAssertion(() => Assert.Contains("Reeds lid", page.Find(".kb-tegels").TextContent, StringComparison.Ordinal));

        // What the reference has and the target has not, as an ordinary member
        var group = s.Data.GoogleGroups[0];
        var owner = new Moss365.Core.Google.GoogleMembership(group, new GoogleMember(reference.Google!.PrimaryEmail, "OWNER", "USER"));
        var rules = Moss365.Core.Analysis.MirrorUser.Compute(s.Data, s.Config, reference, target, new(new[] { owner }, Array.Empty<Moss365.Core.Google.GoogleMembership>(), null));
        var change = Assert.Single(PlanBuilder.Mirror(s.Data, rules, target, s.GoogleDomains));
        Assert.Equal((ChangeAction.GoogleAddGroupMember, target.Google!.PrimaryEmail, "MEMBER"), (change.ChangeAction, change.Target, change.P("rol")));
        Assert.Contains("gewoon lid", Assert.Single(rules).Remark, StringComparison.Ordinal);

        // As long as the groups of one of them are not read nothing is certain
        Assert.Empty(Moss365.Core.Analysis.MirrorUser.Compute(s.Data, s.Config, reference, target, new(null, new[] { owner }, null)));
        Assert.Empty(Moss365.Core.Analysis.MirrorUser.Compute(s.Data, s.Config, reference, target, new(new[] { owner }, null, null)));

        // Groups that follow from another platform are never changed here
        rules = Moss365.Core.Analysis.MirrorUser.Compute(s.Data, s.Config, reference, target, new(new[] { owner }, Array.Empty<Moss365.Core.Google.GoogleMembership>(), Platform.EntraId));
        Assert.Empty(PlanBuilder.Mirror(s.Data, rules, target, s.GoogleDomains));
        Assert.Empty(f.Executed);
    }

    [Fact]
    public void AJobProfileGivesAndComparesTheGroupsAndTheUnitOfGoogle()
    {
        var d = new InventoryData
        {
            GoogleUsers = new[] { new GoogleUser { Id = "g", PrimaryEmail = "lien@example.com", Name = "Lien Maes", Department = "IT", OrgUnitPath = "/" } },
            GoogleGroups = new[] { new GoogleGroup { Id = "1", Email = "zorg@example.com" }, new GoogleGroup { Id = "2", Email = "oud@example.com" } },
            GoogleOrgUnits = new[] { new GoogleOrgUnit { Path = "/Zorg", Name = "Zorg" } },
        };
        var p = new Person { Key = "google:g", Google = d.GoogleUsers[0] };
        var profile = new Moss365.Core.Configuration.JobProfile { Name = "Verpleging", GoogleGroups = { "zorg@example.com", "weg@example.com" }, GoogleOrgUnit = "/Zorg", Department = "Zorg", JobTitle = "Verpleger" };
        var config = new Moss365.Core.Configuration.OrganisationConfig();
        var old = new Moss365.Core.Google.GoogleMembership(d.GoogleGroups[1], new GoogleMember("lien@example.com", "MEMBER", "USER"));
        GoogleProfile Google(IReadOnlyList<Moss365.Core.Google.GoogleMembership>? groups, Platform? follow = null) => new(groups, Moss365.Core.Google.GoogleSource.Itself, follow, new[] { "example.com" });
        ProfileStatus Of(IReadOnlyList<ProfileItem> items, string name) => items.Single(i => i.Name.Contains(name, StringComparison.Ordinal)).Status;

        var items = JobProfilePlans.Compare(d, config, profile, p, Google(new[] { old }));
        Assert.Equal(ProfileStatus.Missing, Of(items, "zorg@example.com"));
        Assert.Equal(ProfileStatus.NotFound, Of(items, "weg@example.com"));
        Assert.Equal(ProfileStatus.Extra, Of(items, "oud@example.com"));
        Assert.Equal(ProfileStatus.Missing, Of(items, "/Zorg"));
        Assert.Equal(ProfileStatus.NotPossible, Of(items, "Verpleger"));
        Assert.Equal(ProfileStatus.NotRead, Of(JobProfilePlans.Compare(d, config, profile, p, Google(null)), "zorg@example.com"));
        Assert.Equal(ProfileStatus.NotPossible, Of(JobProfilePlans.Compare(d, config, profile, p, Google(new[] { old }, Platform.EntraId)), "zorg@example.com"));

        var plan = JobProfilePlans.Apply(d, config, profile, p, removeExtras: true, google: Google(new[] { old })).Plan;
        Assert.Contains(plan, w => w.ChangeAction == ChangeAction.GoogleAddGroupMember && w.P("groep") == "zorg@example.com" && w.Selected);
        Assert.Contains(plan, w => w.ChangeAction == ChangeAction.GoogleRemoveGroupMember && w.P("groep") == "oud@example.com" && !w.Selected);
        Assert.Contains(plan, w => w.ChangeAction == ChangeAction.GoogleUpdateUser && w.P("orgUnitPath") == "/Zorg" && w.P("department") == "Zorg");
        Assert.DoesNotContain(plan, w => w.TargetSystem != TargetSystem.Google);

        var made = JobProfilePlans.FromPerson(d, config, p, "Nieuw", new[] { old });
        Assert.Equal(("oud@example.com", "IT"), (Assert.Single(made.GoogleGroups), made.Department));
    }

    [Fact]
    public void CleaningUpSuspendsAnAccountOfGoogleAndNeverDeletesIt()
    {
        var p = new Person { Key = "google:g", Google = new GoogleUser { Id = "g", PrimaryEmail = "lien@example.com", LastLogin = "2025-01-01T00:00:00Z" } };
        var d = new InventoryData { GoogleUsers = new[] { p.Google } };
        var change = Assert.Single(CleanupPlans.Plan(d, CleanupKind.Staff, new[] { p }, new DateOnly(2027, 1, 1), Moss365.Core.Google.GoogleSource.Itself).Plan);
        Assert.Equal((ChangeAction.GoogleUpdateUser, "True"), (change.ChangeAction, change.P("suspended")));

        // An account that follows is suspended at its source
        var follows = CleanupPlans.Plan(d, CleanupKind.Staff, new[] { p }, new DateOnly(2027, 1, 1), new Moss365.Core.Google.GoogleSource(Platform.EntraId, Moss365.Core.Linking.GoogleFeed.FromEntra, false));
        Assert.Empty(follows.Plan);
        Assert.Single(follows.Errors);
    }

    [Fact]
    public void WhoIsOnlyInGoogleHasNoMailInExchangeAsLongAsNobodySaidSo()
    {
        var only = new Person { Key = "google:g", Google = new GoogleUser { Id = "g", PrimaryEmail = "lien@example.com" } };
        var all = TenantSystems.Both | TenantSystems.GoogleWorkspace;
        Assert.Equal((Moss365.Core.Mail.MailSystem.Gmail, Moss365.Core.Mail.MailLocationReason.Account), Moss365.Core.Mail.MailLocations.Of(only, new(), all));
        Assert.Equal(Moss365.Core.Mail.MailSystem.ExchangeOnline, Moss365.Core.Mail.MailLocations.Of(only, new() { Default = Moss365.Core.Mail.MailSystem.ExchangeOnline }, all).System);
        Assert.Equal(Moss365.Core.Mail.MailSystem.ExchangeOnline, Moss365.Core.Mail.MailLocations.Of(new Person { Key = "entra:e", Entra = new EntraUser { Id = "e", Mail = "an@example.com" } }, new(), all).System);
    }

    [Fact]
    public void ATenantWithOnlyGoogleIsLiveAndShowsNothingOfTheOtherSystems()
    {
        var (hub, _, s, ctx) = GoogleTenantWith(TenantSystems.GoogleWorkspace, "u46-enkel-google");
        using var _ = hub;
        using var __ = ctx;
        Assert.Equal(new[] { "Google" }, s.LiveParts);
        Assert.Equal("Live", s.Data.Origin);
        var bar = ctx.RenderComponent<StatusBar>();
        Assert.NotNull(bar.Find(".kb-online"));
        var person = s.Data.Persons[0];
        Assert.Contains("Google live om", s.OriginOf(new ObjectRef(ObjectKind.User, person.Key, person.Name)), StringComparison.Ordinal);

        // Refreshing somebody reads Google and never asks Entra for an address it does not know
        var targets = RefreshTargets.For(s.Data, new[] { new ObjectRef(ObjectKind.User, person.Key, person.Name) });
        Assert.Empty(targets.EntraUsers);
        Assert.True(s.StartRefresh(new[] { new ObjectRef(ObjectKind.User, person.Key, person.Name) }));
        Assert.True(SpinWait.SpinUntil(() => !s.TaskBusy, TestSettings.Patience));

        // The leaver gets the choices of Google only
        var leaver = ctx.RenderComponent<Offboarding>(p => p.Add(x => x.Key, person.Key));
        var choices = leaver.FindAll(".kb-keuzelijst")[0].TextContent;
        Assert.DoesNotContain("AD", choices, StringComparison.Ordinal);
        Assert.Contains("Uit alle groepen halen", choices, StringComparison.Ordinal);
        Assert.DoesNotContain(s.KpiTrend(), t => t.Kpi == Moss365.Core.Analysis.Kpis.WithoutMfa);
    }
}
