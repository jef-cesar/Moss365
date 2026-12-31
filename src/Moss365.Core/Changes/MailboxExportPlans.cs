using Moss365.Core.Localization;
using Moss365.Core.Mail.Export;
using Moss365.Core.Storage;

namespace Moss365.Core.Changes;

/// <summary>The mailbox to save: its address, its name, and its id in Entra when that is known.</summary>
public sealed record MailboxToSave(string Address, string Name, string? EntraId = null)
{
    /// <summary>How Graph finds it.</summary>
    public string Key => string.IsNullOrEmpty(EntraId) ? Address : EntraId;
}

/// <summary>Whether the signed-in administrator can read a mailbox now.</summary>
/// <param name="Has">The administrator already has Full Access of their own, as far as the data shows: it only has to come
/// through.</param>
/// <param name="Problem">Why it could not be asked, or null.</param>
public sealed record MailboxAccess(string? Administrator, bool? CanRead, bool Has = false, string? Problem = null);

/// <summary>Access that was given for saving a mailbox and that was not taken away again.</summary>
public sealed record TemporaryAccess(string Mailbox, string Name, string Administrator, DateTimeOffset Since);

/// <summary>
/// Saving a mailbox of Exchange Online as an Outlook data file (R22, U45). Moss365 reads as the signed-in administrator, so
/// that person needs access: when there is none, the plan gives Full Access for a while, saves, and takes it away again,
/// also when saving failed or was stopped.
/// </summary>
public static class MailboxExportPlans
{
    /// <summary>The parameter that marks access for a while; it stays in the change log.</summary>
    public const string Temporary = "tijdelijk";

    /// <summary>The name proposed for the file.</summary>
    public static string FileName(string name, DateOnly date)
        => SavedFile.SafeName($"{name.Replace('/', '-').Replace('\\', '-')} {date:yyyy-MM-dd}.pst");

    /// <summary>Why the file cannot be written there, or null.</summary>
    public static string? PathProblem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Texts.T["mailbox-export.choose"];
        }

        var file = path.Trim();
        if (!Path.IsPathFullyQualified(file) || !string.Equals(Path.GetExtension(file), ".pst", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(file).Trim().Length == 0)
        {
            return Texts.T["mailbox-export.path"];
        }

        if (Path.GetDirectoryName(file) is not { Length: > 0 } folder || !Directory.Exists(folder))
        {
            return Texts.T.Format("saved-file.no-folder", Path.GetDirectoryName(file) ?? file);
        }

        return File.Exists(file) ? Texts.T.Format("mailbox-export.exists", Path.GetFileName(file))
            : File.Exists(MailboxSaver.Unfinished(file)) ? Texts.T.Format("mailbox-export.unfinished", Path.GetFileName(MailboxSaver.Unfinished(file)))
            : null;
    }

    public static PlanOutcome Build(MailboxToSave mailbox, string? path, MailboxAccess access)
    {
        if (PathProblem(path) is { } problem)
        {
            return Error(problem);
        }

        if (access.CanRead is null)
        {
            return Error(Texts.T.Format("mailbox-export.not-checked", access.Problem ?? Texts.T["code.security-card.fill-in-the-entra-details"]));
        }

        var plan = new List<Change>();
        Change? give = null;
        if (access is { CanRead: false, Has: false })
        {
            if (string.IsNullOrWhiteSpace(access.Administrator))
            {
                return Error(Texts.T.Format("mailbox-export.not-checked", Texts.T["code.security-card.fill-in-the-entra-details"]));
            }

            give = new Change
            {
                TargetSystem = TargetSystem.Exchange,
                ChangeAction = ChangeAction.ExchangeAddMailboxPermission,
                Target = mailbox.Address,
                TargetName = mailbox.Name,
                Parameters = Access(access.Administrator),
                Description = Texts.T.Format("mailbox-export.plan.give", access.Administrator),
                NewValue = Texts.T.Format("helpdesk.0-for-1", "FullAccess", access.Administrator),
                Warning = Texts.T["mailbox-export.plan.give.warning"],
            };
            plan.Add(give);
        }

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["pad"] = path!.Trim() };
        if (!string.IsNullOrEmpty(mailbox.EntraId))
        {
            parameters["lid"] = mailbox.EntraId;
        }

        if (access.CanRead == false)
        {
            parameters["wacht"] = "True";
        }

        plan.Add(new Change
        {
            TargetSystem = TargetSystem.Graph,
            ChangeAction = ChangeAction.ExchangeExportMailbox,
            Target = mailbox.Address,
            TargetName = mailbox.Name,
            Parameters = parameters,
            Description = Texts.T["mailbox-export.plan.save"],
            NewValue = path.Trim(),
            DependentOf = give?.Id,
        });
        if (give is not null)
        {
            plan.Add(TakeAway(new TemporaryAccess(mailbox.Address, mailbox.Name, access.Administrator!, DateTimeOffset.Now), give.Id));
        }

        return new PlanOutcome(plan, Array.Empty<string>());
    }

    /// <summary>Takes the access away again.</summary>
    public static Change TakeAway(TemporaryAccess access, Guid? after = null) => new()
    {
        TargetSystem = TargetSystem.Exchange,
        ChangeAction = ChangeAction.ExchangeRemoveMailboxPermission,
        Target = access.Mailbox,
        TargetName = access.Name,
        Parameters = Access(access.Administrator),
        Description = Texts.T.Format("mailbox-export.plan.take", access.Administrator),
        CurrentValue = Texts.T.Format("helpdesk.0-for-1", "FullAccess", access.Administrator),
        DependentOf = after,
        Always = true,
    };

    /// <summary>Access of a plan that never got to its last step (the app was closed, Exchange could not be reached), found
    /// back in the change log.</summary>
    public static IReadOnlyList<TemporaryAccess> LeftOver(IEnumerable<LogEntry> log)
    {
        var open = new Dictionary<string, TemporaryAccess>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in log.Where(l => l.Succeeded).OrderBy(l => l.Time))
        {
            var key = $"{l.Target}|{l.Parameters.GetValueOrDefault("Trustee")}|{l.Parameters.GetValueOrDefault("Recht")}";
            if (l.ChangeAction == nameof(ChangeAction.ExchangeAddMailboxPermission))
            {
                if (l.Parameters.ContainsKey(Temporary))
                {
                    open[key] = new TemporaryAccess(l.Target, l.TargetName, l.Parameters.GetValueOrDefault("Trustee") ?? string.Empty, l.Time);
                }
                else
                {
                    open.Remove(key); // Given again to stay
                }
            }
            else if (l.ChangeAction == nameof(ChangeAction.ExchangeRemoveMailboxPermission))
            {
                open.Remove(key);
            }
        }

        return open.Values.OrderBy(t => t.Since).ToList();
    }

    private static Dictionary<string, string> Access(string administrator)
        => new(StringComparer.OrdinalIgnoreCase) { ["Recht"] = "FullAccess", ["Trustee"] = administrator, [Temporary] = "True" };

    private static PlanOutcome Error(string text) => new(Array.Empty<Change>(), new[] { text });
}
