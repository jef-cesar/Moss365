# Google Workspace in Moss365

Google Workspace is the third system a tenant can have, next to Active Directory and Microsoft 365. You turn it on on
the page Tenants (G0). From G1 on, Moss365 reads it, and from G2 on it changes it, always as a plan. Since G4 it is in
the security checks, the devices, the licences and the access reviews too. The steps are in chapter 15 of the
[roadmap](roadmap-1.0.md).

## Your own Google project (U35)

Moss365 talks to Google with an OAuth client of the organisation itself, never with a client of the makers. You make
this project once per organisation.

### With the wizard (U41)

On the page *Tenant inrichten* (settings) choose *Google Workspace*. The wizard has five steps. A step that is done is
closed with a check mark, and the step that is next is open:

1. **Google Cloud CLI on this PC.** The button installs it with winget, or you download it from
   [Google](https://cloud.google.com/sdk/docs/install). Moss365 finds it right after the installation, without a restart.
   Then *Aanmelden bij gcloud* signs in with an account that may create projects; gcloud uses its own client for that, as
   the wizard of Microsoft 365 uses Graph PowerShell. When everything below works already, this step is not needed.
2. **The Google project.** Fill in the project id (6 to 30 lowercase letters, digits and hyphens, for example
   `moss365-contoso`). Is there already a project with the OAuth client? Then use the id of that one: the part after
   `project=` in the address bar of the Google console. What gcloud can do becomes a plan: the project, its APIs (the
   Admin SDK and those of the parts that are on) and, with the part Gmail settings or Google alerts, the service account
   and its key. The key goes straight into the tenant database, encrypted with your Windows account; the file gcloud
   writes is in a folder of its own in the temporary folder and is removed at once.
3. **The OAuth client.** By hand, as Google has no command for it: the consent screen of the type Internal and an OAuth
   client of the type Desktop app. Fill in its client ID and secret, and the primary domain. Google shows the secret only
   once. When the client belongs to another project than the one of step 2, the wizard says so and offers to take over
   that project: Google looks at the project of the client, so its APIs have to be on there.
4. **Domain-wide delegation**, only with the part Gmail settings or Google alerts: the wizard shows the client ID and the
   scopes to copy into the admin console.
5. **Sign in and check.** Signs in at Google and tries the sign-in, the admin role, every API and the delegation. An API
   that is off comes with a link to the page of Google that turns it on.

Does Google show *Access blocked*? That page never comes back to Moss365, so choose *Annuleren* in the yellow bar. The
code at the bottom of the page says why: `org_internal` (the account is not in the organisation of the project),
`admin_policy_enforced` (a super administrator has to trust the app first, under Security, API controls, App access
control) or `invalid_client` (the client ID or the secret is not right).

*Controle van deze pc* looks at the Google side too for a tenant with Google: the Google Cloud CLI (with a button to
install it), who is signed in to gcloud, whether the addresses of Google that the tenant needs can be reached, and whether
the OAuth client and the key of the service account are there.

### With the script

Whoever prefers a script, or works on another PC, does the same with the script:

1. **The project and the API.** Run [`tools/Register-GoogleApp.ps1`](../tools/Register-GoogleApp.ps1) with the Google
   Cloud CLI (`gcloud`), signed in as someone who may create projects:

   ```powershell
   .\tools\Register-GoogleApp.ps1 -ProjectId moss365-contoso
   ```

   The script creates the project, or uses it when it exists already, and turns on the Admin SDK API. Running it
   again changes nothing that is already there.
2. **The consent screen.** In the console, make the OAuth consent screen of the type **Internal**, so that only
   accounts of the organisation can use it. The script shows the link. Google has no command for this step.
3. **The OAuth client.** Also in the console, make an OAuth client of the type **Desktop app**. Again the script
   shows the link.
4. **Connections in Moss365.** Fill in three things for the tenant:
   - the primary domain of Google Workspace;
   - the client ID;
   - the client secret.

   Google says a Desktop app cannot keep its secret secret, so it is no real secret. Moss365 still keeps it only in
   the encrypted tenant database, and never shows or logs it.

## Signing in

**Read Google Workspace** on Connections, or **Load everything live**, shows a sign-in link in the bar at the top,
as for Microsoft. Open it in a browser on this PC and sign in as an administrator of the domain.

- Google sends the browser back to a loopback address of this PC (`http://127.0.0.1` on a free port). There Moss365
  takes the code.
- The flow is the OAuth flow for installed apps with PKCE: the code is only of use to whoever started the sign-in.
- Moss365 accepts only an account of the domain of the tenant, or of a subdomain of it. An account of another domain
  is refused.
- The tokens stay in memory for the session and are never written to a log. With **Stay signed in on this PC** (the
  same setting as for Microsoft) the refresh token is kept in the tenant database, encrypted with your Windows account;
  another part on asks a new sign-in, and turning the setting off removes it.
- Reading without a window (R18) never signs in to Google.

## The scopes

Every sign-in asks these scopes and no others (since G2 also to change users, groups and calendar resources, as the
base permissions of Microsoft 365; after the update to 0.42.0 Google asks the consent once more):

| Scope | For |
| --- | --- |
| `openid`, `email` | Who signed in, to check the domain |
| `admin.directory.user` | Users: read them (name, addresses and aliases, the organisational unit, suspended or archived, administrator, 2-Step Verification, last sign-in, the employee id and the department), and change them (G2) |
| `admin.directory.user.security` | Signing a user out and revoking the access of apps (G2) |
| `admin.directory.group` | Groups: address, name, description, aliases, the members; and change them (G2) |
| `admin.directory.orgunit.readonly` | The organisational units (only read) |
| `admin.directory.resource.calendar` | Calendar resources: rooms and equipment, with capacity, building and floor; and change them (G2) |
| `admin.directory.rolemanagement.readonly` | Admin roles of users, for the whole organisation or one organisational unit (only read) |
| `admin.reports.audit.readonly` | The sign-in and admin logs (only read) |

Licences, group settings, the alerts, the Gmail settings, the data transfer, Vault, the settings of the admin console,
the devices and the usage are each a **part** of Google on *Verbindingen* (U40, U34), off by default: its scope is asked only when the part is on. After turning a part
on or off you sign in to Google again, with the new consent.

The alerts, the Gmail settings and the computers with endpoint verification are different: Google only gives them to a
[service account with domain-wide delegation](https://developers.google.com/workspace/admin/alertcenter/guides/auth). A
sign-in of an administrator that asks the scope of the alerts is refused as a whole, so Moss365 never asks it there (up to
0.49.1 it did, and with the part *Google alerts* on nobody could sign in).

| Part | Scope | API |
| --- | --- | --- |
| Google licences | `apps.licensing` | `licensing.googleapis.com` |
| Google group settings | `apps.groups.settings` | `groupssettings.googleapis.com` |
| Google alerts | `apps.alerts`, for the service account only | `alertcenter.googleapis.com` |
| Gmail settings | `gmail.settings.basic`, `gmail.settings.sharing`, for the service account only | `gmail.googleapis.com` |
| Google data transfer | `admin.datatransfer` | `admin.googleapis.com` |
| Google Vault | `ediscovery`, `devstorage.read_only` | `vault.googleapis.com`, `storage-api.googleapis.com` |
| Google settings (G4) | `cloud-identity.policies.readonly` | `cloudidentity.googleapis.com` |
| Google devices (G4) | `admin.directory.device.mobile.readonly`, `admin.directory.device.chromeos.readonly`; for the service account also `cloud-identity.devices.readonly` | `admin.googleapis.com`, `cloudidentity.googleapis.com` |
| Google usage (G5) | `admin.reports.usage.readonly` | `admin.googleapis.com` |

The script turns all these APIs on; an API that is on gives no right by itself.

## What Moss365 reads (G1)

**Check the project** on *Verbindingen* signs in and asks every API one small question. When something does not work
it says what to do: turn an API on, sign in again for a scope, or give the account an admin role.

Every read becomes a snapshot. The tables are `google-gebruikers.csv`, `google-groepen.csv`, `google-eenheden.csv`,
`google-agendabronnen.csv` and `google-rollen.csv`, and as with the other systems only what changed is stored.
Resources and roles are read each on their own. When the signed-in administrator lacks the right for one of them, the
rest is still read, and what could not be read stays as it was. The Google users are linked to their AD and Entra
accounts on the page Linking persons.

After every read, the login and admin activities of the Reports API are kept locally, as for Entra (R18): the failed
and suspicious logins, those of Google administrators and emergency accounts, and every admin activity. The page of the
kept logs shows them under Google Workspace, with the alerts when that part is on.

With the part **Google licences**, Statistics shows the edition (the Workspace SKU most users have), what that edition
lacks of Vault, context-aware access, advanced endpoint management and the security center, and the active accounts
without a Workspace licence. The editions are data in `src/Moss365.Core/Google/GoogleEditions.cs`: check them against
Google's comparison of the editions when Google changes them.

## Where somebody or something is (U46)

A tenant with more than one system shows a small coloured tag for each system somebody exists in: **AD** (purple), **365**
(blue) and **Google** (green). A tenant with one system has no tags, because there is nothing to tell apart.

- **Gebruikers** has the column *Waar* and a filter: in one of the systems, not in one of them, or in more than one. An
  account that is off in a system has its tag struck through.
- **One list per subject**: *Groepen* also holds the Google groups, *Rooms* the calendar resources of Google, and *Nieuwe
  gebruiker* first asks where the account comes: in AD, only in Microsoft 365 or only in Google. A group with the same
  address in two systems is one row with both tags.
- **The page of a person** shows every value once with the tags of the systems that have it. When they differ, every value
  stands there with its own tag and the row is marked. All groups are in one list.
- The members of Google groups are only read when you ask (the button *Google-groepen lezen*), or by themselves once you are
  signed in at Google. They are never kept in a snapshot.
- **Spiegelgebruiker** and **Functieprofielen** know the Google groups too, and a job profile the organisational unit. Who
  takes over the groups of somebody always becomes an ordinary member, never an owner or a manager. Groups that follow from
  AD or Entra are shown and not changed here.
- **Opkuisronde** looks at the last sign-in of all systems and suspends a Google account that stands on its own. It never
  deletes one.

## What Moss365 changes (G2)

Every change is a plan, as for AD and Microsoft 365: a preview, the confirmation, the role of the app, the change log
(label Google Workspace or Gmail) and undo with the values from before. The engine checks the role and the parts once
more before it runs a step. Moss365 never deletes a user or a group in Google.

- **Users**, in the section Google Workspace on the page of the person: the first and last name, the department, the
  employee id, the organisational unit and suspended; aliases (an address of a domain of the tenant that nobody has);
  a new password (only in the plan, never in a log; Helpdesk); signing out of every session (Helpdesk); revoking the
  access of every app (cannot be undone). A Google administrator as the target needs the profile Beheerder.
- **A new user** on the page *Nieuwe gebruiker*, with the choice *Alleen in Google*: the address by the naming rules of the organisation, the
  organisational unit, the department and the employee id, and the Google groups of a job profile or of a colleague; the
  first password has to be changed at the first sign-in.
- **The source of truth** (U33, the page *Bron van waarheid*): when Google gets its users from Entra (the provisioning
  of the enterprise app) or from AD (Directory Sync), the names, the department, the employee id and suspended follow
  from there, and with Directory Sync also the organisational unit (and with Password Sync the password). Those fields
  are shown, not edited: Moss365 refuses to write them in Google, where the synchronisation would overwrite them. The
  same holds for the name and the members of groups that follow another platform.
- **Groups**, on the page *Groepen* and the page of a group: the name and the description; the members, read
  when you ask, added with a role (member, manager, owner), removed, or given another role; an owner or a manager needs
  Beheerder, a member Groepsleden. With the part Google group settings: who may join, post and see the members, and
  members from outside, with a warning when the group opens up.
- **Calendar resources**, on the page *Rooms* and the page of a resource: the name, the capacity, the floor and the description.
- **Licences**, with the part Google licences, on the page of the person: assign a licence the organisation already
  uses, or remove one (Gmail, Drive and Calendar stop for that user).

## Onboarding and offboarding over all platforms (G3)

The pages *Nieuwe gebruiker* and *Uitstroom* make one plan over AD, Microsoft 365 and Google, each step with its label.
The rules are in `src/Moss365.Core/Changes/OffboardingPlans.cs` and `OnboardingPlans.cs`.

**A leaver**, in this order for Google:

1. **The mail**, when it lives in Gmail and the part Gmail settings is on: the automatic reply, forwarding to who takes
   over, and access to the mailbox (a delegate), up to and including a last day (30 days after leaving when you choose
   none). Mail in Exchange Online gets the same there; for mail elsewhere the page says that it is work by hand.
2. **The account.** Google refuses new mail for a suspended account. So with a step for the mail the account stays on
   until the last day: with a new password that nobody knows, the recovery address and phone cleared (they are not read
   or kept), signed out everywhere and without access for apps. The suspension is ready under *Gepland*. Without a
   step for the mail the account is suspended right away. Choose an organisational unit to move it there as well.
3. **Drive and Calendar** to who takes over (part Google data transfer): every file, private ones included, and the coming
   events with guests. This cannot be undone.
4. **The mailbox as PST** (part Google Vault): see below.
5. **The groups**, with the role the person had (a warning for the last owner), and **the licences** with their part.
   Take a licence away only when the data is handed over and the export is saved.

Where the users of Google follow from Entra or AD, the synchronisation suspends the account and Moss365 does not; signing
out and taking away the access of apps still happens in the plan. An admin role is only read: take it away in the admin
console.

**A new person** gets the account in Google in the same plan where Google keeps its own users: the same name before the @
and the same first password, the organisational unit and the Google groups of the job profile, the groups of the person to
take over from (as an ordinary member), and a licence with its part.

### The mailbox as PST through Vault

The export needs a Vault licence and the Vault privileges, and the scope of Vault can search the mail of everyone. That is
why it is a part, why only the profile Beheerder may do it, and why Moss365 only asks for the mailbox of the person in the
plan.

1. The plan makes a matter in Vault with one export of the mailbox. If the export cannot start, the matter is removed.
2. Google makes the files in the background. *Bezig bij Google* on *Uitstroom* shows how far it is. Google keeps the files
   for fifteen days.
3. *Opslaan* writes the files in a folder of your choice. Each file is checked against the checksum of Google, never
   overwrites another one, and its SHA-256 goes into the change log. Who saved it goes into the access log. A large
   mailbox comes as several files, and Google may pack them in a ZIP file.
4. A plan then removes the export and its matter from Vault. The mailbox itself stays as it is.

## Security, devices, licences and reviews (G4)

**The checks** are on *Beveiligingscontroles*, next to those of AD and Microsoft 365: they count in the hardening score,
the overview, the board summary and the standards (NIS2 and CIS). Each has its explanation behind the ⓘ and links to the
help of Google. A check that could not look says *onbekend* with the reason (a part that is off, no answer, a missing
licence); it never says *in orde* about what it did not see.

| Check | Read from | Solving |
| --- | --- | --- |
| 2-Step Verification: who has none (an administrator first), and for whom it is not enforced | The users | In the admin console: Google lets no program change it |
| Administrators: fewer than two or more than four super administrators, not used for 90 days, suspended with the role still there | The users and roles | In the admin console, or through an access review |
| Apps with access to all mail or files, or to the administration | The log of 180 days | A plan per app that takes its access back (cannot be undone) |
| Groups anyone can join or read, groups with members from outside; sharing in Drive | The parts *Google group settings* and *Google settings* | A plan that closes the groups; Drive in the admin console |
| Forwarding outside | The log of 180 days; with the part *Gmail settings* the mailboxes in it, or every mailbox when you ask (slow), filters included | A plan per mailbox, with undo |
| Settings of the admin console per organisational unit: enforcing 2-Step Verification and its methods, less secure apps, recovery of super administrators, passwords, access of apps, automatic forwarding, forged senders | The part *Google settings*; the account that signs in must be a super administrator | In the admin console: Google lets no program change them |
| SPF, DKIM and DMARC per domain | DNS, from this PC | At the DNS provider. Google has no API for DKIM: only its usual name `google._domainkey` can be looked up |
| Open alerts of the last 30 days | The part *Google alerts* | In the admin console |
| Context-aware access: whether the edition has it, and whom it refused | The licences and the log | Google does not tell a program which apps it guards: without a refusal the answer is *onbekend* |

Reading where the mail of someone goes is in the access log. The alerts of the snapshots (*Meldingen*) also show a new
admin role in Google and a suspended account that is active again.

**The devices** (part *Google devices*) are in the one list of *Toestellen*: phones and tablets, devices with ChromeOS,
and, with the service account of the part Gmail settings, computers with endpoint verification. A device that is in Intune
too is joined by its serial number. Marked are a device that was tampered with and a ChromeOS device that gets no more
updates. Moss365 only reads them; every read is a snapshot, without the moment a device was last seen.

**The licences** (part *Google licences*) are on *Licenties en kosten*: fill in the price per month, and the costs per
department and division count both platforms. A suspended account costs as much as an active one, so it is in the list of
licences that bring nothing, as is an account not used for 90 days; removing is a plan. Google does not say how many
licences were bought.

**The access reviews** have the admin roles of Google and the groups that are open to outside; any other group can be
added. The members are read when the review opens. Removing someone from a group is a plan; an admin role is changed in
the admin console.

## Next to Microsoft 365, and moving (G5)

Which platform is the source, the differences between the platforms, and following a migration in either direction:
[hybrid-and-migration.md](hybrid-and-migration.md).

## Gmail settings (part, U34)

Google only lets an administrator change the Gmail settings of someone else through a **service account with
domain-wide delegation**. Moss365 then reads and changes, on the page of the person: forwarding (to an address outside
the organisation the receiver has to confirm it first, and the plan warns), the automatic reply, delegates (only of the
organisation), filters (a filter that forwards is marked; a removed filter comes back with undo) and the signature.
Reading them goes to the access log.

1. **The service account and its key.** Run the script with `-Gmail`:

   ```powershell
   .\tools\Register-GoogleApp.ps1 -ProjectId moss365-contoso -Gmail
   ```

   It creates the service account `moss365-gmail` in the project and a key in `moss365-gmail-sleutel.json`, and shows
   its client id and the scopes. An organisation policy (`iam.disableServiceAccountKeyCreation`) may forbid keys of
   service accounts; a super administrator then allows keys for this project first.
2. **The domain-wide delegation.** As a super administrator in the admin console of Google: Security, API controls,
   Domain-wide delegation, *Add new*: the client id of the service account (a number of about 21 digits, never the
   OAuth client that ends in `apps.googleusercontent.com`), with the scopes
   `https://www.googleapis.com/auth/gmail.settings.basic,https://www.googleapis.com/auth/gmail.settings.sharing`.
   Moss365 never asks for more than these two. With the part Google devices (G4) one more is needed, for the computers
   with endpoint verification: `https://www.googleapis.com/auth/cloud-identity.devices.readonly`. *Verbindingen* and
   *Inrichten* show the scopes to copy for the parts that are on.
3. **The key in Moss365.** Turn on the part Gmail settings on *Verbindingen* and choose the JSON file under *Serviceaccount
   voor Gmail*. Moss365 keeps the key in the tenant database, encrypted with your Windows account, and never shows or
   logs it; delete the file afterwards. *Vervangen* takes a new key, *Verwijderen* removes it.
4. **Check the project** tries the service account on behalf of the administrator who signed in, and says when the
   delegation is missing.

A token of the service account is asked per user, for an hour, with a JWT signed with the key (RS256), and stays in
memory. Only Google's token address (`oauth2.googleapis.com`) gets it: a key file that names another one is refused.
