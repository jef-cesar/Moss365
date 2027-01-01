# Moss365

**Moss365** is a management app for **Active Directory, Entra ID and Exchange Online** (Microsoft 365) and **Google
Workspace**, for IT teams that manage one or more organisations (tenants). Users, groups, shared mailboxes, rooms, guests, licences, security and
Conditional Access on one screen, with the history of the organisation over time.

[![Latest release](https://img.shields.io/github/v/release/jef-cesar/Moss365?label=latest%20release)](https://github.com/jef-cesar/Moss365/releases/latest)
[![Build](https://github.com/jef-cesar/Moss365/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/jef-cesar/Moss365/actions/workflows/build.yml)

## Download

**[⬇ Download Moss365 for Windows (newest version)](https://github.com/jef-cesar/Moss365/releases/latest/download/Moss365.Desktop-stable-Setup.exe)**:
installs per user, no administrator rights, and updates itself.

- Without installing: [portable zip](https://github.com/jef-cesar/Moss365/releases/latest/download/Moss365.Desktop-stable-Portable.zip)
  (does not update itself).
- Check the download: [SHA256SUMS.txt](https://github.com/jef-cesar/Moss365/releases/latest/download/SHA256SUMS.txt)
  (until 1.0 the app is not signed, so Windows SmartScreen may warn).
- What is new: [release notes of the newest version](https://github.com/jef-cesar/Moss365/releases/latest), and every
  version in the [changelog](CHANGELOG.md).

> **Status**: on the way to 1.0. Every step of the [roadmap](docs/roadmap-1.0.md) is a release (0.x) on the
> [Releases](https://github.com/jef-cesar/Moss365/releases) page; previews (a version with a suffix) are prereleases.
> The interface is still in Dutch until the language step (R15).

## Getting started

1. [Download the setup](https://github.com/jef-cesar/Moss365/releases/latest/download/Moss365.Desktop-stable-Setup.exe)
   and check it against `SHA256SUMS.txt` (until 1.0 the app is not signed).
2. Run it (Windows 10 or 11, no administrator rights needed). The app updates itself from then on (Settings > Controle
   van deze pc > Updates). The zip in the release still works without installing, but does not update itself.
3. **Instellingen > Tenant inrichten**: type a domain of your organisation, sign in once as an Application or Global
   Administrator, and confirm the plan. The app creates the app registration `Moss365`, the profiles and their groups,
   and fills in the connection settings itself. Then **Controle van deze pc** installs what is missing.
   No app registration allowed in your organisation? Then choose there to work through Microsoft's PowerShell or with
   Microsoft's app: [Microsoft 365 without an app registration](docs/without-app-registration.md).

## How Moss365 works

- **Every change is a plan**: first a preview, then a confirmation, then the change log. Undo wherever possible.
- **The app can do no more than your own account**: delegated permissions, no secrets on disk or in a log.
- **Roles** in the app (Reader, Helpdesk, Administrator, Auditor, AppAdmin), enforced down to the engine.
- **Multiple tenants**, strictly separated, each with its own database.
- **AD, Microsoft 365 and Google Workspace side by side**: a tenant has one of them or several, and a coloured tag shows
  where somebody exists ([guide for Google](docs/google.md)).
- **Snapshots**: what the organisation looked like on any date, and the trend of every indicator.
- **A copy outside Microsoft 365**: a mailbox as an Outlook data file (PST), where you want it
  ([guide](docs/mailbox-export.md)).
- **Five languages** for the interface: English, Dutch, Brazilian Portuguese, French and German, following the Windows
  display language by default.
- **Data under your own control**: no telemetry, and no server or service of the makers needed; the data stays with
  the organisation.

## Roadmap

- [Roadmap to 1.0 (Desktop)](docs/roadmap-1.0.md): what comes first.
- [Roadmap Moss365 Server (web version)](docs/roadmap-web.md): after that.

## Licence

Moss365 is open source under the [European Union Public Licence v. 1.2](LICENSE) (EUPL-1.2). Outside contributions are
accepted under a contributor licence agreement, so paid support, installation on the organisation's own infrastructure
or a commercial licence can be offered next to the open version later. The app itself stays free.

Moss365 is not affiliated with Microsoft or Google. Microsoft 365, Entra ID and Exchange Online are trademarks of
Microsoft; Google Workspace is a trademark of Google.
