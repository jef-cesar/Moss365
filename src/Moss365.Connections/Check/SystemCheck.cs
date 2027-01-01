using Moss365.Core.Localization;
using System.Net.Sockets;
using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Connections.Exchange;
using Moss365.Core.Setup;
using Moss365.Core.Storage;

namespace Moss365.Connections.Check;

/// <summary>Checks this PC: PowerShell, the modules for the app and the scripts, the Google Cloud CLI, and whether AD,
/// Microsoft 365 and Google can be reached. Only what the systems of the tenant need.</summary>
public sealed class SystemCheck : ISystemCheck
{
    /// <summary>From this version on Connect-ExchangeOnline can use the token of the app (-AccessToken).</summary>
    public static readonly Version MinimumExchange = new(3, 1);

    /// <summary>The module that signs in for a tenant without an app registration (U42). From this version on, Windows
    /// signs in through WAM as it does now.</summary>
    public const string GraphModule = "Microsoft.Graph.Authentication";
    public static readonly Version MinimumGraph = new(2, 34);

    private readonly Func<string, IPowerShellStarter> _starter;
    private readonly Func<IReadOnlyList<(string Name, string FilePath)>> _powerShells;
    private readonly Func<string, int, CancellationToken, Task<bool>> _reachable;
    private readonly string _workFolder;
    private readonly Func<CancellationToken, Task<DateTimeOffset?>>? _serverTime;
    private readonly Func<CancellationToken, Task<GcloudState>> _gcloud;
    private readonly Func<string, CancellationToken, Task<string>> _installComponent;

    /// <summary>Components outside PowerShell that the app installs itself (after confirmation).</summary>
    public const string PowerShell7 = "PowerShell7";
    public const string Rsat = "RSAT";
    public const string GoogleCloudCli = GoogleSetup.CliModule;

    public SystemCheck(
        Func<string, IPowerShellStarter>? starter = null,
        Func<IReadOnlyList<(string Name, string FilePath)>>? powerShells = null,
        Func<string, int, CancellationToken, Task<bool>>? reachable = null,
        string? workFolder = null,
        Func<CancellationToken, Task<DateTimeOffset?>>? serverTime = null,
        Func<string, CancellationToken, Task<string>>? installComponent = null,
        Func<CancellationToken, Task<GcloudState>>? gcloud = null)
    {
        _starter = starter ?? (path => new PowerShellProcess(path));
        _powerShells = powerShells ?? PowerShellProcess.Available;
        _reachable = reachable ?? Reachable;
        _workFolder = workFolder ?? Path.Combine(Path.GetTempPath(), "Moss365");
        _serverTime = serverTime;
        _gcloud = gcloud ?? (cancel => new Google.GcloudSetup(Google.GcloudSetup.ProcessAsync).ReadAsync(string.Empty, string.Empty, cancel));
        _installComponent = installComponent ?? ComponentInstaller.InstallAsync;
    }

    public sealed record ModuleVersion(string Name, string Version);

