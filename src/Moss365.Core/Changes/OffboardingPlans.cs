using Moss365.Core.Configuration;
using Moss365.Core.Devices;
using Moss365.Core.Google;
using Moss365.Core.Helpdesk;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Setup;

namespace Moss365.Core.Changes;

/// <summary>What an offboarding needs to know next to the inventory (G3): where the mail lives, what Google follows, the
/// parts that are on, and what was read for this person when the plan was asked.</summary>
public sealed record OffboardingContext
{
    public MailSystem Mail { get; init; } = MailSystem.Unknown;
    public GoogleSource GoogleSource { get; init; } = GoogleSource.Itself;
    public Platform? GoogleGroupsFollow { get; init; }
    public IReadOnlyList<string> GoogleDomains { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GoogleParts { get; init; } = Array.Empty<string>();

    /// <summary>The Gmail settings of the person, or why they could not be read.</summary>
    public GmailSettings? Gmail { get; init; }

    public string? GmailNote { get; init; }

    /// <summary>The Google groups of the person, or why they could not be read.</summary>
    public IReadOnlyList<GoogleMembership>? GoogleGroups { get; init; }

    public string? GoogleGroupsNote { get; init; }

    /// <summary>The Intune devices as last read; null when they were not read.</summary>
    public IReadOnlyList<IntuneDevice>? Devices { get; init; }

    /// <summary>The parts of Microsoft 365 that are on.</summary>
    public IReadOnlyList<string> Parts { get; init; } = Array.Empty<string>();

    /// <summary>Whether the administrator can read the mailbox in Exchange Online (R22); only asked when it has to be saved.</summary>
    public MailboxAccess? Mailbox { get; init; }
}

/// <summary>The offboarding of a person over all their platforms: the plan, what has to be known next to it, and the
/// steps for a later day (the end of the mail), which go to Scheduled and never run by themselves.</summary>
public sealed record OffboardingOutcome(IReadOnlyList<Change> Plan, IReadOnlyList<string> Notes, IReadOnlyList<Change> Later, DateOnly? LaterOn);

/// <summary>
/// One plan for a leaver over AD, Microsoft 365 and Google Workspace (G3, U36). The choices are the same for every
/// platform: disabling the account also suspends it in Google, revoking the sessions also signs out there. The mail is
/// handled where it lives. An account is never deleted.
/// </summary>
public static class OffboardingPlans
{
    /// <summary>How long the mail of a leaver is answered or forwarded when no date was chosen.</summary>
    public const int MailDays = 30;

    public static OffboardingOutcome Build(InventoryData data, OrganisationConfig config, Person person, OffboardingOptions options, OffboardingContext context)
    {
        var notes = new List<string>();
        var later = new List<Change>();
        var successor = Successor(data, person, options, notes);
        var until = options.MailUntil ?? options.Date.AddDays(MailDays);

        var plan = PlanBuilder.Offboarding(data, config, person, options).ToList();
        if (context.Mail is not (MailSystem.Unknown or MailSystem.ExchangeOnline))
        {
            // Their mail does not live in Exchange Online: converting stays visible, but is not proposed
            foreach (var w in plan.Where(w => w.ChangeAction == ChangeAction.ExchangeConvertToSharedMailbox))
            {
                w.Selected = false;
            }
        }

        var mail = ExchangeMail(person, successor, options, context, until, notes, later);
        if (mail.Count > 0)
        {
            // Together with the other steps in Exchange, before the mailbox is converted and the licence goes
            var at = plan.FindIndex(w => w.ChangeAction == ChangeAction.ExchangeConvertToSharedMailbox);
            plan.InsertRange(at < 0 ? plan.Count : at, mail);
        }

        if (person.Google is { } google)
        {
            plan.AddRange(GoogleSteps(data, person, google, successor, options, context, until, notes, later));
        }
        else if (options.WantsMail && context.Mail == MailSystem.Gmail)
        {
            notes.Add(Texts.T["offboarding.no-google-account"]);
        }

        if (options.WantsMail && context.Mail is not (MailSystem.ExchangeOnline or MailSystem.Gmail))
        {
            notes.Add(Texts.T.Format("offboarding.mail-elsewhere", MailLocations.Name(context.Mail)));
        }

        if (context.Devices is { } devices)
        {
            var (steps, deviceNotes) = LeaverDevices.Plan(devices, person);
            plan.AddRange(steps);
            notes.AddRange(deviceNotes);
        }

        if (options.ExportMailbox && !(context.Mail == MailSystem.Gmail && person.Google is not null))
        {
            SaveMailbox(data, person, options, context, plan, notes);
        }

        return new OffboardingOutcome(plan, notes, later, later.Count > 0 ? until : null);
    }

