using Moss365.Core.Changes;
using Moss365.Core.Localization;
using Moss365.Core.Permissions;
using Moss365.Core.Setup;

namespace Moss365.UI.Services;

/// <summary>A mailbox that is being saved as a PST, or the outcome of the last one (R22). It goes on while the administrator
/// works on another page; the status bar shows how far it is.</summary>
public sealed class MailboxSaving(string mailbox, string name, string path)
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CancellationTokenSource Stop { get; } = new();

    public string Mailbox { get; } = mailbox;
    public string Name { get; } = name;
    public string Path { get; } = path;
    public string Progress { get; internal set; } = string.Empty;
    public bool Busy => !_done.Task.IsCompleted;
    public bool Stopping => Busy && Stop.IsCancellationRequested;

    /// <summary>The result of the step that saves; null when the plan never got there.</summary>
    public ChangeResult? Result { get; internal set; }

    /// <summary>The plan is over, with the access taken away again.</summary>
    public Task Done => _done.Task;

    internal void End() => _done.TrySetResult();
}

/// <summary>Saving a mailbox of Exchange Online as an Outlook data file (R22, U45).</summary>
public sealed partial class ManagementState
{
    /// <summary>The mailbox that is being saved, or the last one until <see cref="ForgetSaving"/>.</summary>
    public MailboxSaving? Saving { get; private set; }

    /// <summary>How far saving is; more often than <see cref="Changed"/>, and only for what shows it.</summary>
    public event Action? SavingChanged;

    /// <summary>A task, a script or the saving of a mailbox runs: the database stays as it is.</summary>
    public bool AnythingBusy => TaskBusy || ScriptBusy || Saving is { Busy: true };

    public bool MailboxExportOn => PermissionParts.IsOn(Config.PermissionParts, PermissionParts.MailboxExport);

    /// <summary>The plan that saves a mailbox in a file. Signs in and asks whether the administrator can read this mailbox:
    /// only when not, the plan gives access for a while.</summary>
    public async Task<PlanOutcome> MailboxExportPlanAsync(MailboxToSave mailbox, string? path, CancellationToken cancel = default)
    {
        var no = IsHistoric ? Texts.T["code.management-state-library.you-are-looking-at-a"]
            : !HasMicrosoft365 || !Can(Permission.Manage) ? Texts.T["mailbox-export.not-allowed"]
            : !MailboxExportOn ? Texts.T["mailbox-export.part-off"]
            : MailboxExportPlans.PathProblem(path);
        return no is not null
            ? new PlanOutcome(Array.Empty<Change>(), new[] { no })
            : MailboxExportPlans.Build(mailbox, path, await MailboxAccessAsync(mailbox, cancel));
    }

    internal async Task<MailboxAccess> MailboxAccessAsync(MailboxToSave mailbox, CancellationToken cancel)
    {
        if (Graph() is not { } graph)
        {
            return new MailboxAccess(null, null);
        }

        try
        {
            await graph.SignInAsync(cancel);
            return new MailboxAccess(graph.SignedInAs, await graph.CanReadMailboxAsync(mailbox.Key, cancel), HasAccess(mailbox.Address, graph.SignedInAs));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MailboxAccess(null, null, Problem: ex.Message);
        }
    }

    /// <summary>Access that was given to stay may not be taken away at the end: the plan then only waits for it.</summary>
    private bool HasAccess(string address, string? administrator)
        => administrator is not null && Data.Index.Mailbox(address) is { } known && Data.SearchPerson(administrator) is { } person
           && Data.Index.PermissionsOn(known).Any(r => r.Direct && string.Equals(r.Permission, "FullAccess", StringComparison.OrdinalIgnoreCase)
                                                        && r.Who.Key.Equals(person.Key, StringComparison.OrdinalIgnoreCase))
           && !TemporaryAccess(address).Any(t => string.Equals(t.Administrator, administrator, StringComparison.OrdinalIgnoreCase));

    /// <summary>Access that was given for saving a mailbox and is still there (R22), of one mailbox or of all.</summary>
    public IReadOnlyList<TemporaryAccess> TemporaryAccess(string? mailbox = null)
        => IsHistoric || !HasMicrosoft365 || Saving is { Busy: true }
            ? Array.Empty<TemporaryAccess>()
            : MailboxExportPlans.LeftOver(ChangeLog.Recent(5000)).Where(t => mailbox is null || string.Equals(t.Mailbox, mailbox, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Stops saving. The plan still takes the access away; the file is not kept.</summary>
    public void StopSaving()
    {
        if (Saving is { Busy: true } s)
        {
            s.Stop.Cancel();
            SavingChanged?.Invoke();
        }
    }

    public void ForgetSaving()
    {
        if (Saving is { Busy: false })
        {
            Saving = null;
            SavingChanged?.Invoke();
        }
    }

    /// <summary>Notes who saves which mailbox where, keeps the PC awake, and follows how far it is.</summary>
    private Follow? BeginSaving(IReadOnlyList<Change> plan, IProgress<string>? progress)
    {
        if (plan.FirstOrDefault(w => w.Selected && w.ChangeAction == ChangeAction.ExchangeExportMailbox) is not { } save)
        {
            return null;
        }

        if (Saving is { Busy: true })
        {
            throw new InvalidOperationException(Texts.T["mailbox-export.busy"]);
        }

        Access("Mailbox bewaard als PST", $"{save.Target} naar {save.P("pad")}");
        Saving = new MailboxSaving(save.Target, save.TargetName.Length > 0 ? save.TargetName : save.Target, save.P("pad"));
        return new Follow(this, Saving, save.Id, progress, _environment.StayAwake());
    }

    private sealed class Follow(ManagementState state, MailboxSaving saving, Guid step, IProgress<string>? progress, IDisposable? awake) : IProgress<string>, IDisposable
    {
        public CancellationToken Token => saving.Stop.Token;

        public void Report(string value)
        {
            saving.Progress = value;
            progress?.Report(value);
            state.SavingChanged?.Invoke();
        }

        public void Finished(IReadOnlyList<ChangeResult> results) => saving.Result = results.FirstOrDefault(r => r.ChangeId == step);

        public void Dispose()
        {
            awake?.Dispose();
            saving.End();
            state.SavingChanged?.Invoke();
        }
    }
}
