using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Permissions;
using Moss365.Core.Storage;

namespace Moss365.UI.Services;

/// <summary>Onboarding and offboarding over all platforms (G3): what a plan needs to know of Google is read when it is
/// asked, the work that goes on at Google is followed, and an export of Vault is saved in a folder of choice.</summary>
public sealed partial class ManagementState
{
    /// <summary>The offboarding of a person over all their platforms, computed from the data of now. Reads the Google groups
    /// and (for a reply, forwarding or access) the Gmail settings of this person.</summary>
    public async Task<OffboardingOutcome> OffboardingPlanAsync(Person person, OffboardingOptions options, CancellationToken cancel = default)
        => OffboardingPlans.Build(Data, Config, person, options, await OffboardingContextAsync(person, options, cancel));

    /// <summary>The plan of a scheduled action, with what an offboarding needs to know next to the inventory.</summary>
    public async Task<ScheduledPlan> ScheduledPlanAsync(ScheduledAction action, CancellationToken cancel = default)
    {
        var context = action.Kind == ScheduledKind.Offboarding && action.PersonKey is { } key && Data.SearchPerson(key) is { } person
            ? await OffboardingContextAsync(person, action.Options ?? new OffboardingOptions(), cancel)
            : null;
        return ScheduledPlans.PlanFor(action, Data, Config, context);
    }

    private async Task<OffboardingContext> OffboardingContextAsync(Person person, OffboardingOptions options, CancellationToken cancel)
    {
        var context = new OffboardingContext
        {
            Mail = MailOf(person).System,
            GoogleSource = GoogleUserSource,
            GoogleGroupsFollow = GoogleGroupsFollow,
            GoogleDomains = GoogleDomains,
            GoogleParts = GoogleParts,
            Devices = IntuneDevices,
            Parts = Config.PermissionParts,
        };
        if (options.ExportMailbox && context.Mail == MailSystem.ExchangeOnline && MailboxExportOn && person.Entra is { } entra
            && MailboxExportPlans.PathProblem(options.ExportPath) is null)
        {
            // Only when it can be planned: this asks for a sign-in
            context = context with { Mailbox = await MailboxAccessAsync(new MailboxToSave(entra.Mail is { Length: > 0 } a ? a : entra.UserPrincipalName, person.Name, entra.Id), cancel) };
        }

        if (person.Google is not { } google)
        {
            return context;
        }

        if (GoogleGroupsFollow is null)
        {
            var (groups, note) = await ReadGoogleGroupsOfAsync(google, cancel);
            context = context with { GoogleGroups = groups, GoogleGroupsNote = note };
        }

        if (options.WantsMail && context.Mail == MailSystem.Gmail && !google.Suspended)
        {
            var (settings, note) = await ReadGmailAsync(google, cancel);
            context = context with { Gmail = settings, GmailNote = note };
        }

        return context;
    }

    /// <summary>The steps of an offboarding for a later day (the end of the mail) go to Scheduled once something of the plan
    /// went well; they never run by themselves. Returns when, or null when there is nothing for later.</summary>
    public DateTimeOffset? ScheduleRest(Person person, OffboardingOutcome outcome, IReadOnlyList<ChangeResult> results)
    {
        // Only what belongs to a step that was run: no end for a forwarding that was not turned on
        var done = outcome.Plan.Where(w => results.Any(r => r.ChangeId == w.Id && r.Status == ResultStatus.Succeeded)).ToList();
        var rest = outcome.Later.Where(l => l.ChangeAction == ChangeAction.GoogleUpdateUser
            ? done.Any(w => w.ChangeAction.ToString().StartsWith("Gmail", StringComparison.Ordinal) || w.ChangeAction == ChangeAction.GoogleSetPassword)
            : done.Any(w => w.ChangeAction == l.ChangeAction && w.Target == l.Target)).ToList();
        if (rest.Count == 0 || outcome.LaterOn is not { } day)
        {
            return null;
        }

        var moment = day.ToDateTime(new TimeOnly(23, 59));
        var when = new DateTimeOffset(moment, TimeZoneInfo.Local.GetUtcOffset(moment));
        Schedule(ScheduledPlans.Plan(Texts.T.Format("offboarding.rest", person.Name), rest, when, User));
        return when;
    }

    /// <summary>Signed in at Google already, so that reading something small asks nothing of the user.</summary>
    public bool GoogleSignedIn => HasGoogle && !IsHistoric && CanConnect && _factory?.Google(EffectiveSettings)?.SignedInAs is { Length: > 0 };

