using System.Net;
using System.Text.Json.Nodes;
using Moss365.Connections.Graph;
using Moss365.Core.Changes;
using Moss365.Core.Configuration;
using Moss365.Core.Inventory;
using Moss365.Core.Mail;
using Moss365.Core.Setup;
using Moss365.Tests.Pst;
using Xunit;

namespace Moss365.Tests;

/// <summary>R22, U45: a mailbox as PST in a plan: access for a while, saving, stopping, and what may only follow after it.</summary>
public sealed class MailboxExportPlanTests : IDisposable
{
    private const string Admin = "admin@contoso.com";

    private static readonly MailboxToSave Alex = new(FakeMailbox.Owner, "Alex Example", "alex");

    private readonly string _folder = Directory.CreateTempSubdirectory("moss365-plan").FullName;
    private readonly FakeMailbox _box = new();

    private string File_ => Path.Combine(_folder, "Alex.pst");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Runner(TargetSystem system, Func<Change, CancellationToken, ChangeResult>? run = null) : IExecutor
    {
        public List<Change> Ran { get; } = new();
        public TargetSystem TargetSystem => system;

        public Task<IReadOnlyList<ChangeResult>> ExecuteAsync(IReadOnlyList<Change> changes, CancellationToken cancel)
        {
            Ran.AddRange(changes);
            return Task.FromResult<IReadOnlyList<ChangeResult>>(changes.Select(w => run?.Invoke(w, cancel) ?? ChangeResult.Ok(w)).ToList());
        }
    }

    private IReadOnlyList<Change> NoAccessYet() => MailboxExportPlans.Build(Alex, File_, new MailboxAccess(Admin, false)).Plan;

    // ------------------------------------------------------------------ the plan

    [Fact]
    public void WithoutAccessThePlanGivesItForAWhileAndTakesItAwayAgain()
    {
        var plan = NoAccessYet();
        Assert.Equal(new[] { ChangeAction.ExchangeAddMailboxPermission, ChangeAction.ExchangeExportMailbox, ChangeAction.ExchangeRemoveMailboxPermission }, plan.Select(w => w.ChangeAction));
        var (give, save, take) = (plan[0], plan[1], plan[2]);
        Assert.Equal(("FullAccess", Admin, FakeMailbox.Owner), (give.P("Recht"), give.P("Trustee"), give.Target));
        Assert.Equal((File_, "alex", "True", (Guid?)give.Id), (save.P("pad"), save.P("lid"), save.P("wacht"), save.DependentOf));
        Assert.True(take.Always);
        Assert.Equal(give.Id, take.DependentOf); // not of saving: it also runs when that fails
        Assert.All(plan, w => Assert.True(w.Selected));
        Assert.Equal(Platform.ExchangeOnline, Platforms.Of(save));
        Assert.Equal(Moss365.Core.Permissions.Permission.Manage, Moss365.Core.Permissions.PermissionTable.ForAction(save.ChangeAction));
        Assert.All(plan, w => Assert.Contains("-export.", Key(w), StringComparison.Ordinal));

        // Undoing a plan from the change log never gives the access again
        static string Key(Change w)
        {
            var why = Undo.WhyNot(new LogEntry(DateTimeOffset.Now, "t", "c", w.SystemText, w.ChangeAction.ToString(), w.Target, w.TargetName, w.Description, w.Parameters, nameof(ResultStatus.Succeeded), "ok"));
            return new[] { "mailbox-export.no-undo", "mailbox-export.access.no-undo" }.FirstOrDefault(k => Core.Localization.Texts.T[k] == why) ?? why ?? string.Empty;
        }
    }

    [Fact]
    public void AccessThatIsAlreadyThereIsLeftAlone()
    {
        Assert.Equal("", Assert.Single(MailboxExportPlans.Build(Alex, File_, new MailboxAccess(Admin, true)).Plan).P("wacht"));

        // Given by hand a moment ago: only wait for it
        Assert.Equal("True", Assert.Single(MailboxExportPlans.Build(Alex, File_, new MailboxAccess(Admin, false, Has: true)).Plan).P("wacht"));

        // Not known: no plan, with the reason
        var outcome = MailboxExportPlans.Build(Alex, File_, new MailboxAccess(null, null, Problem: "geen netwerk"));
        Assert.Empty(outcome.Plan);
        Assert.Contains("geen netwerk", Assert.Single(outcome.Errors), StringComparison.Ordinal);
        Assert.NotEmpty(MailboxExportPlans.Build(Alex, File_, new MailboxAccess(null, false)).Errors);
    }

