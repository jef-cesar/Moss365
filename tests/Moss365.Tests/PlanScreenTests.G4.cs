using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Devices;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Mail;
using Moss365.Core.Security;
using Moss365.Core.Setup;
using Moss365.Core.Storage;
using Moss365.UI.Pages;
using Moss365.UI.Services;
using Xunit;
using CheckStatus = Moss365.Core.Security.CheckStatus;

namespace Moss365.Tests;

/// <summary>G4: Google Workspace in the security checks, the devices, the licences and the access reviews.</summary>
public sealed partial class PlanScreenTests
{
    private sealed partial class FakeGoogleConnection
    {
        public List<string> MailboxesAsked { get; } = new();

        public int PolicyReads { get; private set; }

        public bool DevicesFail { get; set; }

        public Task<IReadOnlyList<GoogleTokenEvent>?> ReadTokenEventsAsync(DateTimeOffset since, int max, CancellationToken cancel) => Task.FromResult<IReadOnlyList<GoogleTokenEvent>?>(new[]
        {
            new GoogleTokenEvent(DateTimeOffset.Now.AddDays(-2), "cas.vos@test.be", "111-x.apps.googleusercontent.com", "MailApp", false, new[] { "https://mail.google.com/" }),
        });

        public Task<IReadOnlyList<GoogleForwardEvent>?> ReadForwardEventsAsync(DateTimeOffset since, int max, CancellationToken cancel) => Task.FromResult<IReadOnlyList<GoogleForwardEvent>?>(new[]
        {
            new GoogleForwardEvent(DateTimeOffset.Now.AddDays(-2), "cas.vos@test.be", "thuis@fabrikam.com"),
        });

        public Task<GoogleForwardNow?> ReadForwardNowAsync(string user, CancellationToken cancel)
        {
            lock (MailboxesAsked)
            {
                MailboxesAsked.Add(user);
            }

            return Task.FromResult<GoogleForwardNow?>(new(user, new GmailForwarding(user.StartsWith("cas", StringComparison.Ordinal), "thuis@fabrikam.com", "leaveInInbox"), Array.Empty<GmailFilter>()));
        }

        public Task<IReadOnlyList<GoogleAccessDenied>?> ReadAccessDeniedAsync(DateTimeOffset since, int max, CancellationToken cancel)
            => Task.FromResult<IReadOnlyList<GoogleAccessDenied>?>(Array.Empty<GoogleAccessDenied>());

        public Task<IReadOnlyList<GooglePolicy>?> ReadPoliciesAsync(CancellationToken cancel)
        {
            PolicyReads++;
            return Task.FromResult<IReadOnlyList<GooglePolicy>?>(new[]
            {
                new GooglePolicy("security.less_secure_apps", "/", false, 1, new Dictionary<string, string> { ["allowlesssecureapps"] = "true" }),
                new GooglePolicy("drive_and_docs.external_sharing", "/", false, 1, new Dictionary<string, string> { ["externalsharingmode"] = "DISALLOWED" }),
            });
        }

        public Task<GoogleDevicesReading?> ReadDevicesAsync(IProgress<string>? progress, CancellationToken cancel)
            => DevicesFail ? throw new InvalidOperationException("geen toegang") : Task.FromResult<GoogleDevicesReading?>(new(new[]
            {
                new GoogleDevice("m1", GoogleDeviceKind.Mobile, "Pixel 8 (Cas)", "cas.vos@test.be", "Android", "14", "APPROVED", DateTimeOffset.Now) { Serial = "SN-1", Compromised = true },
                new GoogleDevice("c1", GoogleDeviceKind.ChromeOs, "Chromebook (SN-9)", "", "ChromeOS", "120", "ACTIVE", DateTimeOffset.Now) { Serial = "SN-9", Company = true, UpdatesUntil = new DateOnly(2020, 1, 1) },
            }, null));
    }

