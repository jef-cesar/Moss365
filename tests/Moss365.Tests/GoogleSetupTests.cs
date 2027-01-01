using Moss365.Connections.Google;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Setup;
using Xunit;

namespace Moss365.Tests;

/// <summary>U41: the wizard for Google Workspace with gcloud on this PC.</summary>
public sealed class GoogleSetupTests
{
    private static readonly string[] Gmail = { GoogleParts.GmailSettings };

    private static GoogleCheck SignIn(bool ok) => new(Moss365.Core.Localization.Texts.T["google.check.sign-in"], ok, ok ? "beheer@example.com" : "geweigerd");

    [Fact]
    public void ANewProjectIsAPlanAndTheStepsByHandStayOpenUntilChecked()
    {
        var gcloud = new GcloudState(true, "beheer@example.com", false, null, null);
        var a = GoogleSetup.Assess(new GoogleSetupInput("moss365-contoso", gcloud, false, false, Gmail, null, null));
        Assert.Equal(new[] { ChangeAction.GcloudCreateProject, ChangeAction.GcloudEnableServices, ChangeAction.GcloudCreateServiceAccount, ChangeAction.GcloudCreateGmailKey },
            a.Plan.Select(w => w.ChangeAction));
        var apis = a.Plan[1];
        Assert.Equal("admin.googleapis.com gmail.googleapis.com", apis.P("apis"));
        Assert.Equal(a.Plan[0].Id, apis.DependentOf);
        Assert.Equal(a.Plan[2].Id, a.Plan[3].DependentOf);
        Assert.NotNull(a.Plan[3].Warning);
        Assert.All(a.Plan, w => Assert.Equal(("moss365-contoso", Moss365.Core.Permissions.Permission.Settings), (w.Target, Moss365.Core.Permissions.PermissionTable.ForAction(w.ChangeAction))));
        Assert.Equal(new[] { GoogleStepState.Done, GoogleStepState.Now, GoogleStepState.Later, GoogleStepState.Later, GoogleStepState.Later },
            GoogleSetup.Steps(new GoogleSetupInput("moss365-contoso", gcloud, false, false, Gmail, null, null)).Select(s => s.State));
        Assert.All(a.Plan, w => Assert.NotNull(Undo.WhyNot(new LogEntry(DateTimeOffset.Now, "b", "c", "Google", w.ChangeAction.ToString(), w.Target, "", "x", w.Parameters, "Succeeded", ""))));
        Assert.Equal(Platform.GoogleWorkspace, Platforms.Of(ChangeAction.GcloudCreateProject));
    }

    [Fact]
    public void WhatIsThereIsInOrderAndOnlyTheDifferenceIsPlanned()
    {
        var gcloud = new GcloudState(true, "beheer@example.com", true, new[] { "admin.googleapis.com" }, "1234567890");
        var key = new GmailKeyInfo(GoogleSetup.ServiceAccountEmail("moss365-contoso"), "1234567890", "kid-1", "moss365-contoso");
        var checks = new[] { SignIn(true), new GoogleCheck(Moss365.Core.Localization.Texts.T["gmail.check"], false, "unauthorized_client", ServiceAccount: true) };
        var a = GoogleSetup.Assess(new GoogleSetupInput("moss365-contoso", gcloud, true, true, Gmail, key, checks));
        var step = Assert.Single(a.Plan);
        Assert.Equal((ChangeAction.GcloudEnableServices, "gmail.googleapis.com"), (step.ChangeAction, step.P("apis")));
        Assert.Contains(a.Items, i => i.Status == SetupStatus.Missing && i.Explanation.Contains("1234567890", StringComparison.Ordinal));
        Assert.Contains(a.Items, i => i.Status == SetupStatus.Attention && i.Explanation == "unauthorized_client");
        Assert.Equal(2, a.Items.Count(i => i.Status == SetupStatus.InOrder && i.Step == Moss365.Core.Localization.Texts.T["google-setup.step.client"]));

        // Without gcloud signed in nothing is planned; without gcloud the wizard says how to install it
        Assert.Empty(GoogleSetup.Assess(new GoogleSetupInput("moss365-contoso", gcloud with { Account = null }, true, true, Gmail, null, null)).Plan);
        Assert.Equal(SetupStatus.Missing, GoogleSetup.Assess(new GoogleSetupInput("moss365-contoso", new GcloudState(false, null, null, null, null), false, false, Gmail, null, null)).Items[0].Status);
        Assert.Contains("winget", GoogleSetup.CliComponent("x").Solution, StringComparison.Ordinal);
        Assert.Contains(GoogleSetup.Assess(new GoogleSetupInput("Moss_365", gcloud, false, false, Gmail, null, null)).Items, i => i.Status == SetupStatus.Missing);
        // Without the part Gmail settings: no service account
        Assert.DoesNotContain(GoogleSetup.Assess(new GoogleSetupInput("moss365-contoso", gcloud with { ServiceAccountClientId = null }, true, true, Array.Empty<string>(), null, null)).Plan,
            w => w.ChangeAction == ChangeAction.GcloudCreateServiceAccount);
    }

