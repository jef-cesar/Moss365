using System.Globalization;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;
using Moss365.Core.Mail;
using Moss365.Core.Security;
using Moss365.Core.Setup;

namespace Moss365.Core.Google;

/// <summary>A line of the token audit of Google (Reports API, G4): someone gave an app access, or took it back.</summary>
public sealed record GoogleTokenEvent(DateTimeOffset Time, string User, string ClientId, string App, bool Revoked, IReadOnlyList<string> Scopes);

/// <summary>An app with who gave it access and to what, from the token audit.</summary>
public sealed record GoogleAppAccess(string ClientId, string App, IReadOnlyList<string> Users, IReadOnlyList<string> Scopes);

/// <summary>Someone turned on forwarding to an address outside the domain (Reports API, user_accounts).</summary>
public sealed record GoogleForwardEvent(DateTimeOffset Time, string User, string To);

/// <summary>Where the mail of a user goes now, read through the service account (part "Gmail settings").</summary>
public sealed record GoogleForwardNow(string User, GmailForwarding Forwarding, IReadOnlyList<GmailFilter> Filters);

/// <summary>What the forwarding check read: the log, the state of now of the people asked, and whether everyone was.</summary>
public sealed record GoogleForwardReading(IReadOnlyList<GoogleForwardEvent> Events, IReadOnlyList<GoogleForwardNow>? Now, bool Everyone, int Failed = 0);

/// <summary>Context-aware access refused someone (Reports API).</summary>
public sealed record GoogleAccessDenied(DateTimeOffset Time, string User, string App);

/// <summary>
/// A setting of the Admin console as the Policy API gives it (part "Google settings"): the type without "settings/", the
/// organisational unit ("/Sales") or group it was set for, whether it is the default of Google, and its values with the
/// names in lower case and without underscores.
/// </summary>
public sealed record GooglePolicy(string Type, string Scope, bool FromGoogle, double Order, IReadOnlyDictionary<string, string> Values)
{
    public string V(string name) => Values.TryGetValue(name, out var v) ? v : string.Empty;

    public bool? Flag(string name) => V(name) switch { "true" => true, "false" => false, _ => null };
}

/// <summary>What DNS says about the mail of one Google domain (G4); null where DNS gave no answer.</summary>
public sealed record GoogleDomainMail(string Domain, MailSystem Mail, IReadOnlyList<string>? Spf, IReadOnlyList<string>? Dmarc, IReadOnlyList<string>? Dkim);

/// <summary>
/// The security checks of Google Workspace (G4): each says OK, attention, problem or unknown, and says so when a part is
/// off or the edition does not have it. They only read; what Google allows to change is a plan (<see cref="GoogleAdvice"/>).
/// </summary>
public static class GoogleSecurity
{
    public const string TwoStep = "google-2sv";
    public const string Admins = "google-beheerders";
    public const string Apps = "google-apps";
    public const string Sharing = "google-delen";
    public const string Forwarding = "google-doorsturen";
    public const string Settings = "google-instellingen";
    public const string Domains = "google-maildomeinen";
    public const string Alerts = "google-meldingen";
    public const string ContextAware = "google-contextbewust";

    /// <summary>The checks of Google in the order of the screen.</summary>
    public static IReadOnlyList<string> Keys { get; } = new[] { TwoStep, Admins, Apps, Sharing, Forwarding, Settings, Domains, Alerts, ContextAware };

    /// <summary>Google keeps its logs for 180 days.</summary>
    public const int LogDays = 180;

    /// <summary>Google advises more than one super administrator, and few of them.</summary>
    public const int MaxSuperAdmins = 4;

    /// <summary>The least length of a password that is not remarked upon.</summary>
    public const int MinPassword = 12;

    public static string Title(string key) => Texts.T[$"security.check.{key}"];

    /// <summary>The worst status of the lines; a line that could not be read does not hide a problem.</summary>
    private static CheckStatus Worst(IReadOnlyCollection<CheckRow> rows)
        => rows.Any(r => r.Status == CheckStatus.Problem) ? CheckStatus.Problem
            : rows.Any(r => r.Status == CheckStatus.Attention) ? CheckStatus.Attention
            : rows.Any(r => r.Status == CheckStatus.Ok) || rows.Count == 0 ? CheckStatus.Ok
            : CheckStatus.Unknown;

