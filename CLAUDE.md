# Moss365 - notes for contributors and coding agents

**Moss365**: a Windows management app for Active Directory, Entra ID and Exchange Online (Microsoft 365), open source
under the EUPL-1.2. Public repository: never add personal or organisation data (see `CONTRIBUTING.md`; the privacy
check in `.github/workflows/privacy.yml` refuses e-mail addresses outside the example domains, public IPs and a secret
blocklist). The maintainer does not write code: changes must be tested, documented and built by GitHub Actions.
Motto: **data under your own control** ("data in eigen beheer"): the Desktop stays a full edition after 1.0 (U14); no
feature needs a server or a service of the makers.

Plan: [docs/roadmap-1.0.md](docs/roadmap-1.0.md). Current state: R1 to R14 are done (0.37.0); R16 to R20 have their first
version in 0.39.0 and are complete in 0.40.0 (only the test in a test tenant remains, issue 19); G0, the platform basis,
has its first version for 0.41.0 (issue 46), and so have R21 (issue 44: every item; the logon name in AD stays a limitation,
issue 57), G1 (issue 47: reading Google Workspace, every item in 0.42.0) and G2 (issue 48: writing in Google, every item in 0.42.0); the wizard for Google (U41) came with 0.43.0, Microsoft 365 without an app registration (U42) with 0.44.0, G3 (issue 49: onboarding and offboarding over all platforms) with 0.45.0, G4 (issue 50: Google in security, devices, licences and reviews) with 0.47.0 and G5 (issue 51: hybrid environments and following a migration) with 0.48.0 (there is no 0.46.0), R22 (issue 45: the Exchange mailbox as PST, U45) with 0.49.0, and Google on every screen with tags for where somebody exists (U46) with 0.50.0; R15: every screen, Core and the connections take their text from the dictionaries since 0.38.5 (translations still to be reviewed by native speakers): code in English, one database
per tenant, several tenants, snapshots, the set-up wizard, maintenance, encryption, updates and the script library. The code targets .NET 10 (U22, in the CHANGELOG under 0.39.0: .NET 8 has no support since 10 November 2026; `bunit` stays 1.40 until a separate move to bUnit 2). Next, before 1.0 (decided 26 November 2026, U15): R16 security advice (explanation, solving as a plan, guided for high risk, exceptions, hardening score, compromised account), R17 devices and Intune (a destructive action: one device per plan, never a personal device; a device record is deleted only after 90 days disabled), R18 own data (sign-in and audit logs kept locally, reading without a window), R19 the overview (All tenants: only scores and counts, never stored together), R20 access reviews; then (27 November 2026, U27 and U28) G0 the platform basis (Google Workspace as a third system per tenant,
platform labels, where the mail lives, linking persons, the source of truth), R21 edit every object (every field, one
intuitive way of editing, plans with undo), R22 the mailbox as PST at offboarding, and G1 to G5 Google Workspace
(roadmap chapter 15: read, write, onboarding and offboarding over all platforms, security and costs, hybrid and
migration); then the native-speaker review of R15 and 1.0. Open work is in the
GitHub issues (label `roadmap` per step, `limitation`, `test`). The interface texts move to dictionaries (R15, [docs/translating.md](docs/translating.md)): new text in a screen goes through `T["key"]` (in Core and Connections `Texts.T["key"]`, never in a `static readonly` field or `const`) with the key in all five `Localization/Texts/*.json`, and `tests/Moss365.Tests/Localization/untranslated.txt` may only go down; the inventory
keeps the (Dutch) CSV file names of `tools/Export-Inventaris.ps1` (they are also the table names of the snapshots). Script headers are English since 0.18 (`Name:`, `Version:`, ...); the
Dutch keys of older scripts are still read. Data saved before 0.11 uses Dutch
property and enum names: `Storage/LegacyNames.cs` reads them (use `WithLegacyNames()` on every `JsonSerializerOptions`
that reads saved data, and `LegacyNames.TryParseEnum` for enum names stored as text).

## Layout

- `src/Moss365.Core` (net10.0): all logic, no UI, no Windows dependencies, fully tested.
- `src/Moss365.Connections` (net10.0): AD via LDAP, Graph via HttpClient + MSAL, Exchange via a separate PowerShell
  process with the embedded `Exchange/Exchange.ps1` (fixed commands, ASCII only), scripts via `Scripts/Startup.ps1`.
- `src/Moss365.UI` (Razor class library): the screens; logic in screens limited to presentation. `TenantHub` holds the
  tenants; every tenant has its own `ManagementState` (database, connections, sign-in). Screens get the open tenant's
  state (scoped); switching reloads the page.
