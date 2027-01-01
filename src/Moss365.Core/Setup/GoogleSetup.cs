using System.Text.RegularExpressions;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Localization;

namespace Moss365.Core.Setup;

/// <summary>What gcloud on this PC says about the own Google Cloud project (U41); null fields were not read.</summary>
public sealed record GcloudState(
    bool Installed,
    string? Account,
    bool? ProjectExists,
    IReadOnlyList<string>? EnabledApis,
    string? ServiceAccountClientId,
    string? Error = null)
{
    /// <summary>The version of the Google Cloud CLI.</summary>
    public string? Version { get; init; }

    public string? ProjectNumber { get; init; }

    /// <summary>The project of the OAuth client, when that is another one than the project of the wizard.</summary>
    public string? ClientProjectId { get; init; }
}

/// <summary>
/// The Google Cloud CLI (gcloud) on this PC, for the wizard (U41): the Google counterpart of the sign-in of Microsoft
/// Graph PowerShell for Microsoft 365. It reads the project and runs the steps of the plan that Google allows by command:
/// the project, its APIs, the service account of the part Gmail settings and its key (which comes back in
/// <see cref="Change.Secret"/>, never logged).
/// </summary>
public interface IGoogleSetupConnection : IExecutor
{
    /// <summary>What gcloud, the project and the OAuth client (its id is enough) look like now.</summary>
    Task<GcloudState> ReadAsync(string projectId, string clientId, CancellationToken cancel);

    /// <summary>Signs in to gcloud in the browser (gcloud auth login); the account that signed in.</summary>
    Task<string?> SignInAsync(CancellationToken cancel);
}

/// <summary>What the wizard knows of the Google side of a tenant: gcloud, the settings, the parts, the kept key and the
/// last check of the project.</summary>
public sealed record GoogleSetupInput(
    string ProjectId,
    GcloudState? Gcloud,
    bool DomainFilled,
    bool ClientFilled,
    IReadOnlyCollection<string> Parts,
    GmailKeyInfo? Key,
    IReadOnlyList<GoogleCheck>? Checks,
    string ClientId = "");

/// <summary>Where a step of the wizard for Google stands: done, to do now, filled in but only the sign-in can confirm it,
/// or only after an earlier step.</summary>
public enum GoogleStepState
{
    Done,
    Now,
    ToCheck,
    Later,
}

/// <summary>One step of the wizard for Google: what belongs to it and where it stands.</summary>
public sealed record GoogleSetupStep(string Key, GoogleStepState State, IReadOnlyList<SetupItem> Items);

/// <summary>
/// The wizard for Google Workspace (U41), on the page Inrichten next to that of Microsoft 365: it compares what gcloud and
/// the check of the project find with what Moss365 needs, and plans only the difference that Google allows by command
/// (the project, the APIs, the service account and its key). The consent screen, the OAuth client and the domain-wide
/// delegation have no command at Google: they are explained step by step and checked afterwards. <see cref="Steps"/> says
/// which step is next.
/// </summary>
public static class GoogleSetup
{
    public const string ServiceAccountName = "moss365-gmail";

    public const string ProjectName = "Moss365";

    public const string DelegationUrl = "https://admin.google.com/ac/owl/domainwidedelegation";

    public const string InstallUrl = "https://cloud.google.com/sdk/docs/install";

    /// <summary>The steps of the wizard, in order.</summary>
    public const string Cli = "cli", Project = "project", Client = "client", Delegation = "delegation", SignIn = "sign-in";

    private const string ClientSuffix = ".apps.googleusercontent.com";

    private static readonly Regex ProjectPattern = new("^[a-z][a-z0-9-]{4,28}[a-z0-9]$", RegexOptions.CultureInvariant);
    private static readonly Regex ClientNumber = new("^([0-9]{6,20})-", RegexOptions.CultureInvariant);

    /// <summary>The Google Cloud CLI as a component of this PC that the app can install (winget), for the wizard and the
    /// check of this PC.</summary>
    public static CheckRule CliComponent(string group) => new(group, "Google Cloud CLI", CheckStatus.Warning, Texts.T["code.system-check.not-installed"],
        Texts.T["google-setup.cli.needed"], "winget install --id Google.CloudSDK --source winget", CliModule, "winget");

    public const string CliModule = "GoogleCloudCli";

    /// <summary>The id of an OAuth client, not the number of a service account or something else.</summary>
    public static bool ValidClientId(string id) => id.Trim().EndsWith(ClientSuffix, StringComparison.OrdinalIgnoreCase) && id.Trim().Length > ClientSuffix.Length;

    /// <summary>The number of the project an OAuth client belongs to: its id starts with it.</summary>
    public static string? ProjectNumberOf(string clientId) => ValidClientId(clientId) && ClientNumber.Match(clientId.Trim()) is { Success: true } m ? m.Groups[1].Value : null;

