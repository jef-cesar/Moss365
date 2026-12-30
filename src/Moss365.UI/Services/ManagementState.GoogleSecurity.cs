using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Security;

namespace Moss365.UI.Services;

/// <summary>G4: what the security checks of Google read (the rules are in <see cref="GoogleSecurity"/>).</summary>
public sealed partial class ManagementState
{
    /// <summary>The most lines of a log of Google that one check reads.</summary>
    private const int GoogleLogMax = 20_000;

    /// <summary>How many mailboxes are asked at the same time.</summary>
    private const int GmailAtOnce = 5;

    /// <summary>The alerts and the refusals of context-aware access are read for this many days.</summary>
    private const int GoogleAlertDays = 30;

    private async Task<SecurityCheck> GoogleCheckAsync(string key, bool everyMailbox, SecurityCheckRound? round, DateTimeOffset now, CancellationToken cancel)
    {
        var google = HasGoogle ? _factory?.Google(EffectiveSettings) : null;
        var logs = now.AddDays(-GoogleSecurity.LogDays);
        var recent = now.AddDays(-GoogleAlertDays);
        return key switch
        {
            GoogleSecurity.TwoStep => GoogleSecurity.TwoStepVerification(Data),
            GoogleSecurity.Admins => GoogleSecurity.Administrators(Data, now),
            GoogleSecurity.Apps => GoogleSecurity.AppAccess(google is null ? null : await google.ReadTokenEventsAsync(logs, GoogleLogMax, cancel), EffectiveSettings.GoogleClientId),
            GoogleSecurity.Sharing => await GoogleSharingAsync(google, round, cancel),
            GoogleSecurity.Forwarding => GoogleSecurity.ForwardingOutside(google is null ? null : await GoogleForwardingAsync(google, logs, everyMailbox, cancel), GoogleDomains),
            GoogleSecurity.Settings => GoogleSecurity.ConsoleSettings(await GooglePoliciesAsync(google, round, cancel), GoogleParts, now),
            GoogleSecurity.Domains => GoogleSecurity.MailDomains(await GoogleMailDomainsAsync(cancel)),
            GoogleSecurity.Alerts => GoogleSecurity.OpenAlerts(google is null || !Core.Setup.GoogleParts.IsOn(GoogleParts, Core.Setup.GoogleParts.Alerts) ? null : await google.ReadAlertsAsync(recent, GoogleLogMax, cancel), GoogleParts, GoogleAlertDays),
            GoogleSecurity.ContextAware => GoogleSecurity.ContextAwareAccess(google is null ? null : await google.ReadAccessDeniedAsync(recent, GoogleLogMax, cancel), Data.GoogleLicences, GoogleAlertDays),
            _ => SecurityCheck.Unknown(key, key, Texts.T["code.management-state-security-checks.unknown-check"]),
        };
    }

    /// <summary>The settings of the Admin console: read once per round (two checks use them); null while the part is off.</summary>
    private Task<IReadOnlyList<GooglePolicy>?> GooglePoliciesAsync(IGoogleConnection? google, SecurityCheckRound? round, CancellationToken cancel)
    {
        if (google is null || !Core.Setup.GoogleParts.IsOn(GoogleParts, Core.Setup.GoogleParts.Policies))
        {
            return Task.FromResult<IReadOnlyList<GooglePolicy>?>(null);
        }

        return round is null ? google.ReadPoliciesAsync(cancel) : (round.GooglePolicies ??= google.ReadPoliciesAsync(cancel));
    }

    /// <summary>The groups are judged also when the settings of the Admin console cannot be read (the check says so).</summary>
    private async Task<SecurityCheck> GoogleSharingAsync(IGoogleConnection? google, SecurityCheckRound? round, CancellationToken cancel)
    {
        IReadOnlyList<GooglePolicy>? policies = null;
        try
        {
            policies = await GooglePoliciesAsync(google, round, cancel);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning("Google-instellingen lezen mislukt: {Soort}", ex.GetType().Name);
        }

        return GoogleSecurity.SharingOutside(Data, policies, GoogleParts);
    }

