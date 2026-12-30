using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Core.Localization;

namespace Moss365.Connections.Graph;

/// <summary>What the PowerShell session needs to sign in (U42).</summary>
/// <param name="Scopes">The permissions to ask for: the base list and those of the parts that are on.</param>
/// <param name="Keep">Stay signed in: Microsoft's module keeps the sign-in for this Windows account.</param>
public sealed record PowerShellSignIn(string TenantId, IReadOnlyList<string> Scopes, string? Upn, bool Keep);

/// <summary>
/// Microsoft Graph through Microsoft's own PowerShell module (U42): one process (Graph.ps1) that signs in with
/// Connect-MgGraph and then runs the requests of <see cref="GraphClient"/> with Invoke-MgGraphRequest. Moss365 never sees
/// the access token. The process stays open while the app is open; when it stops (the window was closed), the next
/// request signs in again.
/// </summary>
public sealed class PowerShellSession : IDisposable
{
    /// <summary>The longest a request may take: requests wait for each other in one process.</summary>
    private static readonly TimeSpan RequestLimit = TimeSpan.FromMinutes(10);

    private readonly PowerShellSignIn _signIn;
    private readonly SignInStatus? _status;
    private readonly string _powerShell;
    private readonly string _workFolder;
    private readonly IReadOnlyDictionary<string, string>? _environment;
    private readonly bool _ownWindow;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly SemaphoreSlim _writing = new(1, 1);
    private Running? _running;
    private long _lastId;

    /// <param name="ownWindow">The process gets a window of its own (Windows needs one for its sign-in), hidden once signed in.</param>
    /// <param name="environment">Extra environment variables, for the tests (a fake module).</param>
    public PowerShellSession(PowerShellSignIn signIn, SignInStatus? status, string? powerShell = null, string? workFolder = null,
        bool ownWindow = true, IReadOnlyDictionary<string, string>? environment = null)
    {
        _signIn = signIn;
        _status = status;
        _powerShell = powerShell ?? Scripts.ScriptExecutor.SearchPowerShell("7");
        _workFolder = workFolder ?? Path.Combine(Path.GetTempPath(), "Moss365");
        _ownWindow = ownWindow;
        _environment = environment;
    }

    /// <summary>One process, with the requests that wait for an answer.</summary>
    private sealed class Running(Process process)
    {
        public Process Process { get; } = process;
        public ConcurrentDictionary<long, TaskCompletionSource<Answer>> Waiting { get; } = new();
        public TaskCompletionSource<string> SignedIn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Stopped;
    }

    private sealed record Answer(int Status, string? ContentType, int? RetryAfter, byte[] Content);

    public string? SignedInAs { get; private set; }

    /// <summary>Signed in, and the process still runs: only then a request needs no window.</summary>
    public bool Connected => _running is { Stopped: false } r && r.SignedIn.Task.IsCompletedSuccessfully;

    /// <summary>Signs in when needed: Microsoft's own window appears; the app says so in <see cref="SignInStatus"/>.</summary>
    public async Task ConnectAsync(CancellationToken cancel) => await RunningAsync(cancel);

    private async Task<Running> RunningAsync(CancellationToken cancel)
    {
        await _connecting.WaitAsync(cancel);
        try
        {
            if (Connected)
            {
                return _running!;
            }

            Stop();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            var running = await StartAsync(limit.Token);
            _running = running;
            _status?.ShowWindow(limit);
            try
            {
                SignedInAs = await running.SignedIn.Task.WaitAsync(limit.Token);
                return running;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new InvalidOperationException(Texts.T["code.msal-token-source.sign-in-cancelled-or-not"]);
            }
            finally
            {
                _status?.Done();
                if (!running.SignedIn.Task.IsCompletedSuccessfully)
                {
                    Stop();
                }
            }
        }
        finally
        {
            _connecting.Release();
        }
    }