    public async Task<IReadOnlyList<CheckRule>> CheckAsync(ConnectionSettings settings, IProgress<string>? progress, CancellationToken cancel)
    {
        var rules = new List<CheckRule>();
        var (ad, microsoft, google) = (settings.Systems.HasAd(), settings.Systems.HasMicrosoft365(), settings.Systems.HasGoogle());
        var shells = _powerShells();
        if (shells.Count == 0)
        {
            rules.Add(microsoft
                ? new("PowerShell", "PowerShell", CheckStatus.Error, Texts.T["index.not-found"], Texts.T["code.system-check.without-powershell-exchange-does-not"])
                : new("PowerShell", "PowerShell", CheckStatus.Warning, Texts.T["index.not-found"], Texts.T["code.system-check.for-the-scripts"]));
        }

        // The app uses the first one (PowerShell 7 if present) for Exchange
        for (var i = 0; i < shells.Count; i++)
        {
            var (name, path) = shells[i];
            progress?.Report(Texts.T.Format("code.system-check.checking-modules", name));
            try
            {
                var (version, modules, _) = await RunScriptAsync(path, null, cancel);
                rules.Add(new(name, Texts.T["update-panel.version"], CheckStatus.Good, version, i == 0 && microsoft ? Texts.T["code.system-check.the-app-uses-this-powershell"] : Texts.T["code.system-check.for-the-scripts-if-you"]));
                rules.AddRange(Assess(name, path, appUsedThis: i == 0, modules, settings.GraphFilled && settings.MicrosoftSignIn == MicrosoftSignIn.PowerShell)
                    .Where(r => r.Section.StartsWith("ActiveDirectory", StringComparison.Ordinal) ? ad : microsoft));
            }
            catch (Exception ex)
            {
                rules.Add(new(name, Texts.T["word.start"], CheckStatus.Error, "mislukt", ex.Message));
            }
        }

        if (shells.Count > 0 && !shells.Any(s => s.Name == "PowerShell 7"))
        {
            rules.Add(new(Texts.T["code.system-check.this-pc"], "PowerShell 7", CheckStatus.Warning, Texts.T["code.system-check.not-installed"],
                Texts.T["code.system-check.recommended-for-exchange-and-the"],
                "winget install --id Microsoft.PowerShell --source winget", PowerShell7, "winget"));
        }

        progress?.Report(Texts.T["code.system-check.checking-the-clock"]);
        var (clock, host) = microsoft || !google ? ("Microsoft", "login.microsoftonline.com") : ("Google", "accounts.google.com");
        var serverTime = _serverTime is null ? await ServerTimeAsync(host, cancel) : await _serverTime(cancel);
        rules.Add(Clock(DateTimeOffset.UtcNow, serverTime, clock));

        progress?.Report(Texts.T["code.system-check.checking-the-network"]);
        if (settings.AdFilled)
        {
            var server = settings.AdServer.Trim();
            var ldaps = await _reachable(server, 636, cancel);
            var ldap = ldaps || await _reachable(server, 389, cancel);
            rules.Add(new(Texts.T["code.system-check.network"], Texts.T.Format("code.system-check.domain-controller", server), ldap ? CheckStatus.Good : CheckStatus.Error,
                ldaps ? Texts.T["code.system-check.reachable-port-636"] : ldap ? Texts.T["code.system-check.reachable-port-389"] : Texts.T["code.system-check.not-reachable"],
                ldap ? Texts.T["code.system-check.ad-through-ldap-signed-and"] : Texts.T["code.system-check.on-the-company-network-or"]));
        }
        else if (ad)
        {
            rules.Add(new(Texts.T["compare.settings"], Texts.T["connections.domain-controller"], CheckStatus.Warning, Texts.T["code.system-check.not-filled-in"], Texts.T["code.system-check.fill-it-in-on-the"]));
        }

        if (microsoft)
        {
            rules.AddRange(await HostsAsync(Texts.T["code.system-check.network"],
                new[] { ("login.microsoftonline.com", Texts.T["code.system-check.signing-in"]), ("graph.microsoft.com", "Entra"), ("outlook.office365.com", "Exchange Online") }, cancel));
            rules.Add(MicrosoftSettings(settings));
        }

        if (google)
        {
            progress?.Report(Texts.T["code.system-check.checking-google"]);
            rules.AddRange(await GoogleAsync(settings, cancel));
        }

        return rules;
    }

    /// <summary>Whether every host answers on port 443, all at once.</summary>
    private async Task<IReadOnlyList<CheckRule>> HostsAsync(string group, IReadOnlyList<(string Host, string What)> hosts, CancellationToken cancel)
        => await Task.WhenAll(hosts.Select(async h =>
        {
            var ok = await _reachable(h.Host, 443, cancel);
            return new CheckRule(group, h.Host, ok ? CheckStatus.Good : CheckStatus.Error, Texts.T[ok ? "code.system-check.reachable" : "code.system-check.not-reachable"],
                Texts.T.Format(ok ? "code.system-check.needed-for" : "code.system-check.needed-for-check-the-internet", h.What));
        }));