    /// <summary>
    /// The mailbox of Exchange Online as an Outlook data file (R22). Everything that does not touch the mailbox goes first;
    /// saving can take hours. What can take the mailbox away (the licences, also those of a group, and a move out of the
    /// synchronisation) only runs once the file is there.
    /// </summary>
    private static void SaveMailbox(InventoryData data, Person person, OffboardingOptions options, OffboardingContext context, List<Change> plan, List<string> notes)
    {
        if (context.Mail != MailSystem.ExchangeOnline || person.Entra is not { } entra)
        {
            notes.Add(Texts.T.Format("offboarding.export.elsewhere", MailLocations.Name(context.Mail)));
            return;
        }

        var outcome = PermissionParts.IsOn(context.Parts, PermissionParts.MailboxExport)
            ? MailboxExportPlans.Build(new MailboxToSave(entra.Mail is { Length: > 0 } address ? address : entra.UserPrincipalName, person.Name, entra.Id),
                options.ExportPath, context.Mailbox ?? new MailboxAccess(null, null))
            : new PlanOutcome(Array.Empty<Change>(), new[] { Texts.T["mailbox-export.part-off"] });
        var risky = plan.Where(w => TakesMailboxAway(data, w)).ToList();
        if (outcome.Plan.Count == 0)
        {
            notes.AddRange(outcome.Errors);
            if (risky.Any(w => w.Selected))
            {
                notes.Add(Texts.T["offboarding.export.not-planned"]);
                risky.ForEach(w => w.Selected = false);
            }

            return;
        }

        var save = outcome.Plan.First(w => w.ChangeAction == ChangeAction.ExchangeExportMailbox);
        plan.RemoveAll(risky.Contains);
        var convert = plan.Where(w => w.ChangeAction == ChangeAction.ExchangeConvertToSharedMailbox).ToList();
        plan.RemoveAll(convert.Contains);
        plan.AddRange(outcome.Plan);
        plan.AddRange(convert);
        plan.AddRange(risky.Select(w => w.After(save.Id)));
        if (risky.Any(w => w.Selected))
        {
            notes.Add(Texts.T["offboarding.export.first"]);
        }
    }