    public static bool ValidProjectId(string id) => ProjectPattern.IsMatch(id);

    public static string ServiceAccountEmail(string projectId) => $"{ServiceAccountName}@{projectId}.iam.gserviceaccount.com";

    public static string ConsentUrl(string projectId) => "https://console.cloud.google.com/auth/overview" + InProject(projectId);

    public static string ClientUrl(string projectId) => "https://console.cloud.google.com/auth/clients" + InProject(projectId);

    private static string InProject(string projectId) => ValidProjectId(projectId) ? $"?project={Uri.EscapeDataString(projectId)}" : string.Empty;

    /// <summary>The APIs this tenant needs: the Admin SDK always, and the API of every part that is on.</summary>
    public static IReadOnlyList<string> NeededApis(IReadOnlyCollection<string> parts)
        => new[] { "admin.googleapis.com" }.Concat(GoogleParts.All.Where(p => GoogleParts.IsOn(parts, p.Key)).SelectMany(p => p.Apis)).Distinct().ToList();

    /// <summary>The domain and the OAuth client are filled in, and the client is one of this project as far as gcloud can
    /// see.</summary>
    private static bool ClientReady(GoogleSetupInput i) => i.ClientFilled && i.DomainFilled && (i.ClientId.Length == 0 || ValidClientId(i.ClientId)) && !Elsewhere(i);

    /// <summary>The OAuth client belongs to another project: its APIs and its consent screen are those of that project.</summary>
    private static bool Elsewhere(GoogleSetupInput i)
        => i.Gcloud?.ClientProjectId is not null || (i.Gcloud?.ProjectNumber is { } number && ProjectNumberOf(i.ClientId) is { } own && own != number);

    private static GoogleCheck? SignInCheck(GoogleSetupInput i) => i.Checks?.FirstOrDefault(c => c.Name == Texts.T["google.check.sign-in"]);

    private static bool Works(GoogleSetupInput i) => i.Checks is { Count: > 0 } && i.Checks.All(c => c.Ok);

    /// <summary>The steps in order, each with what was found and where it stands. There is always one clear thing to do: a step
    /// is only "now" when everything it needs is there and the steps before it are done.</summary>
    public static IReadOnlyList<GoogleSetupStep> Steps(GoogleSetupInput i)
    {
        var all = Assess(i).Items;
        var gcloud = i.Gcloud is { Installed: true, Account: not null };
        var filled = ClientReady(i);
        IReadOnlyList<SetupItem> Of(string key) => all.Where(x => x.Step == Texts.T["google-setup.step." + key]).ToList();
        bool InOrder(string key) => Of(key) is { Count: > 0 } items && items.All(x => x.Status == SetupStatus.InOrder);

        var steps = new List<GoogleSetupStep>
        {
            new(Cli, InOrder(Cli) ? GoogleStepState.Done : GoogleStepState.Now, Of(Cli)),
        };
        var project = InOrder(Project) || (!gcloud && Works(i)) ? GoogleStepState.Done : gcloud ? GoogleStepState.Now : GoogleStepState.Later;
        steps.Add(new(Project, project, Of(Project)));
        steps.Add(new(Client, InOrder(Client) ? GoogleStepState.Done
            : filled ? SignInCheck(i) is null ? GoogleStepState.ToCheck : GoogleStepState.Now
            : i.Gcloud is { ProjectExists: true, ClientProjectId: null } ? GoogleStepState.Now : GoogleStepState.Later, Of(Client)));
        if (GoogleParts.NeedsServiceAccount(i.Parts))
        {
            steps.Add(new(Delegation, InOrder(Delegation) ? GoogleStepState.Done : DelegationClientId(i).Length > 0 ? GoogleStepState.Now : GoogleStepState.Later, Of(Delegation)));
        }

        steps.Add(new(SignIn, InOrder(SignIn) ? GoogleStepState.Done
            : filled && project != GoogleStepState.Now ? GoogleStepState.Now : GoogleStepState.Later, Of(SignIn)));
        // One thing at a time: what comes after the first open step waits. Only the delegation and the sign-in belong together,
        // because signing in is what shows whether Google accepts the delegation
        var first = steps.FindIndex(s => s.State == GoogleStepState.Now);
        return steps.Select((s, at) => s.State == GoogleStepState.Now && at > first && !(s.Key == SignIn && steps[first].Key == Delegation)
            ? s with { State = GoogleStepState.Later } : s).ToList();
    }