    /// <summary>The hosts of Google: signing in and the directory always, the others with their part.</summary>
    internal static IReadOnlyList<(string Host, string What)> GoogleHosts(IReadOnlyCollection<string> parts)
    {
        var hosts = new List<(string, string)>
        {
            ("accounts.google.com", Texts.T["code.system-check.signing-in"]),
            ("oauth2.googleapis.com", Texts.T["code.system-check.signing-in"]),
            ("admin.googleapis.com", Texts.T["code.system-check.google-directory"]),
        };
        foreach (var (host, part) in new[]
        {
            ("licensing.googleapis.com", GoogleParts.Licences), ("www.googleapis.com", GoogleParts.GroupSettings), ("alertcenter.googleapis.com", GoogleParts.Alerts),
            ("gmail.googleapis.com", GoogleParts.GmailSettings), ("vault.googleapis.com", GoogleParts.Vault), ("storage.googleapis.com", GoogleParts.Vault),
            ("cloudidentity.googleapis.com", GoogleParts.Policies), ("cloudidentity.googleapis.com", GoogleParts.Devices),
        })
        {
            if (GoogleParts.IsOn(parts, part) && !hosts.Any(h => h.Item1 == host))
            {
                hosts.Add((host, Texts.T[$"setup.part.{part}"]));
            }
        }

        return hosts;
    }

    /// <summary>Everything of Google Workspace: the Google Cloud CLI and who is signed in to it, the hosts, the settings and
    /// the key of the service account.</summary>
    private async Task<IReadOnlyList<CheckRule>> GoogleAsync(ConnectionSettings settings, CancellationToken cancel)
    {
        const string Group = "Google Workspace";
        const string Cli = "Google Cloud CLI";
        var rules = new List<CheckRule>();
        var g = await _gcloud(cancel);
        if (!g.Installed)
        {
            rules.Add(GoogleSetup.CliComponent(Group));
        }
        else if (g.Error is { } wrong)
        {
            rules.Add(new(Group, Cli, CheckStatus.Warning, Texts.T["code.system-check.no-answer"], Texts.T.Format("google-setup.cli.error", wrong)));
        }
        else
        {
            rules.Add(new(Group, Cli, CheckStatus.Good, g.Version ?? Texts.T["code.system-check.installed"], Texts.T["google-setup.cli.needed"]));

            // Once the project is set up, nobody has to stay signed in to gcloud
            rules.Add(g.Account is { } account
                ? new(Group, Texts.T["code.system-check.gcloud-account"], CheckStatus.Good, account, Texts.T["google-setup.cli.needed"])
                : new(Group, Texts.T["code.system-check.gcloud-account"], settings.GoogleFilled ? CheckStatus.Good : CheckStatus.Warning, Texts.T["code.system-check.nobody"],
                    Texts.T["google-setup.cli.needed"]));
        }

        rules.AddRange(await HostsAsync(Group, GoogleHosts(settings.GoogleParts), cancel));
        rules.Add(!settings.GoogleFilled || settings.GoogleClientSecret.Trim().Length == 0
            ? new(Group, Texts.T["google-setup.step.client"], CheckStatus.Warning, Texts.T["code.system-check.not-filled-in"], Texts.T["code.system-check.set-up-google"])
            : GoogleSetup.ValidClientId(settings.GoogleClientId)
                ? new(Group, Texts.T["google-setup.step.client"], CheckStatus.Good, Texts.T["code.system-check.filled-in"], Texts.T["code.system-check.google-check-project"])
                : new(Group, Texts.T["google-setup.step.client"], CheckStatus.Error, Texts.T["code.system-check.not-right"], Texts.T["google-setup.client.invalid"]));
        if (GoogleParts.NeedsServiceAccount(settings.GoogleParts))
        {
            rules.Add(settings.GmailKeyStore?.Load() is { Length: > 0 }
                ? new(Group, Texts.T["google-setup.key"], CheckStatus.Good, Texts.T["code.system-check.kept"], Texts.T["code.system-check.google-check-project"])
                : new(Group, Texts.T["google-setup.key"], CheckStatus.Warning, Texts.T["code.system-check.not-filled-in"], Texts.T["code.system-check.set-up-google"]));
        }

        return rules;
    }

