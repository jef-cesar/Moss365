using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Linking;
using Moss365.Core.Mail;
using Moss365.Core.Setup;
using Moss365.Core.Storage;
using Xunit;

namespace Moss365.Tests;

/// <summary>G3: one plan for a leaver and for a new person over AD, Microsoft 365 and Google Workspace.</summary>
public sealed class JoinedPlanTests
{
    private static readonly GoogleUser GoogleAn = new() { Id = "g-an", PrimaryEmail = "an@example.com", OrgUnitPath = "/Sales" };

    private static readonly Person An = new()
    {
        Key = "entra:an",
        Entra = new EntraUser { Id = "an", UserPrincipalName = "an@example.com", Mail = "an@example.com", DisplayName = "An Peeters", AccountEnabled = true },
        Google = GoogleAn,
    };

    private static readonly Person Bo = new()
    {
        Key = "entra:bo",
        Entra = new EntraUser { Id = "bo", UserPrincipalName = "bo@example.com", Mail = "bo@example.com", DisplayName = "Bo Claes", AccountEnabled = true },
        Google = new GoogleUser { Id = "g-bo", PrimaryEmail = "bo@example.com" },
    };

    private static InventoryData Data() => new()
    {
        Persons = new[] { An, Bo },
        GoogleUsers = new[] { GoogleAn, Bo.Google! },
        GoogleGroups = new[] { new GoogleGroup { Id = "gg-1", Email = "team@example.com", Name = "Team" } },
        GoogleOrgUnits = new[] { new GoogleOrgUnit { Path = "/Sales" }, new GoogleOrgUnit { Path = "/Uit dienst" } },
        GoogleLicences = new[] { new GoogleLicence("an@example.com", "Google-Apps", "1010020028", "Business Standard") },
        GoogleRoles = new[] { new GoogleRoleAssignment { UserId = "g-an", Role = "Groups Admin" } },
    };

    private static readonly GmailSettings NoMail = new(new GmailForwarding(false, "", ""), new GmailVacation(false, "", "", false, null, null),
        Array.Empty<string>(), Array.Empty<GmailFilter>(), "", Array.Empty<string>());

    private static OffboardingContext Context(MailSystem mail) => new()
    {
        Mail = mail,
        GoogleDomains = new[] { "example.com" },
        GoogleParts = new[] { GoogleParts.DataTransfer, GoogleParts.Vault, GoogleParts.GmailSettings, GoogleParts.Licences },
        Gmail = NoMail,
        GoogleGroups = new[] { new GoogleMembership(new GoogleGroup { Id = "gg-1", Email = "team@example.com" }, new GoogleMember("an@example.com", "OWNER", "USER"), LastOwner: true) },
    };

    private static OffboardingOutcome Build(OffboardingOptions options, OffboardingContext context, Person? person = null, OrganisationConfig? config = null)
        => OffboardingPlans.Build(Data(), config ?? new OrganisationConfig(), person ?? An, options, context);

    private static int At(OffboardingOutcome o, ChangeAction action) => o.Plan.ToList().FindIndex(w => w.ChangeAction == action);

