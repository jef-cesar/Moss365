using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Setup;

namespace Moss365.Core.Google;

/// <summary>A group a user is a direct member of, with the role there, read when an offboarding asks (G3).</summary>
public sealed record GoogleMembership(GoogleGroup Group, GoogleMember Member, bool LastOwner = false);

public enum GoogleJobKind
{
    /// <summary>Drive and Calendar to another user (Data Transfer API).</summary>
    Transfer,

    /// <summary>The mailbox as PST through Google Vault.</summary>
    Export,
}

public enum GoogleJobState
{
    Running,
    Done,
    Failed,

    /// <summary>Google does not have it any more (an export lives fifteen days).</summary>
    Gone,
}

/// <summary>Work that goes on at Google after the plan (G3): found back from the change log, so that nothing extra is
/// kept.</summary>
public sealed record GoogleJob(GoogleJobKind Kind, string Id, string From, string To, DateTimeOffset Started);

/// <summary>One file of an export: where Google keeps it, its size and its MD5.</summary>
public sealed record GoogleExportFile(string Bucket, string Name, long Size, string Md5);

/// <summary>How far a job is, as Google says it.</summary>
public sealed record GoogleJobStatus(GoogleJobState State, string Detail = "", IReadOnlyList<GoogleExportFile>? Files = null);

/// <summary>
/// The steps of an offboarding in Google Workspace that go on at Google itself (G3): Drive and Calendar to a successor
/// (part "Google data transfer") and the mailbox as PST through Vault (part "Google Vault"), and clearing the recovery
/// address and phone of an account that stays on for its mail. Nothing here deletes a user or a file of a user.
/// </summary>
public static class GoogleLeaver
{
    /// <summary>The applications of the Data Transfer API that Moss365 hands over, with their fixed id at Google.</summary>
    public const string Drive = "55656082996";

    public const string Calendar = "435070579839";

    /// <summary>An export disappears at Google after fifteen days; a transfer stays readable longer.</summary>
    public const int Days = 30;

    public static PlanOutcome Transfer(GoogleUser user, GoogleUser? to, IReadOnlyCollection<string> parts)
    {
        if (!GoogleParts.IsOn(parts, GoogleParts.DataTransfer))
        {
            return PlanOutcome.Error(Texts.T["google.transfer.part-off"]);
        }

        if (to is null || to.Suspended || to.Archived)
        {
            return PlanOutcome.Error(Texts.T["google.transfer.no-successor"]);
        }

        if (string.Equals(to.Id, user.Id, StringComparison.Ordinal))
        {
            return PlanOutcome.Error(Texts.T["offboarding.successor.self"]);
        }

        return PlanOutcome.Of(new[]
        {
            new Change
            {
                TargetSystem = TargetSystem.Google,
                ChangeAction = ChangeAction.GoogleTransferData,
                Target = user.Id,
                TargetName = user.PrimaryEmail,
                Parameters = new(StringComparer.OrdinalIgnoreCase) { ["naarId"] = to.Id, ["naar"] = to.PrimaryEmail },
                Description = Texts.T.Format("google.plan.transfer", user.PrimaryEmail, to.PrimaryEmail),
                CurrentValue = user.PrimaryEmail,
                NewValue = to.PrimaryEmail,
                Warning = Texts.T["google.plan.transfer-warning"],
            },
        });
    }

    public static PlanOutcome Export(GoogleUser user, IReadOnlyCollection<string> parts)
        => GoogleParts.IsOn(parts, GoogleParts.Vault)
            ? PlanOutcome.Of(new[]
            {
                new Change
                {
                    TargetSystem = TargetSystem.Google,
                    ChangeAction = ChangeAction.GoogleExportMailbox,
                    Target = user.PrimaryEmail,
                    TargetName = user.PrimaryEmail,
                    Parameters = new(StringComparer.OrdinalIgnoreCase) { ["indeling"] = "PST" },
                    Description = Texts.T.Format("google.plan.export", user.PrimaryEmail),
                    NewValue = "PST",
                    Warning = Texts.T["google.plan.export-warning"],
                },
            })
            : PlanOutcome.Error(Texts.T["google.export.part-off"]);

    /// <summary>The recovery address and phone away, so that the leaver cannot get back in with "forgot password". What
    /// they were is not read and not kept: it is a private address and number.</summary>
    public static Change ClearRecovery(GoogleUser user) => new()
    {
        TargetSystem = TargetSystem.Google,
        ChangeAction = ChangeAction.GoogleClearRecovery,
        Target = user.Id,
        TargetName = user.PrimaryEmail,
        Description = Texts.T.Format("google.plan.clear-recovery", user.PrimaryEmail),
    };

    /// <summary>The export (and its matter) out of Vault, once the files are saved: nothing stays behind (U39). The mail
    /// itself stays where it is.</summary>
    public static Change RemoveExport(GoogleJob job) => new()
    {
        TargetSystem = TargetSystem.Google,
        ChangeAction = ChangeAction.GoogleRemoveExport,
        Target = job.Id,
        TargetName = job.From,
        Description = Texts.T.Format("google.plan.remove-export", job.From),
        Warning = Texts.T["google.plan.remove-export-warning"],
    };

    /// <summary>The transfers and exports that were started in the last weeks, the newest first; an export that was
    /// removed again is not among them.</summary>
    public static IReadOnlyList<GoogleJob> Jobs(IEnumerable<LogEntry> log, DateTimeOffset now)
    {
        var lines = log.Where(l => l.Succeeded && l.Time >= now.AddDays(-Days)).ToList();
        var removed = lines.Where(l => l.ChangeAction == nameof(ChangeAction.GoogleRemoveExport)).Select(l => l.Target).ToHashSet(StringComparer.Ordinal);
        return lines
            .Where(l => l.Message.Length > 0 && l.ChangeAction is nameof(ChangeAction.GoogleTransferData) or nameof(ChangeAction.GoogleExportMailbox))
            .Select(l => l.ChangeAction == nameof(ChangeAction.GoogleTransferData)
                ? new GoogleJob(GoogleJobKind.Transfer, l.Message, l.TargetName, l.Parameters.GetValueOrDefault("naar") ?? string.Empty, l.Time)
                : new GoogleJob(GoogleJobKind.Export, l.Message, l.TargetName, string.Empty, l.Time))
            .Where(j => !removed.Contains(j.Id))
            .OrderByDescending(j => j.Started)
            .ToList();
    }
}