    private static bool TakesMailboxAway(InventoryData data, Change w) => w.ChangeAction switch
    {
        ChangeAction.GraphRemoveLicences or ChangeAction.AdMove => true,
        ChangeAction.GraphRemoveGroupMember => data.CloudGroups.GetValueOrDefault(w.P("groepId"))?.GroupLicence == true,
        ChangeAction.AdRemoveGroupMember => data.CloudGroups.Values.Any(g => g.GroupLicence && g.FromAd && data.FindAdGroupBySam(g.OnPremisesSamAccountName)
            is { } ad && string.Equals(ad.DistinguishedName, w.P("groepDn"), StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    private static Person? Successor(InventoryData data, Person person, OffboardingOptions options, List<string> notes)
    {
        if (!options.WantsSuccessor)
        {
            return null;
        }

        var found = string.IsNullOrEmpty(options.Successor) ? null : data.SearchPerson(options.Successor);
        if (found is null || found.Key == person.Key)
        {
            notes.Add(Texts.T[found is null ? "offboarding.successor.choose" : "offboarding.successor.self"]);
            return null;
        }

        return found;
    }

    /// <summary>The address of a person where mail reaches them.</summary>
    public static string AddressOf(Person p)
        => new[] { p.Entra?.Mail, p.Ad?.EmailAddress, p.Google?.PrimaryEmail, p.Upn }.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty;

    /// <summary>The text of the automatic reply as proposed; the administrator changes it freely.</summary>
    public static string ReplyProposal(Person person, Person? successor, OrganisationConfig config)
    {
        var company = config.Company.Trim();
        var gone = company.Length > 0 ? Texts.T.Format("offboarding.reply.gone", person.Name, company) : Texts.T.Format("offboarding.reply.gone-short", person.Name);
        return successor is null ? gone : $"{gone} {Texts.T.Format("offboarding.reply.contact", successor.Name, AddressOf(successor))}";
    }

    private static List<Change> ExchangeMail(Person person, Person? successor, OffboardingOptions options, OffboardingContext context, DateOnly until,
        List<string> notes, List<Change> later)
    {
        var plan = new List<Change>();
        if (!options.WantsMail || context.Mail != MailSystem.ExchangeOnline || person.Entra is null)
        {
            return plan;
        }

        var forward = options.ForwardToSuccessor && successor is not null ? AddressOf(successor) : null;
        if (options.AutoReply || forward is not null)
        {
            var end = until.ToDateTime(new TimeOnly(23, 59));
            var (outcome, endOfForwarding) = HelpdeskTools.Absence(person, new AbsenceRequest
            {
                AutoReply = options.AutoReply,
                Internal = options.ReplyText,
                External = options.ReplyText,
                End = new DateTimeOffset(end, TimeZoneInfo.Local.GetUtcOffset(end)),
                ForwardTo = forward,
                KeepCopy = true,
                ForwardUntil = until,
            });
            plan.AddRange(outcome.Plan);
            notes.AddRange(outcome.Errors);
            later.AddRange(endOfForwarding);
        }

        if (options.MailboxAccess && successor is not null)
        {
            if (successor.Entra is { UserPrincipalName: { Length: > 0 } upn })
            {
                plan.Add(new Change
                {
                    TargetSystem = TargetSystem.Exchange,
                    ChangeAction = ChangeAction.ExchangeAddMailboxPermission,
                    Target = person.Entra.Mail is { Length: > 0 } address ? address : person.Entra.UserPrincipalName,
                    TargetName = person.Name,
                    Parameters = new(StringComparer.OrdinalIgnoreCase) { ["Recht"] = "FullAccess", ["Trustee"] = upn },
                    Description = Texts.T.Format("code.mailbox-plans.gets-on-the-mailbox", successor.Name, "FullAccess"),
                    NewValue = Texts.T.Format("helpdesk.0-for-1", "FullAccess", successor.Name),
                });
            }
            else
            {
                notes.Add(Texts.T.Format("offboarding.successor.no-account", successor.Name, "Microsoft 365"));
            }
        }

        return plan;
    }

    private static List<Change> GoogleSteps(InventoryData data, Person person, GoogleUser google, Person? successor, OffboardingOptions options,
        OffboardingContext context, DateOnly until, List<string> notes, List<Change> later)
    {
        var plan = new List<Change>();
        var follows = context.GoogleSource.FollowsFrom;
        var statusFollows = GooglePlans.Followed(context.GoogleSource).Contains(GooglePlans.Suspended);

        // 1. The mail in Gmail: a suspended account gets no new mail, so with a reply or forwarding it stays on for a while
        var mail = GmailSteps(google, successor, options, context, until, statusFollows, notes);
        plan.AddRange(mail);
        var stays = mail.Count > 0 && options.Disable;

        var desired = new GoogleUserDesired(
            OrgUnitPath: string.IsNullOrEmpty(options.GoogleOrgUnit) ? null : options.GoogleOrgUnit,
            Suspended: options.Disable && !statusFollows && !stays ? true : null);
        var outcome = GooglePlans.Edit(data, google, desired, context.GoogleSource);
        notes.AddRange(outcome.Errors);

        if (stays)
        {
            // Nobody knows this password: the account only stays on for its mail. The recovery address would let the
            // leaver make a new one.
            var password = GooglePlans.Password(google, NameRules.InitialPassword(), changeAtNextLogin: false, context.GoogleSource);
            plan.AddRange(password.Plan);
            notes.AddRange(password.Errors);
            plan.Add(GoogleLeaver.ClearRecovery(google));
            later.AddRange(GooglePlans.Edit(data, google, new GoogleUserDesired(Suspended: true), context.GoogleSource).Plan);
            notes.Add(Texts.T.Format("offboarding.google.stays", google.PrimaryEmail, until));
        }

        // 2. Out everywhere, and only then suspended
        var signOut = GooglePlans.SignOut(google);
        var tokens = GooglePlans.RevokeTokens(google);
        signOut.Selected = tokens.Selected = options.RevokeSessions || stays;
        plan.Add(signOut);
        plan.Add(tokens);
        plan.AddRange(outcome.Plan);
        if (statusFollows && follows is { } from)
        {
            notes.Add(Texts.T.Format("offboarding.google.follows", google.PrimaryEmail, Platforms.Name(from)));
        }
        else if (google.Suspended)
        {
            notes.Add(Texts.T.Format("offboarding.google.already", google.PrimaryEmail));
        }

        // 3. What Google does in the background: the data to the successor, the mailbox as PST
        if (options.TransferData)
        {
            Add(GoogleLeaver.Transfer(google, successor?.Google, context.GoogleParts));
        }

        if (options.ExportMailbox && context.Mail == MailSystem.Gmail)
        {
            Add(GoogleLeaver.Export(google, context.GoogleParts));
        }

        void Add(PlanOutcome o)
        {
            plan.AddRange(o.Plan);
            notes.AddRange(o.Errors);
        }

        // 4. The groups, with the role they had
        if (context.GoogleGroupsFollow is { } groupsFrom)
        {
            notes.Add(Texts.T.Format("google.group.members-follow", Platforms.Name(groupsFrom)));
        }
        else if (context.GoogleGroups is { } groups)
        {
            foreach (var m in groups)
            {
                var members = m.LastOwner ? new[] { m.Member } : null;
                foreach (var step in GoogleGroupPlans.RemoveMember(m.Group, m.Member, members, null).Plan)
                {
                    step.Selected = options.RemoveCloudGroups;
                    plan.Add(step);
                }
            }
        }
        else if (context.GoogleGroupsNote is { } note)
        {
            notes.Add(Texts.T.Format("offboarding.google.groups-not-read", note));
        }

        // 5. The licences, last: without one Google may remove the data after a while
        if (GoogleParts.IsOn(context.GoogleParts, GoogleParts.Licences))
        {
            foreach (var licence in data.GoogleLicences.Where(l => string.Equals(l.UserEmail, google.PrimaryEmail, StringComparison.OrdinalIgnoreCase)))
            {
                var step = GoogleGroupPlans.RemoveLicence(google, licence);
                step.Selected = options.RemoveLicences;
                plan.Add(step);
            }

            if (options.RemoveLicences && (options.TransferData || options.ExportMailbox || stays))
            {
                notes.Add(Texts.T["offboarding.google.licence-later"]);
            }
        }

        // An admin role can only be read here: taking it away is work for the admin console
        var roles = data.GoogleRoles.Where(r => r.UserId == google.Id).Select(r => r.Role).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roles.Count > 0 || google.IsAdmin)
        {
            notes.Add(Texts.T.Format("offboarding.google.admin", person.Name, roles.Count > 0 ? string.Join(", ", roles) : "Super Admin"));
        }

        return plan;
    }

    private static List<Change> GmailSteps(GoogleUser google, Person? successor, OffboardingOptions options, OffboardingContext context, DateOnly until,
        bool statusFollows, List<string> notes)
    {
        var plan = new List<Change>();
        if (!options.WantsMail || context.Mail != MailSystem.Gmail)
        {
            return plan;
        }

        if (statusFollows && options.Disable)
        {
            notes.Add(Texts.T["offboarding.gmail.suspended"]);
            return plan;
        }

        if (google.Suspended)
        {
            notes.Add(Texts.T["offboarding.gmail.suspended"]);
            return plan;
        }

        if (GmailPlans.PartOff(context.GoogleParts) is { } off)
        {
            notes.Add(off);
            return plan;
        }

        if (context.Gmail is not { } current)
        {
            notes.Add(Texts.T.Format("offboarding.gmail.not-read", context.GmailNote ?? Texts.T["google.not-available"]));
            return plan;
        }

        void Add(PlanOutcome o)
        {
            plan.AddRange(o.Plan);
            notes.AddRange(o.Errors);
        }

        if (options.AutoReply)
        {
            Add(GmailPlans.Vacation(google, current, new GmailVacationDesired(true, string.Empty, options.ReplyText, false, null, until)));
        }

        if (options.ForwardToSuccessor && successor is not null)
        {
            Add(GmailPlans.Forwarding(google, current, AddressOf(successor), "leaveInInbox", context.GoogleDomains));
        }

        if (options.MailboxAccess && successor is not null)
        {
            if (successor.Google is { Suspended: false } to)
            {
                Add(GmailPlans.AddDelegate(google, current, to.PrimaryEmail, context.GoogleDomains));
            }
            else
            {
                notes.Add(Texts.T.Format("offboarding.successor.no-account", successor.Name, "Google Workspace"));
            }
        }

        return plan;
    }
}
