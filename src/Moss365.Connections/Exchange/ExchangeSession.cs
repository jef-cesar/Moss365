using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Moss365.Core.Changes;
using Moss365.Core.Localization;

namespace Moss365.Connections.Exchange;

/// <summary>
/// Exchange Online for a tenant without an app registration (U42): the module of Microsoft signs in by itself, in the
/// browser. One process (Exchange.ps1 -Sessie) stays open while the app is open, so that this happens once and not at every
/// action; when it stops, the next action signs in again. The jobs run one after the other.
/// </summary>
public sealed class ExchangeSession : IPowerShellStarter, IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);

    private readonly string _tenantId;
    private readonly Func<CancellationToken, Task<string?>>? _first;
    private readonly SignInStatus? _status;
    private readonly string? _powerShell;
    private readonly IReadOnlyDictionary<string, string>? _environment;
    private readonly SemaphoreSlim _one = new(1, 1);
    private Process? _process;
    private Task<string>? _errors;

    /// <param name="tenantId">The tenant of Moss365: the script refuses a sign-in at another one.</param>
    /// <param name="first">Signs in to Graph first, so that never two sign-ins ask at the same time; returns who signed in,
    /// to fill in here.</param>
    /// <param name="environment">Extra environment variables, for the tests (a fake module).</param>
    public ExchangeSession(string tenantId, Func<CancellationToken, Task<string?>>? first, SignInStatus? status, string? powerShell = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        _tenantId = tenantId.Trim();
        _first = first;
        _status = status;
        _powerShell = powerShell;
        _environment = environment;
    }

    /// <summary>The process runs: the next action needs no new sign-in.</summary>
    public bool Running => _process is { HasExited: false };

    public async Task<(int Code, string Errors)> StartAsync(string script, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken cancel)
    {
        string? Argument(string name) => arguments.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        await _one.WaitAsync(cancel);
        try
        {
            if (!Running)
            {
                Stop();
                var upn = _first is null ? null : await _first(cancel);
                Start(script, Argument("-Upn") ?? upn);
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(Limit);
            var signingIn = false;
            try
            {
                var job = JsonSerializer.SerializeToUtf8Bytes(new { opdrachten = Argument("-Opdrachten"), uitvoer = Argument("-Uitvoer") });
                await _process!.StandardInput.WriteLineAsync(Convert.ToBase64String(job).AsMemory(), limit.Token);
                await _process.StandardInput.FlushAsync(limit.Token);
                while (await _process.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                {
                    // Anything else is the module talking
                    switch (line.Trim())
                    {
                        case "MOSS aanmelden":
                            signingIn = true;
                            _status?.ShowWindow(limit, browser: true);
                            break;
                        case "MOSS aangemeld":
                            signingIn = false;
                            _status?.Done();
                            break;
                        case "MOSS klaar":
                            return (0, string.Empty);
                    }
                }

                await _process.WaitForExitAsync(limit.Token);
                return (_process.ExitCode, await _errors!);
            }
            catch (IOException)
            {
                // The process stopped just before this action; the next one signs in again
                var errors = _errors is null ? string.Empty : await _errors.WaitAsync(limit.Token);
                return (1, errors);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                Stop();
                throw signingIn
                    ? new InvalidOperationException(Texts.T["code.msal-token-source.sign-in-cancelled-or-not"])
                    : new TimeoutException(Texts.T["code.exchange-connection.exchange-online-did-not-respond"]);
            }
            catch (OperationCanceledException)
            {
                // Halfway a job: what comes next must not read its answers
                Stop();
                throw;
            }
            finally
            {
                if (signingIn)
                {
                    _status?.Done();
                }
            }
        }
        finally
        {
            _one.Release();
        }
    }

    private void Start(string script, string? upn)
    {
        var info = new ProcessStartInfo(_powerShell ?? PowerShellProcess.SearchPowerShell())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Arguments(script, upn))
        {
            info.ArgumentList.Add(a);
        }

        foreach (var (name, value) in _environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        _process = Process.Start(info) ?? throw new InvalidOperationException(Texts.T["code.exchange-connection.powershell-could-not-be-started"]);
        _errors = _process.StandardError.ReadToEndAsync(CancellationToken.None);
    }

    internal IReadOnlyList<string> Arguments(string script, string? upn)
    {
        var list = new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Sessie", "-TenantId", _tenantId };
        if (!string.IsNullOrWhiteSpace(upn))
        {
            list.AddRange(new[] { "-Upn", upn.Trim() });
        }

        return list;
    }

    private void Stop()
    {
        if (_process is not { } process)
        {
            return;
        }

        _process = null;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Just stopped by itself
        }

        process.Dispose();
    }

    public void Dispose() => Stop();
}