    private static CheckRule MicrosoftSettings(ConnectionSettings settings)
        => settings.GraphFilled && settings.WithoutApp
            ? new(Texts.T["compare.settings"], Texts.T["microsoft-signin.title"], CheckStatus.Good, Texts.T[$"microsoft-signin.{settings.MicrosoftSignIn}"], Texts.T["microsoft-signin.no-profiles"])
            : settings.GraphFilled
            ? new(Texts.T["compare.settings"], Texts.T["setup.step.app"], CheckStatus.Good, Texts.T["code.system-check.tenant-id-and-client-id"], Texts.T["code.system-check.after-a-new-version-check"])
            : new(Texts.T["compare.settings"], Texts.T["setup.step.app"], CheckStatus.Warning, Texts.T["code.system-check.not-filled-in"], Texts.T["code.system-check.set-up-the-tenant-settings"]);

    public async Task<string> InstallAsync(string powerShell, string module, CancellationToken cancel)
    {
        if (module is PowerShell7 or Rsat or GoogleCloudCli)
        {
            return await _installComponent(module, cancel);
        }

        if (!_powerShells().Any(s => string.Equals(s.FilePath, powerShell, StringComparison.OrdinalIgnoreCase)))
        {
            return Texts.T["code.system-check.failed-unknown-powershell"];
        }

        var (_, _, installation) = await RunScriptAsync(powerShell, module, cancel);
        return installation ?? Texts.T["code.system-check.failed-no-answer"];
    }

    /// <summary>Which modules are fine, too old or missing; with a solution and (where possible)
    /// installation.</summary>
    internal static IEnumerable<CheckRule> Assess(string name, string path, bool appUsedThis, IReadOnlyList<ModuleVersion> modules, bool graphThroughPowerShell = false)
    {
        Version? V(string m) => Version.TryParse(modules.FirstOrDefault(x => x.Name == m)?.Version, out var v) ? v : null;

        var exo = V("ExchangeOnlineManagement");
        const string Exo = "ExchangeOnlineManagement";
        if (exo is null)
        {
            yield return new(name, Exo, appUsedThis ? CheckStatus.Error : CheckStatus.Warning, Texts.T["code.system-check.not-installed"],
                appUsedThis ? Texts.T["code.system-check.needed-for-rooms-shared-mailboxes"] : Texts.T["code.system-check.needed-if-you-run-export"],
                $"Install-Module {Exo} -Scope CurrentUser", Exo, path);
        }
        else if (exo < MinimumExchange)
        {
            yield return new(name, Exo, appUsedThis ? CheckStatus.Error : CheckStatus.Warning, exo.ToString(),
                Texts.T.Format("code.system-check.too-old-from-on-exchange", MinimumExchange), $"Install-Module {Exo} -Scope CurrentUser -Force", Exo, path);
        }
        else
        {
            yield return new(name, Exo, CheckStatus.Good, exo.ToString(), "Exchange Online.");
        }

        foreach (var g in new[] { "Microsoft.Graph.Authentication", "Microsoft.Graph.Applications", "Microsoft.Graph.Users", "Microsoft.Graph.Identity.SignIns" })
        {
            var v = V(g);
            if (graphThroughPowerShell && appUsedThis && g == GraphModule)
            {
                // U42: without an app registration everything of Entra goes through this module
                yield return v is null
                    ? new(name, g, CheckStatus.Error, Texts.T["code.system-check.not-installed"], Texts.T["graph-powershell.module-needed"], $"Install-Module {g} -Scope CurrentUser", g, path)
                    : v < MinimumGraph
                        ? new(name, g, CheckStatus.Error, v.ToString(), Texts.T.Format("graph-powershell.module-too-old", MinimumGraph), $"Install-Module {g} -Scope CurrentUser -Force", g, path)
                        : new(name, g, CheckStatus.Good, v.ToString(), Texts.T["graph-powershell.module-good"]);
                continue;
            }

            yield return v is null
                ? new(name, g, CheckStatus.Warning, Texts.T["code.system-check.not-installed"], Texts.T["code.system-check.needed-for-register-app-ps1"],
                    $"Install-Module {g} -Scope CurrentUser", g, path)
                : new(name, g, CheckStatus.Good, v.ToString(), Texts.T["code.system-check.for-the-scripts"]);
        }

        var ad = V("ActiveDirectory");
        yield return ad is null
            ? new(name, "ActiveDirectory (RSAT)", CheckStatus.Warning, Texts.T["code.system-check.not-installed"],
                Texts.T["code.system-check.needed-for-the-ad-part"],
                "Add-WindowsCapability -Online -Name 'Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0'  (als administrator)", Rsat, path)
            : new(name, "ActiveDirectory (RSAT)", CheckStatus.Good, ad.ToString(), Texts.T["code.system-check.for-the-ad-part-of"]);
    }

