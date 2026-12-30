using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using Moss365.Connections.Dns;
using Moss365.Connections.Google;
using Moss365.Core.Analysis;
using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Devices;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Licences;
using Moss365.Core.Mail;
using Moss365.Core.Security;
using Moss365.Core.Setup;
using Xunit;
using CheckStatus = Moss365.Core.Security.CheckStatus;

namespace Moss365.Tests;

/// <summary>G4: the security checks of Google Workspace, their advice, the devices, the licences and the reviews.</summary>
public sealed class GoogleSecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] Domains = { "example.com" };

    private static InventoryData Data() => InventoryLoader.Build(TestData.Files());

    private static GoogleUser User(string name, bool admin = false, bool twoStep = true, bool suspended = false, int daysAgo = 1) => new()
    {
        Id = "g-" + name, PrimaryEmail = name + "@example.com", Name = name, IsAdmin = admin, TwoStepEnrolled = twoStep, TwoStepEnforced = twoStep, Suspended = suspended,
        LastLogin = daysAgo < 0 ? "1970-01-01T00:00:00.000Z" : Now.AddDays(-daysAgo).ToString("o"),
    };

    private static InventoryData With(params GoogleUser[] users) => Data() with { GoogleUsers = users };

    private static CheckRow Row(SecurityCheck c, string start) => Assert.Single(c.Rows, r => r.Object.StartsWith(start, StringComparison.Ordinal));

    // ------------------------------------------------------------------ the checks

    [Fact]
    public void AnAdministratorWithoutASecondStepIsAProblemAndAPersonIsAttention()
    {
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.TwoStepVerification(Data()).Status); // not read: never "OK"

        var d = With(User("an", admin: true, twoStep: false), User("bo", twoStep: false), User("cas"), User("weg", twoStep: false, suspended: true))
            with { GoogleRoles = new[] { new GoogleRoleAssignment { UserId = "g-an", Role = "_SEED_ADMIN_ROLE", SuperAdmin = true, Scope = "CUSTOMER" } } };
        var c = GoogleSecurity.TwoStepVerification(d);
        Assert.Equal(CheckStatus.Problem, c.Status);
        Assert.Equal(CheckStatus.Problem, Row(c, "an@").Status);
        Assert.Equal(CheckStatus.Attention, Row(c, "bo@").Status);
        Assert.DoesNotContain(c.Rows, r => r.Object.StartsWith("weg@", StringComparison.Ordinal)); // suspended accounts do not sign in
        Assert.Contains("2 van 3", c.Rows[0].Detail, StringComparison.Ordinal);

        Assert.Equal(CheckStatus.Ok, GoogleSecurity.TwoStepVerification(With(User("an", admin: true), User("cas"))).Status);
    }

    [Fact]
    public void SuperAdministratorsAreCountedAndAnUnusedOrSuspendedOneIsShown()
    {
        var one = GoogleSecurity.Administrators(With(User("an", admin: true)), Now);
        Assert.Equal(CheckStatus.Attention, one.Status);

        var many = GoogleSecurity.Administrators(With(User("a", true), User("b", true), User("c", true), User("d", true), User("e", true)), Now);
        Assert.Contains("5", many.Rows[0].Detail, StringComparison.Ordinal);

        var d = With(User("an", true), User("bo", true, daysAgo: 200), User("cas", true, daysAgo: -1), User("weg", true, suspended: true), User("dirk"), User("oud", suspended: true)) with
        {
            GoogleRoles = new[]
            {
                new GoogleRoleAssignment { UserId = "g-dirk", Role = "_HELP_DESK_ADMIN_ROLE", Scope = "/Zorg" },
                new GoogleRoleAssignment { UserId = "g-oud", Role = "_GROUPS_ADMIN_ROLE", Scope = "CUSTOMER" },
            },
        };
        var c = GoogleSecurity.Administrators(d, Now);
        Assert.Equal(CheckStatus.Ok, Row(c, "an@").Status);
        Assert.Equal(CheckStatus.Attention, Row(c, "bo@").Status);
        Assert.Contains("nooit", Row(c, "cas@").Detail, StringComparison.Ordinal);
        Assert.Contains("geschorst", Row(c, "weg@").Detail, StringComparison.Ordinal);
        Assert.Equal((CheckStatus.Ok, "_HELP_DESK_ADMIN_ROLE (/Zorg)"), (Row(c, "dirk@").Status, Row(c, "dirk@").Detail));
        Assert.Equal(CheckStatus.Attention, Row(c, "oud@").Status);
        Assert.Equal(CheckStatus.Ok, GoogleSecurity.Administrators(With(User("an", true), User("bo", true)), Now).Status);
    }

    [Theory]
    [InlineData("https://mail.google.com/", "mail")]
    [InlineData("https://www.googleapis.com/auth/gmail.readonly", "mail")]
    [InlineData("https://www.googleapis.com/auth/gmail.send", null)]
    [InlineData("https://www.googleapis.com/auth/drive", "files")]
    [InlineData("https://www.googleapis.com/auth/drive.file", null)]
    [InlineData("https://www.googleapis.com/auth/admin.directory.user", "admin")]
    [InlineData("openid", null)]
    public void WhatAnAppReachesComesFromItsScope(string scope, string? reach) => Assert.Equal(reach, GoogleSecurity.Reach(scope));

    private const string MailScope = "https://mail.google.com/";

    [Fact]
    public void AnAppWithAccessToAllMailIsShownUntilItIsTakenBack()
    {
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.AppAccess(null, "").Status);
        GoogleTokenEvent E(int day, string user, string client, string app, bool revoked, params string[] scopes) => new(Now.AddDays(-day), user, client, app, revoked, scopes);
        var events = new[]
        {
            E(1, "bo@example.com", "111-x.apps.googleusercontent.com", "MailApp", true),
            E(5, "an@example.com", "111-x.apps.googleusercontent.com", "MailApp", false, MailScope),
            E(5, "bo@example.com", "111-x.apps.googleusercontent.com", "MailApp", false, MailScope),
            E(3, "an@example.com", "222-y.apps.googleusercontent.com", "Beheertool", false, "https://www.googleapis.com/auth/admin.directory.user"),
            E(3, "an@example.com", "333-z.apps.googleusercontent.com", "Aanmelden", false, "openid", "email"),
            E(3, "an@example.com", "444-m.apps.googleusercontent.com", "Moss365", false, "https://www.googleapis.com/auth/admin.directory.user"),
        };
        var c = GoogleSecurity.AppAccess(events, "444-m.apps.googleusercontent.com");
        Assert.Equal(CheckStatus.Problem, c.Status);
        Assert.Equal(CheckStatus.Problem, Row(c, "Beheertool (222)").Status);
        var mail = Row(c, "MailApp (111)");
        Assert.Equal((CheckStatus.Attention, "an@example.com"), (mail.Status, mail.FixData!["gebruikers"])); // bo took it back
        Assert.Equal((CheckStatus.Ok, (string?)null), (Row(c, "Moss365").Status, Row(c, "Moss365").Fix));
        Assert.DoesNotContain(c.Rows, r => r.Object.StartsWith("Aanmelden", StringComparison.Ordinal));

        // Taking it back: one step per person, that cannot be undone
        var plan = GoogleAdvice.Plan(mail, With(User("an")), null)!.Plan;
        var step = Assert.Single(plan);
        Assert.Equal((ChangeAction.GoogleRevokeAppToken, "an@example.com", "111-x.apps.googleusercontent.com"), (step.ChangeAction, step.Target, step.P("clientId")));
        Assert.NotNull(step.Warning);
        Assert.Equal(Platform.GoogleWorkspace, Platforms.Of(step));
        Assert.NotNull(Undo.WhyNot(new LogEntry(Now, "b", "t", "Google", nameof(ChangeAction.GoogleRevokeAppToken), step.Target, "", "", step.Parameters, "Succeeded", "")));
    }

    private static GooglePolicy Policy(string type, string scope, params (string, string)[] values) => new(type, scope, false, 1, values.ToDictionary(v => v.Item1, v => v.Item2));

    private static readonly string[] AllParts = { GoogleParts.GroupSettings, GoogleParts.Policies, GoogleParts.Alerts, GoogleParts.GmailSettings, GoogleParts.Licences, GoogleParts.Devices };

    private static AdviceContext Context(params string[] parts)
    {
        var config = new OrganisationConfig();
        config.PermissionParts.AddRange(parts);
        return new AdviceContext(config, null);
    }

    [Fact]
    public void AGroupOpenToEveryoneIsAProblemAndIsClosedAsAPlan()
    {
        var d = With(User("an")) with
        {
            GoogleGroups = new[]
            {
                new GoogleGroup { Id = "1", Email = "open@example.com", Name = "Open", WhoCanJoin = "ANYONE_CAN_JOIN", WhoCanView = "ANYONE_CAN_VIEW", AllowExternalMembers = true },
                new GoogleGroup { Id = "2", Email = "team@example.com", Name = "Team", WhoCanJoin = "INVITED_CAN_JOIN", WhoCanView = "ALL_MEMBERS_CAN_VIEW", AllowExternalMembers = false },
            },
        };
        var off = GoogleSecurity.SharingOutside(d, null, Array.Empty<string>());
        Assert.Equal(CheckStatus.Unknown, off.Status);
        Assert.Contains("staat uit", off.Summary, StringComparison.Ordinal);

        var policies = new[] { Policy("drive_and_docs.external_sharing", "/", ("externalsharingmode", "ALLOWED"), ("allowpublishingfiles", "true")), Policy("drive_and_docs.external_sharing", "/Zorg", ("externalsharingmode", "ALLOWLISTED_DOMAINS")) };
        var c = GoogleSecurity.SharingOutside(d, policies, AllParts);
        Assert.Equal(CheckStatus.Problem, c.Status);
        Assert.Equal(3, c.Rows.Count(r => r.Object.StartsWith("open@", StringComparison.Ordinal)));
        Assert.DoesNotContain(c.Rows, r => r.Object.StartsWith("team@", StringComparison.Ordinal));
        Assert.Equal((CheckStatus.Attention, CheckStatus.Ok), (c.Rows.Single(r => r.Object == "Drive: /").Status, c.Rows.Single(r => r.Object == "Drive: /Zorg").Status));

        // Only the groups: the check says what it did not look at
        Assert.Contains("Google-instellingen", GoogleSecurity.SharingOutside(d, null, new[] { GoogleParts.GroupSettings }).Summary, StringComparison.Ordinal);

        var join = c.Rows.Single(r => r.Fix == GoogleAdvice.GroupJoin);
        var step = Assert.Single(GoogleAdvice.Plan(join, d, Context(GoogleParts.GroupSettings))!.Plan);
        Assert.Equal((ChangeAction.GoogleUpdateGroupSettings, "CAN_REQUEST_TO_JOIN"), (step.ChangeAction, step.P("whoCanJoin")));
        var view = Assert.Single(GoogleAdvice.Plan(c.Rows.Single(r => r.Fix == GoogleAdvice.GroupView), d, Context(GoogleParts.GroupSettings))!.Plan);
        Assert.Equal("ALL_IN_DOMAIN_CAN_VIEW", view.P("whoCanViewGroup"));
        Assert.NotEmpty(GoogleAdvice.Plan(join, d, Context())!.Errors); // the part is off: refused
        Assert.False(GoogleAdvice.Guided(GoogleAdvice.GroupJoin));
        Assert.True(GoogleAdvice.Guided(GoogleAdvice.GroupExternal));
        Assert.Null(GoogleAdvice.Plan(new CheckRow("x", "y", CheckStatus.Problem) { Fix = "other" }, d, null));
        Assert.NotEmpty(GoogleAdvice.Plan(join with { FixData = new Dictionary<string, string> { ["groep"] = "weg@example.com" } }, d, Context(GoogleParts.GroupSettings))!.Errors);
    }

    private static GmailFilter Filter(string id, string to)
    {
        using var criteria = JsonDocument.Parse("""{"from":"bank@example.com"}""");
        using var action = JsonDocument.Parse($$"""{"forward":"{{to}}"}""");
        return GmailPlans.Filter(id, criteria.RootElement, action.RootElement);
    }

    [Fact]
    public void ForwardingOutsideComesFromTheLogAndFromTheMailboxItself()
    {
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.ForwardingOutside(null, Domains).Status);
        var log = new[] { new GoogleForwardEvent(Now.AddDays(-9), "an@example.com", "thuis@fabrikam.com"), new GoogleForwardEvent(Now.AddDays(-20), "bo@example.com", "bo@fabrikam.com") };

        // Without the part: only the log, and the check says so
        var onlyLog = GoogleSecurity.ForwardingOutside(new GoogleForwardReading(log, null, false), Domains);
        Assert.Equal(2, onlyLog.Rows.Count);
        Assert.All(onlyLog.Rows, r => Assert.Null(r.Fix));
        Assert.Contains("Gmail-instellingen", onlyLog.Summary, StringComparison.Ordinal);

        // With the part: an still forwards, bo stopped, cas has a filter; inside the domain is fine
        var none = new GmailForwarding(false, "", "");
        var now = new[]
        {
            new GoogleForwardNow("an@example.com", new GmailForwarding(true, "thuis@fabrikam.com", "leaveInInbox"), Array.Empty<GmailFilter>()),
            new GoogleForwardNow("bo@example.com", none, new[] { Filter("f0", "cas@example.com") }),
            new GoogleForwardNow("cas@example.com", none, new[] { Filter("f1", "dief@fabrikam.com") }),
        };
        var c = GoogleSecurity.ForwardingOutside(new GoogleForwardReading(log, now, true), Domains);
        Assert.Equal((2, CheckStatus.Problem), (c.Rows.Count, c.Status));
        Assert.DoesNotContain(c.Rows, r => r.Object.StartsWith("bo@", StringComparison.Ordinal));

        var d = With(User("an"), User("cas"));
        var stop = Assert.Single(GoogleAdvice.Plan(Row(c, "an@"), d, Context(GoogleParts.GmailSettings))!.Plan);
        Assert.Equal((ChangeAction.GmailSetForwarding, "an@example.com"), (stop.ChangeAction, stop.Target));
        Assert.Equal("thuis@fabrikam.com", stop.Previous!["adres"]); // so it can be undone
        var remove = Assert.Single(GoogleAdvice.Plan(Row(c, "cas@"), d, Context(GoogleParts.GmailSettings))!.Plan);
        Assert.Equal(ChangeAction.GmailRemoveFilter, remove.ChangeAction);
        Assert.NotEmpty(GoogleAdvice.Plan(Row(c, "cas@"), d, Context())!.Errors);

        Assert.Equal(CheckStatus.Ok, GoogleSecurity.ForwardingOutside(new GoogleForwardReading(Array.Empty<GoogleForwardEvent>(), Array.Empty<GoogleForwardNow>(), true), Domains).Status);
        Assert.Contains("3 postvak", GoogleSecurity.ForwardingOutside(new GoogleForwardReading(Array.Empty<GoogleForwardEvent>(), now, false, 3), Domains).Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSettingsOfTheAdminConsoleAreJudgedPerUnitAndTheAdministratorWinsFromTheDefault()
    {
        Assert.Contains("staat uit", GoogleSecurity.ConsoleSettings(null, Array.Empty<string>(), Now).Summary, StringComparison.Ordinal);
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.ConsoleSettings(Array.Empty<GooglePolicy>(), AllParts, Now).Status); // no answer is never "OK"

        var c = GoogleSecurity.ConsoleSettings(new[]
        {
            new GooglePolicy("security.less_secure_apps", "/", true, 0, new Dictionary<string, string> { ["allowlesssecureapps"] = "true" }),
            Policy("security.less_secure_apps", "/", ("allowlesssecureapps", "false")),
            new GooglePolicy("security.super_admin_account_recovery", "/", true, 0, new Dictionary<string, string> { ["enableaccountrecovery"] = "true" }),
            Policy("security.two_step_verification_enforcement", "/", ("enforcedfrom", "2025-01-01T00:00:00Z")),
            Policy("security.two_step_verification_enforcement", "/Zorg", ("enforcedfrom", "2027-06-01T00:00:00Z")),
            Policy("security.two_step_verification_enforcement_factor", "/", ("allowedsigninfactorset", "ALL")),
            Policy("security.password", "/", ("allowedstrength", "STRONG"), ("minimumlength", "8")),
            Policy("api_controls.unconfigured_third_party_apps", "/", ("accesslevel", "BLOCK_ALL")),
            Policy("gmail.auto_forwarding", "/", ("enableautoforwarding", "false")),
            Policy("gmail.spoofing_and_authentication", "/", ("detectdomainnamespoofing", "true"), ("detectemployeenamespoofing", "false")),
            Policy("security.something_new", "/", ("x", "true")),
        }, AllParts, Now);
        Assert.Equal(CheckStatus.Problem, c.Status);
        Assert.Equal(CheckStatus.Ok, Row(c, "Minder veilige apps").Status);
        Assert.Equal((CheckStatus.Attention, true), (Row(c, "Herstel").Status, Row(c, "Herstel").Object.Contains("standaard van Google", StringComparison.Ordinal)));
        Assert.Equal(CheckStatus.Ok, c.Rows.Single(r => r.Object == "Verificatie in twee stappen: /").Status);
        Assert.Equal(CheckStatus.Problem, c.Rows.Single(r => r.Object == "Verificatie in twee stappen: /Zorg").Status); // only from a later day
        Assert.Contains("8", Row(c, "Wachtwoorden").Detail, StringComparison.Ordinal);
        Assert.Equal(CheckStatus.Ok, Row(c, "Automatisch doorsturen").Status);
        Assert.StartsWith("1 ", Row(c, "Vervalste").Detail, StringComparison.Ordinal);
        Assert.Equal(9, c.Rows.Count);
        Assert.All(c.Rows, r => Assert.Null(r.Fix)); // Google lets no program change them
    }

    [Fact]
    public void MailDomainsLookAtSpfDkimAndDmarc()
    {
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.MailDomains(null).Status);
        string[] none = Array.Empty<string>();
        var c = GoogleSecurity.MailDomains(new[]
        {
            new GoogleDomainMail("example.com", MailSystem.Gmail, new[] { "v=spf1 include:_spf.google.com ~all" }, new[] { "v=DMARC1; p=reject" }, new[] { "v=DKIM1; k=rsa; p=MIIB" }),
            new GoogleDomainMail("example.org", MailSystem.Gmail, new[] { "v=spf1 include:spf.protection.outlook.com -all" }, new[] { "v=DMARC1; p=none" }, new[] { "v=DKIM1; p=" }),
            new GoogleDomainMail("example.net", MailSystem.ExchangeOnline, none, none, none),
            new GoogleDomainMail("contoso.com", MailSystem.Gmail, null, null, null),
        });
        Assert.All(c.Rows.Where(r => r.Object.StartsWith("example.com", StringComparison.Ordinal)), r => Assert.Equal(CheckStatus.Ok, r.Status));
        Assert.All(c.Rows.Where(r => r.Object.StartsWith("example.org", StringComparison.Ordinal)), r => Assert.Equal(CheckStatus.Attention, r.Status));
        Assert.Equal(CheckStatus.Problem, Row(c, "example.net (SPF)").Status);
        Assert.DoesNotContain(c.Rows, r => r.Object == "example.net (DKIM)"); // the mail is not in Gmail
        Assert.Equal(CheckStatus.Unknown, Row(c, "contoso.com").Status);
        Assert.Equal(CheckStatus.Problem, c.Status); // a domain without an answer does not hide the problem

        Assert.Equal("v=DMARC1; p=none", Assert.Single(GoogleSecurity.FromParent(new[] { "v=DMARC1; p=reject; sp=none" })!));
        Assert.Equal("v=DMARC1; p=reject", Assert.Single(GoogleSecurity.FromParent(new[] { "v=DMARC1; p=reject" })!));
        Assert.Null(GoogleSecurity.FromParent(null));
    }

    [Fact]
    public void OpenAlertsAndContextAwareAccessNeverGuess()
    {
        AuditEvent A(string id, string severity, string state) => new(id, Now.AddDays(-1), "Leaked password", severity, "Google identity", "", "", "an@example.com", state);
        Assert.Contains("staat uit", GoogleSecurity.OpenAlerts(null, Array.Empty<string>(), 30).Summary, StringComparison.Ordinal);
        var alerts = GoogleSecurity.OpenAlerts(new[] { A("1", "HIGH", "NOT_STARTED"), A("2", "LOW", "CLOSED") }, AllParts, 30);
        Assert.Equal((CheckStatus.Problem, 1), (alerts.Status, alerts.Rows.Count));
        Assert.Equal(CheckStatus.Ok, GoogleSecurity.OpenAlerts(Array.Empty<AuditEvent>(), AllParts, 30).Status);

        // A missing licence is said as such, and no refusal is "unknown", not "OK"
        GoogleLicence L(string name, string product = GoogleEditions.WorkspaceProduct) => new("an@example.com", product, "1", name);
        var denied = new[] { new GoogleAccessDenied(Now, "an@example.com", "Gmail"), new GoogleAccessDenied(Now, "an@example.com", "Drive") };
        var without = GoogleSecurity.ContextAwareAccess(denied, new[] { L("Google Workspace Business Plus") }, 30);
        Assert.Equal(CheckStatus.Unknown, without.Status);
        Assert.Contains("Business Plus", without.Summary, StringComparison.Ordinal);
        Assert.Equal(CheckStatus.Unknown, GoogleSecurity.ContextAwareAccess(Array.Empty<GoogleAccessDenied>(), new[] { L("Google Workspace Enterprise Plus") }, 30).Status);
        Assert.Contains("Google-licenties", GoogleSecurity.ContextAwareAccess(Array.Empty<GoogleAccessDenied>(), Array.Empty<GoogleLicence>(), 30).Summary, StringComparison.Ordinal);
        var works = GoogleSecurity.ContextAwareAccess(denied, new[] { L("Google Workspace for Education Standard", GoogleEditions.EducationProduct) }, 30);
        Assert.Equal((CheckStatus.Ok, "2 keer geweigerd: Gmail, Drive"), (works.Status, Assert.Single(works.Rows).Detail));
    }

    [Fact]
    public void EveryCheckHasItsExplanationAndItsPlaceInTheStandards()
    {
        foreach (var key in GoogleSecurity.Keys)
        {
            var info = Assert.Single(SecurityAdvice.All, a => a.Key == key);
            Assert.NotEmpty(info.Links);
            Assert.All(info.Links, l => Assert.StartsWith("https://", l, StringComparison.Ordinal));
            Assert.All(new[] { "what", "why", "fix", "risk" }, part => Assert.DoesNotContain($"advice.{key}", Moss365.Core.Localization.Texts.T[$"advice.{key}.{part}"], StringComparison.Ordinal));
        }

        // As for Microsoft 365: the mail domains, and what no program can see, are no evidence for a measure
        Assert.All(GoogleSecurity.Keys.Except(new[] { GoogleSecurity.Domains, GoogleSecurity.ContextAware }), key => Assert.Contains(Moss365.Core.Reporting.Standards.All, s => s.Checks.Contains(key)));
    }

    [Fact]
    public void ANewRoleInGoogleIsAnAlertBetweenTwoSnapshots()
    {
        GoogleRoleAssignment R(string user) => new() { UserId = "g-" + user, Role = "_SEED_ADMIN_ROLE", SuperAdmin = true, Scope = "CUSTOMER" };
        var before = With(User("an", true), User("bo"), User("weg", suspended: true)) with { GoogleRoles = new[] { R("an") } };
        var now = With(User("an", true), User("bo", true), User("weg")) with { GoogleRoles = new[] { R("an"), R("bo") } };
        var c = SecurityChecks.Alerts(before, now, Now.AddDays(-1));
        Assert.Contains(c.Rows, r => r.Object == "Google: _SEED_ADMIN_ROLE" && r.Detail.Contains("bo@example.com", StringComparison.Ordinal) && r.Status == CheckStatus.Problem);
        Assert.Contains(c.Rows, r => r.Object == "weg@example.com");

        // The roles read for the first time are no news
        Assert.DoesNotContain(SecurityChecks.Alerts(before with { GoogleRoles = Array.Empty<GoogleRoleAssignment>() }, now, Now.AddDays(-1)).Rows, r => r.Object.StartsWith("Google:", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ devices, licences, reviews

    [Fact]
    public void ADeviceOfGoogleIsJoinedByItsSerialNumberAndKeptInTheSnapshot()
    {
        var google = new[]
        {
            new GoogleDevice("m1", GoogleDeviceKind.Mobile, "Pixel 8 (an)", "an@example.com", "Android", "14", "APPROVED", Now.AddDays(-1)) { Serial = "SN-1", Compromised = true },
            new GoogleDevice("m1b", GoogleDeviceKind.Mobile, "Pixel 8 (bo)", "bo@example.com", "Android", "14", "APPROVED", Now.AddDays(-30)) { Serial = "SN-1" },
            new GoogleDevice("c1", GoogleDeviceKind.ChromeOs, "Chromebook", "", "ChromeOS", "120", "ACTIVE", Now.AddDays(-200)) { Serial = "SN-9", Company = true, UpdatesUntil = new DateOnly(2026, 6, 1) },
            new GoogleDevice("c2", GoogleDeviceKind.ChromeOs, "Oude Chromebook", "", "ChromeOS", "90", "DEPROVISIONED", Now.AddDays(-900)) { UpdatesUntil = new DateOnly(2022, 6, 1) },
        };
        var intune = new[] { new IntuneDevice("i1", "Pixel", "An", "Android", "14", "compliant", Now.AddDays(-2), "personal") { Serial = "sn-1" } };
        var list = DeviceAnalysis.Combine(null, null, intune, Now, google: google);
        Assert.Equal(3, list.Count); // the same phone of two people once
        var phone = list.Single(r => r.Intune is not null);
        Assert.Equal("m1", phone.Google!.Id); // the line seen last
        Assert.Contains("compromised", phone.Findings);
        var chrome = list.Single(r => r.Google?.Id == "c1");
        Assert.Equal(new[] { "updates-ended", "stale" }, chrome.Findings);
        Assert.Empty(list.Single(r => r.Google?.Id == "c2").Findings); // no longer in use
        Assert.Contains("compromised", DeviceAnalysis.Findings);

        var tables = DeviceSnapshot.Tables(null, null, null, Now, google);
        Assert.Equal(new[] { DeviceSnapshot.GoogleTable }, tables.Keys);
        var back = DeviceSnapshot.Read(tables, Now).Google!;
        Assert.Equal((GoogleDeviceKind.ChromeOs, new DateOnly(2026, 6, 1), true, (DateTimeOffset?)null), (back[2].Kind, back[2].UpdatesUntil!.Value, back[2].Company!.Value, back[2].LastSync));
        Assert.Equal((true, (bool?)null, Now), (back[0].Compromised, back[0].Company, back[0].LastSync!.Value));
    }

    [Fact]
    public void ASuspendedAccountWithAGoogleLicenceIsWasteAndCostsMoney()
    {
        var an = User("an") with { Department = "Zorg" };
        var weg = User("weg", suspended: true);
        var arch = User("arch", suspended: true) with { Archived = true };
        var stil = User("stil", daysAgo: 300);
        GoogleLicence L(string user) => new(user + "@example.com", GoogleEditions.WorkspaceProduct, "1010020028", "Google Workspace Business Standard");
        Person P(GoogleUser g) => new() { Key = "google:" + g.Id, Google = g };
        var d = Data() with
        {
            GoogleUsers = new[] { an, weg, arch, stil }, GoogleLicences = new[] { L("an"), L("weg"), L("arch"), L("stil") },
            Persons = new[] { P(an), P(weg), P(arch), P(stil) }, EntraUsers = Array.Empty<EntraUser>(), Licences = Array.Empty<Licence>(),
        };
        var wasted = LicenceAnalysis.Wasted(d, Now.LocalDateTime);
        Assert.Equal(new[] { WasteKind.Disabled, WasteKind.Unused }, wasted.Select(w => w.Kind).OrderBy(k => k));
        Assert.All(wasted, w => Assert.Equal(Platform.GoogleWorkspace, w.Platform));

        var config = new OrganisationConfig();
        config.LicencePrices["1010020028"] = 14m;
        Assert.Equal(28m, LicenceAnalysis.Savings(wasted, config));
        Assert.Equal(56m, LicenceAnalysis.CostPer(d, config, _ => "Alles").Single().Cost);
        Assert.Equal(("1010020028", 4), (LicenceAnalysis.GoogleSkus(d).Single().SkuId, LicenceAnalysis.GoogleSkus(d).Single().Assigned));

        var step = Assert.Single(LicenceAnalysis.Remove(d, wasted.Where(w => w.Kind == WasteKind.Disabled)).Plan);
        Assert.Equal((ChangeAction.GoogleRemoveLicence, "weg@example.com"), (step.ChangeAction, step.Target));
    }

    [Fact]
    public void RolesAndOpenGroupsOfGoogleAreReviewed()
    {
        var d = With(User("an", true), User("bo")) with
        {
            GoogleRoles = new[] { new GoogleRoleAssignment { UserId = "g-an", Role = "Super Admin", SuperAdmin = true, Scope = "CUSTOMER" }, new GoogleRoleAssignment { UserId = "g-bo", Role = "Super Admin", Scope = "/Zorg" } },
            GoogleGroups = new[]
            {
                new GoogleGroup { Email = "open@example.com", Name = "Open", AllowExternalMembers = true, CountMembers = 2 },
                new GoogleGroup { Email = "team@example.com", Name = "Team", CountMembers = 5 },
            },
        };
        var subjects = AccessReviews.Subjects(d).Where(s => s.Kind is ReviewKind.GoogleRole or ReviewKind.GoogleGroup).ToList();
        Assert.Equal(2, subjects.Count);
        var role = subjects.Single(s => s.Kind == ReviewKind.GoogleRole);
        Assert.Contains(role.Members, m => m.Detail == "bo@example.com (/Zorg)");
        var refusal = AccessReviews.Removals(role, role.Members.Select(m => new ReviewDecision(m.Key, false)));
        Assert.Empty(refusal.Plan);
        Assert.Contains("Admin-console", refusal.Errors[0], StringComparison.Ordinal);

        // A group chosen by hand; its members are read when the review opens, and never signed off unseen
        var chosen = AccessReviews.Subjects(d, null, new[] { new ReviewSetting(AccessReviews.SubjectId(ReviewKind.GoogleGroup, "team@example.com")) });
        Assert.Contains(chosen, s => s.Key == "team@example.com" && s.Count == 5);
        var open = subjects.Single(s => s.Kind == ReviewKind.GoogleGroup);
        Assert.Throws<InvalidOperationException>(() => AccessReviews.LogLines(open, Array.Empty<ReviewDecision>(), "b", "r", Now));
        var read = AccessReviews.WithMembers(open, new[] { new GoogleMember("an@example.com", "OWNER", "USER"), new GoogleMember("extern@fabrikam.com", "MANAGER", "USER") });
        var decisions = new[] { new ReviewDecision("an@example.com", true), new ReviewDecision("extern@fabrikam.com", false) };
        Assert.Equal(2, AccessReviews.LogLines(read, decisions, "b", "r", Now).Count(l => l.Parameters.Count > 0));
        var step = Assert.Single(AccessReviews.Removals(read, decisions).Plan);
        Assert.Equal((ChangeAction.GoogleRemoveGroupMember, "extern@fabrikam.com", "open@example.com", "MANAGER"), (step.ChangeAction, step.Target, step.P("groep"), step.Previous!["rol"]));
        Assert.NotEmpty(AccessReviews.Removals(read, decisions, Platform.ActiveDirectory).Errors); // follows AD: changed there
    }

    // ------------------------------------------------------------------ the connection

    private sealed class FakeGoogle : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Bearer)> Asked { get; } = new();
        public Func<string, (HttpStatusCode, string)> Answer { get; set; } = _ => (HttpStatusCode.OK, "{}");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            lock (Asked)
            {
                Asked.Add((request.Method, url, request.Headers.Authorization?.Parameter));
            }

            var (status, text) = Answer(url);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") });
        }
    }

    private static GoogleConnection Connection(FakeGoogle google, params string[] parts)
        => new(new HttpClient(google), _ => Task.FromResult("admin-token"), () => "admin@example.com", parts, "example.com")
        {
            GmailToken = (user, _) => Task.FromResult("gmail-" + user),
            DeviceToken = (user, _) => Task.FromResult("devices-" + user),
        };

    [Fact]
    public async Task TheLogsOfAppsForwardingAndRefusalsAreRead()
    {
        var google = new FakeGoogle
        {
            Answer = url => (HttpStatusCode.OK, url switch
            {
                var u when u.Contains("eventName=authorize", StringComparison.Ordinal) => """
                    {"items":[{"id":{"time":"2026-12-01T08:00:00.000Z"},"actor":{"email":"an@example.com"},"events":[{"name":"authorize","parameters":[
                      {"name":"client_id","value":"111-x"},{"name":"app_name","value":"MailApp"},{"name":"scope","multiValue":["https://mail.google.com/","openid"]}]}]}]}
                    """,
                var u when u.Contains("eventName=revoke", StringComparison.Ordinal) => """
                    {"items":[{"id":{"time":"2026-12-02T08:00:00.000Z"},"actor":{"email":"bo@example.com"},"events":[{"name":"revoke","parameters":[{"name":"client_id","value":"111-x"},{"name":"app_name","value":"MailApp"}]}]}]}
                    """,
                var u when u.Contains("applications/user_accounts", StringComparison.Ordinal) => """
                    {"items":[{"id":{"time":"2026-12-03T08:00:00.000Z"},"actor":{"email":"an@example.com"},"events":[{"name":"email_forwarding_out_of_domain","parameters":[{"name":"email_forwarding_destination_address","value":"thuis@fabrikam.com"}]}]}]}
                    """,
                var u when u.Contains("applications/context_aware_access", StringComparison.Ordinal) => """
                    {"items":[{"id":{"time":"2026-12-04T08:00:00.000Z"},"actor":{"email":"an@example.com"},"events":[{"name":"ACCESS_DENY_EVENT","parameters":[{"name":"CAA_APPLICATION","value":"GMAIL"}]}]}]}
                    """,
                var u when u.EndsWith("/settings/autoForwarding", StringComparison.Ordinal) => """{"enabled":true,"emailAddress":"thuis@fabrikam.com","disposition":"leaveInInbox"}""",
                var u when u.EndsWith("/settings/filters", StringComparison.Ordinal) => """{"filter":[{"id":"f1","criteria":{"from":"bank@example.com"},"action":{"forward":"dief@fabrikam.com"}}]}""",
                _ => "{}",
            }),
        };
        var c = Connection(google);
        var tokens = await c.ReadTokenEventsAsync(Now.AddDays(-180), 100, CancellationToken.None);
        Assert.Equal(2, tokens!.Count);
        Assert.Equal(("an@example.com", "111-x", false), (tokens[0].User, tokens[0].ClientId, tokens[0].Revoked));
        Assert.Contains("https://mail.google.com/", tokens[0].Scopes);
        Assert.True(tokens[1].Revoked);
        Assert.Equal("thuis@fabrikam.com", Assert.Single((await c.ReadForwardEventsAsync(Now.AddDays(-180), 100, CancellationToken.None))!).To);
        Assert.Equal("GMAIL", Assert.Single((await c.ReadAccessDeniedAsync(Now.AddDays(-30), 100, CancellationToken.None))!).App);

        var now = await c.ReadForwardNowAsync("an@example.com", CancellationToken.None);
        Assert.Equal((true, "thuis@fabrikam.com"), (now!.Forwarding.Enabled, now.Forwarding.Address));
        Assert.Equal("dief@fabrikam.com", GoogleAdvice.ForwardOf(Assert.Single(now.Filters)));
        Assert.All(google.Asked.Where(a => a.Url.Contains("/settings/", StringComparison.Ordinal)), a => Assert.Equal("gmail-an@example.com", a.Bearer));
        Assert.All(google.Asked, a => Assert.Equal(HttpMethod.Get, a.Method)); // only reading
    }

    [Fact]
    public async Task TheSettingsOfTheAdminConsoleGetThePathOfTheirUnit()
    {
        var google = new FakeGoogle
        {
            Answer = url => (HttpStatusCode.OK, url.Contains("/policies?", StringComparison.Ordinal)
                ? """
                  {"policies":[
                    {"name":"policies/1","type":"ADMIN","policyQuery":{"orgUnit":"orgUnits/zorg1","sortOrder":2},"setting":{"type":"settings/security.password","value":{"allowedStrength":"STRONG","minimumLength":14}}},
                    {"name":"policies/2","type":"SYSTEM","policyQuery":{"orgUnit":"orgUnits/root1"},"setting":{"type":"settings/security.less_secure_apps","value":{"allow_less_secure_apps":false}}}]}
                  """
                : """{"organizationUnits":[{"orgUnitId":"id:zorg1","orgUnitPath":"/Zorg","parentOrgUnitId":"id:root1","parentOrgUnitPath":"/"}]}"""),
        };
        Assert.Null(await Connection(google).ReadPoliciesAsync(CancellationToken.None)); // the part is off: nothing is asked
        Assert.Empty(google.Asked);
        var policies = await Connection(google, GoogleParts.Policies).ReadPoliciesAsync(CancellationToken.None);
        Assert.Equal(("security.password", "/Zorg", false, "14"), (policies![0].Type, policies[0].Scope, policies[0].FromGoogle, policies[0].V("minimumlength")));
        Assert.Equal(("/", true, false), (policies[1].Scope, policies[1].FromGoogle, policies[1].Flag("allowlesssecureapps")!.Value));
        Assert.Contains(google.Asked, a => a.Url.Contains("setting.type.matches", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheDevicesComeFromThreeSourcesAndOneThatFailsIsSaid()
    {
        var google = new FakeGoogle
        {
            Answer = url => url switch
            {
                var u when u.Contains("/devices/mobile", StringComparison.Ordinal) => (HttpStatusCode.OK, """
                    {"mobiledevices":[{"resourceId":"m1","name":["An"],"email":["an@example.com"],"model":"Pixel 8","os":"Android 14","status":"APPROVED","lastSync":"2026-12-29T08:00:00Z","serialNumber":"SN-1","deviceCompromisedStatus":"Compromised","encryptionStatus":"Encrypted"}]}
                    """),
                var u when u.Contains("/devices/chromeos", StringComparison.Ordinal) => (HttpStatusCode.OK, """
                    {"chromeosdevices":[{"deviceId":"c1","serialNumber":"SN-9","model":"Chromebook X","osVersion":"120.0","status":"ACTIVE","lastSync":"2026-12-28T08:00:00Z","autoUpdateThrough":"2028-06-01","recentUsers":[{"email":"bo@example.com"}]}]}
                    """),
                _ => (HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"Not allowed"}}"""),
            },
        };
        Assert.Null(await Connection(google).ReadDevicesAsync(null, CancellationToken.None));
        var r = await Connection(google, GoogleParts.Devices).ReadDevicesAsync(null, CancellationToken.None);
        Assert.Equal(2, r!.Devices.Count);
        var phone = r.Devices[0];
        Assert.Equal(("an@example.com", "Android", "14", true, true), (phone.Owner, phone.OperatingSystem, phone.Version, phone.Compromised, phone.Encrypted!.Value));
        Assert.Equal(("bo@example.com", new DateOnly(2028, 6, 1), GoogleDeviceKind.ChromeOs), (r.Devices[1].Owner, r.Devices[1].UpdatesUntil!.Value, r.Devices[1].Kind));
        Assert.Contains("eindpuntverificatie", r.Note!, StringComparison.Ordinal);
        Assert.Equal("devices-admin@example.com", google.Asked.Single(a => a.Url.Contains("cloudidentity", StringComparison.Ordinal)).Bearer); // on behalf of the administrator

        // Nothing can be read: an error, never an empty list
        google.Answer = _ => (HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"Not allowed"}}""");
        await Assert.ThrowsAnyAsync<Exception>(() => Connection(google, GoogleParts.Devices).ReadDevicesAsync(null, CancellationToken.None));
    }

    [Fact]
    public void AComputerWithEndpointVerificationIsRead()
    {
        using var json = JsonDocument.Parse("""{"name":"devices/1","deviceType":"WINDOWS","hostname":"PC-1","osVersion":"10.0.26100","serialNumber":"SN-3","ownerType":"BYOD","encryptionState":"NOT_ENCRYPTED","compromisedState":"UNCOMPROMISED","lastSyncTime":"2026-12-29T08:00:00Z"}""");
        var d = GoogleConnection.ToComputer(json.RootElement);
        Assert.Equal(("PC-1", "Windows", false, false, false), (d.Name, d.OperatingSystem, d.Company!.Value, d.Encrypted!.Value, d.Compromised));
    }

    [Fact]
    public async Task TakingBackTheAccessOfAnAppDeletesOnlyThatToken()
    {
        var google = new FakeGoogle { Answer = url => url.Contains("bo@", StringComparison.Ordinal) ? (HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Not found"}}""") : (HttpStatusCode.NoContent, "") };
        Change Step(string user) => new() { TargetSystem = TargetSystem.Google, ChangeAction = ChangeAction.GoogleRevokeAppToken, Target = user, Description = "x", Parameters = new() { ["clientId"] = "111-x.apps", ["app"] = "MailApp" } };
        var results = await Connection(google).ExecuteAsync(new[] { Step("an@example.com"), Step("bo@example.com") }, CancellationToken.None);
        Assert.All(results, r => Assert.Equal(ResultStatus.Succeeded, r.Status)); // no longer there is what was asked
        Assert.Equal((HttpMethod.Delete, true), (google.Asked[0].Method, google.Asked[0].Url.EndsWith("/users/an@example.com/tokens/111-x.apps", StringComparison.Ordinal)));
        Assert.Equal(2, google.Asked.Count);
    }

    // ------------------------------------------------------------------ DNS

    private static byte[] TxtAnswer(ushort id, bool cut, params string[][] records)
    {
        var m = new List<byte>();
        void U16(int v) { m.Add((byte)(v >> 8)); m.Add((byte)v); }
        U16(id); U16(cut ? 0x8380 : 0x8180); U16(1); U16(cut ? 0 : records.Length); U16(0); U16(0);
        m.Add(7); m.AddRange(Encoding.ASCII.GetBytes("contoso")); m.Add(3); m.AddRange(Encoding.ASCII.GetBytes("com")); m.Add(0); U16(16); U16(1);
        foreach (var pieces in cut ? Array.Empty<string[]>() : records)
        {
            U16(0xC00C); U16(16); U16(1); U16(0); U16(300);
            U16(pieces.Sum(p => p.Length + 1));
            foreach (var p in pieces) { m.Add((byte)p.Length); m.AddRange(Encoding.ASCII.GetBytes(p)); }
        }

        return m.ToArray();
    }

    [Fact]
    public void ATxtRecordInPiecesIsJoinedAndTheQuestionAsksForRoom()
    {
        var long1 = new string('a', 255);
        Assert.Equal(new[] { "v=spf1 include:_spf.google.com ~all", long1 + "bc" }, MxLookup.ParseTxt(TxtAnswer(7, false, new[] { "v=spf1 include:_spf.google.com ~all" }, new[] { long1, "bc" }), 7));
        Assert.Throws<InvalidDataException>(() => MxLookup.ParseTxt(TxtAnswer(7, false), 8));

        var q = MxLookup.Query("_dmarc.contoso.com", 0x1234, 16);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(q.AsSpan(10))); // one additional record: EDNS
        Assert.Equal(new byte[] { 0, 16, 0, 1, 0, 0, 41, 0x04, 0xD0, 0, 0, 0, 0, 0, 0 }, q[^15..]);
    }

    [Fact]
    public async Task OnlyKnownNamesUnderADomainAreAskedAndNeverAnAddress()
    {
        var dns = new MxLookup(() => Array.Empty<IPAddress>());
        await Assert.ThrowsAsync<ArgumentException>(() => dns.TxtAsync("contoso.com", "_evil"));
        await Assert.ThrowsAnyAsync<Exception>(() => dns.TxtAsync("geen domein"));
    }

    // ------------------------------------------------------------------ the parts and the set-up

    [Fact]
    public void TheNewPartsAskOnlyToReadAndTheDelegationGetsTheDevicesOnlyWhenOn()
    {
        Assert.All(new[] { GoogleParts.Policies, GoogleParts.Devices }, p =>
        {
            var part = GoogleParts.All.Single(x => x.Key == p);
            Assert.All(part.Scopes, s => Assert.EndsWith(".readonly", s, StringComparison.Ordinal));
        });
        Assert.DoesNotContain(GoogleParts.DeviceScope, GoogleParts.DelegationScopes(new[] { GoogleParts.GmailSettings }));
        Assert.Contains(GoogleParts.DeviceScope, GoogleParts.DelegationScopes(new[] { GoogleParts.GmailSettings, GoogleParts.Devices }));
    }
}