- `src/Moss365.Desktop` (net10.0-windows10.0.17763.0, WPF + BlazorWebView): the window and dependency injection only.
  The Windows version in the target framework is needed: BlazorWebView 10 uses `WebView2CompositionControl`, which needs
  the Windows SDK projection (without it 0.39.0 stopped at the start; the start test in `build.yml` checks it).
- `tests/Moss365.Tests`: xUnit for the core, bUnit for the screens; `tests/powershell` and `tools/tests`: Pester.
- `config/organisatie.json`: the sample organisation (Contoso, made up).
- `scripts/`: the script library (header `<#MOSS365 ... #>`), shipped in the download.
- Storage: `%LOCALAPPDATA%\Moss365\moss365.db` (`AppDatabase`: the list of tenants) and
  `tenants\<id>\tenant.db` (`Database`): everything of a tenant, files included (`IFileStore`, table File). Never data
  of two tenants in one database, list, plan, export or log; never loose files next to a tenant database.
- Snapshots (`Storage/Snapshots.cs`, R4): every read becomes a snapshot (tables Snapshot, Object, Version); only
  changed rows are stored. `ManagementState.AsOf`/`IsHistoric` shows the past read only: `Can` refuses writes and
  `ExecuteAsync` throws, so every new write path must go through those. `DataAt` keeps the last snapshot it built;
  `KpiCount` keeps the counts per `KpiSource` and `ExecuteAsync` clears them. A full Graph read asks group members in
  `$batch` calls of 20 (`GraphClient.BatchGetAsync`), with a request of its own for what the batch did not answer.
- Set-up (`Core/Setup`, R5): `TenantSetup.Assess` compares what the wizard read with `AppManifest` and plans only the
  difference; `TenantSetupConnection` runs it with the Graph PowerShell client. Keep `AppManifest` and
  `tools/Register-App.ps1` the same (permissions, app role ids). A broad or rarely needed permission belongs to a part
  (`Setup/PermissionParts.cs`, U25, U26; `OrganisationConfig.PermissionParts`; `-Onderdelen` in the script): asked
  only when the part is on, taken away when it is off, and the engine refuses the changes of a part that is off.
  Google (U41): `Setup/GoogleSetup.cs` (`Assess` compares gcloud's `GcloudState` and the check of the project with what
  is needed; the actions `GcloudCreateProject`, `GcloudEnableServices`, `GcloudCreateServiceAccount`,
  `GcloudCreateGmailKey`, role Settings), run by `Connections/Google/GcloudSetup.cs` (gcloud of the PC, fixed
  commands with checked arguments; the key comes back in `Secret` and `ManagementState.ExecuteGoogleSetupAsync` keeps
  it with `SaveGmailKey`), shown by `GoogleSetupPanel` on `inrichten` (which fits Microsoft 365 or Google;
  `?systeem=google`); the consent screen, the OAuth client and the domain-wide delegation stay by hand and are checked
  afterwards. `GoogleSetup.Steps` decides the five steps and which one is open (one clear thing to do); `ProjectNumberOf`
  the client id finds the project it belongs to; `GcloudLocator` finds gcloud also when PATH is from before the
  installation. An API that is off is `ApiOff` (`GoogleConnection.cs`): one sentence with its page. The check of the PC
  (`Connections/Check/SystemCheck.cs`) only looks at what the systems of the tenant need (`ConnectionSettings.Systems`).
- Without an app registration (U42, U43, [docs/without-app-registration.md](docs/without-app-registration.md)):
  `ConnectionSettings.MicrosoftSignIn` (`AppRegistration`, `PowerShell`, `MicrosoftClient`; `WithoutApp`), chosen with
  `ManagementState.SetMicrosoftSignIn` on `MicrosoftSignInPanel`. Only the transport under `GraphClient` differs:
  `PowerShellGraphHandler` -> `PowerShellSession` (`Connections/Graph`) -> one process with the embedded `Graph.ps1`
  (`Connect-MgGraph`, `Invoke-MgGraphRequest`; only Microsoft Graph, five methods; Moss365 never gets the token), so a new
  Graph call works in every mode by itself. `MicrosoftClient` is MSAL with `AppManifest.GraphPowerShellClientId` and
  `PermissionParts.GraphScopes`. Exchange and the scripts then sign in with Microsoft's modules (no token from Moss365): `ExchangeSession` keeps one
  process open (`Exchange.ps1 -Sessie`), and a sign-in at another tenant is refused (`Test-ExoTenant`, `Assert-MossTenant`). Always
  use `ManagementState.RolesMode` (Off without an app), never `Config.RolesModeEffective`, to decide on rights. The shared app
  of Microsoft: `IGraphConnection.ReadSharedAppAsync` (`SharedApp`), also in the check `app-rechten`. In PowerShell mode
  nothing of Entra is read without a window.
