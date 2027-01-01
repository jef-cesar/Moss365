using Moss365.Core.Localization;
using Moss365.Core.Changes;
using Moss365.Connections.Ad;
using Moss365.Connections.Exchange;
using Moss365.Connections.Graph;

namespace Moss365.Connections;

/// <summary>Creates the real connections. The Graph token is kept while the app is open (one sign-in per
/// session).</summary>
public sealed class ConnectionFactory : IConnectionFactory
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly object _lock = new();
    private readonly SignInStatus? _signIn;
    private MsalTokenSource? _token;
    private string? _tokenKey;

    /// <summary>Reading without a window (R18): never a sign-in link, only the kept sign-in.</summary>
    private readonly bool _withoutWindow;

    public ConnectionFactory(SignInStatus? signIn = null, bool withoutWindow = false)
    {
        _signIn = signIn;
        _withoutWindow = withoutWindow;
    }

    /// <summary>Why Exchange could not use the same sign-in, or null.</summary>
    public string? ExchangeMessage => _token?.ExchangeMessage;

    public ISystemCheck? Check { get; } = new Check.SystemCheck();

    /// <summary>The MX check of where the mail lives (G0): DNS of this PC.</summary>
    public Moss365.Core.Mail.IMxLookup? Dns { get; } = new Dns.MxLookup();

    private IUpdateCheck? _updates;

    public IUpdateCheck? Updates => _updates ??= new Updates.GitHubUpdates(_http);

    public IAdConnection? Ad(ConnectionSettings settings, string? password)
        => OperatingSystem.IsWindows() && settings.AdFilled ? new AdLdap(settings.AdServer, settings.AdUser, password, new NetlogonShare(settings.AdServer, settings.NetlogonPath)) : null;

    public Core.LogonScripts.ILogonScriptShare? LogonScripts(ConnectionSettings settings)
        => OperatingSystem.IsWindows() && settings.AdFilled ? new NetlogonShare(settings.AdServer, settings.NetlogonPath) : null;

    public IGraphConnection? Graph(ConnectionSettings settings)
    {
        if (!settings.GraphFilled)
        {
            return null;
        }

        if (settings.MicrosoftSignIn == MicrosoftSignIn.PowerShell)
        {
            // U42: Microsoft's own module signs in and sends the requests; everything above the HTTP client stays the same
            if (_withoutWindow || Session(settings) is not { } session)
            {
                return null;
            }

            return new GraphConnection(new GraphClient(session.Http, null), () => session.PowerShell.SignedInAs, () => null, session.PowerShell.ConnectAsync,
                _ => Task.FromResult(session.PowerShell.Connected));
        }

        EndSessions(exchangeToo: !settings.WithoutApp);
        var token = Token(settings);
        return new GraphConnection(new GraphClient(_http, token.TokenAsync), () => token.SignedInAs, () => token.AppRoles, token.TokenAsync, token.SilentAsync);
    }

    private (PowerShellSession PowerShell, HttpClient Http)? _session;
    private string? _sessionKey;

    /// <summary>The PowerShell session of a tenant without an app registration (U42): one while the app is open.</summary>
    private (PowerShellSession PowerShell, HttpClient Http)? Session(ConnectionSettings settings)
    {
        var scopes = Core.Setup.PermissionParts.GraphScopes(settings.GraphParts);
        var key = $"{settings.TenantId.Trim()}|{settings.ManagementUpn.Trim()}|{settings.RememberSignIn}|{string.Join(',', scopes)}";
        lock (_lock)
        {
            if (_session is null || _sessionKey != key)
            {
                _session?.PowerShell.Dispose();
                var session = new PowerShellSession(new PowerShellSignIn(settings.TenantId, scopes, settings.ManagementUpn, settings.RememberSignIn), _signIn);
                // Signing in may take longer than a request: the session has its own limits
                _session = (session, new HttpClient(new PowerShellGraphHandler(session)) { Timeout = Timeout.InfiniteTimeSpan });
                _sessionKey = key;
            }

            return _session;
        }
    }

    private Google.GoogleSignIn? _google;
    private string? _googleKey;

    /// <summary>Google Workspace (G1): one sign-in per session and per client of the tenant.</summary>
    public IGoogleConnection? Google(ConnectionSettings settings)
    {
        if (!settings.GoogleFilled)
        {
            return null;
        }

        var scopes = Core.Setup.GoogleParts.Scopes(settings.GoogleParts);
        var key = $"{settings.GoogleDomain.Trim()}|{settings.GoogleClientId.Trim()}|{string.Join(' ', scopes)}|{settings.RememberSignIn}";
        Google.GoogleSignIn signIn;
        lock (_lock)
        {
            if (_google is null || _googleKey != key)
            {
                // "Stay signed in" (as for Microsoft): the refresh token encrypted with the Windows account
                var cache = settings.RememberSignIn && settings.GoogleTokenCache is { } store && OperatingSystem.IsWindows() ? new Check.ProtectedTokenStore(store) : null;
                _google = new Google.GoogleSignIn(_http, settings.GoogleClientId, settings.GoogleClientSecret, settings.GoogleDomain, _signIn, _withoutWindow, scopes, cache);
                _googleKey = key;
            }

            signIn = _google;
        }

        // The service account (U34), only with a part on that needs it and its key kept. Every part gets tokens with only its
        // own scope, so that a missing delegation of one leaves the others
        Google.GmailTokens? gmail = null, devices = null, alerts = null;
        if (Core.Setup.GoogleParts.NeedsServiceAccount(settings.GoogleParts) && Key(settings) is { } account)
        {
            Google.GmailTokens? Tokens(ref Google.GmailTokens? kept, string part, string? scope)
                => !Core.Setup.GoogleParts.IsOn(settings.GoogleParts, part) ? null
                    : kept is not null && kept.KeyId == account.KeyId ? kept : kept = new Google.GmailTokens(_http, account, scope: scope);

            lock (_lock)
            {
                gmail = Tokens(ref _gmail, Core.Setup.GoogleParts.GmailSettings, null);
                devices = Tokens(ref _devices, Core.Setup.GoogleParts.Devices, Core.Setup.GoogleParts.DeviceScope);
                alerts = Tokens(ref _alerts, Core.Setup.GoogleParts.Alerts, Core.Setup.GoogleParts.AlertScope);
            }
        }

        return new Google.GoogleConnection(_http, signIn.TokenAsync, () => signIn.SignedInAs, settings.GoogleParts, settings.GoogleDomain)
        {
            GmailToken = gmail is null ? null : gmail.TokenAsync,
            DeviceToken = devices is null ? null : devices.TokenAsync,
            AlertToken = alerts is null ? null : alerts.TokenAsync,
        };
    }

    private Google.GmailTokens? _gmail;
    private Google.GmailTokens? _devices;
    private Google.GmailTokens? _alerts;

    /// <summary>The wizard for Google (U41) with the Google Cloud CLI of this PC; never without a window.</summary>
    public Core.Setup.IGoogleSetupConnection? GoogleSetup() => _withoutWindow ? null : new Moss365.Connections.Google.GcloudSetup(Moss365.Connections.Google.GcloudSetup.ProcessAsync);

    /// <summary>The key of the service account, encrypted with the Windows account (DPAPI) on top of the tenant database.</summary>
    private static ITokenCacheStore? GmailStore(ConnectionSettings settings)
        => settings.GmailKeyStore is { } store && OperatingSystem.IsWindows() ? new Check.ProtectedTokenStore(store) : null;

    private static Core.Google.GmailKey? Key(ConnectionSettings settings)
        => GmailStore(settings)?.Load() is { } bytes ? Core.Google.GmailKey.Parse(System.Text.Encoding.UTF8.GetString(bytes)).Key : null;

    public Core.Google.GmailKeyInfo? GmailKey(ConnectionSettings settings) => Key(settings)?.Info;

    public string? SaveGmailKey(ConnectionSettings settings, string? json)
    {
        if (GmailStore(settings) is not { } store)
        {
            return Core.Localization.Texts.T["gmail.key.no-store"];
        }

        if (json is null)
        {
            store.Clear();
            return null;
        }

        var (key, error) = Core.Google.GmailKey.Parse(json);
        if (key is null)
        {
            return error;
        }

        store.Save(System.Text.Encoding.UTF8.GetBytes(json));
        return null;
    }

    public IExchangeConnection? Exchange(ConnectionSettings settings)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        // With a Tenant and Client ID: the same sign-in as Graph (link in the app); otherwise Exchange signs in by
        // itself
        // Without an app registration (U42) Exchange always signs in by itself, with Microsoft's own client of its module
        if (settings.WithoutApp)
        {
            return new ExchangeConnection(settings.ManagementUpn, ExchangeSession(settings));
        }

        var token = settings.GraphFilled ? Token(settings) : null;
        return new ExchangeConnection(settings.ManagementUpn, new PowerShellProcess(), token: token is null ? null : token.ExchangeTokenAsync,
            signedInAs: token is null ? null : () => token.SignedInAs);
    }

    private ExchangeSession? _exchangeSession;
    private string? _exchangeKey;

    /// <summary>The Exchange session of a tenant without an app registration: one while the app is open, so that the module
    /// signs in once. Graph signs in first: never two sign-ins at the same time.</summary>
    private ExchangeSession ExchangeSession(ConnectionSettings settings)
    {
        var key = $"{settings.TenantId.Trim()}|{settings.ManagementUpn.Trim()}|{settings.MicrosoftSignIn}";
        lock (_lock)
        {
            if (_exchangeSession is null || _exchangeKey != key)
            {
                _exchangeSession?.Dispose();
                _exchangeSession = new ExchangeSession(settings.TenantId, async cancel =>
                {
                    if (settings.GraphFilled && Graph(settings) is { } graph)
                    {
                        await graph.SignInAsync(cancel);
                    }

                    return SignedInAs(settings);
                }, _signIn);
                _exchangeKey = key;
            }

            return _exchangeSession;
        }
    }

    /// <summary>Another way of signing in was chosen: the open processes with the previous sign-in stop.</summary>
    private void EndSessions(bool exchangeToo)
    {
        lock (_lock)
        {
            _session?.PowerShell.Dispose();
            _session = null;
            _sessionKey = null;
            if (exchangeToo)
            {
                _exchangeSession?.Dispose();
                _exchangeSession = null;
                _exchangeKey = null;
            }
        }
    }

    /// <summary>Who is signed in without an app registration, to fill in the sign-in of Exchange beforehand.</summary>
    private string? SignedInAs(ConnectionSettings settings)
        => !settings.GraphFilled ? null
            : settings.MicrosoftSignIn == MicrosoftSignIn.PowerShell ? Session(settings)?.PowerShell.SignedInAs : Token(settings).SignedInAs;

    public Core.Scripts.IScriptExecutor? Scripts(ConnectionSettings settings, string? adPassword)
    {
        if (settings.WithoutApp)
        {
            // U42: a script signs in with Microsoft's modules; only the sign-in with Microsoft's client can pass its Graph token
            var client = settings.GraphFilled && settings.MicrosoftSignIn == MicrosoftSignIn.MicrosoftClient ? Token(settings) : null;
            return new Scripts.ScriptExecutor(client is null ? null : client.TokenAsync, null, () => SignedInAs(settings) ?? (settings.ManagementUpn.Length > 0 ? settings.ManagementUpn : null),
                settings.AdServer, settings.AdUser, adPassword,
                ownSignIn: new PowerShellSignIn(settings.TenantId, Core.Setup.PermissionParts.GraphScopes(settings.GraphParts), settings.ManagementUpn, settings.RememberSignIn));
        }

        var token = settings.GraphFilled ? Token(settings) : null;
        return new Scripts.ScriptExecutor(
            token is null ? null : token.TokenAsync,
            token is null ? null : token.ExchangeTokenAsync,
            () => token?.SignedInAs ?? (settings.ManagementUpn.Length > 0 ? settings.ManagementUpn : null),
            settings.AdServer, settings.AdUser, adPassword);
    }

    public IReadOnlyList<IExecutor> Executors(ConnectionSettings settings, string? adPassword)
    {
        var output = new List<IExecutor>();
        if (Ad(settings, adPassword) is IExecutor ad)
        {
            output.Add(ad);
        }

        if (Graph(settings) is IExecutor graph)
        {
            output.Add(graph);
        }

        if (Exchange(settings) is IExecutor exchange)
        {
            output.Add(exchange);
        }

        if (Google(settings) is IExecutor google)
        {
            output.Add(google);
        }

        return output;
    }

    private TenantSetupConnection? _setup;

    public Core.Setup.ITenantSetupConnection? Setup(string tenantId)
    {
        var id = tenantId.Trim();
        if (!Core.Setup.TenantLookup.IsTenantId(id))
        {
            return null;
        }

        lock (_lock)
        {
            // One sign-in per tenant while the app is open
            if (_setup is null || !string.Equals(_setup.TenantId, id, StringComparison.OrdinalIgnoreCase))
            {
                _setup = new TenantSetupConnection(_http, id, _signIn);
            }

            return _setup;
        }
    }

    public async Task<Core.Setup.TenantLookupResult> FindTenantAsync(string domainOrId, CancellationToken cancel)
    {
        if (Core.Setup.TenantLookup.Clean(domainOrId) is not { } clean)
        {
            return new(null, Texts.T["code.connection-factory.enter-a-domain-e-g"]);
        }

        try
        {
            using var answer = await _http.GetAsync(Core.Setup.TenantLookup.MetadataUrl(clean), cancel);
            var text = await answer.Content.ReadAsStringAsync(cancel);
            return Core.Setup.TenantLookup.TenantIdFrom(text) is { } id
                ? new(id, null)
                : new(null, answer.StatusCode == System.Net.HttpStatusCode.BadRequest ? Texts.T.Format("code.connection-factory.microsoft-knows-no-tenant-with", clean) : Texts.T.Format("code.connection-factory.no-tenant-found", (int)answer.StatusCode));
        }
        catch (HttpRequestException ex)
        {
            return new(null, Texts.T.Format("code.connection-factory.login-microsoftonline-com-not-reachable", ex.Message));
        }
    }

    public Core.Scripts.IScriptLibrarySource? ScriptLibrary(string? folder)
        => string.IsNullOrWhiteSpace(folder) ? new Scripts.GitHubScriptSource(_http) : new Scripts.FolderScriptSource(folder.Trim());

    public Core.Setup.LocalDomain? FindLocalDomain() => Connections.Check.LocalDomainFinder.Find();

    private MsalTokenSource Token(ConnectionSettings settings)
    {
        // U42: with the client of Microsoft Graph PowerShell the sign-in asks for the permissions itself
        var microsoft = settings.MicrosoftSignIn == MicrosoftSignIn.MicrosoftClient;
        var clientId = microsoft ? Core.Setup.AppManifest.GraphPowerShellClientId : settings.ClientId.Trim();
        var scopes = microsoft ? Core.Setup.PermissionParts.GraphScopes(settings.GraphParts) : null;
        var key = $"{settings.TenantId.Trim()}|{clientId}|{settings.ManagementUpn.Trim()}|{settings.RememberSignIn}|{(scopes is null ? string.Empty : string.Join(',', scopes))}";
        lock (_lock)
        {
            if (_token is null || _tokenKey != key)
            {
                var cache = settings.RememberSignIn && settings.TokenCache is { } store && OperatingSystem.IsWindows() ? new Check.ProtectedTokenStore(store) : null;
                _token = new MsalTokenSource(settings.TenantId, clientId, settings.ManagementUpn, _signIn, scopes, cache: cache, silentOnly: _withoutWindow);
                _tokenKey = key;
            }

            return _token;
        }
    }
}