    /// <summary>A gcloud that answers what a project with the Admin SDK on says, and records what it was asked.</summary>
    private sealed class FakeGcloud
    {
        public List<string> Asked { get; } = new();
        public bool Installed { get; set; } = true;
        public string? WrittenKey { get; private set; }

        public Task<GcloudRun> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancel)
        {
            if (!Installed)
            {
                throw new System.ComponentModel.Win32Exception("gcloud");
            }

            var line = string.Join(' ', args);
            Asked.Add(line);
            if (line.StartsWith("iam service-accounts keys create", StringComparison.Ordinal))
            {
                WrittenKey = args[4];
                File.WriteAllText(args[4], """{"type":"service_account","client_email":"x@example.com"}""");
            }

            return Task.FromResult(line switch
            {
                var l when l.StartsWith("auth list", StringComparison.Ordinal) => new GcloudRun(0, "beheer@example.com\n", ""),
                "version --format=json" => new GcloudRun(0, """{"Google Cloud SDK":"550.0.0","core":"2026.11.20"}""", ""),
                "projects describe moss365-contoso --format=value(projectNumber)" => new GcloudRun(0, "111111111111\n", ""),
                "projects describe 222222222222 --format=value(projectId)" => new GcloudRun(0, "ander-project\n", ""),
                var l when l.StartsWith("projects describe", StringComparison.Ordinal) => new GcloudRun(1, "", "ERROR: (gcloud.projects.describe) not found"),
                var l when l.StartsWith("services list", StringComparison.Ordinal) => new GcloudRun(0, "admin.googleapis.com\ncompute.googleapis.com\n", ""),
                var l when l.StartsWith("iam service-accounts describe", StringComparison.Ordinal) => new GcloudRun(1, "", "ERROR: (gcloud.iam.service-accounts.describe) NOT_FOUND"),
                var l when l.StartsWith("projects create", StringComparison.Ordinal) => new GcloudRun(1, "", "ERROR: (gcloud.projects.create) Project already exists"),
                _ => new GcloudRun(0, "", ""),
            });
        }
    }

    [Fact]
    public async Task GcloudGetsOnlyFixedCommandsAndTheKeyNeverStaysOnDisk()
    {
        var fake = new FakeGcloud();
        var gcloud = new GcloudSetup(fake.RunAsync);
        var state = await gcloud.ReadAsync("moss365-contoso", "111111111111-abc.apps.googleusercontent.com", CancellationToken.None);
        Assert.Equal(("550.0.0", "111111111111", (string?)null), (state.Version, state.ProjectNumber, state.ClientProjectId));
        Assert.Equal((true, "beheer@example.com", (bool?)true, (string?)null), (state.Installed, state.Account, state.ProjectExists, state.ServiceAccountClientId));
        Assert.Contains("admin.googleapis.com", state.EnabledApis!);

        Change Step(ChangeAction a, params (string, string)[] p) => new()
        {
            TargetSystem = TargetSystem.Google, ChangeAction = a, Target = "moss365-contoso", Description = "x",
            Parameters = p.ToDictionary(x => x.Item1, x => x.Item2, StringComparer.OrdinalIgnoreCase),
        };
        var key = Step(ChangeAction.GcloudCreateGmailKey);
        var results = await gcloud.ExecuteAsync(new[]
        {
            Step(ChangeAction.GcloudCreateProject, ("naam", "Moss365")),
            Step(ChangeAction.GcloudEnableServices, ("apis", "gmail.googleapis.com")),
            Step(ChangeAction.GcloudEnableServices, ("apis", "compute.googleapis.com")),
            Step(ChangeAction.GcloudCreateServiceAccount),
            key,
        }, CancellationToken.None);
        Assert.Equal(new[] { ResultStatus.Succeeded, ResultStatus.Succeeded, ResultStatus.Failed, ResultStatus.Succeeded, ResultStatus.Succeeded }, results.Select(r => r.Status));
        Assert.Contains("projects create moss365-contoso --name=Moss365", fake.Asked);
        Assert.Contains("services enable gmail.googleapis.com --project=moss365-contoso", fake.Asked);
        Assert.Contains("iam service-accounts create moss365-gmail --display-name=Moss365 Gmail settings --project=moss365-contoso", fake.Asked);
        Assert.Contains("service_account", key.Secret, StringComparison.Ordinal);
        Assert.False(File.Exists(fake.WrittenKey));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fake.WrittenKey)));

        // A project id that is not one never reaches gcloud; neither does gcloud that is not installed
        Assert.Equal(ResultStatus.Failed, (await gcloud.ExecuteAsync(new[] { new Change { TargetSystem = TargetSystem.Google, ChangeAction = ChangeAction.GcloudCreateProject, Target = "x & del", Description = "x" } }, CancellationToken.None))[0].Status);
        Assert.DoesNotContain(fake.Asked, a => a.Contains('&'));
        Assert.False((await new GcloudSetup(new FakeGcloud { Installed = false }.RunAsync).ReadAsync("moss365-contoso", string.Empty, CancellationToken.None)).Installed);
    }

    /// <summary>Google looks at the project of the OAuth client: with another project in the wizard its APIs would be turned
    /// on in the wrong place, so nothing is planned until one of the two is changed.</summary>
    [Fact]
    public async Task AnOAuthClientOfAnotherProjectIsRecognisedBeforeAnythingIsPlanned()
    {
        const string Client = "222222222222-abc.apps.googleusercontent.com";
        var gcloud = new GcloudSetup(new FakeGcloud().RunAsync);
        var state = await gcloud.ReadAsync("moss365-contoso", Client, CancellationToken.None);
        Assert.Equal("ander-project", state.ClientProjectId);

        var input = new GoogleSetupInput("moss365-contoso", state, true, true, Gmail, null, null, Client);
        var a = GoogleSetup.Assess(input);
        Assert.Empty(a.Plan);
        Assert.Contains(a.Items, i => i.Status == SetupStatus.Attention && i.Explanation.Contains("ander-project", StringComparison.Ordinal) && i.Explanation.Contains("moss365-contoso", StringComparison.Ordinal));
        var steps = GoogleSetup.Steps(input).ToDictionary(s => s.Key, s => s.State);
        Assert.Equal((GoogleStepState.Done, GoogleStepState.Now, GoogleStepState.Later), (steps[GoogleSetup.Cli], steps[GoogleSetup.Project], steps[GoogleSetup.SignIn]));

        // Nothing filled in yet as the project: the one of the client is proposed
        Assert.Equal("ander-project", (await gcloud.ReadAsync(string.Empty, Client, CancellationToken.None)).ClientProjectId);

        // Not visible for this account: the number still says that it is another one
        var hidden = state with { ClientProjectId = null };
        Assert.Contains(GoogleSetup.Assess(input with { Gcloud = hidden }).Items, i => i.Status == SetupStatus.Attention && i.Step == Moss365.Core.Localization.Texts.T["google-setup.step.client"]);

        // What is not the id of an OAuth client, such as the number of a service account
        Assert.Contains(GoogleSetup.Assess(input with { ClientId = "112233445566778899" }).Items, i => i.Explanation == Moss365.Core.Localization.Texts.T["google-setup.client.invalid"]);
        Assert.Null(GoogleSetup.ProjectNumberOf("112233445566778899"));
        Assert.Equal("222222222222", GoogleSetup.ProjectNumberOf(" " + Client + " "));
    }

    [Fact]
    public void TheStepThatIsNextIsAlwaysOneAndEverythingWorkingNeedsNoGcloud()
    {
        static Dictionary<string, GoogleStepState> Of(GoogleSetupInput i) => GoogleSetup.Steps(i).ToDictionary(s => s.Key, s => s.State);
        const string Client = "111111111111-abc.apps.googleusercontent.com";
        var none = Array.Empty<string>();
        var nothing = Of(new GoogleSetupInput(string.Empty, null, false, false, none, null, null));
        Assert.Equal(GoogleStepState.Now, nothing[GoogleSetup.Cli]);
        Assert.Single(nothing, s => s.Value == GoogleStepState.Now);
        Assert.False(nothing.ContainsKey(GoogleSetup.Delegation));

        var project = new GcloudState(true, "beheer@example.com", true, new[] { "admin.googleapis.com" }, null) { ProjectNumber = "111111111111" };
        var ready = Of(new GoogleSetupInput("moss365-contoso", project, false, false, none, null, null));
        Assert.Equal((GoogleStepState.Done, GoogleStepState.Now, GoogleStepState.Later), (ready[GoogleSetup.Project], ready[GoogleSetup.Client], ready[GoogleSetup.SignIn]));

        var filled = Of(new GoogleSetupInput("moss365-contoso", project, true, true, none, null, null, Client));
        Assert.Equal((GoogleStepState.ToCheck, GoogleStepState.Now), (filled[GoogleSetup.Client], filled[GoogleSetup.SignIn]));

        // The client, the delegation and the sign-in wait while the project is not done; the delegation and the sign-in go together
        var noKey = Of(new GoogleSetupInput("moss365-contoso", project with { EnabledApis = GoogleParts.Apis, ServiceAccountClientId = "1234567890" }, false, false, Gmail, null, null));
        Assert.Equal(GoogleSetup.Project, Assert.Single(noKey, s => s.Value == GoogleStepState.Now).Key);
        var key = new GmailKeyInfo(GoogleSetup.ServiceAccountEmail("moss365-contoso"), "1234567890", "kid-1", "moss365-contoso");
        var delegate1 = Of(new GoogleSetupInput("moss365-contoso", project with { EnabledApis = GoogleParts.Apis, ServiceAccountClientId = "1234567890" }, true, true, Gmail, key, null, Client));
        Assert.Equal(new[] { GoogleSetup.Delegation, GoogleSetup.SignIn }, delegate1.Where(s => s.Value == GoogleStepState.Now).Select(s => s.Key));

        // Set up by hand, on a PC without gcloud: signing in confirms everything
        var works = Of(new GoogleSetupInput(string.Empty, new GcloudState(false, null, null, null, null), true, true, none, null, new[] { SignIn(true) }, Client));
        Assert.All(works, s => Assert.Equal(GoogleStepState.Done, s.Value));

        // An API that is off comes with the page of Google to turn it on
        var off = GoogleSetup.Assess(new GoogleSetupInput(string.Empty, null, true, true, none, null,
            new[] { SignIn(true), new GoogleCheck("Gebruikers", false, "uit", Link: "https://console.developers.google.com/x") }, Client));
        Assert.Contains(off.Items, i => i.Link == "https://console.developers.google.com/x" && i.Status == SetupStatus.Attention);
    }

    /// <summary>Google's installer adds gcloud to the PATH of the account, which a program that runs already does not see.</summary>
    [Fact]
    public void GcloudIsFoundRightAfterInstallingWithoutARestart()
    {
        var root = Directory.CreateTempSubdirectory("moss365-gcloud-").FullName;
        try
        {
            var bin = Path.Combine(root, "Google", "Cloud SDK", "google-cloud-sdk", "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "gcloud.cmd"), string.Empty);
            string Folder(Environment.SpecialFolder f) => f == Environment.SpecialFolder.LocalApplicationData ? root : string.Empty;

            // Not in the PATH of the process, only where the installer puts it
            Assert.Equal(Path.Combine(bin, "gcloud.cmd"), GcloudLocator.Find(GcloudLocator.Folders((_, _) => null, Folder), "gcloud.cmd"));

            // In the PATH of the account, which the process has not got yet
            Assert.Equal(Path.Combine(bin, "gcloud.cmd"), GcloudLocator.Find(
                GcloudLocator.Folders((_, t) => t == EnvironmentVariableTarget.User ? $"\"{bin}\"{Path.PathSeparator}." : string.Empty, _ => string.Empty), "gcloud.cmd"));

            // Never from the current folder
            Assert.All(GcloudLocator.Folders((_, _) => $".{Path.PathSeparator}bin", _ => string.Empty), f => Assert.True(Path.IsPathFullyQualified(f)));
            Assert.Null(GcloudLocator.Find(new[] { root }, "gcloud.cmd"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>gcloud is a .cmd file on Windows: it has to run from a folder with a space in its name, as the installer uses.</summary>
    [Fact]
    public async Task ARealProgramInAFolderWithASpaceGetsItsArguments()
    {
        var root = Directory.CreateTempSubdirectory("moss365 cloud sdk ").FullName;
        try
        {
            var file = Path.Combine(root, GcloudLocator.FileName);
            if (OperatingSystem.IsWindows())
            {
                // As gcloud.cmd of Google does: everything goes on with %* (cmd itself also splits %1 and %2 at a "=")
                File.WriteAllText(file, "@echo off\r\necho %*\r\necho wrong 1>&2\r\nexit /b 3\r\n");
            }
            else
            {
                File.WriteAllText(file, "#!/bin/sh\necho \"$1\"\necho \"$2\"\necho wrong >&2\nexit 3\n");
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var run = await GcloudSetup.ProcessAsync(file, new[] { "--name=Moss365 Contoso", "--format=value(projectNumber)" }, TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.Equal((3, "wrong"), (run.Exit, run.Error.Trim()));
            Assert.Equal(OperatingSystem.IsWindows() ? new[] { "\"--name=Moss365 Contoso\" --format=value(projectNumber)" } : new[] { "--name=Moss365 Contoso", "--format=value(projectNumber)" }, run.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Google refuses the whole sign-in of an administrator when it asks for the scope of the alerts.</summary>
    [Fact]
    public void TheSignInNeverAsksWhatGoogleOnlyGivesToAServiceAccount()
    {
        var all = GoogleParts.All.Select(p => p.Key).ToArray();
        var scopes = GoogleParts.Scopes(all);
        Assert.DoesNotContain(GoogleParts.AlertScope, scopes);
        Assert.DoesNotContain(GoogleParts.DeviceScope, scopes);
        Assert.DoesNotContain(scopes, s => GoogleParts.GmailScopes.Contains(s));
        Assert.Equal(new[] { GoogleParts.AlertScope }, GoogleParts.DelegationScopes(new[] { GoogleParts.Alerts }));
        Assert.True(GoogleParts.NeedsServiceAccount(new[] { GoogleParts.Alerts }));
        Assert.False(GoogleParts.NeedsServiceAccount(new[] { GoogleParts.Licences, GoogleParts.Devices }));
    }
}