- Maintenance (`Storage/Maintenance.cs`): retention in `OrganisationConfig.Retention`; cleaning up is always preview,
  confirmation, archive (change log, access log), then remove. `RemoveSnapshots` keeps every remaining date exact
  (a test compares all of them).
- Encryption (`Storage/Encryption.cs`, `TenantHub.Encryption.cs`, [docs/encryption.md](docs/encryption.md)): a random
  key per tenant, opened with `Database(path, key)`; moss365.db keeps only the protected key. Never log a key, password
  or recovery key; `TenantHub.Open` throws `TenantLockedException` until the tenant is unlocked. A new tenant is encrypted
  with the Windows account by default (U24: `TenantHub.AddNew` with a key from `NewKey`, after the recovery key is
  confirmed on Tenants; `TryKey` accepts the key while the database does not exist yet).
- Updates (R7): Velopack, pack id `Moss365.Desktop` (never `Moss365`: Velopack removes its install folder on uninstall,
  and `%LOCALAPPDATA%\Moss365` holds the data). `Program.Main` runs `VelopackApp` first. `AppUpdates` refuses while
  anything runs or is open and copies every database first. The release workflow packs channel `stable`, or `preview`
  for a version with a suffix. The job `release` only runs for a new `Version` and publishes it right away (U23, the
  maintainer's approval, was reverted on 27 November 2026): raising `Version` is the decision to release, so only with
  the maintainer's go-ahead.
- Script library (R8, `Scripts/ScriptIndex.cs`): `scripts/index.json` must match `scripts/` (a test; regenerate with
  `MOSS365_WRITE_INDEX=1`, see CONTRIBUTING). Downloads are checked against the SHA-256 in the index; pins per tenant in
  `scripts/pins.json` of the tenant store. Never change the bytes of `scripts/` through Git (`.gitattributes`).
- Systems per tenant (0.19; G0: `TenantInfo.Systems`, any combination of AD, Microsoft 365 and Google Workspace,
  `TenantSystemsInfo.Effective`: nothing chosen is AD and Microsoft 365): connections always use
  `ManagementState.EffectiveSettings`, never `Settings`, so that nothing touches a system the tenant does not have;
  screens check `State.HasAd` / `State.HasMicrosoft365`, the menu `Access.FitsTenant`. Without AD, `State.Data` leaves
  every AD object out (`InventoryData.WithoutAd`); background steps update the full data (`_data`), never `Data`.
  Without Microsoft 365, `State.Data` leaves out Entra and Exchange (`WithoutMicrosoft365`), without Google
  `WithoutGoogle`; `Access.FitsTenant(path, State.Systems)` decides the menu, the settings and Ctrl+K (a test checks all
  seven combinations; `koppelingen` and `bron` need two systems).
- Platform labels (G0, U30): `Changes/Platforms.cs` (`Platform`: AD, Entra ID, Exchange Online, Exchange on-premises,
  Intune, Google Workspace, Gmail; a name and a fixed colour, never a logo; `Platforms.Of(change)` by the first word of
  the action, `OfLog` for the change log, `OfTable` for the snapshot tables), shown by `PlatformLabel` on plan steps, the
  change log, the differences between snapshots and the sections of pages. A new kind of section or action gets its label.
- Where the mail lives (G0, U31): `Mail/MailLocations.cs` (a default per tenant, per person by hand or by the domain,
  `Classify` of MX hosts, `Differing`), document `postlocatie` (`ManagementState.Mail.cs`, in the change log); the MX
  check through `IConnectionFactory.Dns` (`Connections/Dns/MxLookup.cs`, one UDP question to the DNS servers of the PC,
  only counts in the technical log); page `postlocatie`. Screens for mail work with `State.MailOf(person)`.
- Google Workspace (G1, [docs/google.md](docs/google.md)): `Connections/Google/GoogleSignIn.cs` (OAuth for installed
  apps with PKCE and a loopback `TcpListener`, through `SignInStatus`; the scopes of `GoogleParts.BaseScopes` and of the
  parts that are on; an account outside the domain is refused; tokens only in memory, never without a window) and
  `GoogleConnection.cs` (Directory API with paging);
  `IConnectionFactory.Google`, settings `GoogleDomain`/`GoogleClientId`/`GoogleClientSecret` (only through
  `EffectiveSettings` for a tenant with Google), lane "Google" in `StartLoading`, `InventoryComponent.Google` and the
  tables `google-gebruikers.csv`, `google-groepen.csv`, `google-eenheden.csv`, `google-agendabronnen.csv`,
  `google-rollen.csv`, `google-licenties.csv`; `tools/Register-GoogleApp.ps1` (gcloud). A Google scope that can also
  write is a part (`Setup/GoogleParts.cs`, U40: licences, group settings; `ConnectionSettings.GoogleParts`; the alerts go
  only through the service account, `NeedsServiceAccount`, `AlertScope`: their scope in a sign-in makes Google refuse it all),
  asked only when on. Stay signed in keeps the refresh token in document `google-aanmelding` (DPAPI). The logs go to
  `LocalLog` as kinds `google-signin`, `google-audit`, `google-alert`. Editions are data (`Google/GoogleEditions.cs`).
  Writing (G2): `TargetSystem.Google`, the actions `Google...`/`Gmail...` (labels Google Workspace and Gmail), run by
  `GoogleConnection` as an `IExecutor` (`Google/GoogleExecutor.cs`; 409/404 for what is already so is a success; a user
  is never deleted); plans in `Core/Google/GooglePlans.cs` (users; `GooglePlans.Source`/`Followed`: what Entra
  provisioning or Directory Sync carries is refused and changed at the source), `GoogleGroupPlans.cs` (groups, members
  with their role through `GoogleSetGroupMemberRole`, settings, resources, licences) and `GmailPlans.cs`; screens
  `GoogleUserEditor` and `GmailCard` on the person page, `GoogleNewUserForm` on `nieuw`, pages `google-groep/<id>` and
  `google-bron/<id>` (the lists are `groepen` and `rooms`, U46). Members (`ReadMembersAsync`) and Gmail settings (`ReadGmailAsync`, in the access log) are read on
  demand, never in a snapshot. The part `gmail-settings` (U34) works through a service account: its JSON key in
  document `gmail-serviceaccount` (`ConnectionSettings.GmailKeyStore`, DPAPI in `ConnectionFactory`, never shown or
  logged; `GmailKey.Parse` only accepts Google's token address), tokens per user from a JWT with RS256
  (`Connections/Google/GmailTokens.cs`, only `GoogleParts.GmailScopes`); `Register-GoogleApp.ps1 -Gmail`. The roles:
  password and signing out Helpdesk, members GroupMembers (an owner or manager Manage), a Google administrator as
  target needs Privileged.
- Where somebody exists, and one list per subject (U46): `SystemTags` (a tag AD/365/Google only for the systems somebody is
  in, and nothing at all when `State.SeveralSystems` is false; next to `PlatformLabel`, which names the platform of a step)
  from `Person.Systems`/`SystemsOff`; `SystemSelect` with `Changes/SystemFilter.cs`. `Inventory/ListRows.cs`: `GroupRow`
  (AD, cloud and Google groups in one list; the id of a Google group has the prefix `google:`), `RoomRow`, `PersonGroup`;
  `Inventory/PersonFields.cs`: a value once with its systems, every value when they differ. Google groups of a person are
  read on demand with `GoogleGroupsRead` and kept in memory for a quarter of an hour (`State.GoogleGroupsKnown`); mirror
  (`MirrorGoogle`), job profiles (`GoogleProfile`, `ProfileStatus.NotRead`) and the person page use them; a copy is always an
  ordinary member. A screen must also make sense in a tenant with only Google: `State.LiveParts`, `BiStatistics.Fits`.
- Onboarding and offboarding over all platforms (G3): `Changes/OffboardingPlans.cs` (`Build` with an `OffboardingContext`
  read by `ManagementState.Leaving.cs`: where the mail lives, the source of Google, its groups and Gmail settings; returns
  the plan, notes, and `Later` steps that `ScheduleRest` puts under Gepland) and `OnboardingPlans.WithGoogle`. A suspended
  Google account gets no mail: with a reply or forwarding in Gmail it stays on until the last day with an unknown password.
  New choices in `OffboardingOptions` are off by default (they are saved in scheduled actions). `Google/GoogleLeaver.cs`:
  the parts `google-data-transfer` and `google-vault`, `GoogleTransferData`/`GoogleExportMailbox` (the id of the job is the
  message in the change log; `Jobs` finds them back, nothing else is kept), `GoogleRemoveExport`, `GoogleClearRecovery`;
  calls in `Connections/Google/GoogleLeaverCalls.cs`; screen `GoogleLeaverJobs`; files of a person go through
  `Storage/SavedFile.cs` (a folder of choice, `.part`, MD5 of the source, SHA-256, never overwritten).
- Google in security, devices, licences and reviews (G4): `Google/GoogleSecurity.cs` (nine checks, keys `google-...` in
  `GoogleSecurity.Keys`; what was not seen is Unknown with the reason, never OK; `Worst` of its own, because Unknown is
  the highest `CheckStatus`), `Google/GoogleAdvice.cs` (the fixes, in the solve chain of `SecurityAdvice`; a closed group is
  one plan, the rest guided), read by `ManagementState.GoogleSecurity.cs` through
  `Connections/Google/GoogleSecurityCalls.cs`. Google has no API to write the settings of the Admin console, 2-Step
  Verification or DKIM: the advice says where. Reading parts `google-policies` (Policy API, super administrator) and
  `google-devices` (phones and ChromeOS with the sign-in; computers with endpoint verification only through the service
  account, a token of its own with `GoogleParts.DeviceScope`; the scopes to delegate are `GoogleParts.DelegationScopes`).
  SPF, DKIM and DMARC through `IMxLookup.TxtAsync` (only the fixed prefixes). Devices: `GoogleDevice` in
  `DeviceAnalysis.Combine` (by serial number), table `toestellen-google.csv`. Licences: `LicenceAnalysis` counts both
  platforms (`WastedLicence.Google`, the price per SKU id). Reviews: `ReviewKind.GoogleRole`/`GoogleGroup` (the members are
  read when the review opens: `MembersToRead`, `WithReviewMembersAsync`).
- Hybrid environments and migration (G5, [docs/hybrid-and-migration.md](docs/hybrid-and-migration.md)): `Linking/SourceOfTruth.cs`
  also asks `EntraUsers` (from Google), `NotCarried` (fields the synchronisation leaves out) and where people sign in
  (`SignInPlace`); a circle is refused. `Changes/HybridPlans.cs` with a `HybridContext` (`State.Hybrid`) wraps `AttributePlans.User`:
  a field goes to its source, and to Google too when that stands on its own; every caller that writes user fields passes it.
  `Linking/PersonDifferences.cs` compares per person (status, no counterpart, mailbox, fields) and makes the plan (only
  ever blocks), page `vergelijk`; `AdEntraComparison` stays for the KPI. Migration: `Migration/MigrationPlan.cs` (document `migratie`: direction,
  waves, ticks; `migratie-groottes`: sizes) and `MigrationSteps.Compute` (what is seen, ticked, not needed or open, per person
  and for the tenant), `ManagementState.Migration.cs`, page `migratie` and `MigrationCard` on the person page. Moss365 copies
  nothing and writes nothing on the platforms here; a tick is a change log line with action `Migration`. While one runs,
  `MailLocationSettings.DomainsAside` keeps the MX records from moving persons. Sizes: `ReadUserSizesAsync` (Graph usage
  reports, beta; Google with the part `google-usage`).
- The mailbox as PST (R22, U45, [docs/mailbox-export.md](docs/mailbox-export.md)): `Core/Pst` writes the file format ([MS-PST];
  no package), `Core/Mail/Export` maps Graph items to Outlook properties (`OutlookItems`, `OutlookSeries`, `OutlookPeople`)
  and `MailboxSaver` writes them (a `.part` until it is whole, never overwritten, a next file from 45 GB, stops at 1 GB
  free), read by `Connections/Graph/GraphMailbox.cs` (Graph v1.0, never `exportItems`). The action
  `ExchangeExportMailbox` runs in `GraphConnection` and fails when something is missing in the file, so that nothing
  follows that can take the mailbox away. `Changes/MailboxExportPlans.cs`: Full Access for a while (parameter `tijdelijk`),
  save, take it away (`Change.Always`: also after a stop); `LeftOver` finds access that stayed behind in the change log
  (`TemporaryAccessCard`). `OffboardingPlans.SaveMailbox` puts licences, licence groups and `AdMove` after it.
  `ManagementState.MailboxExport.cs`: `Saving` (progress on every page through `SavingChanged`, not `Changed`),
  `StopSaving`, `AnythingBusy` (ask this before anything that touches the database). The window: `IAppEnvironment.ChooseNewFile`.
  `PlanExecutor` writes the change log per series and passes progress to an executor that takes it.
- Linking persons (G0, U32): `Linking/PersonLinks.cs` (AD and Entra by the anchor as before; a Google account by address,
  employee id, alias; links by hand win, document `koppelingen`; doubtful cases, also AD accounts not synchronised next
  to a cloud account with their address), applied in `State.Data` once there are Google users; page `koppelingen`.
- Source of truth (G0, U33): `Linking/SourceOfTruth.cs` (chains per kind, proposed from the synchronisation, asked for
  Google: itself, from Entra, from AD), document `bron`; page `bron`. A change goes to the source
  (`AttributePlans.ViaAd` for a synchronised account; a test proves it).
- Editing every object (R21): a user through `AttributePlans` (the field table `Fields`: AD attribute, Graph property or
  both; a Graph-only field such as `usageLocation` is written in Entra also for a synchronised account; `ValidValue`
  checks while typing) and `EditUser` in sections; guests `GuestPlans.Edit`/`InviteAgain`; computers
  `Devices/ComputerPlans.cs` (`ComputerEditor`); group settings `GroupPlans.Settings` (`GroupSettingsEditor`; Exchange
  through the fixed `GroepInstellen`); mailbox settings `MailboxPlans.Settings` (`PostvakInstellen`; the primary address as `WindowsEmailAddress`, the old one stays
  an alias; `MailboxPlans.AddressHolder` refuses an address another recipient has). The UPN is a `SignInFields` field (a
  confirmation on the page); the sAMAccountName is never changed: it is the person key (`ad:<sam>`) and the snapshot key.
  `accountExpires` goes through `AttributePlans.ExpiryValue` (file time of the start of the next day; "0" is never).
  The primary address of a person: `AdSetProxyAddresses` (mail and the whole proxyAddresses list, `WithPrimary`) for an
  account from AD, `WindowsEmailAddress` on the mailbox otherwise. Mail contacts: `InventoryData.Contacts` (table
  `exo-contacten.csv`, read with `LeesPostvakken`/`LeesObjecten`; `ExchangeData.Contacts` null = not read, keep them),
  `Changes/ContactPlans.cs` through the fixed `ContactAanmaken`/`ContactInstellen`; pages `contacten` and `contact/<smtp>`.
  Working hours of a room: `ExchangeRoomWorkingHours` through the fixed `Werkuren` (`PlanBuilder.WorkDaysText` makes
  the days comparable). Extension attributes: `UserDesired.ExtensionAttribute1..15`, in Graph as
  `onPremisesExtensionAttributes.extensionAttributeN` (`GraphConnection.AttributesContent` nests a key with a dot). Every yes/no value
  of `Exchange.ps1` goes through `$JaNee`. Reading a new field: add it to the reader, `InventoryWriter` and
  `InventoryLoader`; `Snapshots.SameRow`/`SameAsBefore` make a column read for the first time no change.
- Organisation settings (R9): naming in `Configuration/Naming.cs` (`OrganisationConfig.Naming`, used by
  `PlanBuilder.NewUser`), suggestions in `Setup/OrganisationSuggestions.cs` (shown by `SuggestionsPanel` on Organisatie
  and in the wizard), templates in `Configuration/OrganisationTemplates.cs` (only add what is missing). Job profiles
  (0.22): `OrganisationConfig.JobProfiles` (groups and mailboxes by name; `JobProfiles.BumpVersions` on save),
  `Changes/JobProfilePlans.cs` (compare, apply, from a person, holders); who got which version: document
  `functieprofielen` (`ManagementState.ProfileAssignments`). "Profiles" in `ProfilesRequired` are the app roles; since 0.30
  `OrganisationConfig.Roles` (`RolesMode`: Off, Transition, Required; `RolesModeEffective`) decides, per tenant. New users
  in the cloud (0.31): `Changes/CloudUserPlans.cs` (`GraphCreateUser`, password only in `Secret`); `GraphConnection`
  remembers ids it just created or invited, so later steps of the same plan can use the UPN or address. Logon scripts
  (0.32): `LogonScripts/LogonScripts.cs` (analysis, explanation, diff, plans), `ILogonScriptShare` (real: `Ad/NetlogonShare.cs`),
  writing through `AdWriteLogonScript` in `AdLdap`; versions are the change log entries. Helpdesk (0.33):
  `Helpdesk/HelpdeskTools.cs`; a Temporary Access Pass comes back in `Change.Secret` (never logged); BitLocker, LAPS and
  message trace go through `ManagementState.Helpdesk.cs`, which writes the access log. "Stay signed in" keeps the MSAL
  cache in the tenant database, DPAPI-encrypted (`ProtectedTokenStore`), only when chosen. Security checks (0.34):
  `Security/SecurityChecks.cs` computes OK/attention/problem/unknown from readings (`IGraphConnection.ReadAppsAsync`, ...,
  `IAdConnection.ReadSecurityAsync`/`ReadGpoAsync`, `IExchangeConnection.ReadForwardingAsync`); run by `ManagementState.SecurityChecks.cs`. Advice (R16): `Security/SecurityAdvice.cs` (the explanation per check in
  `advice.<key>.what/why/fix/risk`, weights, MITRE and Learn links, accepted risks as change log lines `AcceptRisk`,
  the hardening score); document `beveiligingscontroles` keeps the last results, the accepted risks, the score per
  day and the result of every check per day (`SecurityResults.History`, 400 days: what was open on a date in the past). `SecurityCheckResults` applies the accepted risks; an unknown result never replaces a real one kept earlier. A compromised account:
  `Security/CompromisedAccount.cs` (block in AD, a cloud account in Entra, new random password in `Secret`, revoke
  sessions, out of privileged AD groups; never deletes), shown by `CompromisedCard` on the user page.
  Solving advice (R16): a `CheckRow.Fix` (with `FixData` from the reading) names what solves it: an account flag of
  `SecurityAdvice.AccountFlags` (`AdSetAccountFlag`), a kind of `Security/AdHardening.cs` (`AdHardening`, only
  `AdHardening.Kinds`; also the check of the privileged AD groups, found by well-known SID), of `Security/TenantAdvice.cs`
  (`GraphUpdatePolicy` only for `TenantAdvice.PolicyTargets`, `GraphRoleEligibility` for PIM) or of
  `Security/ExchangeAdvice.cs` (`ExchangeOrganisationSetting` through the fixed `OrganisatieInstellen` of Exchange.ps1,
  only `ExchangeAdvice.Settings`; SPF and DMARC read with Resolve-DnsName in that process), or a library script
  (`script:Name`, e.g. `scripts/Security/Reset-KrbtgtPassword.ps1`). `SecurityAdvice.Solve` makes one plan of what is not
  guided; a guided fix (U16: delegation, Protected Users, SMS and voice, SMTP AUTH) is `SolveRow`, one line per plan.
  Every write permission belongs to a part (`PermissionParts`, U25), refused by the planner and the engine when off;
  `TenantAdvice.Refusal` and `ExchangeAdvice.Refusal` are in the refuse chain. Everything is undone through `Previous`. Licences (0.35): `Licences/LicenceAnalysis.cs`
  (waste, costs with `OrganisationConfig.LicencePrices`, against job profiles); `GraphRemoveLicences` takes optional `skuIds`.
  Devices, Teams and SharePoint (0.36): `Devices/DeviceAnalysis.cs` (stale computers, systems, Intune, groups without
  owner/with guests/unused, sites); reads `IAdConnection.ReadComputersAsync`, `IGraphConnection.ReadIntuneDevicesAsync`/
  `ReadCollaborationAsync` (usage reports from the beta endpoint, JSON); disabling computers is `AdDisableAccount`.
  Devices and Intune (R17): the end of support per system and build is data (`Devices/lifecycle.json`, `Lifecycle.Of`);
  `DeviceAnalysis.Combine` makes one list over AD, Entra (`ReadEntraDevicesAsync`) and Intune with findings. Actions on
  Intune devices are `IntuneDeviceAction` changes from `Devices/DevicePlans.cs` (safe: Helpdesk; rename and retire:
  Manage; wipe and fresh start: Manage, the device name typed, never a personal device); `DeviceSafety` checks every
  plan in the planner and in the engine (never a personal device, one device to wipe per plan), like `CaSafety`, and
  `GraphConnection` asks Intune again before wiping. Only a rename or a new primary user can be undone. Offboarding
  takes the person's devices along (`LeaverDevices`: retire a personal device, never a wipe). Every read on Toestellen
  is a snapshot of the device tables (`Devices/DeviceSnapshot.cs`, `toestellen-*.csv`, no moment of last seen); on a
  date in the past `AdComputers`/`IntuneDevices`/`EntraDevices` come from that snapshot. Compliance (U26):
  `Devices/Compliance.cs` (`ComplianceAnalysis`, `ComplianceTemplates`; `IGraphConnection.ReadComplianceAsync`, per device
  `ReadDeviceComplianceAsync` from the beta), read with the devices and never in a snapshot; the baselines and the setting
  for devices without a policy (`IntuneSetComplianceSettings`, all settings as read with one changed) are plans of the part
  `compliance-policies`. Clean-up (U18, U25): `Devices/DeviceCleanup.cs` (disable after 90 days not seen, delete after 90
  days disabled with the Intune record first and a BitLocker warning; never hybrid joined or Autopilot, and
  `GraphConnection` asks Entra again); Entra only with the part `entra-device-cleanup`. `PermissionParts.Refusal` is in the
  refuse chain of `ManagementState.ExecuteAsync`: the engine refuses a write of a part that is off.
  Own data (R18): `Security/LocalLogs.cs` decides which sign-ins are kept (failed, risky, administrators, emergency
  accounts) next to the whole directory audit log; table `LocalLog` (migration 5, `Storage/LocalLogStore.cs`, never a
  line twice) is filled after every read of Entra (`ManagementState.LocalLogs.cs`) while `Retention.KeepLocalLogs` is
  on (the default) and cleaned up by maintenance after `Retention.LocalLogDays`; screen `bewaarde-logboeken`
  (Permission.SignIns, writes the access log). Since your last visit: `Security/SinceLastVisit.cs` (audit lines,
  privileged AD groups between the snapshot of the last visit and now, emergency sign-ins, minus the change log);
  the start screen marks the visit once per session (`ManagementState.BeginVisit`, document `laatste-bezoek`), reading
  without a window never does. Reading without a window: `Scheduling/Unattended.cs` (the task XML for the Task
  Scheduler, an interactive token and never a password, what a tenant can read), `Moss365.exe --lezen <tenant id>`
  (`Desktop/Headless.cs`: skips while the app is open, never a sign-in link, `ConnectionFactory(withoutWindow: true)`),
  `ManagementState.RunUnattendedAsync` (AD and Entra only, never a write), `IAppEnvironment.Scheduler` (schtasks in
  `Desktop/WindowsTaskScheduler.cs`), page `lezen-zonder-venster`.
  Access reviews (R20): `Security/AccessReviews.cs` (privileged AD groups, admin roles, Entra groups with a role, shared
  mailboxes, app permissions from the check `app-rechten`; reviewer and interval per subject in document
  `toegangsreviews`; each decision a change log line with action `Review`; removals as plans for AD groups and
  mailboxes only: no permission to change roles, role-assignable groups or apps), page `toegangsreviews` (Security to
  see, Manage to record); `AccessReviews.Summary` goes into the period report and, as the pseudo-check
  `toegangsreviews`, into the standards.
  The overview (R19): `Reporting/Overview.cs` (tiles with a key, block, link and trend; the layout per role, kept per
  person in document `overzicht-indeling`), computed by `ManagementState.Overview.cs`; after a read the own tiles are kept
  per day in `KpiStand` with the prefix `overzicht:` (counts only). The start screen shows the blocks; the inventory is
  the settings page `inventaris`. All tenants: `TenantHub.Summaries` with `Database.ReadCounts` (opened only to read,
  no migration, no state of the tenant), page `alle-tenants`; never stored or exported together. Board summary:
  `Reporting/BoardSummary.cs` (overview, scores and `PeriodReport.AppendBody`).
  Reporting (0.37, `Reporting/`): `PeriodReport` (from `ReadKpiSnapshot` and the change log; `ToHtml`/`ToCsv`, CSV never
  starts a cell with a formula), `DataQuality`, `Standards` (checks mapped to NIS2/CIS), `GuestRenewal` (document
  `gastenverlenging`), `StaffRequests` (document `aanvragen`; decisions are change log lines with action `Request`),
  `ServiceHealth` (`IGraphConnection.ReadServiceHealthAsync`), `TenantComparison` (only differences, nothing stored).
- Menu (0.21, `UI/Services/MenuModel.cs`): the main menu groups and the settings side bar; a new page is added there
  (and to `Access` for its role). Settings pages use `@layout SettingsLayout`; Ctrl+K searches `MenuModel.AllPages`.
- `CHANGELOG.md`: a release is created when `Version` in `Directory.Build.props` has no release yet; the text comes
  from the `## <version>` section.

## Build and test (Linux works too)

```
dotnet test tests/Moss365.Tests
dotnet publish src/Moss365.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## Rules (see also CONTRIBUTING.md)

- Every write is a plan: preview (`PlanView`), confirmation, execution (`PlanExecutor`), change log. Undo via
  `Change.Previous` and `Undo`.
- Never store or log secrets. The technical log holds no names, parameters or secrets (a test checks this).
- Roles are enforced on the page (`Access.ForPath`), the buttons (`State.Can`) and in the engine (`refuse`).
- Conditional Access: `CaSafety` checks every write in the planner and in the engine; never delete a policy. The editor
  (`Analysis/CaEditor.cs`, 0.30) builds on the JSON as read and sends only the changed parts (`Patch`), with `Previous`.
- Scheduled actions never run by themselves. Offboarding never deletes accounts.
- New `ChangeAction` values are appended at the end (stored as numbers in older data, as names in the change log).
- Database schema changes: a migration appended to `Database.Migrations`; never change an existing one.
- PowerShell embedded in the app and in `scripts/` is ASCII only.
- One branch: `main`.