    [Fact]
    public void TheFileMustBeNewAndInAFolderThatExists()
    {
        Assert.Null(MailboxExportPlans.PathProblem(File_));
        Assert.Null(MailboxExportPlans.PathProblem(" " + Path.Combine(_folder, "ALEX.PST") + " "));
        foreach (var wrong in new[] { null, "", "  ", "Alex.pst", Path.Combine(_folder, "Alex.zip"), Path.Combine(_folder, ".pst"), Path.Combine(_folder, "weg", "Alex.pst") })
        {
            Assert.NotNull(MailboxExportPlans.PathProblem(wrong));
        }

        File.WriteAllText(File_, "x");
        Assert.Contains("Alex.pst", MailboxExportPlans.PathProblem(File_), StringComparison.Ordinal);
        Assert.Empty(MailboxExportPlans.Build(Alex, File_, new MailboxAccess(Admin, true)).Plan);
        File.Delete(File_);
        File.WriteAllText(Moss365.Core.Mail.Export.MailboxSaver.Unfinished(File_), "x");
        Assert.NotNull(MailboxExportPlans.PathProblem(File_));

        Assert.Equal("Alex Example 2026-12-31.pst", MailboxExportPlans.FileName("Alex Example", new DateOnly(2026, 12, 31)));
        Assert.DoesNotContain('/', MailboxExportPlans.FileName("a/b\\c", new DateOnly(2026, 12, 31)));
    }

    [Fact]
    public void TheEngineRefusesItWhileThePartIsOff()
    {
        var save = NoAccessYet()[1];
        Assert.NotNull(PermissionParts.Refusal(save, null));
        Assert.Null(PermissionParts.Refusal(save, new[] { PermissionParts.MailboxExport }));
        Assert.DoesNotContain("Mail.Read.Shared", AppManifest.GraphScopes);
        Assert.Contains("Mail.Read.Shared", PermissionParts.GraphScopes(new[] { PermissionParts.MailboxExport }));
    }

    // ------------------------------------------------------------------ running it

    [Fact]
    public async Task TheAccessIsTakenAwayAlsoWhenSavingFailsOrIsStopped()
    {
        foreach (var stopped in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            var log = new JsonlChangeLog(Path.Combine(_folder, "log" + stopped));
            var tokens = new List<bool>();
            var exchange = new Runner(TargetSystem.Exchange, (w, cancel) => { tokens.Add(cancel.CanBeCanceled); return ChangeResult.Ok(w); });
            var graph = new Runner(TargetSystem.Graph, (w, _) =>
            {
                // What was done before is in the change log while saving still runs: the app can stop here
                Assert.Equal(nameof(ChangeAction.ExchangeAddMailboxPermission), Assert.Single(log.Recent(10)).ChangeAction);
                Assert.Single(MailboxExportPlans.LeftOver(log.Recent(10)));
                if (stopped)
                {
                    stop.Cancel();
                }

                return ChangeResult.Error(w, "schijf vol");
            });
            var plan = NoAccessYet().ToList();
            plan.Add(new Change { TargetSystem = TargetSystem.Exchange, ChangeAction = ChangeAction.ExchangeConvertToSharedMailbox, Target = Alex.Address, Description = "gedeeld" });
            plan.Add(new Change { TargetSystem = TargetSystem.Graph, ChangeAction = ChangeAction.GraphRemoveLicences, Target = Alex.Address, Description = "licenties", DependentOf = plan[1].Id });

            var results = await new PlanExecutor(new IExecutor[] { exchange, graph }, log, () => "t").ExecuteAsync(plan, "test", null, stop.Token);
            Assert.Equal(new[]
            {
                ResultStatus.Succeeded, ResultStatus.Failed, ResultStatus.Succeeded, stopped ? ResultStatus.Skipped : ResultStatus.Succeeded, ResultStatus.Skipped,
            }, results.Select(r => r.Status));
            Assert.Contains(exchange.Ran, w => w.ChangeAction == ChangeAction.ExchangeRemoveMailboxPermission);
            Assert.All(tokens, t => Assert.False(t)); // access is never cut off halfway
            Assert.DoesNotContain(graph.Ran, w => w.ChangeAction == ChangeAction.GraphRemoveLicences);
            Assert.Equal(5, log.Recent(10).Count);
            Assert.Single(log.Recent(10).Select(l => l.PlanId).Distinct());
            Assert.Empty(MailboxExportPlans.LeftOver(log.Recent(10)));
        }
    }

