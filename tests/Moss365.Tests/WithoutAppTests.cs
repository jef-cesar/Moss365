using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Moss365.Connections.Check;
using Moss365.Connections.Exchange;
using Moss365.Connections.Graph;
using Moss365.Connections.Scripts;
using Moss365.Core.Changes;
using Moss365.Core.Localization;
using Moss365.Core.Scheduling;
using Moss365.Core.Scripts;
using Moss365.Core.Security;
using Moss365.Core.Setup;
using Moss365.Core.Storage;
using Xunit;
using CheckStatus = Moss365.Core.Changes.CheckStatus;

namespace Moss365.Tests;

/// <summary>
/// Microsoft 365 without an app registration (U42): the real Graph.ps1 in a real PowerShell process, with a fake module of
/// Microsoft. Without PowerShell on this machine these tests skip themselves (the build server has it).
/// </summary>
public sealed class WithoutAppTests : IDisposable
{
    private const string Tenant = "11111111-2222-3333-4444-555555555555";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "moss-zonder-app-" + Guid.NewGuid().ToString("N"));

    /// <summary>What the module of Microsoft does, as far as Graph.ps1 uses it: it answers what it was asked.</summary>
    private const string FakeModule = """
        function Connect-MgGraph {
            param([string]$TenantId, [string[]]$Scopes, [string]$ContextScope, [switch]$NoWelcome, [string]$LoginHint)
            if ($env:MOSS_TEST_FOUT) { throw $env:MOSS_TEST_FOUT }
            Write-Warning 'The module talks on the output too.'
            Write-Host 'Welcome to Microsoft Graph!'
            $script:c = [pscustomobject]@{ Account = $LoginHint; TenantId = $TenantId; Scopes = $Scopes; ContextScope = $ContextScope }
        }
        function Get-MgContext { $script:c }
        function Invoke-MgGraphRequest {
            param([string]$Method, [uri]$Uri, [hashtable]$Headers, $Body, [string]$ContentType, [string]$OutputType, [switch]$SkipHttpErrorCheck)
            if ($Uri.AbsolutePath -like '*/stop') { [Environment]::Exit(9) }
            if ($Uri.AbsolutePath -like '*/kapot') { throw 'The network is down.' }
            $code = if ($Uri.AbsolutePath -like '*/weg') { 404 } elseif ($Uri.AbsolutePath -like '*/druk') { 429 } else { 200 }
            $json = @{ method = $Method; uri = $Uri.AbsoluteUri; body = "$Body"; type = $ContentType; level = $(if ($Headers) { $Headers['ConsistencyLevel'] })
                       auth = $(if ($Headers) { $Headers.ContainsKey('Authorization') } else { $false }); scope = $script:c.ContextScope; scopes = $script:c.Scopes; accent = "$([char]0xE9)$([char]0x20AC)"
                       error = @{ code = 'Request_ResourceNotFound'; message = 'Not here.' } } | ConvertTo-Json -Compress
            if ($OutputType -ne 'HttpResponseMessage') { return ($json | ConvertFrom-Json) }
            Add-Type -AssemblyName System.Net.Http
            $r = New-Object System.Net.Http.HttpResponseMessage ([System.Net.HttpStatusCode]$code)
            $r.Content = New-Object System.Net.Http.StringContent ($json, [Text.Encoding]::UTF8, 'application/json')
            if ($code -eq 429) { $r.Headers.RetryAfter = New-Object System.Net.Http.Headers.RetryConditionHeaderValue ([TimeSpan]::FromSeconds(7)) }
            $r
        }
        """;

    /// <summary>The module of Exchange Online, as far as Exchange.ps1 uses it here. Every sign-in is a line in a file.</summary>
    private const string FakeExchange = """
        function Connect-ExchangeOnline {
            param([string]$UserPrincipalName, [switch]$ShowBanner, [string]$AccessToken, [switch]$DisableWAM)
            Add-Content -LiteralPath $env:MOSS_TEST_LOG "in $UserPrincipalName $([bool]$AccessToken) $DisableWAM"
            if ($env:MOSS_TEST_WACHT) { Start-Sleep -Seconds 60 }
            Write-Host 'The module talks on the output too.'
            $script:v = [pscustomobject]@{ TenantID = $env:MOSS_TEST_TENANT; State = 'Connected' }
        }
        function Get-ConnectionInformation { $script:v }
        function Disconnect-ExchangeOnline { param([switch]$Confirm) $script:v = $null; Add-Content -LiteralPath $env:MOSS_TEST_LOG 'uit' }
        function Add-DistributionGroupMember { param($Identity, $Member, [switch]$BypassSecurityGroupManagerCheck)
            if ($Identity -eq 'stop') { [Environment]::Exit(9) }
            Add-Content -LiteralPath $env:MOSS_TEST_LOG "lid $Identity $Member" }
        """;

    private static readonly Lazy<bool> HasPowerShell = new(() =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(ScriptExecutor.SearchPowerShell("7"), "-NoProfile -Command exit 0")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            p!.WaitForExit(60000);
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    });

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private Dictionary<string, string> WithFakeModule()
    {
        var module = Path.Combine(_folder, "modules", "Microsoft.Graph.Authentication");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "Microsoft.Graph.Authentication.psm1"), FakeModule);
        var exchange = Path.Combine(_folder, "modules", "ExchangeOnlineManagement");
        Directory.CreateDirectory(exchange);
        File.WriteAllText(Path.Combine(exchange, "ExchangeOnlineManagement.psm1"), FakeExchange);
        return new Dictionary<string, string> { ["PSModulePath"] = Path.Combine(_folder, "modules") + Path.PathSeparator + Environment.GetEnvironmentVariable("PSModulePath") };
    }

    private PowerShellSession Session(SignInStatus? status = null, bool keep = false, string? error = null)
    {
        var environment = WithFakeModule();
        if (error is not null)
        {
            environment["MOSS_TEST_FOUT"] = error;
        }

        return new PowerShellSession(new PowerShellSignIn(Tenant, new[] { "User.ReadWrite.All", "Group.ReadWrite.All" }, "admin@contoso.com", keep), status,
            workFolder: _folder, ownWindow: false, environment: environment);
    }

    private static GraphClient Client(PowerShellSession session) => new(new HttpClient(new PowerShellGraphHandler(session)) { Timeout = Timeout.InfiniteTimeSpan }, null);

    [Fact]
    public async Task RequestsGoThroughTheModuleOfMicrosoft()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        var status = new SignInStatus();
        var shown = new List<bool>();
        status.Changed += () => shown.Add(status.InWindow);
        using var session = Session(status);
        var client = Client(session);
        Assert.False(session.Connected);

        var read = await client.GetAsync("/users?$select=id&$filter=startswith(displayName,'an')", CancellationToken.None);
        Assert.Equal("GET", read.GetProperty("method").GetString());
        Assert.StartsWith("https://graph.microsoft.com/v1.0/users?$select=id&$filter=startswith(displayName,", read.GetProperty("uri").GetString());
        Assert.Equal("eventual", read.GetProperty("level").GetString());
        Assert.False(read.GetProperty("auth").GetBoolean()); // the module adds the token; Moss365 has none
        Assert.Equal("é€", read.GetProperty("accent").GetString());
        Assert.Equal("Process", read.GetProperty("scope").GetString());
        Assert.Equal(new[] { "User.ReadWrite.All", "Group.ReadWrite.All" }, read.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()));

        // Signed in once: the app showed Microsoft's window and hid that message again
        Assert.True(session.Connected);
        Assert.Equal("admin@contoso.com", session.SignedInAs);
        Assert.Equal(new[] { true, false }, shown);

        var written = await client.PostWithResponseAsync("/users", new { displayName = "José Peeters" }, CancellationToken.None);
        Assert.Equal("José Peeters", JsonDocument.Parse(written.GetProperty("body").GetString()!).RootElement.GetProperty("displayName").GetString());
        Assert.Equal("application/json; charset=utf-8", written.GetProperty("type").GetString());

        // Several at once: every answer goes to its own request
        var many = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => client.GetAsync($"/groups/{i}", CancellationToken.None)));
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"https://graph.microsoft.com/v1.0/groups/{i}"), many.Select(m => m.GetProperty("uri").GetString()));
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public async Task ErrorsOfGraphAndOfTheModuleStayTheSame()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        using var session = Session();
        var client = Client(session);
        var missing = await Assert.ThrowsAsync<GraphError>(() => client.GetAsync("/users/weg", CancellationToken.None));
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal("Request_ResourceNotFound", missing.Code);

        using var http = new HttpClient(new PowerShellGraphHandler(session));
        using var busy = await http.GetAsync("https://graph.microsoft.com/v1.0/druk");
        Assert.Equal(TimeSpan.FromSeconds(7), busy.Headers.RetryAfter?.Delta);

        var down = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/kapot", CancellationToken.None));
        Assert.Contains("The network is down.", down.Message, StringComparison.Ordinal);

        // Never anything else than Microsoft Graph
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync("https://example.com/v1.0/users", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.GetAsync("https://graph.microsoft.com.example.com/v1.0/users"));
    }

    [Fact]
    public async Task AStoppedProcessSignsInAgainAtTheNextRequest()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        using var session = Session(keep: true);
        var client = Client(session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync("/stop", CancellationToken.None));
        Assert.False(session.Connected);
        var again = await client.GetAsync("/users", CancellationToken.None);
        Assert.Equal("CurrentUser", again.GetProperty("scope").GetString()); // stay signed in
        Assert.True(session.Connected);
    }

    [Fact]
    public async Task AFailedOrCancelledSignInIsSaidPlainly()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        using (var refused = Session(error: "AADSTS50105: not assigned."))
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => refused.ConnectAsync(CancellationToken.None));
            Assert.Contains("AADSTS50105", ex.Message, StringComparison.Ordinal);
            Assert.False(refused.Connected);
        }

        // Cancel in the app while the window of Microsoft waits
        var status = new SignInStatus();
        status.Changed += () => { if (status.InWindow) { _ = Task.Run(status.Cancel); } };
        using var cancelled = Session(status);
        var stopped = await Assert.ThrowsAsync<InvalidOperationException>(() => cancelled.ConnectAsync(CancellationToken.None));
        Assert.Equal(Texts.T["code.msal-token-source.sign-in-cancelled-or-not"], stopped.Message);
        Assert.False(status.InWindow);
    }

    private string Log => Path.Combine(_folder, "log.txt");

    private string[] LogLines() => File.Exists(Log) ? File.ReadAllLines(Log) : Array.Empty<string>();

    private (ExchangeSession Session, ExchangeConnection Exchange) Exchange(SignInStatus? status = null, string tenant = Tenant, bool waits = false, string settingsTenant = Tenant)
    {
        var environment = WithFakeModule();
        environment["MOSS_TEST_LOG"] = Log;
        environment["MOSS_TEST_TENANT"] = tenant;
        if (waits)
        {
            environment["MOSS_TEST_WACHT"] = "1";
        }

        var session = new ExchangeSession(settingsTenant, _ => Task.FromResult<string?>("admin@contoso.com"), status, ScriptExecutor.SearchPowerShell("7"), environment);
        return (session, new ExchangeConnection(null, session, _folder));
    }

    private static Change Member(string group, string member)
        => new() { TargetSystem = TargetSystem.Exchange, ChangeAction = ChangeAction.ExchangeAddGroupMember, Target = member, Description = "test", Parameters = { ["groep"] = group } };

    [Fact]
    public async Task ExchangeSignsInOnceForEveryActionTogether()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        var status = new SignInStatus();
        var shown = new List<(bool Window, bool Browser)>();
        status.Changed += () => shown.Add((status.InWindow, status.InBrowser));
        var (session, exchange) = Exchange(status);
        using (session)
        {
            var results = new List<ChangeResult>();
            foreach (var member in new[] { "an@contoso.com", "bo@contoso.com" })
            {
                results.AddRange(await exchange.ExecuteAsync(new[] { Member("team", member) }, CancellationToken.None));
            }

            // At the same time: one after the other in the same process
            var both = await Task.WhenAll(exchange.ExecuteAsync(new[] { Member("team", "cas@contoso.com") }, CancellationToken.None),
                exchange.ExecuteAsync(new[] { Member("team", "dee@contoso.com") }, CancellationToken.None));
            results.AddRange(both.SelectMany(r => r));
            Assert.All(results, r => Assert.True(r.Status == ResultStatus.Succeeded, r.Message));
            Assert.Equal(new[] { (true, true), (false, false) }, shown);

            // The process stops: this action fails, and the next one signs in again
            await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.RunScriptAsync(new[] { new ExchangeConnection.Command("1", "LidToevoegen", new() { ["Identity"] = "stop", ["Member"] = "x" }) }, CancellationToken.None));
            Assert.False(session.Running);
            Assert.Equal(ResultStatus.Succeeded, (await exchange.ExecuteAsync(new[] { Member("team", "eva@contoso.com") }, CancellationToken.None)).Single().Status);
        }

        var log = LogLines();
        Assert.Equal(new[] { "in admin@contoso.com False True", "in admin@contoso.com False True" }, log.Where(l => l.StartsWith("in ", StringComparison.Ordinal)));
        Assert.Equal(5, log.Count(l => l.StartsWith("lid team ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ExchangeNeverWorksInAnotherTenant()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        var (session, exchange) = Exchange(tenant: "99999999-2222-3333-4444-555555555555");
        using (session)
        {
            var result = (await exchange.ExecuteAsync(new[] { Member("team", "an@contoso.com") }, CancellationToken.None)).Single();
            Assert.Equal(ResultStatus.Failed, result.Status);
            Assert.Contains("another tenant", result.Message, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(LogLines(), l => l.StartsWith("lid ", StringComparison.Ordinal));
        Assert.Contains("uit", LogLines());
    }

    [Fact]
    public async Task CancellingTheSignInOfExchangeStopsIt()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        var status = new SignInStatus();
        status.Changed += () => { if (status.InWindow) { _ = Task.Run(status.Cancel); } };
        var (session, exchange) = Exchange(status, waits: true);
        using (session)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.RunScriptAsync(new[] { new ExchangeConnection.Command("1", "LeesRooms", new()) }, CancellationToken.None));
            Assert.Equal(Texts.T["code.msal-token-source.sign-in-cancelled-or-not"], ex.Message);
            Assert.False(session.Running);
            Assert.False(status.InWindow);
        }
    }

    [Fact]
    public async Task AScriptUsesTheModuleWithoutATokenOfTheApp()
    {
        if (!HasPowerShell.Value)
        {
            return;
        }

        var before = Environment.GetEnvironmentVariable("PSModulePath");
        Environment.SetEnvironmentVariable("PSModulePath", WithFakeModule()["PSModulePath"]);
        try
        {
            var path = Path.Combine(_folder, "Proef.ps1");
            File.WriteAllText(path, "<#MOSS365\nName: Proef\nConnection: Graph\n#>\n$r = Invoke-MossGraph '/users/an'\n\"$($r.uri) $($r.auth)\"\n(Get-MgContext).Account\n", new UTF8Encoding(true));
            var run = Path.Combine(_folder, "run");
            Directory.CreateDirectory(run);
            var lines = new List<string>();
            // Another organisation than the one of Moss365: the script does not run
            var wrong = new ScriptExecutor(ownSignIn: new PowerShellSignIn("contoso.com", new[] { "User.Read.All" }, null, false));
            Assert.Equal(4, await wrong.ExecuteAsync(new ScriptCommand(ScriptLibrary.ReadFile(path, false), new Dictionary<string, string>(), false, run), new Collect(lines), CancellationToken.None));
            Assert.DoesNotContain(lines, l => l.Contains("/users/an", StringComparison.Ordinal));
            lines.Clear();
            var executor = new ScriptExecutor(upn: () => "admin@contoso.com", ownSignIn: new PowerShellSignIn(Tenant, new[] { "User.Read.All" }, null, false));
            var code = await executor.ExecuteAsync(new ScriptCommand(ScriptLibrary.ReadFile(path, false), new Dictionary<string, string>(), false, run),
                new Collect(lines), CancellationToken.None);
            Assert.True(code == 0, string.Join("\n", lines));
            Assert.Contains(lines, l => l.Contains("https://graph.microsoft.com/v1.0/users/an False", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("admin@contoso.com", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", before);
        }
    }

    private sealed class Collect(List<string> lines) : IProgress<ScriptEvent>
    {
        public void Report(ScriptEvent value)
        {
            lock (lines)
            {
                lines.Add(value.ToString() ?? string.Empty);
            }
        }
    }

    [Fact]
    public void TheProcessGetsNoSecretAndAWindowOnlyWhenItSignsInItself()
    {
        using var session = new PowerShellSession(new PowerShellSignIn(Tenant, new[] { "A", "B" }, null, true), null, "pwsh", _folder);
        Assert.Equal(new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "x.ps1", "-TenantId", Tenant, "-Rechten", "A,B", "-Bewaren", "-Verberg" }, session.Arguments("x.ps1"));
    }

    [Fact]
    public void WithoutAnAppRegistrationNoClientIdIsNeeded()
    {
        var s = new ConnectionSettings { TenantId = Tenant };
        Assert.False(s.GraphFilled);
        s.MicrosoftSignIn = MicrosoftSignIn.PowerShell;
        Assert.True(s.GraphFilled);
        Assert.True(s.WithoutApp);
        s.MicrosoftSignIn = MicrosoftSignIn.MicrosoftClient;
        Assert.True(s.GraphFilled);

        // The parts that are on decide what the sign-in asks for
        Assert.DoesNotContain("Directory.AccessAsUser.All", PermissionParts.GraphScopes(Array.Empty<string>()));
        Assert.Contains("Directory.AccessAsUser.All", PermissionParts.GraphScopes(new[] { PermissionParts.EntraDeviceCleanup }));
    }

    [Fact]
    public void ReadingWithoutAWindowNeverUsesPowerShell()
    {
        var check = Unattended.Check(false, false, false, true, true, true, EncryptionMethod.WindowsAccount, throughPowerShell: true);
        Assert.False(check.ReadsMicrosoft365);
        Assert.Contains(Texts.T["unattended.note.powershell"], check.Notes);
        Assert.True(Unattended.Check(false, false, false, true, true, true, EncryptionMethod.WindowsAccount).ReadsMicrosoft365);
    }

    [Fact]
    public void ThePcCheckNeedsTheModuleOnlyForThatTenant()
    {
        CheckStatus Of(string version, bool through) => SystemCheck.Assess("7", "pwsh.exe", true,
            version.Length == 0 ? Array.Empty<SystemCheck.ModuleVersion>() : new[] { new SystemCheck.ModuleVersion(SystemCheck.GraphModule, version) }, through)
            .Single(r => r.Section == SystemCheck.GraphModule).Status;
        Assert.Equal(CheckStatus.Error, Of(string.Empty, true));
        Assert.Equal(CheckStatus.Error, Of("2.10.0", true));
        Assert.Equal(CheckStatus.Good, Of("2.42.0", true));
        Assert.Equal(CheckStatus.Warning, Of(string.Empty, false));
    }

    [Fact]
    public void TheSharedAppOpenToEveryoneIsAttention()
    {
        var none = Array.Empty<AppCredential>();
        var open = new SharedApp(true, true, false, 0, new[] { "Directory.Read.All", "User.ReadWrite.All" });
        Assert.True(open.OpenToEveryone);
        var check = SecurityChecks.AppPermissions(new AppsReading(none, Array.Empty<AppPermission>(), open));
        Assert.Contains(check.Rows, r => r.Object == SharedApp.Name && r.Detail.Contains("User.ReadWrite.All", StringComparison.Ordinal));

        foreach (var fine in new[] { open with { AssignmentRequired = true }, open with { Enabled = false }, open with { Present = false }, open with { Scopes = Array.Empty<string>() } })
        {
            Assert.Empty(SecurityChecks.AppPermissions(new AppsReading(none, Array.Empty<AppPermission>(), fine)).Rows);
            Assert.NotEmpty(fine.Explanation);
        }
    }
}
