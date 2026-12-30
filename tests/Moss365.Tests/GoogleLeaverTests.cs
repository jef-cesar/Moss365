using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moss365.Connections.Google;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Setup;
using Moss365.Core.Storage;
using Xunit;

namespace Moss365.Tests;

/// <summary>G3: what an offboarding asks of Google (transfer, export, groups), with a fake Google.</summary>
public sealed class GoogleLeaverTests
{
    private sealed class FakeGoogle : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Asked { get; } = new();
        public Func<HttpRequestMessage, (HttpStatusCode, string)> Answer { get; set; } = _ => (HttpStatusCode.OK, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Asked.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            var (status, text) = Answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly GoogleUser An = new() { Id = "g-an", PrimaryEmail = "an.peeters@example.com" };
    private static readonly GoogleUser Bo = new() { Id = "g-bo", PrimaryEmail = "bo@example.com" };
    private static readonly string[] AllParts = { GoogleParts.DataTransfer, GoogleParts.Vault };

    private static GoogleConnection Connect(FakeGoogle google) => new(new HttpClient(google), _ => Task.FromResult("token-1")) { RetryDelay = TimeSpan.Zero };

    private static async Task<ChangeResult> Run(FakeGoogle google, Change change) => (await Connect(google).ExecuteAsync(new[] { change }, CancellationToken.None))[0];

    [Fact]
    public async Task DriveAndCalendarGoToTheSuccessorWithThePrivateFiles()
    {
        var google = new FakeGoogle { Answer = _ => (HttpStatusCode.OK, """{"id":"transfer-1","overallTransferStatusCode":"inProgress"}""") };
        var result = await Run(google, Assert.Single(GoogleLeaver.Transfer(An, Bo, AllParts).Plan));
        Assert.Equal((ResultStatus.Succeeded, "transfer-1"), (result.Status, result.Message));
        var (method, url, body) = Assert.Single(google.Asked);
        Assert.Equal((HttpMethod.Post, "https://admin.googleapis.com/admin/datatransfer/v1/transfers"), (method, url));
        var sent = JsonDocument.Parse(body!).RootElement;
        Assert.Equal(("g-an", "g-bo"), (sent.GetProperty("oldOwnerUserId").GetString(), sent.GetProperty("newOwnerUserId").GetString()));
        var drive = sent.GetProperty("applicationDataTransfers")[0];
        Assert.Equal(GoogleLeaver.Drive, drive.GetProperty("applicationId").GetString());
        Assert.Equal(new[] { "PRIVATE", "SHARED" }, drive.GetProperty("applicationTransferParams")[0].GetProperty("value").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(GoogleLeaver.Calendar, sent.GetProperty("applicationDataTransfers")[1].GetProperty("applicationId").GetString());

        // Never without the part, without a successor, to the leaver or to a suspended account
        Assert.Single(GoogleLeaver.Transfer(An, Bo, Array.Empty<string>()).Errors);
        Assert.Single(GoogleLeaver.Transfer(An, null, AllParts).Errors);
        Assert.Single(GoogleLeaver.Transfer(An, An, AllParts).Errors);
        Assert.Single(GoogleLeaver.Transfer(An, Bo with { Suspended = true }, AllParts).Errors);
    }

    [Fact]
    public async Task AnExportIsMadeInAMatterOfItsOwnAndAFailedOneLeavesNothingBehind()
    {
        var google = new FakeGoogle { Answer = r => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath.EndsWith("/exports", StringComparison.Ordinal) ? """{"id":"e-1","status":"IN_PROGRESS"}""" : """{"matterId":"m-1"}""") };
        var step = Assert.Single(GoogleLeaver.Export(An, AllParts).Plan);
        var result = await Run(google, step);
        Assert.Equal((ResultStatus.Succeeded, "m-1/e-1"), (result.Status, result.Message));
        var sent = JsonDocument.Parse(google.Asked[1].Body!).RootElement;
        Assert.Equal("https://vault.googleapis.com/v1/matters/m-1/exports", google.Asked[1].Url);
        Assert.Equal("an.peeters@example.com", sent.GetProperty("query").GetProperty("accountInfo").GetProperty("emails")[0].GetString());
        Assert.Equal("PST", sent.GetProperty("exportOptions").GetProperty("mailOptions").GetProperty("exportFormat").GetString());
        Assert.Matches("^[A-Za-z0-9 ._-]+$", sent.GetProperty("name").GetString());

        // No Vault licence: the empty matter is closed and deleted again
        google = new FakeGoogle
        {
            Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/exports", StringComparison.Ordinal)
                ? (HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"No license."}}""")
                : (HttpStatusCode.OK, """{"matterId":"m-2"}"""),
        };
        result = await Run(google, step);
        Assert.Equal(ResultStatus.Failed, result.Status);
        Assert.Equal(new[] { "POST matters", "POST exports", "POST m-2:close", "DELETE m-2" }, google.Asked.Select(a => $"{a.Method} {a.Url.Split('/')[^1]}"));

        Assert.Single(GoogleLeaver.Export(An, Array.Empty<string>()).Errors);
    }

    [Fact]
    public async Task TheStatusOfAJobIsReadAndAnExportGoesAwayWithItsMatter()
    {
        var export = new GoogleJob(GoogleJobKind.Export, "m-1/e-1", An.PrimaryEmail, "", DateTimeOffset.Now);
        var transfer = new GoogleJob(GoogleJobKind.Transfer, "t-1", An.PrimaryEmail, Bo.PrimaryEmail, DateTimeOffset.Now);
        var google = new FakeGoogle
        {
            Answer = r => r.RequestUri!.AbsolutePath.Contains("/transfers/", StringComparison.Ordinal)
                ? (HttpStatusCode.OK, $$"""{"overallTransferStatusCode":"failed","applicationDataTransfers":[{"applicationId":"{{GoogleLeaver.Drive}}","applicationTransferStatus":"failed"},{"applicationId":"{{GoogleLeaver.Calendar}}","applicationTransferStatus":"completed"}]}""")
                : (HttpStatusCode.OK, """{"status":"COMPLETED","stats":{"totalArtifactCount":"12","exportedArtifactCount":"12"},"cloudStorageSink":{"files":[{"bucketName":"b-1","objectName":"x/y/an-1.zip","size":"2048","md5Hash":"abc"}]}}"""),
        };
        var connection = Connect(google);
        var failed = await connection.ReadJobAsync(transfer, CancellationToken.None);
        Assert.Equal((GoogleJobState.Failed, "Drive"), (failed!.State, failed.Detail));
        var done = await connection.ReadJobAsync(export, CancellationToken.None);
        Assert.Equal((GoogleJobState.Done, "12 / 12"), (done!.State, done.Detail));
        Assert.Equal(new GoogleExportFile("b-1", "x/y/an-1.zip", 2048, "abc"), Assert.Single(done.Files!));

        google.Asked.Clear();
        Assert.Equal(ResultStatus.Succeeded, (await connection.ExecuteAsync(new[] { GoogleLeaver.RemoveExport(export) }, CancellationToken.None))[0].Status);
        Assert.Equal(new[] { "DELETE e-1", "POST m-1:close", "DELETE m-1" }, google.Asked.Select(a => $"{a.Method} {a.Url.Split('/')[^1]}"));

        // Gone at Google itself: said, and cleaning up is still a success
        google.Answer = _ => (HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Not found."}}""");
        Assert.Equal(GoogleJobState.Gone, (await connection.ReadJobAsync(export, CancellationToken.None))!.State);
        Assert.Equal(ResultStatus.Succeeded, (await connection.ExecuteAsync(new[] { GoogleLeaver.RemoveExport(export) }, CancellationToken.None))[0].Status);
    }

