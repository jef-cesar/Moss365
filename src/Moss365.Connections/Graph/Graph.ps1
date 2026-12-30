<#
.SYNOPSIS
    Microsoft Graph through Microsoft's own PowerShell module, for a tenant without an app registration (U42).

.DESCRIPTION
    Moss365 starts this script in a separate PowerShell process and keeps it open while the app is open. It signs in with
    Connect-MgGraph (Microsoft's own sign-in, in Microsoft's own app "Microsoft Graph Command Line Tools") and then passes
    the requests of Moss365 to Invoke-MgGraphRequest. Moss365 never sees the access token.

    Requests come in on the input, one line each: base64 of { "id", "m" (method), "u" (address), "h" (headers), "b" (body) }.
    Answers go out on the output, one line each: "MOSS <base64 of a JSON header> <base64 of the content>". Everything else
    a module writes is ignored by the app.

    Safety: only the five methods below, only https://graph.microsoft.com. Nothing is written to disk or logged.
    The process stops when Moss365 closes the input, so also when the app stops.

.PARAMETER Bewaren
    Keep the sign-in for the next time (Stay signed in): Microsoft's module then keeps it for this Windows account.
    Without it the sign-in only exists in this process.

.PARAMETER Verberg
    Hide the window of this process after signing in. The window is needed for signing in: the sign-in of Windows (WAM)
    asks for one, and Microsoft's module cannot do without it for its own app.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$TenantId,
    [Parameter(Mandatory = $true)][string]$Rechten,
    [string]$Upn,
    [switch]$Bewaren,
    [switch]$Verberg
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$Methodes = @('GET', 'POST', 'PATCH', 'PUT', 'DELETE')
$Graph = 'https://graph.microsoft.com/'

function Send-Moss {
    param([hashtable]$Kop, [byte[]]$Inhoud = @())
    $json = $Kop | ConvertTo-Json -Compress -Depth 5
    [Console]::Out.WriteLine('MOSS ' + [Convert]::ToBase64String($utf8.GetBytes($json)) + ' ' + [Convert]::ToBase64String($Inhoud))
    [Console]::Out.Flush()
}

function New-GraphAanmelding {
    # Only what this version of the module knows: -NoWelcome and -LoginHint came later than the rest
    param([string]$TenantId, [string[]]$Rechten, [string]$Upn, [bool]$Bewaren, [string[]]$BeschikbareParameters)
    $aanmelding = @{ TenantId = $TenantId; Scopes = $Rechten; ContextScope = $(if ($Bewaren) { 'CurrentUser' } else { 'Process' }); ErrorAction = 'Stop' }
    if ($BeschikbareParameters -contains 'NoWelcome') { $aanmelding['NoWelcome'] = $true }
    if ($Upn -and $BeschikbareParameters -contains 'LoginHint') { $aanmelding['LoginHint'] = $Upn }
    return $aanmelding
}

function Hide-Venster {
    # Only a window of its own: in Windows Terminal the visible window can also hold tabs of the administrator
    try {
        $venster = Add-Type -Name Moss365Venster -Namespace Moss365 -PassThru -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int n);
'@
        $h = $venster::GetConsoleWindow()
        if ($h -ne [IntPtr]::Zero -and $venster::IsWindowVisible($h)) { [void]$venster::ShowWindow($h, 0) }
    }
    catch { }
}

# ---- Sign in ----
try { [Console]::Title = 'Moss365 - Microsoft Graph PowerShell' } catch { }
try {
    Import-Module Microsoft.Graph.Authentication -ErrorAction Stop
    $aanmelding = New-GraphAanmelding -TenantId $TenantId -Rechten @($Rechten -split ',') -Upn $Upn -Bewaren $Bewaren.IsPresent `
        -BeschikbareParameters @((Get-Command Connect-MgGraph).Parameters.Keys)
    Connect-MgGraph @aanmelding | Out-Null
    $context = Get-MgContext
    if (-not $context) { throw 'Microsoft Graph PowerShell did not sign in.' }
    # A kept sign-in may belong to another tenant: never work in the wrong one
    $id = [guid]::Empty
    if ([guid]::TryParse($TenantId, [ref]$id) -and "$($context.TenantId)" -ne $TenantId) {
        throw "Signed in to another tenant ($($context.TenantId)) than the one of Moss365 ($TenantId)."
    }
    Send-Moss @{ s = 'verbonden'; account = "$($context.Account)" }
}
catch {
    Send-Moss @{ s = 'fout'; t = "$($_.Exception.Message)" }
    exit 4
}
if ($Verberg) { Hide-Venster }

# ---- Requests, one after the other, until Moss365 closes the input ----
while ($null -ne ($regel = [Console]::In.ReadLine())) {
    if (-not $regel.Trim()) { continue }
    $id = 0
    try {
        $v = $utf8.GetString([Convert]::FromBase64String($regel.Trim())) | ConvertFrom-Json
        $id = $v.id
        if ($Methodes -cnotcontains [string]$v.m) { throw "Method '$($v.m)' is not allowed." }
        if (-not ([string]$v.u).StartsWith($Graph, [StringComparison]::OrdinalIgnoreCase)) { throw 'Only Microsoft Graph is allowed.' }
        $verzoek = @{ Method = [string]$v.m; Uri = [string]$v.u; OutputType = 'HttpResponseMessage'; SkipHttpErrorCheck = $true; ErrorAction = 'Stop' }
        $koppen = @{}
        foreach ($k in $v.h.PSObject.Properties) { $koppen[$k.Name] = [string]$k.Value }
        if ($koppen.Count -gt 0) { $verzoek['Headers'] = $koppen }
        if ($null -ne $v.b) { $verzoek['Body'] = [string]$v.b; $verzoek['ContentType'] = 'application/json; charset=utf-8' }

        $antwoord = Invoke-MgGraphRequest @verzoek
        $inhoud = if ($antwoord.Content) { [byte[]]$antwoord.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() } else { [byte[]]@() }
        $kop = @{ id = $id; st = [int]$antwoord.StatusCode }
        if ($antwoord.Content -and $antwoord.Content.Headers.ContentType) { $kop['ct'] = "$($antwoord.Content.Headers.ContentType)" }
        if ($antwoord.Headers.RetryAfter -and $antwoord.Headers.RetryAfter.Delta) { $kop['ra'] = [int]$antwoord.Headers.RetryAfter.Delta.TotalSeconds }
        Send-Moss -Kop $kop -Inhoud $inhoud
        $antwoord.Dispose()
    }
    catch {
        Send-Moss @{ id = $id; fout = "$($_.Exception.Message)" }
    }
}
exit 0