    /// <summary>The groups a Google user is a direct member of, read live; null with a note when that is not possible now.</summary>
    public async Task<(IReadOnlyList<GoogleMembership>? Groups, string? Note)> ReadGoogleGroupsOfAsync(GoogleUser user, CancellationToken cancel = default)
    {
        if (IsHistoric || !HasGoogle || _factory?.Google(EffectiveSettings) is not { } google)
        {
            return (null, Texts.T["google.fill-in"]);
        }

        try
        {
            var groups = await google.ReadGroupsOfAsync(user.PrimaryEmail, cancel);
            return (groups, groups is null ? Texts.T["google.not-available"] : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>What a new user needs to know of Google; the groups of the person to take over from are read when there is
    /// one with an account in Google.</summary>
    public async Task<GoogleOnboardingContext> GoogleOnboardingAsync(NewUserRequest request, CancellationToken cancel = default)
    {
        var context = new GoogleOnboardingContext { Source = GoogleUserSource, GroupsFollow = GoogleGroupsFollow, EntraFollows = Hybrid.EntraFollowsGoogle, Domains = GoogleDomains, Parts = GoogleParts };
        if (GoogleGroupsKnown(request.Mirror) is { } known)
        {
            return context with { MirrorGroups = known };
        }

        if (request.InGoogle && request.Mirror?.Google is { } mirror && context.Source.FollowsFrom is null && context.GroupsFollow is null)
        {
            var (groups, note) = await ReadGoogleGroupsOfAsync(mirror, cancel);
            context = context with { MirrorGroups = groups, MirrorNote = note };
        }

        return context;
    }

    /// <summary>The transfers and exports of the last weeks, found back in the change log.</summary>
    public IReadOnlyList<GoogleJob> GoogleJobs() => HasGoogle && !IsHistoric ? GoogleLeaver.Jobs(ChangeLog.Recent(5000), DateTimeOffset.Now) : Array.Empty<GoogleJob>();

    public async Task<(GoogleJobStatus? Status, string? Note)> ReadGoogleJobAsync(GoogleJob job, CancellationToken cancel = default)
    {
        if (IsHistoric || !HasGoogle || _factory?.Google(EffectiveSettings) is not { } google)
        {
            return (null, Texts.T["google.fill-in"]);
        }

        try
        {
            var status = await google.ReadJobAsync(job, cancel);
            return (status, status is null ? Texts.T["google.not-available"] : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Saves every file of a finished export in a folder of choice (U38), each checked against the MD5 of Google. The
    /// access log notes who did it, the change log where the files went and their SHA-256. The mail of a person is only
    /// for who may manage.
    /// </summary>
    public async Task<(IReadOnlyList<SavedFile>? Files, string? Error)> SaveGoogleExportAsync(GoogleJob job, IReadOnlyList<GoogleExportFile> files, string folder, IProgress<string>? progress, CancellationToken cancel = default)
    {
        if (IsHistoric || !Can(Permission.Manage) || !HasGoogle || _factory?.Google(EffectiveSettings) is not { } google)
        {
            return (null, Texts.T["google.export.not-allowed"]);
        }

        if (files.Count == 0)
        {
            return (null, Texts.T["google.export.gone"]);
        }

        Access("Mailbox-export opgehaald", $"{job.From} naar {folder}");
        var saved = new List<SavedFile>();
        try
        {
            foreach (var f in files)
            {
                progress?.Report(Texts.T.Format("google.export.saving", saved.Count + 1, files.Count));
                saved.Add(await SavedFile.WriteAsync(folder.Trim(), f.Name, f.Md5, (to, c) => google.DownloadExportAsync(f, to, c), cancel));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type only: a message can hold the path or the name of a person
            Log.Warning("Mailbox-export ophalen mislukt na {Aantal} bestanden: {Soort}", saved.Count, ex.GetType().Name);
            return (null, saved.Count == 0 ? ex.Message : Texts.T.Format("google.export.partly", ex.Message, saved.Count));
        }

        ChangeLog.Write(new LogEntry(DateTimeOffset.Now, User, Texts.T["menu.uitstroom"], "Google", "MailboxExport", job.From, job.From,
            Texts.T.Format("google.export.saved-log", job.From, folder.Trim()),
            new Dictionary<string, string> { ["map"] = folder.Trim(), ["sha256"] = string.Join("; ", saved.Select(s => $"{Path.GetFileName(s.Path)}: {s.Sha256}")) },
            nameof(ResultStatus.Succeeded), string.Empty));
        Log.Information("Mailbox-export opgehaald: {Aantal} bestanden", saved.Count);
        Changed?.Invoke();
        return (saved, null);
    }
}