    /// <summary>The number to fill in at the domain-wide delegation: that of the service account of this project.</summary>
    public static string DelegationClientId(GoogleSetupInput i)
        => i.Key is { } key && (i.Gcloud?.ServiceAccountClientId is null || string.Equals(key.ClientEmail, ServiceAccountEmail(i.ProjectId.Trim()), StringComparison.OrdinalIgnoreCase))
            ? key.ClientId
            : i.Gcloud?.ServiceAccountClientId ?? string.Empty;

    public static SetupAssessment Assess(GoogleSetupInput i)
    {
        var items = new List<SetupItem>();
        var plan = new List<Change>();
        void Item(string step, string name, SetupStatus status, string explanation) => items.Add(new SetupItem(Texts.T["google-setup.step." + step], Texts.T[name], status, explanation));

        // 1. gcloud on this PC
        var g = i.Gcloud;
        if (g is not { Installed: true, Account: not null } && Works(i))
        {
            Item(Cli, "google-setup.cli", SetupStatus.InOrder, Texts.T["google-setup.cli.not-needed"]);
        }
        else if (g is null)
        {
            Item(Cli, "google-setup.cli", SetupStatus.Unknown, Texts.T["google-setup.not-checked"]);
        }
        else if (!g.Installed)
        {
            Item(Cli, "google-setup.cli", SetupStatus.Missing, Texts.T["google-setup.cli.missing"]);
        }
        else if (g.Account is null)
        {
            Item(Cli, "google-setup.cli", SetupStatus.Missing, g.Error is { } wrong ? Texts.T.Format("google-setup.cli.error", wrong) : Texts.T["google-setup.cli.sign-in"]);
        }
        else
        {
            Item(Cli, "google-setup.cli", SetupStatus.InOrder, Texts.T.Format("google-setup.cli.ok", g.Account));
        }

        // 2. The project and its APIs: what gcloud can do becomes a plan. Never in a project the OAuth client is not in: the
        // APIs would be on in the wrong one
        var project = i.ProjectId.Trim();
        var other = g?.ClientProjectId;
        var canRun = g is { Installed: true, Account: not null } && other is null;
        Change? created = null;
        if (other is not null)
        {
            Item(Project, "google-setup.project", SetupStatus.Attention, ValidProjectId(project)
                ? Texts.T.Format("google-setup.project.other", other, project)
                : Texts.T.Format("google-setup.project.from-client", other));
        }
        else if (!ValidProjectId(project))
        {
            Item(Project, "google-setup.project", SetupStatus.Missing, Texts.T[project.Length == 0 ? "google-setup.project.empty" : "google-setup.project.invalid"]);
        }
        else if (g?.ProjectExists is null)
        {
            Item(Project, "google-setup.project", SetupStatus.Unknown, g?.Error ?? Texts.T["google-setup.not-checked"]);
        }
        else if (g.ProjectExists == true)
        {
            Item(Project, "google-setup.project", SetupStatus.InOrder, project);
        }
        else
        {
            Item(Project, "google-setup.project", SetupStatus.Missing, g.Error ?? Texts.T.Format("google-setup.project.missing", project));
            if (canRun)
            {
                created = Step0(ChangeAction.GcloudCreateProject, project, Texts.T.Format("google-setup.plan.project", project), new() { ["naam"] = ProjectName });
                plan.Add(created);
            }
        }

        var needed = NeededApis(i.Parts);
        if (other is null && ValidProjectId(project) && (g?.EnabledApis is not null || created is not null))
        {
            var missing = needed.Where(a => created is not null || !g!.EnabledApis!.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
            Item(Project, "google-setup.apis", missing.Count == 0 ? SetupStatus.InOrder : SetupStatus.Missing,
                missing.Count == 0 ? string.Join(", ", needed) : Texts.T.Format("google-setup.apis.missing", string.Join(", ", missing)));
            if (missing.Count > 0 && canRun)
            {
                plan.Add(Step0(ChangeAction.GcloudEnableServices, project, Texts.T.Format("google-setup.plan.apis", string.Join(", ", missing)),
                    new() { ["apis"] = string.Join(' ', missing) }, created?.Id));
            }
        }
        else if (other is null && ValidProjectId(project))
        {
            Item(Project, "google-setup.apis", SetupStatus.Unknown, Texts.T["google-setup.not-checked"]);
        }

        // The service account in the same project and its key, for the parts that need it (U34)
        var account = ServiceAccountEmail(project);
        if (GoogleParts.NeedsServiceAccount(i.Parts) && ValidProjectId(project) && other is null)
        {
            Change? madeAccount = null;
            if (g?.ServiceAccountClientId is { Length: > 0 })
            {
                Item(Project, "google-setup.service-account", SetupStatus.InOrder, account);
            }
            else if (g is null || g.ProjectExists is null)
            {
                Item(Project, "google-setup.service-account", SetupStatus.Unknown, Texts.T["google-setup.not-checked"]);
            }
            else
            {
                Item(Project, "google-setup.service-account", SetupStatus.Missing, Texts.T.Format("google-setup.service-account.missing", account));
                if (canRun)
                {
                    madeAccount = Step0(ChangeAction.GcloudCreateServiceAccount, project, Texts.T.Format("google-setup.plan.service-account", account), new(), created?.Id);
                    plan.Add(madeAccount);
                }
            }

            var keyOk = i.Key is { } key && string.Equals(key.ClientEmail, account, StringComparison.OrdinalIgnoreCase);
            Item(Project, "google-setup.key", keyOk ? SetupStatus.InOrder : i.Key is not null ? SetupStatus.Attention : SetupStatus.Missing,
                keyOk ? Texts.T.Format("google-setup.key.ok", i.Key!.KeyId) : i.Key is { } stranger ? Texts.T.Format("google-setup.key.other", stranger.ClientEmail) : Texts.T["google-setup.key.missing"]);
            if (!keyOk && canRun && (g?.ServiceAccountClientId is { Length: > 0 } || madeAccount is not null))
            {
                plan.Add(Step0(ChangeAction.GcloudCreateGmailKey, project, Texts.T.Format("google-setup.plan.key", account), new(),
                    madeAccount?.Id, Texts.T["google-setup.plan.key-warning"]));
            }
        }

        // 3. The consent screen and the OAuth client: by hand in the console, then filled in and checked here
        var signIn = SignInCheck(i);
        Item(Client, "google-setup.consent", signIn?.Ok == true ? SetupStatus.InOrder : i.ClientFilled ? SetupStatus.Unknown : SetupStatus.Missing,
            signIn?.Ok == true ? Texts.T["google-setup.consent.ok"] : Texts.T["google-setup.consent.todo"]);
        var (client, why) = !i.ClientFilled || !i.DomainFilled ? (SetupStatus.Missing, "google-setup.client.todo")
            : i.ClientId.Length > 0 && !ValidClientId(i.ClientId) ? (SetupStatus.Missing, "google-setup.client.invalid")
            : Elsewhere(i) ? (SetupStatus.Attention, "google-setup.client.elsewhere")
            : signIn is null ? (SetupStatus.Unknown, "google-setup.check-now")
            : signIn.Ok ? (SetupStatus.InOrder, "google-setup.client.ok") : (SetupStatus.Attention, "google-setup.client.failed");
        Item(Client, "google-setup.client", client, Texts.T[why]);

        // 4. The domain-wide delegation: one line for the delegation, and one per thing that goes through the service account
        if (GoogleParts.NeedsServiceAccount(i.Parts))
        {
            var delegated = i.Checks?.Where(c => c.ServiceAccount).ToList() ?? new List<GoogleCheck>();
            var clientId = DelegationClientId(i);
            var ok = delegated.Count > 0 && delegated.All(c => c.Ok);
            Item(Delegation, "google-setup.delegation", ok ? SetupStatus.InOrder : delegated.Count == 0 ? SetupStatus.Unknown : SetupStatus.Missing,
                ok ? Texts.T["google-setup.delegation.ok"]
                    : clientId.Length == 0 ? Texts.T["google-setup.manual.delegation-first"]
                    : Texts.T.Format("google-setup.delegation.todo", clientId));
            items.AddRange(delegated.Where(c => !c.Ok).Select(c => new SetupItem(Texts.T["google-setup.step." + Delegation], c.Name, SetupStatus.Attention, c.Message ?? string.Empty, c.Link)));
        }

        // 5. Signing in, the admin role and every API of the project, from the check of the project
        if (i.Checks is null || i.Checks.Count == 0)
        {
            Item(SignIn, "google-setup.sign-in", SetupStatus.Unknown, Texts.T[i.ClientFilled ? "google-setup.not-checked" : "google-setup.client-first"]);
        }
        else
        {
            items.AddRange(i.Checks.Where(c => !c.ServiceAccount)
                .Select(c => new SetupItem(Texts.T["google-setup.step." + SignIn], c.Name, c.Ok ? SetupStatus.InOrder : SetupStatus.Attention, c.Message ?? string.Empty, c.Link)));
        }

        return new SetupAssessment(items, plan, null);
    }

    private static Change Step0(ChangeAction action, string project, string description, Dictionary<string, string> parameters, Guid? after = null, string? warning = null) => new()
    {
        TargetSystem = TargetSystem.Google,
        ChangeAction = action,
        Target = project,
        TargetName = project,
        Parameters = new Dictionary<string, string>(parameters, StringComparer.OrdinalIgnoreCase),
        Description = description,
        DependentOf = after,
        Warning = warning,
    };
}
