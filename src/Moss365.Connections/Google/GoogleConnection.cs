using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Core.Inventory;
using Moss365.Core.Localization;

namespace Moss365.Connections.Google;

/// <summary>An error of a Google API: the status and Google's message (never the request or the token).</summary>
public sealed class GoogleError(HttpStatusCode status, string message, ApiOff? off = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>The API is not turned on in the project of the OAuth client, or null.</summary>
    public ApiOff? Off { get; } = off;
}

/// <summary>An API that is off: which one, in which project (its number or id), and where to turn it on.</summary>
public sealed partial record ApiOff(string Api, string Project)
{
    // Only these characters go from the answer of Google into the link
    [System.Text.RegularExpressions.GeneratedRegex(@"project[s/= ]+([a-z0-9][a-z0-9-]{4,29})", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex InProject();

    public string Link => $"https://console.developers.google.com/apis/api/{Api}/overview{(Project.Length > 0 ? "?project=" + Project : string.Empty)}";

    /// <summary>Whether the answer says that the API is off. Google names the service by its host, except for two.</summary>
    public static ApiOff? In(string url, string text)
    {
        if (!text.Contains("has not been used in project", StringComparison.OrdinalIgnoreCase) && !text.Contains("SERVICE_DISABLED", StringComparison.Ordinal)
            && !text.Contains("accessNotConfigured", StringComparison.OrdinalIgnoreCase) && !text.Contains("it is disabled", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var api = new Uri(url).Host switch
        {
            "www.googleapis.com" => "groupssettings.googleapis.com",
            "storage.googleapis.com" => "storage-api.googleapis.com",
            var host => host,
        };
        return new ApiOff(api, InProject().Match(text) is { Success: true } m ? m.Groups[1].Value : string.Empty);
    }
}

/// <summary>
/// Reading Google Workspace through the Admin SDK Directory API (G1): users (projection full), organisational units and
/// groups, with paging (nextPageToken) and one retry on 429/503.
/// </summary>
public sealed partial class GoogleConnection : IGoogleConnection, IExecutor
{
    internal const string Directory = "https://admin.googleapis.com/admin/directory/v1";

    internal const string Reports = "https://admin.googleapis.com/admin/reports/v1";
    internal const string Licensing = "https://licensing.googleapis.com/apps/licensing/v1";
    internal const string GroupsSettings = "https://www.googleapis.com/groups/v1/groups";
    internal const string AlertCenter = "https://alertcenter.googleapis.com/v1beta1";

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly Func<string?> _signedInAs;
    private readonly IReadOnlyList<string> _parts;
    private readonly string _domain;

    public GoogleConnection(HttpClient http, Func<CancellationToken, Task<string>> token, Func<string?>? signedInAs = null,
        IReadOnlyList<string>? parts = null, string domain = "")
    {
        _http = http;
        _token = token;
        _signedInAs = signedInAs ?? (() => null);
        _parts = parts ?? Array.Empty<string>();
        _domain = domain.Trim();
    }

    private bool PartOn(string part) => Core.Setup.GoogleParts.IsOn(_parts, part);

    /// <summary>The check of the own project (G1): the sign-in, then one small question per API Moss365 uses (a part only
    /// when it is on), each with what to do when it does not work.</summary>
    public async Task<IReadOnlyList<GoogleCheck>> CheckAsync(CancellationToken cancel)
    {
        var checks = new List<GoogleCheck>();
        try
        {
            await _token(cancel);
            checks.Add(new GoogleCheck(Texts.T["google.check.sign-in"], true, SignedInAs));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            checks.Add(new GoogleCheck(Texts.T["google.check.sign-in"], false, ex.Message));
            return checks;
        }

        var probes = new List<(string Name, string Url, string Api)>
        {
            (Texts.T["google.read.users"], $"{Directory}/users?customer=my_customer&maxResults=1", "admin.googleapis.com"),
            (Texts.T["google.read.org-units"], $"{Directory}/customer/my_customer/orgunits?type=children", "admin.googleapis.com"),
            (Texts.T["google.read.groups"], $"{Directory}/groups?customer=my_customer&maxResults=1", "admin.googleapis.com"),
            (Texts.T["google.read.resources"], $"{Directory}/customer/my_customer/resources/calendars?maxResults=1", "admin.googleapis.com"),
            (Texts.T["google.read.roles"], $"{Directory}/customer/my_customer/roles?maxResults=1", "admin.googleapis.com"),
            (Texts.T["google.read.logs"], $"{Reports}/activity/users/all/applications/login?maxResults=1", "admin.googleapis.com"),
        };
        if (PartOn(Core.Setup.GoogleParts.Licences))
        {
            probes.Add((Texts.T["google.read.licences"], $"{Licensing}/product/Google-Apps/users?customerId={Uri.EscapeDataString(_domain)}&maxResults=1", "licensing.googleapis.com"));
        }

        if (PartOn(Core.Setup.GoogleParts.DataTransfer))
        {
            probes.Add((Texts.T["setup.part.google-data-transfer"], $"{DataTransfer}/applications?maxResults=1", "admin.googleapis.com"));
        }

        if (PartOn(Core.Setup.GoogleParts.Vault))
        {
            probes.Add((Texts.T["setup.part.google-vault"], $"{Vault}/matters?pageSize=1", "vault.googleapis.com"));
        }

        if (PartOn(Core.Setup.GoogleParts.Policies))
        {
            probes.Add((Texts.T["setup.part.google-policies"], $"{CloudIdentity}/policies?pageSize=1", "cloudidentity.googleapis.com"));
        }

        if (PartOn(Core.Setup.GoogleParts.Devices))
        {
            probes.Add((Texts.T["google.read.mobile"], $"{Directory}/customer/my_customer/devices/mobile?maxResults=1", "admin.googleapis.com"));
            probes.Add((Texts.T["google.read.chromeos"], $"{Directory}/customer/my_customer/devices/chromeos?maxResults=1", "admin.googleapis.com"));
        }

        if (PartOn(Core.Setup.GoogleParts.Usage))
        {
            probes.Add((Texts.T["setup.part.google-usage"], $"{UsageUrl(UsageDay(4))}&maxResults=1", "admin.googleapis.com"));
        }

        foreach (var (name, url, api) in probes)
        {
            try
            {
                await GetAsync(url, cancel);
                checks.Add(new GoogleCheck(name, true));
            }
            catch (GoogleError ex)
            {
                checks.Add(new GoogleCheck(name, false, Advice(ex, api), Link: ex.Off?.Link));
            }
        }

        // Through the service account, on behalf of the administrator who signed in: the Gmail settings (G2), the computers
        // with endpoint verification (G4) and the alerts, each with its own scope in the domain-wide delegation
        async Task ServiceAccountAsync(string name, Func<string, CancellationToken, Task<string>>? tokens, Func<string, string> url, string api)
        {
            if (tokens is null)
            {
                checks.Add(new GoogleCheck(name, false, Texts.T["gmail.no-service-account"], ServiceAccount: true));
                return;
            }

            if (SignedInAs is not { Length: > 0 } admin)
            {
                return;
            }

            try
            {
                await SendAsync(HttpMethod.Get, url(admin), null, cancel, c => tokens(admin, c));
                checks.Add(new GoogleCheck(name, true, ServiceAccount: true));
            }
            catch (GoogleError ex)
            {
                checks.Add(new GoogleCheck(name, false, Advice(ex, api), ServiceAccount: true, Link: ex.Off?.Link));
            }
            catch (InvalidOperationException ex)
            {
                checks.Add(new GoogleCheck(name, false, ex.Message, ServiceAccount: true));
            }
        }

        if (PartOn(Core.Setup.GoogleParts.GmailSettings))
        {
            await ServiceAccountAsync(Texts.T["gmail.check"], GmailToken, admin => $"{Gmail}/{Key(admin)}/settings/autoForwarding", "gmail.googleapis.com");
        }

        if (PartOn(Core.Setup.GoogleParts.Alerts))
        {
            await ServiceAccountAsync(Texts.T["google.read.alerts"], AlertToken, _ => $"{AlertCenter}/alerts?pageSize=1", "alertcenter.googleapis.com");
        }

        // The phones and ChromeOS also work without the service account, so without one this is not a fault
        if (PartOn(Core.Setup.GoogleParts.Devices) && DeviceToken is not null)
        {
            await ServiceAccountAsync(Texts.T["google.read.computers"], DeviceToken,
                _ => $"{CloudIdentity}/devices?customer={Uri.EscapeDataString("customers/my_customer")}&view=USER_ASSIGNED_DEVICES&pageSize=1", "cloudidentity.googleapis.com");
        }

        return checks;
    }

    /// <summary>What to do about an error of the check: the API off in the project, a scope not granted, or no
    /// administrator.</summary>
    internal static string Advice(GoogleError ex, string api)
    {
        var m = ex.Message;
        if (ex.Off is not null)
        {
            return Texts.T.Format("google.check.api-off", api);
        }

        if (m.Contains("insufficient", StringComparison.OrdinalIgnoreCase) && m.Contains("scope", StringComparison.OrdinalIgnoreCase))
        {
            return Texts.T["google.check.scope"];
        }

        return ex.Status == HttpStatusCode.Forbidden ? Texts.T["google.check.not-admin"] : m;
    }

    public string? SignedInAs => _signedInAs();

    public async Task<GoogleData> ReadAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report(Texts.T["google.read.users"]);
        var users = (await AllAsync($"{Directory}/users?customer=my_customer&projection=full&maxResults=500&orderBy=email", "users", cancel)).Select(ToUser).ToList();
        progress?.Report(Texts.T["google.read.org-units"]);
        var root = await GetAsync($"{Directory}/customer/my_customer/orgunits?type=all", cancel);
        var unitItems = Items(root, "organizationUnits").ToList();
        var units = unitItems.Select(ToOrgUnit).ToList();
        progress?.Report(Texts.T["google.read.groups"]);
        var groups = (await AllAsync($"{Directory}/groups?customer=my_customer&maxResults=200", "groups", cancel)).Select(ToGroup).ToList();
        if (PartOn(Core.Setup.GoogleParts.GroupSettings))
        {
            progress?.Report(Texts.T["google.read.group-settings"]);
            groups = await WithSettingsAsync(groups, progress, cancel);
        }

        // Resources and admin roles: each on its own, so that a missing right leaves the rest (null = not read)
        IReadOnlyList<GoogleResource>? resources = null;
        IReadOnlyList<GoogleRoleAssignment>? roles = null;
        try
        {
            progress?.Report(Texts.T["google.read.resources"]);
            resources = (await AllAsync($"{Directory}/customer/my_customer/resources/calendars?maxResults=500", "items", cancel)).Select(ToResource).ToList();
        }
        catch (GoogleError ex)
        {
            progress?.Report(Texts.T.Format("google.read.part-failed", Texts.T["google.read.resources"], ex.Message));
        }

        try
        {
            progress?.Report(Texts.T["google.read.roles"]);
            var definitions = (await AllAsync($"{Directory}/customer/my_customer/roles?maxResults=100", "items", cancel))
                .ToDictionary(r => S(r, "roleId"), r => (Name: S(r, "roleName"), Super: B(r, "isSuperAdminRole")));
            var unitPaths = unitItems.Where(u => S(u, "orgUnitId").Length > 0).ToDictionary(u => S(u, "orgUnitId"), u => S(u, "orgUnitPath"));
            roles = (await AllAsync($"{Directory}/customer/my_customer/roleassignments?maxResults=200", "items", cancel))
                .Select(a => ToRoleAssignment(a, definitions, unitPaths)).Where(a => a is not null).Select(a => a!).ToList();
        }
        catch (GoogleError ex)
        {
            progress?.Report(Texts.T.Format("google.read.part-failed", Texts.T["google.read.roles"], ex.Message));
        }

        // Licences only with their part (U40): its scope can also assign them
        IReadOnlyList<GoogleLicence>? licences = null;
        if (PartOn(Core.Setup.GoogleParts.Licences))
        {
            progress?.Report(Texts.T["google.read.licences"]);
            licences = await LicencesAsync(progress, cancel);
        }

        progress?.Report(Texts.T.Format("google.read.done", users.Count, groups.Count, units.Count));
        return new GoogleData(users, groups, units, resources, roles, licences);
    }

    /// <summary>The licences per product; a product the customer does not have is skipped, and when none can be read the
    /// licences are not read (null).</summary>
    private async Task<IReadOnlyList<GoogleLicence>?> LicencesAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        var output = new List<GoogleLicence>();
        var anyRead = false;
        string? last = null;
        foreach (var product in Core.Google.GoogleEditions.Products)
        {
            try
            {
                output.AddRange((await AllAsync($"{Licensing}/product/{product}/users?customerId={Uri.EscapeDataString(_domain)}&maxResults=1000", "items", cancel))
                    .Select(ToLicence).Where(l => l.UserEmail.Length > 0));
                anyRead = true;
            }
            catch (GoogleError ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                // The customer has no subscription of this product
                anyRead = true;
            }
            catch (GoogleError ex)
            {
                last = ex.Message;
            }
        }

        if (!anyRead)
        {
            progress?.Report(Texts.T.Format("google.read.part-failed", Texts.T["google.read.licences"], last ?? string.Empty));
            return null;
        }

        return output;
    }

    /// <summary>The settings of every group (one question per group); a group whose settings cannot be read keeps none.</summary>
    private async Task<List<GoogleGroup>> WithSettingsAsync(List<GoogleGroup> groups, IProgress<string>? progress, CancellationToken cancel)
    {
        var output = new List<GoogleGroup>(groups.Count);
        string? failed = null;
        foreach (var g in groups)
        {
            try
            {
                output.Add(WithSettings(g, await GetAsync($"{GroupsSettings}/{Uri.EscapeDataString(g.Email)}?alt=json", cancel)));
            }
            catch (GoogleError ex)
            {
                failed ??= ex.Message;
                output.Add(g);
            }
        }

        if (failed is not null)
        {
            progress?.Report(Texts.T.Format("google.read.part-failed", Texts.T["google.read.group-settings"], failed));
        }

        return output;
    }

    internal static GoogleGroup WithSettings(GoogleGroup g, JsonElement s) => g with
    {
        WhoCanJoin = S(s, "whoCanJoin"),
        WhoCanPost = S(s, "whoCanPostMessage"),
        WhoCanViewMembership = S(s, "whoCanViewMembership"),
        WhoCanView = S(s, "whoCanViewGroup"),
        // A text "true" or "false" in this API
        AllowExternalMembers = S(s, "allowExternalMembers") is { Length: > 0 } x ? string.Equals(x, "true", StringComparison.OrdinalIgnoreCase) : null,
    };

    /// <summary>Tokens of the service account for the alerts, on behalf of an administrator: Google does not give them to a
    /// sign-in.</summary>
    internal Func<string, CancellationToken, Task<string>>? AlertToken { get; init; }

    public async Task<IReadOnlyList<Core.Security.AuditEvent>> ReadAlertsAsync(DateTimeOffset since, int max, CancellationToken cancel)
    {
        if (AlertToken is not { } tokens)
        {
            throw new InvalidOperationException(Texts.T["google.alerts.no-service-account"]);
        }

        // Who signed in is known only after the sign-in
        await _token(cancel);
        var admin = SignedInAs is { Length: > 0 } who ? who : throw new InvalidOperationException(Texts.T["google.sign-in-needed"]);
        var at = since.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var filter = Uri.EscapeDataString($"createTime >= \"{at}\"");
        return (await AllAsync($"{AlertCenter}/alerts?pageSize=100&filter={filter}", "alerts", cancel, max, c => tokens(admin, c))).Select(ToAlert).ToList();
    }

    /// <summary>An alert as an audit line: the type, the severity, the source, the address it is about, the status.</summary>
    internal static Core.Security.AuditEvent ToAlert(JsonElement a)
    {
        var meta = a.TryGetProperty("metadata", out var m) ? m : default;
        var data = a.TryGetProperty("data", out var d) ? d : default;
        var about = S(data, "email") is { Length: > 0 } email ? email
            : Items(data, "loginDetails").Select(l => S(l, "email")).FirstOrDefault(e => e.Length > 0) ?? S(data, "actorEmail");
        var time = DateTimeOffset.TryParse(S(a, "createTime"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;
        return new Core.Security.AuditEvent(S(a, "alertId"), time, S(a, "type"), S(meta, "severity"), S(a, "source"), string.Empty, string.Empty, about, S(meta, "status"));
    }

    internal static GoogleLicence ToLicence(JsonElement l) => new(S(l, "userId"), S(l, "productId"), S(l, "skuId"), S(l, "skuName"));


    public async Task<GoogleLogs> ReadLogsAsync(DateTimeOffset loginsSince, DateTimeOffset adminSince, int max, CancellationToken cancel)
    {
        string Since(DateTimeOffset t) => Uri.EscapeDataString(t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        var logins = (await AllAsync($"{Reports}/activity/users/all/applications/login?startTime={Since(loginsSince)}&maxResults=1000", "items", cancel, max))
            .SelectMany(ToLogins).ToList();
        var admin = (await AllAsync($"{Reports}/activity/users/all/applications/admin?startTime={Since(adminSince)}&maxResults=1000", "items", cancel, max))
            .SelectMany(ToAdminEvents).ToList();
        return new GoogleLogs(logins, admin);
    }

    /// <summary>The logins of one activity (one per event): a failure has error code 1, a suspicious login risk "high";
    /// the id is the unique qualifier of Google with the event, so a line is never kept twice.</summary>
    internal static IEnumerable<SignInEvent> ToLogins(JsonElement a)
    {
        var id = a.TryGetProperty("id", out var i) ? i : default;
        var actor = a.TryGetProperty("actor", out var ac) ? ac : default;
        var time = DateTimeOffset.TryParse(S(id, "time"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;
        var n = 0;
        foreach (var e in Items(a, "events"))
        {
            var name = S(e, "name");
            var suspicious = name.StartsWith("suspicious_", StringComparison.Ordinal) || Parameters(e).Any(p => p.Name == "is_suspicious" && p.Value == "true");
            var failed = name is "login_failure" || name.StartsWith("account_disabled", StringComparison.Ordinal);
            yield return new SignInEvent(
                time, S(actor, "profileId"), S(actor, "email"), string.Empty, "Google", S(a, "ipAddress"), string.Empty,
                failed ? 1 : 0, failed || suspicious ? name : string.Empty,
                Parameters(e).FirstOrDefault(p => p.Name == "login_type").Value ?? string.Empty,
                Id: $"{S(id, "uniqueQualifier")}:{n++}", Risk: suspicious ? "high" : string.Empty);
        }
    }

    /// <summary>The admin activities of one item, as audit lines (who, what, on which user or group).</summary>
    internal static IEnumerable<Core.Security.AuditEvent> ToAdminEvents(JsonElement a)
    {
        var id = a.TryGetProperty("id", out var i) ? i : default;
        var actor = a.TryGetProperty("actor", out var ac) ? ac : default;
        var time = DateTimeOffset.TryParse(S(id, "time"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;
        var n = 0;
        foreach (var e in Items(a, "events"))
        {
            var parameters = Parameters(e).ToList();
            var target = parameters.FirstOrDefault(p => p.Name is "USER_EMAIL" or "GROUP_EMAIL" or "ORG_UNIT_NAME" or "DEVICE_ID").Value ?? string.Empty;
            yield return new Core.Security.AuditEvent($"{S(id, "uniqueQualifier")}:{n++}", time, S(e, "name"), S(e, "type"), "Google Admin", S(actor, "email"),
                string.Empty, target, string.Empty);
        }
    }

    private static IEnumerable<(string Name, string? Value)> Parameters(JsonElement e)
        => Items(e, "parameters").Select(p => (S(p, "name"), p.TryGetProperty("value", out var v) ? v.GetString()
            : p.TryGetProperty("boolValue", out var b) ? (b.ValueKind == JsonValueKind.True ? "true" : "false")
            : p.TryGetProperty("multiValue", out var m) && m.ValueKind == JsonValueKind.Array ? string.Join(", ", m.EnumerateArray().Select(x => x.GetString())) : null));

    /// <summary>All items of a list across its pages (at most <paramref name="max"/>).</summary>
    internal async Task<List<JsonElement>> AllAsync(string url, string property, CancellationToken cancel, int max = int.MaxValue,
        Func<CancellationToken, Task<string>>? token = null)
    {
        var output = new List<JsonElement>();
        string? page = null;
        do
        {
            var answer = await SendAsync(HttpMethod.Get, page is null ? url : $"{url}&pageToken={Uri.EscapeDataString(page)}", null, cancel, token);
            output.AddRange(Items(answer, property));
            page = answer.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        }
        while (!string.IsNullOrEmpty(page) && output.Count < max);

        return output.Count > max ? output.Take(max).ToList() : output;
    }

    private Task<JsonElement> GetAsync(string url, CancellationToken cancel) => SendAsync(HttpMethod.Get, url, null, cancel);

    /// <summary>A request with the token of the sign-in (or another, for Gmail), one retry on 429/503; an empty answer
    /// is an empty object.</summary>
    private async Task<JsonElement> SendAsync(HttpMethod method, string url, object? body, CancellationToken cancel, Func<CancellationToken, Task<string>>? token = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await (token ?? _token)(cancel));
            if (body is not null)
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
            }

            using var answer = await _http.SendAsync(request, cancel);
            var text = await answer.Content.ReadAsStringAsync(cancel);
            if (answer.IsSuccessStatusCode)
            {
                using var json = JsonDocument.Parse(text.Trim().Length == 0 ? "{}" : text);
                return json.RootElement.Clone();
            }

            if (attempt == 0 && answer.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancel);
                continue;
            }

            throw Error(answer.StatusCode, url, text);
        }
    }

    /// <summary>The error of an answer: an API that is off in a sentence with the page to turn it on, else Google's own
    /// message.</summary>
    internal static GoogleError Error(HttpStatusCode status, string url, string text)
        => ApiOff.In(url, text) is { } off
            ? new GoogleError(status, Texts.T.Format("google.api-off", off.Api, off.Project.Length > 0 ? off.Project : "?", off.Link), off)
            : new GoogleError(status, Message(status, text));

    /// <summary>Google's message, with a hint for the usual cause (403: not an administrator).</summary>
    internal static string Message(HttpStatusCode status, string text)
    {
        string? message = null;
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m))
            {
                message = m.GetString();
            }
        }
        catch (JsonException)
        {
        }

        var hint = status == HttpStatusCode.Forbidden ? " " + Texts.T["google.forbidden"] : string.Empty;
        return $"{(int)status} {message ?? status.ToString()}{hint}";
    }

    internal static GoogleUser ToUser(JsonElement u)
    {
        var name = u.TryGetProperty("name", out var n) ? n : default;
        var organisations = Items(u, "organizations").ToList();
        var organisation = organisations.FirstOrDefault(o => B(o, "primary"));
        if (organisation.ValueKind == JsonValueKind.Undefined)
        {
            organisation = organisations.FirstOrDefault();
        }

        var lastLogin = S(u, "lastLoginTime");
        return new GoogleUser
        {
            Id = S(u, "id"),
            PrimaryEmail = S(u, "primaryEmail"),
            Aliases = Strings(u, "aliases"),
            Name = S(name, "fullName"),
            GivenName = S(name, "givenName"),
            FamilyName = S(name, "familyName"),
            Department = S(organisation, "department"),
            OrgUnitPath = S(u, "orgUnitPath") is { Length: > 0 } ou ? ou : "/",
            Suspended = B(u, "suspended"),
            Archived = B(u, "archived"),
            EmployeeId = Items(u, "externalIds").Where(x => S(x, "type") == "organization").Select(x => S(x, "value")).FirstOrDefault() ?? string.Empty,
            // Google gives 1970 for "never signed in"
            LastLogin = lastLogin.StartsWith("1970-", StringComparison.Ordinal) ? string.Empty : lastLogin,
            CreationTime = S(u, "creationTime"),
            IsAdmin = B(u, "isAdmin"),
            TwoStepEnrolled = B(u, "isEnrolledIn2Sv"),
            TwoStepEnforced = B(u, "isEnforcedIn2Sv"),
        };
    }

    internal static GoogleGroup ToGroup(JsonElement g) => new()
    {
        Id = S(g, "id"),
        Email = S(g, "email"),
        Name = S(g, "name"),
        Description = S(g, "description"),
        // A number as text in the Directory API
        CountMembers = int.TryParse(S(g, "directMembersCount"), out var n) ? n : 0,
        Aliases = Strings(g, "aliases"),
        AdminCreated = B(g, "adminCreated"),
    };

    internal static GoogleResource ToResource(JsonElement r) => new()
    {
        Id = S(r, "resourceId"),
        Email = S(r, "resourceEmail"),
        Name = S(r, "resourceName"),
        Type = S(r, "resourceType"),
        Category = S(r, "resourceCategory"),
        Capacity = r.TryGetProperty("capacity", out var c) && c.TryGetInt32(out var n) ? n : null,
        Building = S(r, "buildingId"),
        Floor = S(r, "floorName"),
        Description = S(r, "resourceDescription"),
    };

    /// <summary>An assignment to a user (a role given to a group is not one person: left out here); the scope as the
    /// path of the organisational unit.</summary>
    internal static GoogleRoleAssignment? ToRoleAssignment(JsonElement a, IReadOnlyDictionary<string, (string Name, bool Super)> roles, IReadOnlyDictionary<string, string> unitPaths)
    {
        if (S(a, "assigneeType") is { Length: > 0 } type && !string.Equals(type, "user", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var role = roles.TryGetValue(S(a, "roleId"), out var r) ? r : (Name: S(a, "roleId"), Super: false);
        var unit = S(a, "orgUnitId");
        return new GoogleRoleAssignment
        {
            UserId = S(a, "assignedTo"),
            Role = role.Name,
            SuperAdmin = role.Super,
            Scope = S(a, "scopeType") == "ORG_UNIT" ? (unitPaths.TryGetValue(unit, out var path) ? path : unit) : "CUSTOMER",
        };
    }

    internal static GoogleOrgUnit ToOrgUnit(JsonElement o) => new()
    {
        Path = S(o, "orgUnitPath"),
        Name = S(o, "name"),
        Description = S(o, "description"),
        ParentPath = S(o, "parentOrgUnitPath"),
    };

    private static IEnumerable<JsonElement> Items(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(x => x.Clone()) : Enumerable.Empty<JsonElement>();

    private static IReadOnlyList<string> Strings(JsonElement e, string name)
        => Items(e, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToList();

    private static string S(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            _ => string.Empty,
        } : string.Empty;

    private static bool B(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
