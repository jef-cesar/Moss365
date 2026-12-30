# Microsoft 365 without an app registration

Some organisations do not want an app registration for Moss365 in their Entra ID. Since 0.44.0 that is a choice per
tenant (U42 and U43 in the [roadmap](roadmap-1.0.md)), on *Tenant inrichten* and on *Verbindingen*. This page is the
study behind that choice, and explains how each way works.

## In short

There is no way to use Microsoft Graph without *any* app: every access token is issued to one. "Without an app
registration" therefore means **with an app of Microsoft** instead of one of your own. For Microsoft Graph PowerShell that
is the shared app *Microsoft Graph Command Line Tools* (`14d82eec-204b-4c2f-b7e8-296a70dab67e`), which Entra adds to the
tenant as an enterprise application at the first sign-in.

**Our advice stays an app registration of your own.** It is safer, not less safe: you see exactly what Moss365 may do, only
Moss365 gets it, and the profiles work. Choose one of the other two when the organisation does not allow one.

## The three ways

| | Own app registration (default) | Through Microsoft's PowerShell | With Microsoft's app for Graph PowerShell |
|---|---|---|---|
| App registration in your tenant | Yes, `Moss365`, made by the wizard | No | No |
| Who asks for the token | Moss365 | Microsoft's own module | Moss365, as Microsoft's app |
| Moss365 sees the access token | Yes, in memory | No | Yes, in memory |
| The permissions belong to | Moss365 only | The shared app: every tool that uses it | The shared app: every tool that uses it |
| Profiles in Moss365 | Yes | No (U43) | No (U43) |
| Conditional Access for Moss365 alone | Yes | No, only for the shared app | No, only for the shared app |
| Needed on the PC | Nothing for Entra | The module `Microsoft.Graph.Authentication` (2.34 or later) | Nothing for Entra |
| Speed | Several requests at once | One request after the other | Several requests at once |
| Reading without a window | Yes | No | Yes |
| Exchange Online | The same sign-in | Microsoft's module signs in, in the browser | Microsoft's module signs in, in the browser |

Every screen and every plan works in all three: only the way a request reaches Microsoft Graph differs. In all three, Moss365
can do no more than your own account: the permissions are delegated.

About the third way: Microsoft documents this app for its own PowerShell module. We found no page that supports other
programs signing in as this app, nor one that forbids it. If Microsoft changes the app, this way can stop working;
the other two do not depend on that.

## What to watch out for: the shared app

An administrator who allows a permission "on behalf of your organisation" allows it to the shared app, so to **everyone who
may use that app** and to every script that uses it. Nobody gets more than their own rights, but a script a user is tricked
into running can then use those rights without asking again. By default, everyone in the organisation may use the app.

So close it:

1. Sign in with Moss365 once, so that the app exists in the tenant.
2. In the Entra admin center: *Enterprise applications* > *Microsoft Graph Command Line Tools* > *Users and groups*: assign
   the administrators, **yourself first**.
3. *Properties* > *Assignment required?* > **Yes**.

*Nakijken wie deze app mag gebruiken* on *Verbindingen* shows whether this is done: whether the app is open to everyone, how
many people and groups are assigned, and which permissions count for the whole organisation. The security check of the
permissions of apps warns for it too, also for a tenant with its own app registration. Moss365 does not change it for you.

Taking permissions away later is done in Entra as well (*Permissions* of the same app). Turning a part off in Moss365 stops
Moss365 from asking for its permission and refuses its changes, but a permission allowed earlier stays with the shared app.

## How it works

### Through Microsoft's PowerShell

Moss365 starts one separate PowerShell process with a fixed script (`src/Moss365.Connections/Graph/Graph.ps1`), which stays
open while the app is open:

- It signs in with `Connect-MgGraph`, in a window of Microsoft. On Windows that is the Web Account Manager; Microsoft's module
  cannot turn it off for its own app, and it needs a console window. So the process has a window of its own, which is
  hidden after signing in. Windows Terminal is left alone, as that window can also hold your own tabs.
- Then it passes the requests of Moss365 to `Invoke-MgGraphRequest`: five methods, only to `https://graph.microsoft.com`.
  The module adds the token; Moss365 never receives it.
- It refuses a sign-in at another tenant than the one of Moss365.
- *Aangemeld blijven* lets the module keep the sign-in for your Windows account (`-ContextScope CurrentUser`); otherwise it
  only exists in that process (`-ContextScope Process`).
- Close the window or stop the process, and the next request signs in again.

*Controle van deze pc* checks the module and can install it.

### With Microsoft's app

The normal sign-in of Moss365 in the browser, with the client id of Microsoft's app and the permissions written out one by
one. *Aangemeld blijven* and *Lezen zonder venster* work as with an app registration of your own.

### Exchange Online

In both ways, Microsoft's module `ExchangeOnlineManagement` signs in by itself, in the browser. Moss365 keeps that process
open (`Exchange.ps1 -Sessie`), so you sign in once and not at every action. Graph signs in first, so that never two sign-ins
ask at the same time. Moss365 then compares the tenant you signed in to with its own: with an account of another
organisation it signs out again and does nothing.

### Permissions

Both ask for the same delegated permissions as the app registration would have: the basic ones, and those of the parts that
are on. An administrator who may grant them has to allow them once.

### Scripts

A script from the library that needs Exchange signs in with Microsoft's module itself, every time it runs; through
Microsoft's PowerShell also for Graph. `Invoke-MossGraph` keeps working. A script refuses another tenant too, so *Tenant ID* on
*Verbindingen* has to be the id, not a domain.

## Limits

- **No profiles** (U43): the sign-in carries no app roles. Whoever can sign in may do in Moss365 what their own rights in
  Entra and Exchange allow. The choice on *Organisatie* is kept, and counts again with an app registration of your own.
- **No reading without a window through PowerShell**: Microsoft can show its sign-in window at any time. AD is still read.
- **Not yet tested in a real tenant** ([issue 19](https://github.com/jef-cesar/Moss365/issues/19)). The process, the requests
  and the errors are tested with an imitation of the module; that requests and texts with accents pass through the real
  module (2.42.0) unchanged was checked against a server of our own. The sign-in window itself was not.
- **A kept sign-in** of Microsoft's module belongs to your Windows account, not to Moss365: turning *Aangemeld blijven* off or
  choosing another way does not remove it. `Disconnect-MgGraph` in PowerShell does.
- National clouds (such as US Government) are not supported, as in the rest of Moss365.

## Sources

- [Connect-MgGraph](https://learn.microsoft.com/en-us/powershell/module/microsoft.graph.authentication/connect-mggraph) and
  [Set-MgGraphOption](https://learn.microsoft.com/en-us/powershell/module/microsoft.graph.authentication/set-mggraphoption):
  the sign-in, `-ContextScope`, and that the Web Account Manager stays on for Microsoft's own app.
- [Invoke-MgGraphRequest](https://learn.microsoft.com/en-us/powershell/module/microsoft.graph.authentication/invoke-mggraphrequest).
- [Grant tenant-wide admin consent](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/grant-admin-consent):
  consent for the organisation gives every user access to the app, unless assignment is required.
- [Connect-ExchangeOnline](https://learn.microsoft.com/en-us/powershell/module/exchangepowershell/connect-exchangeonline).