    [Fact]
    public async Task TheGroupsOfAUserComeWithTheRoleAndTheLastOwner()
    {
        var google = new FakeGoogle
        {
            Answer = r => r.RequestUri!.PathAndQuery switch
            {
                var u when u.Contains("userKey=", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"groups":[{"id":"1","email":"team@example.com","name":"Team"},{"id":"2","email":"alle@example.com","name":"Alle"},{"id":"3","email":"weg@example.com","name":"Weg"}]}"""),
                var u when u.Contains("roles=OWNER", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"members":[{"email":"an.peeters@example.com","role":"OWNER"}]}"""),
                var u when u.Contains("team", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"email":"an.peeters@example.com","role":"OWNER"}"""),
                var u when u.Contains("alle", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"email":"an.peeters@example.com","role":"MEMBER"}"""),
                _ => (HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Not found."}}"""),
            },
        };
        var groups = await Connect(google).ReadGroupsOfAsync(An.PrimaryEmail, CancellationToken.None);
        Assert.Equal(new[] { ("alle@example.com", "MEMBER", false), ("team@example.com", "OWNER", true) }, groups!.Select(g => (g.Group.Email, g.Member.Role, g.LastOwner)));
        Assert.DoesNotContain(google.Asked, a => a.Url.Contains("customer=", StringComparison.Ordinal)); // Google refuses the two together
    }

    [Fact]
    public async Task AStepForAUserThatWasJustMadeIsTriedAgain()
    {
        var tries = 0;
        var google = new FakeGoogle
        {
            Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal) && ++tries < 3
                ? (HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Resource Not Found: memberKey"}}""")
                : (HttpStatusCode.OK, """{"id":"new-1"}"""),
        };
        var create = new Change
        {
            TargetSystem = TargetSystem.Google, ChangeAction = ChangeAction.GoogleCreateUser, Target = "lien@example.com", Description = "x", Secret = "Geheim-123!",
            Parameters = new() { ["givenName"] = "Lien", ["familyName"] = "Maes" },
        };
        Change Member(string address) => new()
        {
            TargetSystem = TargetSystem.Google, ChangeAction = ChangeAction.GoogleAddGroupMember, Target = address, Description = "x",
            Parameters = new() { ["groep"] = "team@example.com", ["rol"] = "MEMBER" },
        };
        var results = await Connect(google).ExecuteAsync(new[] { create, Member("lien@example.com") }, CancellationToken.None);
        Assert.All(results, r => Assert.Equal(ResultStatus.Succeeded, r.Status));
        Assert.Equal(3, tries);

        // Someone who was not made here: the answer of Google counts at once
        tries = 0;
        Assert.Equal(ResultStatus.Failed, (await Run(google, Member("weg@example.com"))).Status);
        Assert.Equal(1, tries);
    }

    [Fact]
    public async Task TheRecoveryDetailsAreClearedWithoutBeingRead()
    {
        var google = new FakeGoogle();
        Assert.Equal(ResultStatus.Succeeded, (await Run(google, GoogleLeaver.ClearRecovery(An))).Status);
        var (method, _, body) = Assert.Single(google.Asked);
        Assert.Equal(HttpMethod.Patch, method);
        Assert.Equal("""{"recoveryEmail":"","recoveryPhone":""}""", body);
    }

    [Fact]
    public void JobsComeFromTheChangeLogWithoutWhatWasRemoved()
    {
        var now = DateTimeOffset.Now;
        LogEntry Line(ChangeAction action, string target, string message, int days, bool ok = true) => new(now.AddDays(-days), "jan", "Uitstroom", "Google", action.ToString(), target, An.PrimaryEmail, "x",
            new Dictionary<string, string> { ["naar"] = Bo.PrimaryEmail }, ok ? nameof(ResultStatus.Succeeded) : nameof(ResultStatus.Failed), message);
        var jobs = GoogleLeaver.Jobs(new[]
        {
            Line(ChangeAction.GoogleTransferData, "g-an", "t-1", 2),
            Line(ChangeAction.GoogleTransferData, "g-an", "403", 1, ok: false),
            Line(ChangeAction.GoogleExportMailbox, An.PrimaryEmail, "m-1/e-1", 3),
            Line(ChangeAction.GoogleExportMailbox, An.PrimaryEmail, "m-2/e-2", 1),
            Line(ChangeAction.GoogleRemoveExport, "m-1/e-1", "", 0),
            Line(ChangeAction.GoogleExportMailbox, An.PrimaryEmail, "m-0/e-0", GoogleLeaver.Days + 1),
        }, now);
        Assert.Equal(new[] { "m-2/e-2", "t-1" }, jobs.Select(j => j.Id));
        Assert.Equal((An.PrimaryEmail, Bo.PrimaryEmail), (jobs[1].From, jobs[1].To));
    }

    [Fact]
    public void TheNewPartsAskTheirScopesOnlyWhenOnAndTheEngineRefusesWithoutThem()
    {
        Assert.DoesNotContain(GoogleParts.Scopes(null), s => s.Contains("ediscovery", StringComparison.Ordinal) || s.Contains("datatransfer", StringComparison.Ordinal));
        Assert.Contains("https://www.googleapis.com/auth/ediscovery", GoogleParts.Scopes(new[] { GoogleParts.Vault }));
        var export = Assert.Single(GoogleLeaver.Export(An, AllParts).Plan);
        var transfer = Assert.Single(GoogleLeaver.Transfer(An, Bo, AllParts).Plan);
        Assert.NotNull(GoogleParts.Refusal(export, Array.Empty<string>()));
        Assert.NotNull(GoogleParts.Refusal(transfer, new[] { GoogleParts.Vault }));
        Assert.Null(GoogleParts.Refusal(export, AllParts));
        Assert.Null(GoogleParts.Refusal(transfer, AllParts));
        Assert.All(new[] { export, transfer }, w => Assert.Equal(Core.Permissions.Permission.Manage, Core.Permissions.PermissionTable.ForAction(w.ChangeAction)));
    }

    [Fact]
    public async Task AFileIsCheckedNeverOverwrittenAndStaysInItsFolder()
    {
        var folder = Directory.CreateTempSubdirectory("moss365-export").FullName;
        try
        {
            var content = Encoding.UTF8.GetBytes("de inhoud van een export");
            Task Write(Stream s, CancellationToken c) => s.WriteAsync(content, c).AsTask();
            var hex = Convert.ToHexString(MD5.HashData(content)).ToLowerInvariant();
            var first = await SavedFile.WriteAsync(folder, "../../buiten/an:1.zip", hex, Write, CancellationToken.None);
            Assert.Equal(Path.Combine(folder, "an_1.zip"), first.Path);
            Assert.Equal((content.Length, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()), ((int)first.Size, first.Sha256));

            // The same name again gets a number; base64 as Cloud Storage gives it is fine too
            var second = await SavedFile.WriteAsync(folder, "an_1.zip", Convert.ToBase64String(MD5.HashData(content)), Write, CancellationToken.None);
            Assert.Equal(Path.Combine(folder, "an_1 (2).zip"), second.Path);

            // Damaged, or broken off: nothing is left behind
            await Assert.ThrowsAsync<InvalidOperationException>(() => SavedFile.WriteAsync(folder, "kapot.zip", new string('0', 32), Write, CancellationToken.None));
            await Assert.ThrowsAsync<HttpRequestException>(() => SavedFile.WriteAsync(folder, "kapot.zip", null, (_, _) => throw new HttpRequestException("weg"), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => SavedFile.WriteAsync(Path.Combine(folder, "bestaat-niet"), "a.zip", null, Write, CancellationToken.None));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
