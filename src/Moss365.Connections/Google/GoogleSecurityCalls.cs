using System.Globalization;
using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Core.Devices;
using Moss365.Core.Google;
using Moss365.Core.Localization;
using Moss365.Core.Setup;

namespace Moss365.Connections.Google;

/// <summary>
/// What the security checks and the device list ask of Google (G4), only reading: the audit events of apps, forwarding and
/// context-aware access (Reports API), the settings of the Admin console (Policy API, part "Google settings") and the
/// devices (part "Google devices"). Nothing of it goes into a snapshot, except the devices.
/// </summary>
public sealed partial class GoogleConnection
{
    internal const string CloudIdentity = "https://cloudidentity.googleapis.com/v1";

    /// <summary>The settings of the Admin console that are asked: their groups, not every setting there is.</summary>
    internal const string PolicyFilter = @"setting.type.matches('^settings/(security|api_controls)\\..*$') || setting.type.matches('^settings/gmail\\.(auto_forwarding|spoofing_and_authentication)$') || setting.type.matches('^settings/drive_and_docs\\.external_sharing$')";

    /// <summary>Tokens of the service account for the devices with endpoint verification, on behalf of an administrator;
    /// apart from those of Gmail, so that a missing delegation of one leaves the other.</summary>
    internal Func<string, CancellationToken, Task<string>>? DeviceToken { get; init; }