    [Fact]
    public async Task StoppedBeforeTheAccessWasGivenNothingRuns()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var exchange = new Runner(TargetSystem.Exchange);
        var results = await new PlanExecutor(new IExecutor[] { exchange, new Runner(TargetSystem.Graph) }, new JsonlChangeLog(Path.Combine(_folder, "log")), () => "t")
            .ExecuteAsync(NoAccessYet(), "test", null, stop.Token);
        Assert.All(results, r => Assert.Equal(ResultStatus.Skipped, r.Status));
        Assert.Empty(exchange.Ran);
    }

    [Fact]
    public void AccessThatIsStillThereIsFoundInTheChangeLog()
    {
        static LogEntry Line(int minute, ChangeAction action, string mailbox, bool temporary = true, ResultStatus status = ResultStatus.Succeeded)
        {
            var parameters = new Dictionary<string, string> { ["Recht"] = "FullAccess", ["Trustee"] = Admin };
            if (temporary)
            {
                parameters[MailboxExportPlans.Temporary] = "True";
            }

            return new LogEntry(new DateTimeOffset(2026, 12, 31, 10, minute, 0, TimeSpan.Zero), "t", "c", "Exchange", action.ToString(), mailbox, mailbox, "", parameters, status.ToString(), "");
        }

        const ChangeAction give = ChangeAction.ExchangeAddMailboxPermission, take = ChangeAction.ExchangeRemoveMailboxPermission;
        var left = MailboxExportPlans.LeftOver(new[]
        {
            Line(9, give, "niet@contoso.com", status: ResultStatus.Failed),
            Line(8, take, "hand@contoso.com", temporary: false), Line(7, give, "hand@contoso.com"),
            Line(6, give, "blijft@contoso.com", temporary: false), Line(5, give, "blijft@contoso.com"),
            Line(4, take, "mislukt@contoso.com", status: ResultStatus.Failed), Line(3, give, "mislukt@contoso.com"),
            Line(2, take, "klaar@contoso.com"), Line(1, give, "klaar@contoso.com"),
        });
        var one = Assert.Single(left);
        Assert.Equal(("mislukt@contoso.com", Admin), (one.Mailbox, one.Administrator));
        Assert.Equal((ChangeAction.ExchangeRemoveMailboxPermission, Admin), (MailboxExportPlans.TakeAway(one).ChangeAction, MailboxExportPlans.TakeAway(one).P("Trustee")));
    }

    // ------------------------------------------------------------------ through Graph

    private GraphConnection Graph(Func<TimeSpan, CancellationToken, Task>? wait = null)
        => new(new GraphClient(new HttpClient(_box), null)) { Wait = wait ?? ((_, _) => Task.CompletedTask) };

    private static Change Save(string path, bool wait = false)
    {
        var plan = MailboxExportPlans.Build(new MailboxToSave(FakeMailbox.Owner, "Alex Example"), path, new MailboxAccess(Admin, !wait, Has: wait)).Plan;
        return Assert.Single(plan);
    }

    private static JsonObject Mail(string id) => new()
    {
        ["id"] = id, ["subject"] = "Bericht " + id, ["body"] = new JsonObject { ["contentType"] = "text", ["content"] = "x" },
        ["receivedDateTime"] = "2026-03-04T09:30:05Z", ["createdDateTime"] = "2026-03-04T09:30:05Z", ["lastModifiedDateTime"] = "2026-03-04T09:30:05Z",
    };

    [Fact]
    public async Task ItWaitsUntilTheAccessWorksAndKeepsTheFingerprint()
    {
        _box.Add("inbox", Mail("m1"));
        var refused = 0;
        _box.Instead = path => path.Contains("$top=1&", StringComparison.Ordinal) && refused++ < 3 ? FakeMailbox.Error(HttpStatusCode.Forbidden) : null;
        var waited = new List<TimeSpan>();
        var said = new List<string>();
        var graph = Graph((time, _) => { waited.Add(time); return Task.CompletedTask; });
        var save = Save(File_, wait: true);
        var result = Assert.Single(await graph.ExecuteAsync(new[] { save }, new Collect(said), CancellationToken.None));
        Assert.Equal((ResultStatus.Succeeded, 3), (result.Status, waited.Count));
        Assert.True(File.Exists(File_));
        var sum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(File_)));
        Assert.Contains($"Alex.pst: {sum}", save.P("sha256"), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(said);

        // Access that never comes: given up after a while, nothing written
        refused = int.MinValue;
        waited.Clear();
        result = Assert.Single(await graph.ExecuteAsync(new[] { Save(Path.Combine(_folder, "B.pst"), wait: true) }, CancellationToken.None));
        Assert.Equal(ResultStatus.Failed, result.Status);
        Assert.Equal(GraphConnection.AccessLimit, waited.Aggregate(TimeSpan.Zero, (a, b) => a + b));
        Assert.Single(Directory.GetFiles(_folder));
        Assert.False(await graph.CanReadMailboxAsync(FakeMailbox.Owner, CancellationToken.None));
        _box.Instead = _ => null;
        Assert.True(await graph.CanReadMailboxAsync(FakeMailbox.Owner, CancellationToken.None));
    }

    [Fact]
    public async Task AStoppedOrIncompleteFileIsNoSuccess()
    {
        for (var i = 0; i < 3; i++)
        {
            _box.Add("inbox", Mail("m" + i));
        }

        // Stopped: the file is gone, and what follows in the same series says why it did not run
        using (var stop = new CancellationTokenSource())
        {
            _box.AfterPage = path => { if (path.Contains("messages", StringComparison.Ordinal)) { stop.Cancel(); } };
            var next = new Change { TargetSystem = TargetSystem.Graph, ChangeAction = ChangeAction.GraphRemoveLicences, Target = FakeMailbox.Owner, Description = "x" };
            var results = await Graph().ExecuteAsync(new[] { Save(File_), next }, stop.Token);
            Assert.Equal(new[] { ResultStatus.Failed, ResultStatus.Skipped }, results.Select(r => r.Status));
            Assert.Empty(Directory.GetFiles(_folder));
        }

        // One message that cannot be read: the file stays, but nothing may follow that takes the mailbox away
        _box.AfterPage = _ => { };
        _box.Instead = path => path.StartsWith("messages/m1?", StringComparison.Ordinal)
                               || path.StartsWith("mailFolders/inbox/messages", StringComparison.Ordinal) && path.Contains("subject", StringComparison.Ordinal)
            ? FakeMailbox.Error(HttpStatusCode.InternalServerError) : null;
        var result = Assert.Single(await Graph().ExecuteAsync(new[] { Save(File_) }, CancellationToken.None));
        Assert.Equal(ResultStatus.Failed, result.Status);
        Assert.True(File.Exists(File_), result.Message);
        Assert.Contains(Core.Localization.Texts.T["mailbox-export.incomplete"], result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItStopsBeforeTheDiskIsFull()
    {
        _box.Add("inbox", Mail("m1"));
        var saver = new Moss365.Core.Mail.Export.MailboxSaver(_box.Source(), File_, "Alex Example", free: _ => 100L << 20);
        await Assert.ThrowsAnyAsync<IOException>(() => saver.RunAsync(Enum.GetValues<Moss365.Core.Mail.Export.MailboxFolderKind>(), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    // ------------------------------------------------------------------ offboarding

    private static readonly Person Leaver = new()
    {
        Key = "ad:alex",
        Ad = new AdUser { SamAccountName = "alex", DistinguishedName = "CN=Alex,DC=contoso,DC=com", DisplayName = "Alex Example", Enabled = true, MemberOr = new[] { "CN=LIC,DC=contoso,DC=com", "CN=Gewoon,DC=contoso,DC=com" } },
        Entra = new EntraUser { Id = "alex", UserPrincipalName = FakeMailbox.Owner, Mail = FakeMailbox.Owner, DisplayName = "Alex Example", AccountEnabled = true, Licences = new[] { "SPE_E3" } },
    };

    private static InventoryData Data() => new()
    {
        Persons = new[] { Leaver },
        AdUsers = new[] { Leaver.Ad! },
        EntraUsers = new[] { Leaver.Entra! },
        AdGroupsByDn = new[] { Group("LIC"), Group("Gewoon") }.ToDictionary(g => g.DistinguishedName, StringComparer.OrdinalIgnoreCase),
        CloudGroups = new[]
        {
            new CloudGroup { Id = "c-lic", DisplayName = "Licentie cloud", GroupLicence = true },
            new CloudGroup { Id = "c-team", DisplayName = "Team" },
            new CloudGroup { Id = "c-ad", DisplayName = "LIC", GroupLicence = true, FromAd = true, OnPremisesSamAccountName = "LIC" },
        }.ToDictionary(g => g.Id),
        CloudMembership = new Dictionary<string, IReadOnlySet<string>> { ["alex"] = new HashSet<string> { "c-lic", "c-team", "c-ad" } },
    };

    private static AdGroup Group(string name) => new() { SamAccountName = name, Name = name, DistinguishedName = $"CN={name},DC=contoso,DC=com" };

    private OffboardingOutcome Leave(OffboardingContext context, string? path)
        => OffboardingPlans.Build(Data(), new OrganisationConfig { Offboarding = new OffboardingRule { Ou = "Uit dienst" } }, Leaver, new OffboardingOptions
        {
            ExportMailbox = true, ExportPath = path, RemoveLicences = true, RemoveCloudGroups = true, AdRemoveGroups = true, ToSharedMailbox = true, Move = true,
        }, context);

    [Fact]
    public void AtOffboardingWhatCanTakeTheMailboxAwayOnlyFollowsTheFile()
    {
        var context = new OffboardingContext { Mail = MailSystem.ExchangeOnline, Parts = new[] { PermissionParts.MailboxExport }, Mailbox = new MailboxAccess(Admin, false) };
        var plan = Leave(context, File_).Plan.ToList();
        var save = plan.Single(w => w.ChangeAction == ChangeAction.ExchangeExportMailbox);
        var at = plan.IndexOf(save);
        var risky = plan.Where(w => w.DependentOf == save.Id).ToList();
        Assert.Equal(4, risky.Count);
        Assert.All(risky, w => Assert.True(plan.IndexOf(w) > at && w.Selected, w.Description));
        Assert.Contains(risky, w => w.ChangeAction == ChangeAction.GraphRemoveLicences);
        Assert.Contains(risky, w => w.ChangeAction == ChangeAction.AdMove);
        Assert.Contains(risky, w => w.ChangeAction == ChangeAction.GraphRemoveGroupMember && w.P("groepId") == "c-lic");
        Assert.Contains(risky, w => w.ChangeAction == ChangeAction.AdRemoveGroupMember && w.P("groepDn").StartsWith("CN=LIC", StringComparison.Ordinal));

        // The rest does not wait hours for it: closing the account comes first, and an ordinary group too
        Assert.True(plan.FindIndex(w => w.ChangeAction == ChangeAction.AdDisableAccount) < at);
        Assert.True(plan.FindIndex(w => w.P("groepId") == "c-team") < at);
        Assert.True(plan.FindIndex(w => w.ChangeAction == ChangeAction.ExchangeConvertToSharedMailbox) > plan.FindIndex(w => w.Always));
    }

    [Fact]
    public void WhenTheMailboxCannotBeSavedNothingThatTakesItAwayIsTicked()
    {
        var on = new OffboardingContext { Mail = MailSystem.ExchangeOnline, Parts = new[] { PermissionParts.MailboxExport }, Mailbox = new MailboxAccess(Admin, true) };
        foreach (var outcome in new[]
        {
            Leave(on with { Parts = Array.Empty<string>() }, File_),
            Leave(on with { Mailbox = null }, File_),
            Leave(on, null),
        })
        {
            Assert.DoesNotContain(outcome.Plan, w => w.ChangeAction == ChangeAction.ExchangeExportMailbox);
            Assert.True(outcome.Notes.Count >= 2);
            Assert.All(outcome.Plan.Where(w => w.ChangeAction is ChangeAction.GraphRemoveLicences or ChangeAction.AdMove || w.P("groepId") == "c-lic"), w => Assert.False(w.Selected));
            Assert.True(outcome.Plan.Single(w => w.ChangeAction == ChangeAction.AdDisableAccount).Selected);
        }

        // Mail somewhere else: said, and nothing else changes
        var elsewhere = Leave(on with { Mail = MailSystem.ExchangeOnPremises }, File_);
        Assert.NotEmpty(elsewhere.Notes);
        Assert.True(elsewhere.Plan.Single(w => w.ChangeAction == ChangeAction.GraphRemoveLicences).Selected);
    }

    private sealed class Collect(List<string> said) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (said)
            {
                said.Add(value);
            }
        }
    }
}