    private static GoogleData OpenGroupSample() => GoogleSample() with
    {
        Groups = new[]
        {
            new GoogleGroup { Id = "gg-1", Email = "team@test.be", Name = "Team", CountMembers = 2, WhoCanJoin = "ANYONE_CAN_JOIN", WhoCanPost = "ALL_MEMBERS_CAN_POST", WhoCanViewMembership = "ALL_MEMBERS_CAN_VIEW", WhoCanView = "ALL_MEMBERS_CAN_VIEW", AllowExternalMembers = false },
            new GoogleGroup { Id = "gg-2", Email = "intern@test.be", Name = "Intern", CountMembers = 1, WhoCanJoin = "INVITED_CAN_JOIN", WhoCanView = "ALL_MEMBERS_CAN_VIEW", AllowExternalMembers = false },
        },
        Roles = new[] { new GoogleRoleAssignment { UserId = "g-cas", Role = "Super Admin", SuperAdmin = true, Scope = "CUSTOMER" } },
        Licences = new[] { new GoogleLicence("cas.vos@test.be", GoogleEditions.WorkspaceProduct, "1010020028", "Google Workspace Business Standard") },
    };

    /// <summary>The key of a service account as Google gives it, with a key made for this test.</summary>
    private static string ServiceAccountFile()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account", ["project_id"] = "moss365-test", ["private_key_id"] = "kid-1", ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = "moss365-gmail@example.com", ["client_id"] = "1234567890", ["token_uri"] = GmailKey.GoogleTokenUri,
        });
    }

    [Fact]
    public void TheSecurityChecksOfGoogleAreOnThePageAndAnOpenGroupIsClosedAsAPlan()
    {
        // Without Google none of them is there
        Assert.DoesNotContain(State.SecurityCheckList(), c => c.Key.StartsWith("google-", StringComparison.Ordinal));

        var (hub, f, s, ctx) = GoogleTenant("g4-controles", OpenGroupSample(), GoogleParts.GroupSettings, GoogleParts.Policies, GoogleParts.GmailSettings);
        using var _ = hub;
        using var __ = ctx;
        Assert.Equal(GoogleSecurity.Keys, s.SecurityCheckList().Select(c => c.Key).Where(k => k.StartsWith("google-", StringComparison.Ordinal)));
        Assert.Null(s.SaveGmailKey(ServiceAccountFile()));

        var round = new SecurityCheckRound();
        foreach (var key in GoogleSecurity.Keys)
        {
            s.RunSecurityCheckAsync(key, round: round).GetAwaiter().GetResult();
        }

        var results = s.SecurityCheckResults;
        Assert.Equal(1, f.GoogleFake!.PolicyReads); // two checks, one question
        Assert.Equal(CheckStatus.Problem, results[GoogleSecurity.Sharing].Status);
        Assert.Equal(CheckStatus.Problem, results[GoogleSecurity.Settings].Status);
        Assert.Equal(CheckStatus.Attention, results[GoogleSecurity.Apps].Status);
        Assert.Equal(CheckStatus.Unknown, results[GoogleSecurity.Alerts].Status);
        Assert.Contains("staat uit", results[GoogleSecurity.Alerts].Summary, StringComparison.Ordinal);
        Assert.Contains("Business Standard", results[GoogleSecurity.ContextAware].Summary, StringComparison.Ordinal); // a missing licence is said
        Assert.Equal(CheckStatus.Attention, results[GoogleSecurity.Forwarding].Status);
        Assert.Equal(new[] { "cas.vos@test.be" }, f.GoogleFake.MailboxesAsked); // only who is in the log
        Assert.Contains(s.Database.ReadAccess(10), a => a.What == "Gmail-doorsturen gecontroleerd" && a.Details == "cas.vos@test.be");
        s.RunSecurityCheckAsync(GoogleSecurity.Forwarding, withRules: true).GetAwaiter().GetResult();
        Assert.Contains("nieuw@test.be", f.GoogleFake.MailboxesAsked); // every mailbox when asked
        Assert.Contains(s.Database.ReadAccess(10), a => a.What == "Gmail-doorsturen gecontroleerd" && a.Details == "2 accounts");
        Assert.DoesNotContain(s.Database.ReadTechnicalLog(500), l => l.Message.Contains("cas.vos", StringComparison.OrdinalIgnoreCase));

        var page = ctx.RenderComponent<SecurityChecksPage>();
        Assert.Contains("Elk Gmail-postvak", page.Markup, StringComparison.Ordinal);
        AngleSharp.Dom.IElement Line(string title) => page.FindAll("tr").First(r => r.QuerySelector("strong")?.TextContent == title);
        ConfirmSteady(page, () => Line("Google: groepen en bestanden open naar buiten").QuerySelectorAll("button").First(b => b.TextContent.StartsWith("Oplossen", StringComparison.Ordinal)).Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleUpdateGroupSettings && w.Target == "team@test.be" && w.P("whoCanJoin") == "CAN_REQUEST_TO_JOIN"));

        // Guided: one app at a time
        page = Settled(ctx, s, () => ctx.RenderComponent<SecurityChecksPage>());
        Assert.DoesNotContain(Line("Google: apps met toegang").QuerySelectorAll("button"), b => b.TextContent.StartsWith("Oplossen", StringComparison.Ordinal));
        Do(page, () => Line("Google: apps met toegang").QuerySelectorAll("button").First(b => b.TextContent.StartsWith("Details", StringComparison.Ordinal)).Click());
        ConfirmSteady(page, () => page.FindAll("button").First(b => b.GetAttribute("aria-label")?.Contains("MailApp", StringComparison.Ordinal) == true).Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleRevokeAppToken && w.Target == "cas.vos@test.be"));
    }

    [Fact]
    public void TheMailDomainsOfGoogleAreLookedUpWithTheDmarcOfTheDomainAbove()
    {
        var (hub, f, s, ctx) = GoogleTenant("g4-dns", null);
        using var _ = hub;
        using var __ = ctx;
        f.MxFake.Gmail = true;
        f.MxFake.Txt["test.be"] = new[] { "v=spf1 include:_spf.google.com ~all", "google-site-verification=x" };
        f.MxFake.Txt["_dmarc.test.be"] = new[] { "v=DMARC1; p=reject" };
        f.MxFake.Txt["google._domainkey.test.be"] = new[] { "v=DKIM1; k=rsa; p=MIIB" };
        var c = s.RunSecurityCheckAsync(GoogleSecurity.Domains).GetAwaiter().GetResult();
        Assert.Equal((CheckStatus.Ok, 3), (c.Status, c.Rows.Count(r => r.Object.StartsWith("test.be", StringComparison.Ordinal))));
        Assert.DoesNotContain(s.Database.ReadTechnicalLog(200), l => l.Message.Contains("test.be", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheDevicesOfGoogleAreInTheOneListAndInTheSnapshot()
    {
        var (hub, f, s, ctx) = GoogleTenant("g4-toestellen", null);
        using var _ = hub;
        using var __ = ctx;
        s.ReadDevicesAsync().GetAwaiter().GetResult();
        Assert.Null(s.GoogleDevices);
        Assert.Contains("Google-toestellen", s.DevicesNote!, StringComparison.Ordinal); // the part is off, and it is said

        s.Config.PermissionParts.Add(GoogleParts.Devices);
        s.ReadDevicesAsync().GetAwaiter().GetResult();
        Assert.Equal(2, s.GoogleDevices!.Count);
        Assert.Contains(DeviceSnapshot.GoogleTable, s.Database.SnapshotList().Last().Tables);
        Assert.Contains(s.DeviceList, r => r.Google?.Id == "m1" && r.Findings.Contains("compromised"));

        var page = ctx.RenderComponent<DevicesPage>();
        Assert.Contains("telefoon of tablet", page.Find("#google-toestellen").TextContent, StringComparison.Ordinal);
        Assert.Contains("gekraakt", page.Markup, StringComparison.Ordinal);
        Assert.Contains("krijgt geen updates meer", page.Markup, StringComparison.Ordinal);

        // A failed read keeps what was there and says why
        f.GoogleFake!.DevicesFail = true;
        s.ReadDevicesAsync().GetAwaiter().GetResult();
        Assert.Equal(2, s.GoogleDevices!.Count);
        Assert.Contains("geen toegang", s.DevicesNote!, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLicencesOfGoogleHaveTheirPriceAndTheirPlace()
    {
        var (hub, _, s, ctx) = GoogleTenant("g4-licenties", OpenGroupSample(), GoogleParts.Licences);
        using var _1 = hub;
        using var __ = ctx;
        var page = ctx.RenderComponent<LicencesPage>();
        Assert.Contains("Business Standard", page.Find("#google-licenties").TextContent, StringComparison.Ordinal);
        Do(page, () => page.Find("#google-licenties input").Change("14"));
        Assert.Equal(14m, s.Config.LicencePrices["1010020028"]);
        Assert.Contains("14", page.Find("#google-licenties tfoot").TextContent, StringComparison.Ordinal);

        // Also for a tenant with only Google
        Assert.True(Access.FitsTenant("licenties", TenantSystems.GoogleWorkspace));
        Assert.False(Access.FitsTenant("licenties", TenantSystems.ActiveDirectory));
    }

    [Fact]
    public void AnOpenGoogleGroupIsReviewedWithItsMembersReadNow()
    {
        var (hub, f, s, ctx) = GoogleTenant("g4-review", OpenGroupSample(), GoogleParts.GroupSettings);
        using var _ = hub;
        using var __ = ctx;
        var page = ctx.RenderComponent<AccessReviewsPage>();
        AngleSharp.Dom.IElement Line(string text) => page.FindAll("tbody tr").First(r => r.TextContent.Contains(text, StringComparison.Ordinal));
        Assert.Contains("beheerdersrol in Google", Line("Super Admin").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(page.FindAll("tbody tr"), r => r.TextContent.Contains("intern@test.be", StringComparison.Ordinal));

        // Any other group can be added
        Do(page, () => page.Find("#google-groep-toevoegen select").Change("intern@test.be"));
        Do(page, () => page.Find("#google-groep-toevoegen button").Click());
        Assert.Contains("Google-groep", Line("intern@test.be").TextContent, StringComparison.Ordinal);

        Do(page, () => Line("team@test.be").QuerySelectorAll("button").First(b => b.TextContent == "Reviewen").Click());
        page.WaitForAssertion(() => Assert.Contains("nieuw@test.be", page.Markup, StringComparison.Ordinal));
        Assert.NotNull(f.GoogleFake);
    }

    [Fact]
    public void WhoReadsTheConversationsOfAGroupIsASettingOfTheGroup()
    {
        var (hub, f, _, ctx) = GoogleTenant("g4-groep", OpenGroupSample(), GoogleParts.GroupSettings);
        using var _1 = hub;
        using var __ = ctx;
        var page = ctx.RenderComponent<GoogleGroupDetail>(p => p.Add(x => x.Id, "gg-1"));
        Do(page, () => page.Find("select[aria-label='Wie de gesprekken leest']").Change("ALL_IN_DOMAIN_CAN_VIEW"));
        ConfirmSteady(page, () => page.Find("select[aria-label='Wie de gesprekken leest']").Closest("section")!.QuerySelectorAll("button").First(b => b.TextContent == "Plan maken").Click());
        page.WaitForAssertion(() => Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.GoogleUpdateGroupSettings && w.P("whoCanViewGroup") == "ALL_IN_DOMAIN_CAN_VIEW"));
    }
}