    private static string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));

    private static DateTimeOffset Time(string text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;

    /// <summary>The events of one application of the Reports API: when, who, the name and the parameters.</summary>
    private async Task<IEnumerable<(DateTimeOffset Time, string User, string Name, IReadOnlyList<(string Name, string? Value)> Parameters)>> EventsAsync(
        string application, string? eventName, DateTimeOffset since, int max, CancellationToken cancel)
        => (await AllAsync($"{Reports}/activity/users/all/applications/{application}?startTime={At(since)}&maxResults=1000{(eventName is null ? string.Empty : $"&eventName={eventName}")}", "items", cancel, max))
            .SelectMany(a =>
            {
                var time = Time(S(a.TryGetProperty("id", out var i) ? i : default, "time"));
                var user = S(a.TryGetProperty("actor", out var ac) ? ac : default, "email");
                return Items(a, "events").Where(e => eventName is null || S(e, "name") == eventName)
                    .Select(e => (time, user, S(e, "name"), (IReadOnlyList<(string, string?)>)Parameters(e).ToList()));
            });

    private static string P(IReadOnlyList<(string Name, string? Value)> parameters, string name)
        => parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value ?? string.Empty;

    public async Task<IReadOnlyList<GoogleTokenEvent>?> ReadTokenEventsAsync(DateTimeOffset since, int max, CancellationToken cancel)
    {
        var output = new List<GoogleTokenEvent>();
        foreach (var name in new[] { "authorize", "revoke" })
        {
            output.AddRange((await EventsAsync("token", name, since, max, cancel)).Select(e => new GoogleTokenEvent(e.Time, e.User, P(e.Parameters, "client_id"), P(e.Parameters, "app_name"), name == "revoke",
                P(e.Parameters, "scope").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))));
        }

        return output;
    }

    public async Task<IReadOnlyList<GoogleForwardEvent>?> ReadForwardEventsAsync(DateTimeOffset since, int max, CancellationToken cancel)
        => (await EventsAsync("user_accounts", "email_forwarding_out_of_domain", since, max, cancel))
            .Select(e => new GoogleForwardEvent(e.Time, e.User, P(e.Parameters, "email_forwarding_destination_address"))).ToList();

    public async Task<IReadOnlyList<GoogleAccessDenied>?> ReadAccessDeniedAsync(DateTimeOffset since, int max, CancellationToken cancel)
        => (await EventsAsync("context_aware_access", "ACCESS_DENY_EVENT", since, max, cancel))
            .Select(e => new GoogleAccessDenied(e.Time, e.User, P(e.Parameters, "CAA_APPLICATION") is { Length: > 0 } app ? app : P(e.Parameters, "BLOCKED_API_ACCESS"))).ToList();

    /// <summary>Only where the mail of a user goes: forwarding and the filters (two questions instead of the six of the
    /// Gmail settings).</summary>
    public async Task<GoogleForwardNow?> ReadForwardNowAsync(string user, CancellationToken cancel)
    {
        if (GmailToken is not { } tokens)
        {
            return null;
        }

        Task<string> Token(CancellationToken c) => tokens(user, c);
        var forwarding = await SendAsync(HttpMethod.Get, $"{Gmail}/{Key(user)}/settings/autoForwarding", null, cancel, Token);
        var filters = await SendAsync(HttpMethod.Get, $"{Gmail}/{Key(user)}/settings/filters", null, cancel, Token);
        return new GoogleForwardNow(user, new GmailForwarding(B(forwarding, "enabled"), S(forwarding, "emailAddress"), S(forwarding, "disposition")),
            Items(filters, "filter").Select(ToFilter).ToList());
    }

    private static GmailFilter ToFilter(JsonElement f)
        => GmailPlans.Filter(S(f, "id"), f.TryGetProperty("criteria", out var c) ? c : default, f.TryGetProperty("action", out var a) ? a : default);

    // ------------------------------------------------------------------ the settings of the Admin console

    public async Task<IReadOnlyList<GooglePolicy>?> ReadPoliciesAsync(CancellationToken cancel)
    {
        if (!PartOn(GoogleParts.Policies))
        {
            return null;
        }

        var policies = await AllAsync($"{CloudIdentity}/policies?pageSize=100&filter={Uri.EscapeDataString(PolicyFilter)}", "policies", cancel);
        var units = UnitPaths(Items(await GetAsync($"{Directory}/customer/my_customer/orgunits?type=all", cancel), "organizationUnits"));
        return policies.Select(p => ToPolicy(p, units)).Where(p => p.Type.Length > 0).ToList();
    }

    /// <summary>The path per organisational unit; the root is not in the list of Google, only as the parent of others.</summary>
    internal static IReadOnlyDictionary<string, string> UnitPaths(IEnumerable<JsonElement> units)
    {
        var output = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in units)
        {
            output[UnitId(S(u, "orgUnitId"))] = S(u, "orgUnitPath");
            if (S(u, "parentOrgUnitPath") == "/")
            {
                output[UnitId(S(u, "parentOrgUnitId"))] = "/";
            }
        }

        return output;
    }

    /// <summary>The Directory API writes "id:03ph8a2z", the Policy API "orgUnits/03ph8a2z".</summary>
    private static string UnitId(string id) => id.StartsWith("id:", StringComparison.Ordinal) ? id[3..] : id.StartsWith("orgUnits/", StringComparison.Ordinal) ? id[9..] : id;

    /// <summary>A setting with its values under the names in lower case and without underscores: Google writes them in both
    /// ways.</summary>
    internal static GooglePolicy ToPolicy(JsonElement p, IReadOnlyDictionary<string, string> unitPaths)
    {
        var query = p.TryGetProperty("policyQuery", out var q) ? q : default;
        var setting = p.TryGetProperty("setting", out var s) ? s : default;
        var type = S(setting, "type");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (setting.ValueKind == JsonValueKind.Object && setting.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object)
        {
            foreach (var x in v.EnumerateObject())
            {
                values[x.Name.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant()] = x.Value.ValueKind switch
                {
                    JsonValueKind.String => x.Value.GetString() ?? string.Empty,
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Null => string.Empty,
                    _ => x.Value.GetRawText(),
                };
            }
        }

        var unit = UnitId(S(query, "orgUnit"));
        // An unknown unit is the root of a domain without other units
        var where = S(query, "group") is { Length: > 0 } group ? group : unit.Length == 0 ? "/" : unitPaths.TryGetValue(unit, out var path) ? path : unitPaths.Count == 0 ? "/" : unit;
        return new GooglePolicy(type.StartsWith("settings/", StringComparison.Ordinal) ? type["settings/".Length..] : type, where, S(p, "type") == "SYSTEM",
            double.TryParse(S(query, "sortOrder"), NumberStyles.Float, CultureInfo.InvariantCulture, out var order) ? order : 0, values);
    }

    // ------------------------------------------------------------------ devices

    /// <summary>
    /// The devices (part "Google devices"): phones and ChromeOS with the sign-in; the computers with endpoint verification
    /// only through the service account, because Google gives them to nobody else. Each source on its own: what cannot be
    /// read is said, the rest stays.
    /// </summary>
    public async Task<GoogleDevicesReading?> ReadDevicesAsync(IProgress<string>? progress, CancellationToken cancel)
    {
        if (!PartOn(GoogleParts.Devices))
        {
            return null;
        }

        var output = new List<GoogleDevice>();
        var notes = new List<string>();
        var read = 0;
        Exception? first = null;
        async Task Source(string name, Func<Task<IEnumerable<GoogleDevice>>> devices)
        {
            progress?.Report(name);
            try
            {
                output.AddRange(await devices());
                read++;
            }
            catch (Exception ex) when (ex is GoogleError or InvalidOperationException)
            {
                first ??= ex;
                notes.Add(Texts.T.Format("google.read.part-failed", name, ex.Message));
            }
        }

        await Source(Texts.T["google.read.mobile"], async () =>
            (await AllAsync($"{Directory}/customer/my_customer/devices/mobile?maxResults=100&projection=FULL", "mobiledevices", cancel)).Select(ToMobile));
        await Source(Texts.T["google.read.chromeos"], async () =>
            (await AllAsync($"{Directory}/customer/my_customer/devices/chromeos?maxResults=200&projection=FULL", "chromeosdevices", cancel)).Select(ToChromeOs));
        if (DeviceToken is { } tokens && SignedInAs is { Length: > 0 } admin)
        {
            await Source(Texts.T["google.read.computers"], async () =>
                (await AllAsync($"{CloudIdentity}/devices?customer={Uri.EscapeDataString("customers/my_customer")}&view=USER_ASSIGNED_DEVICES&pageSize=100", "devices", cancel, token: c => tokens(admin, c)))
                .Where(d => S(d, "deviceType") is "WINDOWS" or "MAC_OS" or "LINUX").Select(ToComputer));
        }
        else
        {
            notes.Add(Texts.T["google.devices.no-service-account"]);
        }

        // Nothing could be read at all: an error, never an empty list
        if (read == 0 && first is not null)
        {
            throw first;
        }

        return new GoogleDevicesReading(output, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    private static DateTimeOffset? When(string text) => Time(text) is { Year: > 1980 } t ? t : null;

    /// <summary>A name to show: the serial number after the model, because many devices have the same model.</summary>
    private static string DeviceName(string model, string serial, string id)
        => model.Length > 0 ? (serial.Length > 0 ? $"{model} ({serial})" : model) : serial.Length > 0 ? serial : id;

    internal static GoogleDevice ToMobile(JsonElement d)
    {
        // "Android 14" or "iOS 17.5": the version after the last space
        var os = S(d, "os");
        var cut = os.LastIndexOf(' ');
        var serial = S(d, "serialNumber");
        var model = S(d, "model");
        var name = Strings(d, "name").FirstOrDefault() ?? string.Empty;
        return new GoogleDevice(S(d, "resourceId"), GoogleDeviceKind.Mobile, DeviceName(model, name.Length > 0 ? name : serial, S(d, "deviceId")), Strings(d, "email").FirstOrDefault() ?? string.Empty,
            cut > 0 ? os[..cut] : os.Length > 0 ? os : S(d, "type"), cut > 0 ? os[(cut + 1)..] : string.Empty, S(d, "status"), When(S(d, "lastSync")))
        {
            Serial = serial,
            Model = model,
            Encrypted = S(d, "encryptionStatus") is { Length: > 0 } e ? e.ToUpperInvariant() switch { "ENCRYPTED" or "ACTIVE" => true, "NOT_ENCRYPTED" or "INACTIVE" or "UNENCRYPTED" => false, _ => null } : null,
            // "Undetected" or "No compromise detected" is fine
            Compromised = S(d, "deviceCompromisedStatus") is { Length: > 0 } c && c.StartsWith("Compromised", StringComparison.OrdinalIgnoreCase),
        };
    }

    internal static GoogleDevice ToChromeOs(JsonElement d)
    {
        var serial = S(d, "serialNumber");
        var model = S(d, "model");
        return new GoogleDevice(S(d, "deviceId"), GoogleDeviceKind.ChromeOs, DeviceName(model, serial, S(d, "deviceId")),
            S(d, "annotatedUser") is { Length: > 0 } user ? user : Items(d, "recentUsers").Select(u => S(u, "email")).FirstOrDefault(e => e.Length > 0) ?? string.Empty,
            "ChromeOS", S(d, "osVersion"), S(d, "status"), When(S(d, "lastSync")))
        {
            Serial = serial,
            Model = model,
            Company = true,
            UpdatesUntil = Day(S(d, "autoUpdateThrough")) ?? Day(S(d, "autoUpdateExpiration")),
        };
    }

    /// <summary>A day of Google: a date, a moment, or milliseconds since 1970 as text.</summary>
    private static DateOnly? Day(string text)
        => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms > 0
            ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime)
            : When(text) is { } t ? DateOnly.FromDateTime(t.UtcDateTime) : null;

    internal static GoogleDevice ToComputer(JsonElement d)
    {
        var serial = S(d, "serialNumber");
        var model = S(d, "model");
        var version = S(d, "osVersion");
        return new GoogleDevice(S(d, "name"), GoogleDeviceKind.Computer, S(d, "hostname") is { Length: > 0 } host ? host : DeviceName(model, serial, S(d, "name")), string.Empty,
            S(d, "deviceType") switch { "WINDOWS" => "Windows", "MAC_OS" => "macOS", _ => "Linux" }, version, S(d, "managementState"), When(S(d, "lastSyncTime")))
        {
            Serial = serial,
            Model = model,
            Company = S(d, "ownerType") switch { "COMPANY" => true, "BYOD" => false, _ => null },
            Encrypted = S(d, "encryptionState") switch { "ENCRYPTED" => true, "NOT_ENCRYPTED" => false, _ => null },
            Compromised = S(d, "compromisedState") == "COMPROMISED",
        };
    }
}
