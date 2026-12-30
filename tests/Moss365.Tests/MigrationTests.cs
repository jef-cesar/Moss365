using System.Net;
using Moss365.Connections.Google;
using Moss365.Connections.Graph;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Mail;
using Moss365.Core.Migration;
using Moss365.Core.Setup;
using Moss365.Core.Storage;
using Xunit;

namespace Moss365.Tests;

/// <summary>G5: following a migration between Google Workspace and Microsoft 365: the steps, and the sizes.</summary>
public class MigrationTests
{
    private sealed class FakeGoogle : HttpMessageHandler
    {
        public Func<string, (HttpStatusCode, string)> Answer { get; set; } = _ => (HttpStatusCode.OK, "{}");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, text) = Answer(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private const TenantSystems Systems = TenantSystems.Microsoft365 | TenantSystems.GoogleWorkspace;
    private static readonly MigrationTick Tick = new("test", DateTimeOffset.UnixEpoch);

    private static EntraUser Entra(string name, bool licence = true, bool guest = false) => new()
    {
        Id = "e-" + name, UserPrincipalName = name + "@contoso.com", DisplayName = name, AccountEnabled = true, Licences = licence ? new[] { "SPE_E3" } : Array.Empty<string>(), UserType = guest ? "Guest" : "Member",
    };

    private static GoogleUser Google(string name, bool on = true) => new() { Id = "g-" + name, PrimaryEmail = name + "@contoso.com", Name = name, Suspended = !on };

    private static InventoryData Data(IEnumerable<EntraUser> entra, IEnumerable<GoogleUser> google)
    {
        var data = new InventoryData { EntraUsers = entra.ToArray(), GoogleUsers = google.ToArray() };
        return data with { Persons = PersonLinks.Attach(InventoryLoader.LinkPersons(data.AdUsers, data.EntraUsers), data.GoogleUsers, new LinkSettings()).Persons };
    }

    private static MigrationPlan Plan(MigrationDirection direction = MigrationDirection.ToMicrosoft365) => new() { Direction = direction, StartedAt = DateTimeOffset.UnixEpoch };

    private static MailLocationSettings InGmail => new() { Default = MailSystem.Gmail, DomainsAside = true };

    private static MigrationStatus Of(MigrationState state, string step) => state.Tenant.Single(t => t.Key == step).Status;

    [Fact]
    public void TheMoveOfATestUserIsFollowedFromStartToEnd()
    {
        var plan = Plan();
        var mail = InGmail;
        MigrationState Now(InventoryData data, MigrationSizeReading? sizes = null) => MigrationSteps.Compute(plan, data, Systems, mail, sizes);

        // Only in Google: everything is still to do, and the account comes first
        var data = Data(Array.Empty<EntraUser>(), new[] { Google("an") });
        var row = Assert.Single(Now(data).Rows);
        Assert.Equal((MigrationStep.Account, 0), (row.Next!.Value, row.CountDone));
        Assert.NotNull(MigrationSteps.Warning(Now(data).Rows));

        // Put in a wave now, before there is an account
        plan = (plan with { Waves = new[] { new MigrationWave("w1", "Test", null) } }).With(row.Person, p => p with { Wave = "w1" });
        var before = row.Person.Key;

        // The account is there, without a licence yet: the person gets another key with it, and stays in the wave
        data = Data(new[] { Entra("an", licence: false) }, new[] { Google("an") });
        row = Assert.Single(Now(data).Rows);
        Assert.Equal((MigrationStatus.Seen, MigrationStep.Licence), (row.Steps[MigrationStep.Account], row.Next!.Value));
        Assert.NotEqual(before, row.Person.Key);
        Assert.Equal("Test", row.Wave?.Name);
        Assert.Equal(MigrationStatus.Seen, Of(Now(data), "accounts"));
        Assert.Equal(MigrationStatus.Seen, Of(Now(data), "domain"));
        data = Data(new[] { Entra("an") }, new[] { Google("an") });
        row = Assert.Single(Now(data).Rows);
        Assert.Equal(MigrationStep.Mail, row.Next);
        var an = row.Person;

        // The mail is copied (by hand), and lives there from now on (seen)
        plan = plan.With(an, p => p with { Ticks = new Dictionary<MigrationStep, MigrationTick> { [MigrationStep.Mail] = Tick } });
        Assert.Equal(("Test", an.Key), (Now(data).Rows[0].Wave?.Name, Assert.Single(plan.Persons).Key)); // kept once, under the new key
        Assert.Equal(MigrationStep.MailLocation, Now(data).Rows[0].Next);
        Assert.Null(MigrationSteps.Warning(Now(data).Rows));
        Assert.Equal(MigrationStatus.Seen, Of(Now(data), "mail-tool"));
        mail = mail with { Users = new Dictionary<string, MailSystem>(StringComparer.OrdinalIgnoreCase) { [an.Key] = MailSystem.ExchangeOnline } };
        Assert.Equal(MigrationStep.Files, Now(data).Rows[0].Next);

        // Nothing in Drive: no files to move
        var sizes = new MigrationSizeReading(DateTimeOffset.Now, null, new MigrationSizes(new[] { new MigrationSize("an@contoso.com", 900, 0) }, null));
        Assert.Equal(MigrationStatus.NotNeeded, Now(data, sizes).Rows[0].Steps[MigrationStep.Files]);
        Assert.Equal(900, Now(data, sizes).Rows[0].From!.MailMb);

        plan = plan.With(an, p => p with { Ticks = new Dictionary<MigrationStep, MigrationTick>(p.Ticks) { [MigrationStep.Checked] = Tick } });
        row = Now(data, sizes).Rows[0];
        Assert.True(row.Done);
        Assert.Null(row.Next);

        // The old account is switched off afterwards: the person stays in the list, and stays done
        data = Data(new[] { Entra("an") }, new[] { Google("an", on: false) });
        Assert.True(Assert.Single(Now(data, sizes).Rows).Done);

        // The end for the tenant: the MX records, the default, the clean-up
        Assert.Equal(MigrationStatus.Open, Of(Now(data, sizes), "mx"));
        mail = mail with { Default = MailSystem.ExchangeOnline, Routes = new[] { new MailRoute("contoso.com", new[] { "contoso-com.mail.protection.outlook.com" }, MailSystem.ExchangeOnline) } };
        plan = plan with { Tenant = new Dictionary<string, MigrationTick> { ["coexistence"] = Tick, ["groups"] = Tick, ["cleanup"] = Tick } };
        Assert.All(Now(data, sizes).Tenant, s => Assert.NotEqual(MigrationStatus.Open, s.Status));
    }

    [Fact]
    public void TheOtherWayTheLicenceIsOnlySeenWithItsPart()
    {
        var data = Data(new[] { Entra("an"), Entra("gast", guest: true) }, new[] { Google("an") });
        var mail = new MailLocationSettings { Default = MailSystem.ExchangeOnline, DomainsAside = true };
        var row = Assert.Single(MigrationSteps.Compute(Plan(MigrationDirection.ToGoogle), data, Systems, mail, null).Rows); // a guest does not move
        Assert.Equal((MigrationStatus.Seen, MigrationStatus.Open), (row.Steps[MigrationStep.Account], row.Steps[MigrationStep.Licence]));

        data = data with { GoogleLicences = new[] { new GoogleLicence("an@contoso.com", "Google-Apps", "1010020028", "Business Standard") } };
        Assert.Equal(MigrationStatus.Seen, MigrationSteps.Compute(Plan(MigrationDirection.ToGoogle), data, Systems, mail, null).Rows[0].Steps[MigrationStep.Licence]);
    }

    [Fact]
    public void TheMxRecordsDoNotMoveAPersonDuringAMigration()
    {
        var person = Data(new[] { Entra("an") }, new[] { Google("an") }).Persons[0];
        var routes = new[] { new MailRoute("contoso.com", new[] { "contoso-com.mail.protection.outlook.com" }, MailSystem.ExchangeOnline) };
        Assert.Equal(MailSystem.ExchangeOnline, MailLocations.Of(person, new MailLocationSettings { Default = MailSystem.Gmail, Routes = routes }, Systems).System);
        Assert.Equal(MailSystem.Gmail, MailLocations.Of(person, InGmail with { Routes = routes }, Systems).System);
    }

    [Theory]
    [InlineData(MailSystem.Unknown, MailSystem.Gmail)]
    [InlineData(MailSystem.ExchangeOnline, MailSystem.Gmail)] // the new platform already: else everyone would seem to have moved
    [InlineData(MailSystem.ExchangeOnPremises, MailSystem.ExchangeOnPremises)]
    public void TheMoveStartsWithTheMailOnTheOldSide(MailSystem before, MailSystem after)
        => Assert.Equal(after, MigrationSteps.StartDefault(MigrationDirection.ToMicrosoft365, new MailLocationSettings { Default = before }));

    [Fact]
    public void WhereTheMailLivesIsKeptWhenAnAccountIsLinked()
    {
        var alone = Data(Array.Empty<EntraUser>(), new[] { Google("an") }).Persons[0];
        var linked = Data(new[] { Entra("an") }, new[] { Google("an") }).Persons[0];
        var mail = new MailLocationSettings { Default = MailSystem.ExchangeOnline, Users = new Dictionary<string, MailSystem>(StringComparer.OrdinalIgnoreCase) { [alone.Key] = MailSystem.Gmail } };
        Assert.Equal((MailSystem.Gmail, MailLocationReason.ByHand), MailLocations.Of(linked, mail, Systems));
        Assert.Null(MailLocations.ByHand(linked, new MailLocationSettings()));
    }

    [Fact]
    public void WhoStaysBehindIsNotCounted()
    {
        var data = Data(new[] { Entra("an") }, new[] { Google("an"), Google("scanner") });
        var plan = Plan();
        Assert.Equal(MigrationStatus.Open, Of(MigrationSteps.Compute(plan, data, Systems, InGmail, null), "accounts"));
        var scanner = data.Persons.Single(p => p.Google?.Id == "g-scanner");
        plan = plan.With(scanner, p => p with { Stays = true });
        var state = MigrationSteps.Compute(plan, data, Systems, InGmail, null);
        Assert.Equal(2, state.Rows.Count);
        Assert.Single(state.Moving);
        Assert.Equal(MigrationStatus.Seen, Of(state, "accounts"));

        // Nothing kept about a person: no line in the document
        Assert.Empty(plan.With(scanner, p => p with { Stays = false }).Persons);
    }

    [Fact]
    public void TheGroupsAreComparedByAddress()
    {
        var data = Data(new[] { Entra("an") }, new[] { Google("an") }) with
        {
            GoogleGroups = new[] { new GoogleGroup { Id = "1", Name = "Team", Email = "team@contoso.com" }, new GoogleGroup { Id = "2", Name = "Zorg", Email = "zorg@contoso.com" } },
            CloudGroups = new Dictionary<string, CloudGroup> { ["g1"] = new() { Id = "g1", DisplayName = "Team", Mail = "Team@contoso.com" } },
        };
        var state = MigrationSteps.Compute(Plan(), data, Systems, InGmail, null);
        Assert.Equal(new[] { ("Zorg", false), ("Team", true) }, state.Groups.Select(g => (g.Name, g.There)));
        Assert.Equal((MigrationStatus.Open, "1 / 2"), (Of(state, "groups"), state.Tenant.Single(t => t.Key == "groups").Count));
        Assert.True(Assert.Single(MigrationSteps.Compute(Plan(MigrationDirection.ToGoogle), data, Systems, InGmail, null).Groups).There);
    }

    [Fact]
    public void EveryStepHasATextAndOnlyLinksToTheMakers()
    {
        foreach (var direction in Enum.GetValues<MigrationDirection>())
        {
            foreach (var key in MigrationSteps.Tenant)
            {
                Assert.NotEmpty(MigrationSteps.Help(key, direction));
                if (MigrationSteps.Link(key, direction) is { } link && link.StartsWith("http", StringComparison.Ordinal))
                {
                    Assert.Contains(new Uri(link).Host, new[] { "learn.microsoft.com", "knowledge.workspace.google.com" });
                }
            }
        }
    }

    // ------------------------------------------------------------------ the sizes

    [Fact]
    public async Task TheSizesOfMicrosoftComeFromTheUsageReports()
    {
        FakeGraph Reports(string an) => new FakeGraph()
            .Op(HttpMethod.Get, "https://graph.microsoft.com/beta/reports/getMailboxUsageDetail(period='D7')", new
            {
                value = new object[]
                {
                    new { userPrincipalName = an, storageUsedInBytes = 3L << 30, isDeleted = false, reportRefreshDate = "2026-12-27" },
                    new { userPrincipalName = "weg@contoso.com", storageUsedInBytes = 1L << 30, isDeleted = true, reportRefreshDate = "2026-12-27" },
                },
            })
            .Op(HttpMethod.Get, "https://graph.microsoft.com/beta/reports/getOneDriveUsageAccountDetail(period='D7')", new
            {
                value = new object[] { new { ownerPrincipalName = an, storageUsedInBytes = 5L << 20, isDeleted = false, reportRefreshDate = "2026-12-27" } },
            });
        GraphConnection Make(FakeGraph f) => new(new GraphClient(new HttpClient(f), _ => Task.FromResult("token")));

        var sizes = await Make(Reports("an@contoso.com")).ReadUserSizesAsync(CancellationToken.None);
        Assert.Equal(new MigrationSize("an@contoso.com", 3072, 5), Assert.Single(sizes!.Sizes));
        Assert.Equal(new DateOnly(2026, 12, 27), sizes.Date);
        Assert.Null(sizes.Note);

        // The tenant hides the names: nothing to link, and the note says where to change it
        var hidden = await Make(Reports("0A1B2C3D")).ReadUserSizesAsync(CancellationToken.None);
        Assert.Empty(hidden!.Sizes);
        Assert.NotNull(hidden.Note);
    }

    [Fact]
    public async Task TheSizesOfGoogleComeFromTheNewestReportAndOnlyWithTheirPart()
    {
        var asked = 0;
        var google = new FakeGoogle
        {
            Answer = _ => ++asked switch
            {
                1 => (HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"Data for dates later than 2026-12-26 is not yet available."}}"""),
                2 => (HttpStatusCode.OK, """{"kind":"admin#reports#usageReports","warnings":[{"code":"PARTIAL_DATA_AVAILABLE"}]}"""),
                _ => (HttpStatusCode.OK, """
                    {"usageReports":[
                      {"date":"2026-12-25","entity":{"type":"USER","userEmail":"an@contoso.com"},"parameters":[{"name":"accounts:gmail_used_quota_in_mb","intValue":"2048"},{"name":"accounts:drive_used_quota_in_mb","intValue":"0"}]},
                      {"date":"2026-12-25","entity":{"type":"USER","userEmail":"bo@contoso.com"},"parameters":[{"name":"accounts:gmail_used_quota_in_mb","intValue":"7"}]}]}
                    """),
            },
        };
        Assert.Null(await new GoogleConnection(new HttpClient(google), _ => Task.FromResult("t")).ReadUserSizesAsync(CancellationToken.None));
        Assert.Equal(0, asked);

        var connection = new GoogleConnection(new HttpClient(google), _ => Task.FromResult("t"), () => "admin@contoso.com", new[] { GoogleParts.Usage }, "contoso.com");
        var sizes = await connection.ReadUserSizesAsync(CancellationToken.None);
        Assert.Equal(new[] { new MigrationSize("an@contoso.com", 2048, 0), new MigrationSize("bo@contoso.com", 7, null) }, sizes!.Sizes);
        Assert.Equal(3, asked);
        Assert.NotNull(sizes.Date);
        Assert.EndsWith(".readonly", Assert.Single(GoogleParts.All.Single(p => p.Key == GoogleParts.Usage).Scopes), StringComparison.Ordinal);
    }
}