    [Fact]
    public void TheSameChoicesHoldForEveryPlatformAndNobodyIsDeleted()
    {
        var outcome = Build(new OffboardingOptions { RemoveCloudGroups = true, RemoveLicences = true, TransferData = true, Successor = Bo.Key, GoogleOrgUnit = "/Uit dienst" }, Context(MailSystem.ExchangeOnline));
        var actions = outcome.Plan.Select(w => w.ChangeAction).ToList();
        Assert.Contains(actions, a => a.ToString().StartsWith("Graph", StringComparison.Ordinal));
        Assert.DoesNotContain(actions, a => a.ToString().Contains("Delete", StringComparison.Ordinal));

        // Out everywhere first, then suspended and moved in one step, then the data, the groups and the licence last
        var suspend = outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleUpdateUser);
        Assert.Equal(("True", "/Uit dienst"), (suspend.P("suspended"), suspend.P("orgUnitPath")));
        Assert.True(At(outcome, ChangeAction.GoogleSignOut) < At(outcome, ChangeAction.GoogleUpdateUser));
        Assert.True(At(outcome, ChangeAction.GoogleUpdateUser) < At(outcome, ChangeAction.GoogleTransferData));
        Assert.True(At(outcome, ChangeAction.GoogleTransferData) < At(outcome, ChangeAction.GoogleRemoveGroupMember));
        Assert.True(At(outcome, ChangeAction.GoogleRemoveGroupMember) < At(outcome, ChangeAction.GoogleRemoveLicence));
        Assert.Equal("g-bo", outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleTransferData).P("naarId"));
        Assert.All(outcome.Plan.Where(w => w.TargetSystem == TargetSystem.Google), w => Assert.True(w.Selected));
        Assert.NotNull(outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleRemoveGroupMember).Warning); // the last owner
        Assert.Contains(outcome.Notes, n => n.Contains("Groups Admin", StringComparison.Ordinal));
        Assert.Empty(outcome.Later);

        // Not chosen: shown, not ticked
        outcome = Build(new OffboardingOptions(), Context(MailSystem.ExchangeOnline));
        Assert.False(outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleRemoveGroupMember).Selected);
        Assert.False(outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleRemoveLicence).Selected);
        Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction is ChangeAction.GoogleTransferData or ChangeAction.GoogleExportMailbox);
    }

    [Fact]
    public void AnAccountWithMailInGmailStaysOnUntilTheLastDayAndNobodyCanSignIn()
    {
        var until = new DateOnly(2027, 2, 15);
        var outcome = Build(new OffboardingOptions { AutoReply = true, ReplyText = "Ik werk hier niet meer.", ForwardToSuccessor = true, MailboxAccess = true, ExportMailbox = true, Successor = Bo.Key, MailUntil = until }, Context(MailSystem.Gmail));
        Assert.Contains(outcome.Plan, w => w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal) && w.Parameters.Values.Contains("bo@example.com"));
        Assert.Contains(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleExportMailbox);
        Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleUpdateUser && w.P("suspended") == "True");
        Assert.DoesNotContain(outcome.Plan, w => w.TargetSystem == TargetSystem.Exchange && w.ChangeAction == ChangeAction.ExchangeAddMailboxPermission);

        // A password nobody knows, no way back in, signed out: always, also when the option is off
        var password = outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleSetPassword);
        Assert.True(password.Secret is { Length: >= 12 });
        Assert.DoesNotContain(outcome.Plan, w => w.Parameters.Values.Contains(password.Secret!) || w.Description.Contains(password.Secret!, StringComparison.Ordinal));
        Assert.True(At(outcome, ChangeAction.GoogleSetPassword) < At(outcome, ChangeAction.GoogleSignOut));
        Assert.Contains(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleClearRecovery);
        Assert.True(Build(new OffboardingOptions { AutoReply = true, ReplyText = "x", RevokeSessions = false }, Context(MailSystem.Gmail)).Plan.Single(w => w.ChangeAction == ChangeAction.GoogleSignOut).Selected);

        // The suspension is for the last day, as a step of its own
        var later = Assert.Single(outcome.Later);
        Assert.Equal((ChangeAction.GoogleUpdateUser, "True"), (later.ChangeAction, later.P("suspended")));
        Assert.Equal(until, outcome.LaterOn);
        Assert.Contains(outcome.Notes, n => n.Contains("2027", StringComparison.Ordinal));
    }

    [Fact]
    public void MailInGmailThatCannotBeSetIsSaidAndTheAccountIsSuspended()
    {
        var options = new OffboardingOptions { AutoReply = true, ReplyText = "x" };
        foreach (var context in new[]
        {
            Context(MailSystem.Gmail) with { GoogleParts = Array.Empty<string>() },
            Context(MailSystem.Gmail) with { Gmail = null, GmailNote = "geen sleutel" },
        })
        {
            var outcome = Build(options, context);
            Assert.Equal("True", outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleUpdateUser).P("suspended"));
            Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleSetPassword);
            Assert.Empty(outcome.Later);
            Assert.NotEmpty(outcome.Notes);
        }
    }

    [Fact]
    public void WhereGoogleFollowsTheSynchronisationSuspends()
    {
        var systems = TenantSystems.Microsoft365 | TenantSystems.GoogleWorkspace;
        var context = Context(MailSystem.Gmail) with
        {
            GoogleSource = GooglePlans.Source(systems, Data(), new SourceSettings { GoogleUsers = GoogleFeed.FromEntra }),
            GoogleGroupsFollow = Platform.EntraId,
        };
        var outcome = Build(new OffboardingOptions { AutoReply = true, ReplyText = "x", RemoveCloudGroups = true }, context);
        Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction is ChangeAction.GoogleUpdateUser or ChangeAction.GoogleRemoveGroupMember or ChangeAction.GoogleSetPassword);
        Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal));
        Assert.Contains(outcome.Plan, w => w.ChangeAction == ChangeAction.GoogleSignOut);
        Assert.Contains(outcome.Notes, n => n.Contains("Entra ID", StringComparison.Ordinal));
    }

    [Fact]
    public void MailInExchangeIsSetBeforeTheMailboxIsConverted()
    {
        var outcome = Build(new OffboardingOptions { AutoReply = true, ReplyText = "Weg.", ForwardToSuccessor = true, MailboxAccess = true, ToSharedMailbox = true, Successor = Bo.Key, Date = new DateOnly(2027, 1, 4) }, Context(MailSystem.ExchangeOnline));
        var access = outcome.Plan.Single(w => w.ChangeAction == ChangeAction.ExchangeAddMailboxPermission);
        Assert.Equal(("an@example.com", "FullAccess", "bo@example.com"), (access.Target, access.P("Recht"), access.P("Trustee")));
        var convert = At(outcome, ChangeAction.ExchangeConvertToSharedMailbox);
        Assert.All(outcome.Plan.Select((w, i) => (w, i)).Where(x => x.w.TargetSystem == TargetSystem.Exchange && x.w.ChangeAction != ChangeAction.ExchangeConvertToSharedMailbox), x => Assert.True(x.i < convert));
        Assert.Equal(new DateOnly(2027, 1, 4).AddDays(OffboardingPlans.MailDays), outcome.LaterOn); // the end of the forwarding
        Assert.All(outcome.Later, w => Assert.Equal(TargetSystem.Exchange, w.TargetSystem));

        // The account in Google has no mail to wait for: suspended now
        Assert.Equal("True", outcome.Plan.Single(w => w.ChangeAction == ChangeAction.GoogleUpdateUser).P("suspended"));
    }

    [Fact]
    public void ASuccessorIsAskedWhenNeededAndNeverTheLeaver()
    {
        Assert.Contains(Build(new OffboardingOptions { ForwardToSuccessor = true }, Context(MailSystem.Gmail)).Notes, n => n.Contains("Kies wie overneemt", StringComparison.Ordinal));
        var self = Build(new OffboardingOptions { TransferData = true, Successor = An.Key }, Context(MailSystem.Gmail));
        Assert.DoesNotContain(self.Plan, w => w.ChangeAction == ChangeAction.GoogleTransferData);
        Assert.NotEmpty(self.Notes);
        var elsewhere = Build(new OffboardingOptions { AutoReply = true, ReplyText = "x" }, Context(MailSystem.Other));
        Assert.DoesNotContain(elsewhere.Plan, w => (w.TargetSystem == TargetSystem.Exchange && w.Selected) || w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal));
        Assert.Contains(elsewhere.Notes, n => n.Contains("met de hand", StringComparison.Ordinal));
        Assert.Equal("An Peeters werkt niet meer bij Contoso. Neem contact op met Bo Claes (bo@example.com).", OffboardingPlans.ReplyProposal(An, Bo, new OrganisationConfig { Company = "Contoso" }));
    }

    [Fact]
    public void AnOffboardingOfBeforeStaysTheSame()
    {
        // Saved before 0.45: without the new choices, and without what Google needs
        var old = System.Text.Json.JsonSerializer.Deserialize<OffboardingOptions>("""{"Disable":true,"RevokeSessions":true,"Date":"2027-01-04"}""")!;
        var person = new Person { Key = An.Key, Entra = An.Entra };
        var before = PlanBuilder.Offboarding(Data(), new OrganisationConfig(), person, old);
        var now = OffboardingPlans.Build(Data(), new OrganisationConfig(), person, old, new OffboardingContext());
        Assert.Equal(before.Select(w => (w.ChangeAction, w.Target, w.Selected)), now.Plan.Select(w => (w.ChangeAction, w.Target, w.Selected)));
        Assert.Empty(now.Notes);
        Assert.Empty(now.Later);
    }

    private static NewUserProposal Cloud(NewUserRequest request) => new("lien.maes", "lien.maes@example.com", "Lien Maes", "", "Geheim-123-abc!", Array.Empty<string>(), Array.Empty<string>(),
        new[] { new Change { TargetSystem = TargetSystem.Graph, ChangeAction = ChangeAction.GraphCreateUser, Target = "lien.maes@example.com", Description = "x", Secret = "Geheim-123-abc!" } }, Array.Empty<Change>());

    [Fact]
    public void ANewPersonGetsTheAccountTheGroupsAndTheLicenceInGoogleInTheSamePlan()
    {
        var config = new OrganisationConfig();
        config.JobProfiles.Add(new JobProfile { Id = "verkoop", Name = "Verkoop", GoogleGroups = { "team@example.com", "bestaat-niet@example.com" }, GoogleOrgUnit = "/Sales" });
        var request = new NewUserRequest { GivenName = "Lien", Surname = "Maes", JobProfile = "verkoop", InGoogle = true, GoogleDomain = "example.com", GoogleLicence = "Google-Apps|1010020028" };
        var context = new GoogleOnboardingContext { Domains = new[] { "example.com" }, Parts = new[] { GoogleParts.Licences } };
        var proposal = OnboardingPlans.WithGoogle(Cloud(request), Data(), config, request, context);

        var create = proposal.Now.Single(w => w.ChangeAction == ChangeAction.GoogleCreateUser);
        Assert.Equal(("lien.maes@example.com", "/Sales", "Geheim-123-abc!"), (create.Target, create.P("orgUnitPath"), create.Secret));
        Assert.Equal(proposal.Now[0].Id, create.DependentOf); // no account in Google when the first one failed
        var member = proposal.Now.Single(w => w.ChangeAction == ChangeAction.GoogleAddGroupMember);
        Assert.Equal(("team@example.com", "MEMBER", create.Id), (member.P("groep"), member.P("rol"), member.DependentOf));
        Assert.Equal(create.Id, proposal.Now.Single(w => w.ChangeAction == ChangeAction.GoogleAssignLicence).DependentOf);
        Assert.Contains(proposal.Warnings, w => w.Contains("bestaat-niet@example.com", StringComparison.Ordinal));

        // Not asked: nothing; Google follows Entra: the synchronisation makes it, and that is said
        request.InGoogle = false;
        Assert.Single(OnboardingPlans.WithGoogle(Cloud(request), Data(), config, request, context).Now);
        request.InGoogle = true;
        var source = GooglePlans.Source(TenantSystems.Microsoft365 | TenantSystems.GoogleWorkspace, Data(), new SourceSettings { GoogleUsers = GoogleFeed.FromEntra });
        var follows = OnboardingPlans.WithGoogle(Cloud(request), Data(), config, request, context with { Source = source });
        Assert.Single(follows.Now);
        Assert.Contains(follows.Warnings, w => w.Contains("synchronisatie", StringComparison.Ordinal));
    }
}