    /// <summary>
    /// Who forwards outside: the log, and with the part Gmail settings the mailboxes themselves: those in the log, or
    /// every mailbox when asked (slow). Reading someone's settings is noted once in the access log.
    /// </summary>
    private async Task<GoogleForwardReading> GoogleForwardingAsync(IGoogleConnection google, DateTimeOffset since, bool everyMailbox, CancellationToken cancel)
    {
        var events = await google.ReadForwardEventsAsync(since, GoogleLogMax, cancel) ?? Array.Empty<GoogleForwardEvent>();
        if (GmailPlans.PartOff(GoogleParts) is not null || GmailKey is null)
        {
            return new GoogleForwardReading(events, null, Everyone: false);
        }

        var logged = events.Select(e => e.User).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var users = Data.GoogleUsers.Where(u => !u.Suspended && !u.Archived && (everyMailbox || logged.Contains(u.PrimaryEmail))).Select(u => u.PrimaryEmail).ToList();
        if (users.Count == 0)
        {
            return new GoogleForwardReading(events, Array.Empty<GoogleForwardNow>(), everyMailbox);
        }

        Access("Gmail-doorsturen gecontroleerd", users.Count == 1 ? users[0] : Texts.T.Format("google.sec.forward.accounts", users.Count));
        var now = new List<GoogleForwardNow>();
        var failed = 0;
        foreach (var some in users.Chunk(GmailAtOnce))
        {
            var answers = await Task.WhenAll(some.Select(async user =>
            {
                try
                {
                    return await google.ReadForwardNowAsync(user, cancel);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return null; // an account without Gmail, or no delegation: counted below
                }
            }));
            now.AddRange(answers.OfType<GoogleForwardNow>());
            failed += answers.Count(a => a is null);

            // Nothing answers (no delegation): not hundreds of questions for nothing
            if (now.Count == 0 && failed >= 2 * GmailAtOnce)
            {
                failed = users.Count;
                break;
            }
        }

        return new GoogleForwardReading(events, now, everyMailbox && failed == 0, failed);
    }

    /// <summary>SPF, DKIM and DMARC of the Google domains through the DNS servers of this PC; null without them.</summary>
    private async Task<IReadOnlyList<GoogleDomainMail>?> GoogleMailDomainsAsync(CancellationToken cancel)
    {
        if (!HasGoogle || _factory?.Dns is not { } dns)
        {
            return null;
        }

        var output = new List<GoogleDomainMail>();
        foreach (var domain in GoogleDomains.Where(MailLocations.IsDomain))
        {
            async Task<IReadOnlyList<string>?> Txt(string of, string? prefix, string? starts)
            {
                try
                {
                    var all = await dns.TxtAsync(of, prefix, cancel);
                    return starts is null ? all : all?.Where(t => t.StartsWith(starts, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return null; // no answer: said per domain
                }
            }

            var mail = MailSystem.Unknown;
            try
            {
                mail = MailLocations.Classify((await dns.MxAsync(domain, cancel)).Select(m => m.Host).ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("DNS-vraag mislukt: {Soort}", ex.GetType().Name);
            }

            // A domain without a DMARC record of its own follows the one of the domain above it
            var dmarc = await Txt(domain, "_dmarc", "v=DMARC1");
            for (var above = domain; dmarc is { Count: 0 } && above[(above.IndexOf('.', StringComparison.Ordinal) + 1)..] is var parent && parent.Contains('.', StringComparison.Ordinal); above = parent)
            {
                dmarc = GoogleSecurity.FromParent(await Txt(parent, "_dmarc", "v=DMARC1"));
            }

            output.Add(new GoogleDomainMail(domain, mail, await Txt(domain, null, "v=spf1"), dmarc, mail == MailSystem.Gmail ? await Txt(domain, "google._domainkey", null) : Array.Empty<string>()));
        }

        return output;
    }

    /// <summary>The members of a Google group for its review (R20, G4), read live; other subjects have theirs already. Null
    /// with a note when they cannot be read now.</summary>
    public async Task<(ReviewSubject? Subject, string? Note)> WithReviewMembersAsync(ReviewSubject subject, CancellationToken cancel = default)
    {
        if (subject.MembersToRead is null)
        {
            return (subject, null);
        }

        var group = Data.GoogleGroups.FirstOrDefault(g => string.Equals(g.Email, subject.Key, StringComparison.OrdinalIgnoreCase)) ?? new GoogleGroup { Email = subject.Key };
        var (members, note) = await ReadGoogleMembersAsync(group, cancel);
        return members is null ? (null, note) : (AccessReviews.WithMembers(subject, members), null);
    }
}