    private async Task<(string Version, IReadOnlyList<ModuleVersion> Modules, string? Installation)> RunScriptAsync(string path, string? install, CancellationToken cancel)
    {
        var script = await EmbeddedScript.PlaceAsync("Check.ps1", _workFolder, cancel);
        var output = Path.Combine(_workFolder, $"controle-{Guid.NewGuid():N}.json");
        try
        {
            var arguments = new List<string> { "-Uitvoer", output };
            if (install is not null)
            {
                arguments.AddRange(new[] { "-Installeer", install });
            }

            var (code, errors) = await _starter(path).StartAsync(script, arguments, null, cancel);
            if (!File.Exists(output))
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(errors) ? Texts.T.Format("code.system-check.powershell-stopped-with-code", code) : errors.Trim());
            }

            using var doc = JsonDocument.Parse((await File.ReadAllTextAsync(output, cancel)).TrimStart('﻿'));
            var root = doc.RootElement;
            string S(JsonElement e, string n) => e.TryGetProperty(n, out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() ?? string.Empty : string.Empty;
            var modules = root.TryGetProperty("Modules", out var m) && m.ValueKind == JsonValueKind.Array
                ? m.EnumerateArray().Select(x => new ModuleVersion(S(x, "Naam"), S(x, "Versie"))).ToList()
                : new List<ModuleVersion>();
            var installation = S(root, "Installatie");
            return ($"{S(root, "PowerShell")} ({S(root, "Editie")})", modules, installation.Length > 0 ? installation : null);
        }
        finally
        {
            if (File.Exists(output))
            {
                File.Delete(output);
            }
        }
    }

    /// <summary>Kerberos and the sign-in fail when the clock of the PC is more than five minutes off.</summary>
    internal static CheckRule Clock(DateTimeOffset now, DateTimeOffset? server, string with = "Microsoft")
    {
        if (server is not { } s)
        {
            return new(Texts.T["code.system-check.this-pc"], "Klok", CheckStatus.Warning, Texts.T["code.system-check.cannot-be-compared"], Texts.T.Format("code.system-check.microsoft-not-reachable-to-check", with));
        }

        var off = Math.Abs((now - s).TotalSeconds);
        var text = off < 60 ? "juist" : Texts.T.Format("code.system-check.min-difference", Math.Round(off / 60));
        return off switch
        {
            > 300 => new(Texts.T["code.system-check.this-pc"], "Klok", CheckStatus.Error, text, Texts.T.Format("code.system-check.more-than-5-minutes-difference", with)),
            > 60 => new(Texts.T["code.system-check.this-pc"], "Klok", CheckStatus.Warning, text, Texts.T["code.system-check.the-clock-is-a-bit"]),
            _ => new(Texts.T["code.system-check.this-pc"], "Klok", CheckStatus.Good, text, Texts.T.Format("code.system-check.in-sync-with-microsoft", with)),
        };
    }

    private static readonly HttpClient TimeClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static async Task<DateTimeOffset?> ServerTimeAsync(string host, CancellationToken cancel)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, $"https://{host}/");
            using var answer = await TimeClient.SendAsync(request, cancel);
            return answer.Headers.Date;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<bool> Reachable(string host, int port, CancellationToken cancel)
    {
        using var client = new TcpClient();
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await client.ConnectAsync(host, port, time.Token);
            return true;
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            return false;
        }
    }
}