    private async Task<Running> StartAsync(CancellationToken cancel)
    {
        var script = await EmbeddedScript.PlaceAsync("Graph.ps1", _workFolder, cancel);
        var info = new ProcessStartInfo(_powerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = !_ownWindow,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in Arguments(script))
        {
            info.ArgumentList.Add(a);
        }

        foreach (var (name, value) in _environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        var process = Process.Start(info) ?? throw new InvalidOperationException(Texts.T["code.exchange-connection.powershell-could-not-be-started"]);
        var running = new Running(process);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = Task.Run(() => ReadAnswersAsync(running, errors), CancellationToken.None);
        return running;
    }

    internal IReadOnlyList<string> Arguments(string script)
    {
        var list = new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-TenantId", _signIn.TenantId.Trim(), "-Rechten", string.Join(',', _signIn.Scopes) };
        if (!string.IsNullOrWhiteSpace(_signIn.Upn))
        {
            list.AddRange(new[] { "-Upn", _signIn.Upn.Trim() });
        }

        if (_signIn.Keep)
        {
            list.Add("-Bewaren");
        }

        if (_ownWindow)
        {
            list.Add("-Verberg");
        }

        return list;
    }

    private static async Task ReadAnswersAsync(Running running, Task<string> errors)
    {
        string? reason = null;
        try
        {
            while (await running.Process.StandardOutput.ReadLineAsync() is { } line)
            {
                Take(running, line);
            }

            reason = (await errors).Trim();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            reason = ex.Message;
        }

        running.Stopped = true;
        var stopped = new InvalidOperationException(string.IsNullOrEmpty(reason) ? Texts.T["graph-powershell.stopped"] : Texts.T.Format("graph-powershell.stopped-because", reason));
        running.SignedIn.TrySetException(stopped);
        _ = running.SignedIn.Task.Exception;
        foreach (var id in running.Waiting.Keys)
        {
            if (running.Waiting.TryRemove(id, out var waiting))
            {
                waiting.TrySetException(stopped);
            }
        }
    }

    /// <summary>One line of the process; anything that is not an answer (the module talks too) is ignored.</summary>
    private static void Take(Running running, string line)
    {
        var parts = line.Split(' ');
        if (parts.Length < 2 || parts[0] != "MOSS")
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(Convert.FromBase64String(parts[1]));
            var head = doc.RootElement;
            string? S(string name) => head.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? N(string name) => head.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            switch (S("s"))
            {
                case "verbonden":
                    running.SignedIn.TrySetResult(S("account") ?? string.Empty);
                    return;
                case "fout":
                    running.SignedIn.TrySetException(new InvalidOperationException(Texts.T.Format("graph-powershell.sign-in-failed", S("t") ?? string.Empty)));
                    return;
            }

            if (N("id") is not { } id || !running.Waiting.TryRemove(id, out var waiting))
            {
                return;
            }

            if (N("st") is { } status)
            {
                waiting.TrySetResult(new Answer(status, S("ct"), N("ra"), parts.Length > 2 ? Convert.FromBase64String(parts[2]) : Array.Empty<byte>()));
            }
            else
            {
                waiting.TrySetException(new HttpRequestException(S("fout") ?? string.Empty));
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            // Not an answer of Graph.ps1
        }
    }

    /// <summary>Runs one request in the process; an address outside Microsoft Graph is refused here and in the script.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        if (request.RequestUri is not { Scheme: "https", Host: "graph.microsoft.com" } address)
        {
            throw new InvalidOperationException(Texts.T["graph-powershell.only-graph"]);
        }

        var running = await RunningAsync(cancel);
        var id = Interlocked.Increment(ref _lastId);
        // The module signs in and adds the token itself
        var headers = request.Headers.Where(h => !string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => string.Join(", ", h.Value));
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancel);
        var line = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { id, m = request.Method.Method, u = address.AbsoluteUri, h = headers, b = body }));

        var waiting = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        running.Waiting[id] = waiting;
        try
        {
            await _writing.WaitAsync(cancel);
            try
            {
                await running.Process.StandardInput.WriteLineAsync(line.AsMemory(), cancel);
                await running.Process.StandardInput.FlushAsync(cancel);
            }
            catch (IOException)
            {
                throw new InvalidOperationException(Texts.T["graph-powershell.stopped"]);
            }
            finally
            {
                _writing.Release();
            }

            if (running.Stopped)
            {
                throw new InvalidOperationException(Texts.T["graph-powershell.stopped"]);
            }

            var answer = await waiting.Task.WaitAsync(RequestLimit, cancel);
            var response = new HttpResponseMessage((HttpStatusCode)answer.Status) { RequestMessage = request, Content = new ByteArrayContent(answer.Content) };
            if (answer.ContentType is { } type)
            {
                response.Content.Headers.TryAddWithoutValidation("Content-Type", type);
            }

            if (answer.RetryAfter is { } seconds)
            {
                response.Headers.TryAddWithoutValidation("Retry-After", seconds.ToString(CultureInfo.InvariantCulture));
            }

            return response;
        }
        finally
        {
            running.Waiting.TryRemove(id, out _);
        }
    }

    private void Stop()
    {
        if (_running is not { } running)
        {
            return;
        }

        _running = null;
        SignedInAs = null;
        try
        {
            if (!running.Process.HasExited)
            {
                running.Process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Just stopped by itself
        }

        running.Process.Dispose();
    }

    public void Dispose() => Stop();
}

/// <summary>Puts <see cref="PowerShellSession"/> under an <see cref="HttpClient"/>, so that everything that uses Microsoft
/// Graph works the same with and without an app registration.</summary>
public sealed class PowerShellGraphHandler(PowerShellSession session) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => session.SendAsync(request, cancellationToken);
}