    private static SecurityCheck Unknown(string key, string why) => SecurityCheck.Unknown(key, Title(key), why);

    /// <summary>The summary: how many lines need a look, or that nothing does; with what was not looked at.</summary>
    private static SecurityCheck Result(string key, IReadOnlyList<CheckRow> rows, string none, params string?[] notes)
    {
        var open = rows.Count(r => r.Status is CheckStatus.Attention or CheckStatus.Problem);
        var summary = open == 0 ? none : Texts.T.Format("code.security-checks.point-s-to-check", open);
        return new SecurityCheck(key, Title(key), Worst(rows), string.Join(" ", notes.Prepend(summary).Where(n => !string.IsNullOrEmpty(n))), rows);
    }

    private static string PartOff(string part) => Texts.T.Format("google.sec.part-off", Texts.T[$"setup.part.{part}"]);

    private static bool Active(GoogleUser u) => !u.Suspended && !u.Archived;

    private static HashSet<string> AdminIds(InventoryData d) => d.GoogleRoles.Select(r => r.UserId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static DateTimeOffset? Date(string text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) && t.Year > 1980 ? t : null;

    private static string Day(DateTimeOffset t) => t.LocalDateTime.ToString("d", Texts.T.Culture);

    // ------------------------------------------------------------------ 2-Step Verification and administrators

    /// <summary>Who has no 2-Step Verification (an administrator without it is a problem), and whether it is enforced.</summary>
    public static SecurityCheck TwoStepVerification(InventoryData d)
    {
        var active = d.GoogleUsers.Where(Active).ToList();
        if (active.Count == 0)
        {
            return Unknown(TwoStep, Texts.T["google.sec.not-read"]);
        }

        var admins = AdminIds(d);
        var rows = active.Where(u => !u.TwoStepEnrolled)
            .Select(u => u.IsAdmin || admins.Contains(u.Id)
                ? new CheckRow(u.PrimaryEmail, Texts.T["google.sec.2sv.admin-without"], CheckStatus.Problem)
                : new CheckRow(u.PrimaryEmail, Texts.T["google.sec.2sv.without"], CheckStatus.Attention))
            .OrderByDescending(r => r.Status).ThenBy(r => r.Object, StringComparer.OrdinalIgnoreCase).ToList();
        var notEnforced = active.Count(u => !u.TwoStepEnforced);
        if (notEnforced > 0)
        {
            rows.Insert(0, new CheckRow(Texts.T["google.sec.2sv.enforcement"], Texts.T.Format("google.sec.2sv.not-enforced", notEnforced, active.Count), CheckStatus.Attention));
        }

        return Result(TwoStep, rows, Texts.T.Format("google.sec.2sv.ok", active.Count));
    }

    /// <summary>The super administrators: how many, not used for 90 days, suspended with the role still there; the other
    /// administrators are shown with their role.</summary>
    public static SecurityCheck Administrators(InventoryData d, DateTimeOffset now, int unusedDays = 90)
    {
        if (d.GoogleUsers.Count == 0)
        {
            return Unknown(Admins, Texts.T["google.sec.not-read"]);
        }

        var superRoles = d.GoogleRoles.Where(r => r.SuperAdmin).Select(r => r.UserId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var super = d.GoogleUsers.Where(u => u.IsAdmin || superRoles.Contains(u.Id)).OrderBy(u => u.PrimaryEmail, StringComparer.OrdinalIgnoreCase).ToList();
        var working = super.Where(Active).ToList();
        var rows = new List<CheckRow>();
        if (working.Count < 2)
        {
            rows.Add(new CheckRow(Texts.T["google.sec.admins.number"], Texts.T.Format("google.sec.admins.too-few", working.Count), CheckStatus.Attention));
        }
        else if (working.Count > MaxSuperAdmins)
        {
            rows.Add(new CheckRow(Texts.T["google.sec.admins.number"], Texts.T.Format("google.sec.admins.too-many", working.Count, MaxSuperAdmins), CheckStatus.Attention));
        }

        foreach (var u in super)
        {
            var last = Date(u.LastLogin);
            rows.Add(!Active(u) ? new CheckRow(u.PrimaryEmail, Texts.T["google.sec.admins.suspended"], CheckStatus.Attention)
                : last is null ? new CheckRow(u.PrimaryEmail, Texts.T["google.sec.admins.never"], CheckStatus.Attention)
                : last < now.AddDays(-unusedDays) ? new CheckRow(u.PrimaryEmail, Texts.T.Format("google.sec.admins.unused", Day(last.Value)), CheckStatus.Attention)
                : new CheckRow(u.PrimaryEmail, Texts.T["google.sec.admins.super"], CheckStatus.Ok));
        }

        var byId = d.GoogleUsers.GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var superIds = super.Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in d.GoogleRoles.Where(r => !superIds.Contains(r.UserId)).GroupBy(r => r.UserId, StringComparer.OrdinalIgnoreCase))
        {
            var known = byId.GetValueOrDefault(g.Key);
            var roles = string.Join(", ", g.Select(r => r.Scope == "CUSTOMER" ? r.Role : $"{r.Role} ({r.Scope})").Distinct(StringComparer.Ordinal));
            rows.Add(known is not null && !Active(known)
                ? new CheckRow(known.PrimaryEmail, Texts.T.Format("google.sec.admins.role-suspended", roles), CheckStatus.Attention)
                : new CheckRow(known?.PrimaryEmail ?? g.Key, roles, CheckStatus.Ok));
        }

        return Result(Admins, rows, Texts.T.Format("google.sec.admins.ok", working.Count));
    }

    // ------------------------------------------------------------------ apps with access

    /// <summary>What an app can reach with a scope that is broad: the administration, all mail or all files; null for any
    /// other scope.</summary>
    public static string? Reach(string scope)
    {
        const string auth = "https://www.googleapis.com/auth/";
        if (scope.TrimEnd('/') == "https://mail.google.com")
        {
            return "mail";
        }

        if (!scope.StartsWith(auth, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = scope[auth.Length..].ToLowerInvariant();
        return name.StartsWith("admin.", StringComparison.Ordinal) || name.StartsWith("apps.", StringComparison.Ordinal) || name.StartsWith("cloud-identity", StringComparison.Ordinal)
               || name is "ediscovery" or "cloud-platform" ? "admin"
            : name.StartsWith("gmail.", StringComparison.Ordinal) && name is not ("gmail.labels" or "gmail.send" or "gmail.addons.current.action.compose") ? "mail"
            : name is "drive" or "drive.readonly" or "drive.metadata" or "drive.metadata.readonly" or "documents" or "spreadsheets" ? "files"
            : null;
    }

    /// <summary>Who gives which app access now: per person and app the last line counts, a line that takes it back
    /// removes it.</summary>
    public static IReadOnlyList<GoogleAppAccess> Access(IEnumerable<GoogleTokenEvent> events)
    {
        var now = new Dictionary<(string User, string Client), (string App, HashSet<string> Scopes)>();
        foreach (var e in events.Where(e => e.ClientId.Length > 0 && e.User.Length > 0).OrderBy(e => e.Time))
        {
            var key = (e.User.ToLowerInvariant(), e.ClientId);
            if (e.Revoked)
            {
                now.Remove(key);
                continue;
            }

            var scopes = now.TryGetValue(key, out var before) ? before.Scopes : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            scopes.UnionWith(e.Scopes);
            now[key] = (e.App, scopes);
        }

        return now.GroupBy(x => x.Key.Client, StringComparer.Ordinal).Select(g => new GoogleAppAccess(g.Key,
                g.Select(x => x.Value.App).LastOrDefault(a => a.Length > 0) ?? g.Key,
                g.Select(x => x.Key.User).OrderBy(u => u, StringComparer.Ordinal).ToList(),
                g.SelectMany(x => x.Value.Scopes).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.Ordinal).ToList()))
            .OrderBy(a => a.App, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The apps that people gave access to all their mail or files, or to the administration. The own app of the
    /// tenant (Moss365) is OK.</summary>
    public static SecurityCheck AppAccess(IReadOnlyList<GoogleTokenEvent>? events, string ownClientId)
    {
        if (events is null)
        {
            return Unknown(Apps, Texts.T["google.sec.not-signed-in"]);
        }

        var apps = Access(events);
        var rows = new List<CheckRow>();
        foreach (var a in apps)
        {
            var reach = a.Scopes.Select(Reach).OfType<string>().Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToList();
            if (reach.Count == 0)
            {
                continue;
            }

            // The number of the project in the client id tells two apps with the same name apart
            var name = $"{a.App} ({a.ClientId.Split('-', '.')[0]})";
            if (ownClientId.Trim().Length > 0 && a.ClientId == ownClientId.Trim())
            {
                rows.Add(new CheckRow(name, Texts.T["google.sec.apps.own"], CheckStatus.Ok));
                continue;
            }

            rows.Add(new CheckRow(name, Texts.T.Format("google.sec.apps.reach", a.Users.Count, string.Join(", ", reach.Select(r => Texts.T[$"google.sec.reach.{r}"]))),
                reach.Contains("admin") ? CheckStatus.Problem : CheckStatus.Attention)
            {
                Fix = GoogleAdvice.RevokeApp,
                FixData = new Dictionary<string, string>
                {
                    ["client"] = a.ClientId, ["app"] = a.App, ["gebruikers"] = string.Join(';', a.Users.Take(GoogleAdvice.MaxRevoke)),
                },
            });
        }

        return Result(Apps, rows.OrderByDescending(r => r.Status).ToList(), Texts.T.Format("google.sec.apps.ok", apps.Count, LogDays));
    }

    // ------------------------------------------------------------------ sharing and forwarding outside

    /// <summary>The setting that counts per organisational unit or group: what an administrator set before the default of
    /// Google, the last one first.</summary>
    public static IReadOnlyList<GooglePolicy> Effective(IReadOnlyList<GooglePolicy> policies, string type)
        => policies.Where(p => string.Equals(p.Type, type, StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.Scope, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(p => p.FromGoogle).ThenByDescending(p => p.Order).First())
            .OrderBy(p => p.Scope, StringComparer.OrdinalIgnoreCase).ToList();

    private static string Where(GooglePolicy p) => p.FromGoogle ? Texts.T.Format("google.sec.default-of-google", p.Scope) : p.Scope;

    /// <summary>Groups anyone can join or read or that take members from outside (part "Google group settings"), and
    /// sharing files outside (part "Google settings").</summary>
    public static SecurityCheck SharingOutside(InventoryData d, IReadOnlyList<GooglePolicy>? policies, IReadOnlyCollection<string> parts)
    {
        var groupsOn = GoogleParts.IsOn(parts, GoogleParts.GroupSettings);
        var policiesOn = GoogleParts.IsOn(parts, GoogleParts.Policies);
        var known = d.GoogleGroups.Where(g => g.WhoCanJoin.Length > 0).ToList();
        var groupsRead = groupsOn && (known.Count > 0 || d.GoogleGroups.Count == 0) && d.GoogleUsers.Count > 0;
        if (!groupsRead && policies is null)
        {
            return Unknown(Sharing, !groupsOn && !policiesOn ? PartOff(GoogleParts.GroupSettings) + " " + PartOff(GoogleParts.Policies) : Texts.T["google.sec.not-read"]);
        }

        var rows = new List<CheckRow>();
        if (groupsRead)
        {
            foreach (var g in known.OrderBy(g => g.Email, StringComparer.OrdinalIgnoreCase))
            {
                CheckRow Row(string text, CheckStatus status, string fix) => new($"{g.Email} ({Texts.T["google.sec.fix." + fix]})", text, status)
                {
                    Fix = fix,
                    FixData = new Dictionary<string, string> { ["groep"] = g.Email },
                };
                if (g.AnyoneCanJoin)
                {
                    rows.Add(Row(Texts.T["google.sec.group.join"], CheckStatus.Problem, GoogleAdvice.GroupJoin));
                }

                if (g.AnyoneCanView)
                {
                    rows.Add(Row(Texts.T["google.sec.group.view"], CheckStatus.Problem, GoogleAdvice.GroupView));
                }

                if (g.AllowExternalMembers == true)
                {
                    rows.Add(Row(Texts.T["google.sec.group.external"], CheckStatus.Attention, GoogleAdvice.GroupExternal));
                }
            }
        }

        foreach (var p in policies is null ? Array.Empty<GooglePolicy>() : Effective(policies, "drive_and_docs.external_sharing"))
        {
            var open = p.V("externalsharingmode") == "ALLOWED";
            var link = open && p.Flag("allowpublishingfiles") == true;
            rows.Add(new CheckRow($"Drive: {Where(p)}", link ? Texts.T["google.sec.drive.link"] : open ? Texts.T["google.sec.drive.open"]
                    : p.V("externalsharingmode") == "ALLOWLISTED_DOMAINS" ? Texts.T["google.sec.drive.domains"] : Texts.T["google.sec.drive.closed"],
                link ? CheckStatus.Attention : CheckStatus.Ok));
        }

        return Result(Sharing, rows, Texts.T["google.sec.sharing.ok"],
            groupsRead ? null : groupsOn ? Texts.T["google.sec.groups.not-read"] : PartOff(GoogleParts.GroupSettings),
            policies is not null ? null : policiesOn ? Texts.T["google.sec.drive.not-read"] : PartOff(GoogleParts.Policies));
    }

    /// <summary>
    /// Forwarding outside: the log says who turned it on in the last 180 days; with the part "Gmail settings" the state
    /// of now is asked of them, or (slow) of everyone, with the filters that forward.
    /// </summary>
    public static SecurityCheck ForwardingOutside(GoogleForwardReading? r, IReadOnlyCollection<string> domains)
    {
        if (r is null)
        {
            return Unknown(Forwarding, Texts.T["google.sec.not-signed-in"]);
        }

        bool Outside(string address) => address.Contains('@') && !domains.Any(d => address.EndsWith("@" + d, StringComparison.OrdinalIgnoreCase));
        var rows = new List<CheckRow>();
        var asked = (r.Now ?? Array.Empty<GoogleForwardNow>()).ToDictionary(n => n.User, StringComparer.OrdinalIgnoreCase);
        foreach (var n in asked.Values.OrderBy(n => n.User, StringComparer.OrdinalIgnoreCase))
        {
            if (n.Forwarding.Enabled && Outside(n.Forwarding.Address))
            {
                rows.Add(new CheckRow(n.User, Texts.T.Format("google.sec.forward.on", n.Forwarding.Address), CheckStatus.Attention)
                {
                    Fix = GoogleAdvice.ForwardOff,
                    FixData = new Dictionary<string, string> { ["gebruiker"] = n.User, ["adres"] = n.Forwarding.Address, ["disposition"] = n.Forwarding.Disposition },
                });
            }

            foreach (var f in n.Filters.Where(f => f.Forwards && Outside(GoogleAdvice.ForwardOf(f))))
            {
                rows.Add(new CheckRow($"{n.User} ({f.Id})", Texts.T.Format("google.sec.forward.filter", f.Summary), CheckStatus.Problem)
                {
                    Fix = GoogleAdvice.FilterOff,
                    FixData = new Dictionary<string, string> { ["gebruiker"] = n.User, ["id"] = f.Id, ["json"] = f.Json, ["filter"] = f.Summary },
                });
            }
        }

        // Not asked now (the part is off, or the account could not be read): the log is all there is
        foreach (var e in r.Events.Where(e => !asked.ContainsKey(e.User)).GroupBy(e => e.User, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(e => e.Time).First()))
        {
            rows.Add(new CheckRow(e.User, Texts.T.Format("google.sec.forward.log", Day(e.Time), e.To), CheckStatus.Attention));
        }

        return Result(Forwarding, rows, Texts.T[r.Everyone ? "google.sec.forward.ok-everyone" : "google.sec.forward.ok"],
            r.Now is null ? PartOff(GoogleParts.GmailSettings) : null, r.Failed > 0 ? Texts.T.Format("google.sec.forward.failed", r.Failed) : null);
    }

    // ------------------------------------------------------------------ settings of the Admin console

    /// <summary>The settings of the Admin console that matter for security, where they were set. Google lets no program
    /// change them: the advice is where to find them.</summary>
    public static SecurityCheck ConsoleSettings(IReadOnlyList<GooglePolicy>? policies, IReadOnlyCollection<string> parts, DateTimeOffset now)
    {
        if (policies is null)
        {
            return Unknown(Settings, GoogleParts.IsOn(parts, GoogleParts.Policies) ? Texts.T["google.sec.not-signed-in"] : PartOff(GoogleParts.Policies));
        }

        var rows = new List<CheckRow>();
        void Each(string type, string name, Func<GooglePolicy, (CheckStatus Status, string Text)?> judge)
        {
            foreach (var p in Effective(policies, type))
            {
                if (judge(p) is { } x)
                {
                    rows.Add(new CheckRow($"{Texts.T[$"google.set.{name}"]}: {Where(p)}", x.Text, x.Status));
                }
            }
        }

        (CheckStatus, string)? Off(bool? on, string name, CheckStatus bad)
            => on is null ? null : on == true ? (bad, Texts.T[$"google.set.{name}.on"]) : (CheckStatus.Ok, Texts.T[$"google.set.{name}.off"]);

        Each("security.two_step_verification_enforcement", "enforce", p => Date(p.V("enforcedfrom")) is { } from && from <= now
            ? (CheckStatus.Ok, Texts.T.Format("google.set.enforce.on", Day(from)))
            : (CheckStatus.Problem, Texts.T["google.set.enforce.off"]));
        Each("security.two_step_verification_enforcement_factor", "methods", p => p.V("allowedsigninfactorset") switch
        {
            "" => null,
            "ALL" => (CheckStatus.Attention, Texts.T["google.set.methods.all"]),
            _ => (CheckStatus.Ok, Texts.T["google.set.methods.ok"]),
        });
        Each("security.less_secure_apps", "less-secure", p => Off(p.Flag("allowlesssecureapps"), "less-secure", CheckStatus.Problem));
        Each("security.super_admin_account_recovery", "recovery", p => Off(p.Flag("enableaccountrecovery"), "recovery", CheckStatus.Attention));
        Each("security.password", "password", p => !int.TryParse(p.V("minimumlength"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? null
            : p.V("allowedstrength") == "WEAK" ? (CheckStatus.Attention, Texts.T["google.set.password.weak"])
            : length < MinPassword ? (CheckStatus.Attention, Texts.T.Format("google.set.password.short", length, MinPassword))
            : (CheckStatus.Ok, Texts.T.Format("google.set.password.ok", length)));
        Each("api_controls.unconfigured_third_party_apps", "apps", p => p.V("accesslevel") switch
        {
            "BLOCK_ALL" or "ALLOW_SIGN_IN_ONLY" => (CheckStatus.Ok, Texts.T["google.set.apps.ok"]),
            _ => (CheckStatus.Attention, Texts.T["google.set.apps.open"]),
        });
        Each("gmail.auto_forwarding", "forwarding", p => Off(p.Flag("enableautoforwarding"), "forwarding", CheckStatus.Attention));
        Each("gmail.spoofing_and_authentication", "spoofing", p =>
        {
            var off = new[] { "detectdomainnamespoofing", "detectemployeenamespoofing", "detectdomainspoofingfromunauthenticatedsenders" }.Count(f => p.Flag(f) == false);
            return off > 0 ? (CheckStatus.Attention, Texts.T.Format("google.set.spoofing.off", off)) : (CheckStatus.Ok, Texts.T["google.set.spoofing.ok"]);
        });

        return rows.Count == 0
            ? Unknown(Settings, Texts.T["google.sec.settings.none"])
            : Result(Settings, rows.OrderByDescending(r => r.Status).ToList(), Texts.T.Format("google.sec.settings.ok", rows.Count));
    }

    // ------------------------------------------------------------------ mail domains, alerts, context-aware access

    /// <summary>SPF, DKIM and DMARC of the Google domains, from DNS. Google has no API for DKIM: only its usual selector
    /// ("google") can be looked up.</summary>
    public static SecurityCheck MailDomains(IReadOnlyList<GoogleDomainMail>? domains)
    {
        if (domains is null || domains.Count == 0)
        {
            return Unknown(Domains, Texts.T["google.sec.not-read"]);
        }

        var rows = new List<CheckRow>();
        foreach (var d in domains)
        {
            if (d.Spf is null || d.Dmarc is null)
            {
                rows.Add(new CheckRow(d.Domain, Texts.T["google.sec.dns.no-answer"], CheckStatus.Unknown));
                continue;
            }

            var spf = ExchangeAdvice.SpfRow(d.Domain, d.Spf);
            if (d.Mail == MailSystem.Gmail && d.Spf.Count == 1 && d.Spf[0].Contains("~all", StringComparison.OrdinalIgnoreCase))
            {
                // What Google itself advises for Gmail: DMARC decides about the rest
                spf = spf with { Status = CheckStatus.Ok, Detail = $"{Texts.T["advice.spf.ok"]} ({d.Spf[0]})" };
            }

            rows.Add(spf.Status != CheckStatus.Problem && d.Mail == MailSystem.Gmail && !d.Spf.Any(s => s.Contains("_spf.google.com", StringComparison.OrdinalIgnoreCase))
                ? spf with { Status = CheckStatus.Attention, Detail = Texts.T["google.sec.spf.without-google"] }
                : spf);
            rows.Add(ExchangeAdvice.DmarcRow(d.Domain, d.Dmarc));
            if (d.Mail == MailSystem.Gmail)
            {
                rows.Add(d.Dkim is null ? new CheckRow($"{d.Domain} (DKIM)", Texts.T["google.sec.dns.no-answer"], CheckStatus.Unknown)
                    : d.Dkim.Any(HasKey) ? new CheckRow($"{d.Domain} (DKIM)", Texts.T["google.sec.dkim.ok"], CheckStatus.Ok)
                    : new CheckRow($"{d.Domain} (DKIM)", Texts.T["google.sec.dkim.none"], CheckStatus.Attention));
            }
        }

        return Result(Domains, rows, Texts.T["advice.domains.none"]);
    }

    /// <summary>A DMARC record as the domains below it follow it: the policy for subdomains (sp) when there is one.</summary>
    public static IReadOnlyList<string>? FromParent(IReadOnlyList<string>? records)
        => records?.Select(r => ExchangeAdvice.Tag(r, "sp") is { Length: > 0 } sp ? $"v=DMARC1; p={sp}" : r).ToList();

    /// <summary>A DKIM record with a key (an empty p= means that the key was taken back).</summary>
    private static bool HasKey(string record) => ExchangeAdvice.Tag(record, "p") is { Length: > 0 };

    /// <summary>The alerts of the Alert Center that are still open (part "Google alerts").</summary>
    public static SecurityCheck OpenAlerts(IReadOnlyList<AuditEvent>? alerts, IReadOnlyCollection<string> parts, int days)
    {
        if (alerts is null)
        {
            return Unknown(Alerts, GoogleParts.IsOn(parts, GoogleParts.Alerts) ? Texts.T["google.sec.not-signed-in"] : PartOff(GoogleParts.Alerts));
        }

        var rows = alerts.Where(a => !string.Equals(a.Result, "CLOSED", StringComparison.OrdinalIgnoreCase)).OrderByDescending(a => a.Time)
            .Select(a => new CheckRow(a.TargetName.Length > 0 ? $"{a.Activity} · {a.TargetName}" : a.Activity, Texts.T.Format("google.sec.alert", Day(a.Time), a.Service),
                string.Equals(a.Category, "HIGH", StringComparison.OrdinalIgnoreCase) ? CheckStatus.Problem : CheckStatus.Attention))
            .OrderByDescending(r => r.Status).ToList();
        return Result(Alerts, rows, Texts.T.Format("google.sec.alerts.ok", days));
    }

    /// <summary>
    /// Context-aware access: whether the edition has it, and whom it refused. Google has no API that says which apps it
    /// guards, so without a refusal the answer is "unknown", never a guess.
    /// </summary>
    public static SecurityCheck ContextAwareAccess(IReadOnlyList<GoogleAccessDenied>? denied, IReadOnlyList<GoogleLicence> licences, int days)
    {
        if (licences.Count > 0 && !licences.Any(l => GoogleEditions.OfLicence(l)?.ContextAwareAccess == true))
        {
            var sku = GoogleEditions.Of(licences).SkuName;
            return Unknown(ContextAware, Texts.T.Format("google.sec.caa.no-licence", sku.Length > 0 ? sku : Texts.T["word.unknown"]));
        }

        if (denied is null)
        {
            return Unknown(ContextAware, Texts.T["google.sec.not-signed-in"]);
        }

        if (denied.Count == 0)
        {
            return Unknown(ContextAware, Texts.T.Format("google.sec.caa.nothing", days) + (licences.Count == 0 ? " " + Texts.T["google.sec.caa.edition-unknown"] : string.Empty));
        }

        var rows = denied.GroupBy(x => x.User, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count())
            .Select(g => new CheckRow(g.Key, Texts.T.Format("google.sec.caa.denied", g.Count(), string.Join(", ", g.Select(x => x.App).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5))), CheckStatus.Ok))
            .ToList();
        return new SecurityCheck(ContextAware, Title(ContextAware), CheckStatus.Ok, Texts.T.Format("google.sec.caa.works", denied.Count, days), rows);
    }
}
