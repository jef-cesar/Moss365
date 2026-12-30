# Several platforms, and moving between them

For an organisation that has more than one of Active Directory, Microsoft 365 and Google Workspace (step G5). Moss365
shows every person once, writes every change once, and follows a move from one platform to the other.

Not yet tested with a real Workspace domain or a real migration (issue 19).

## Every change once, at the source

*Bron van waarheid* (settings) says for this organisation where a change belongs. Moss365 proposes what it can see in the
synchronisation, and asks the rest:

| Question | Why |
| --- | --- |
| Do the users and groups in Google live on their own, or do they come from Entra or from AD? | What is synchronised is changed at the source, never in the copy |
| Do the users in Entra come from Google (automatic provisioning of Google)? | Then the source is Google. Both ways at once is a circle, and is refused |
| Which fields does the synchronisation leave out (department, employee id, organisational unit)? | Those are still changed in Google itself |
| Where do people sign in: at Microsoft, at Google, or somewhere else? | A new password in Google helps nobody who signs in at Microsoft: the plan says so |

Then *Bewerken* on a person's page is one form. Each field has the label of the platform where it is written. Where AD or
Entra and Google stand side by side, with nothing synchronising them, one change becomes a step on both (you can turn
that off). It works the same for several users at once, for a job profile and for going back to an earlier value.

A new person where Entra follows Google is made in Google: *Nieuwe gebruiker* says so and links to it. The plan for a
**compromised account** blocks the person on every platform where they have an account.

## The differences

*Verschillen tussen platformen* compares AD, Entra ID and Google per person:

- **Who is where**: how many persons have an account on which platforms. Click for the list.
- **Status**: off at the source, still on elsewhere. The plan only ever blocks; it never turns an account on.
- **No counterpart**: a synchronised account whose source is gone, or an account that should have come along.
- **Mail**: a mailbox where the mail of that person does not live.
- **Fields**: a name, department or employee id that is not the same. The value of the source is proposed, and you can
  choose another one; the change goes to the source, and to Google where that stands on its own.

A person who is not linked to the right account is put right on *Personen koppelen*.

## Following a migration

*Migratie* (menu *Werk*, for a tenant with Microsoft 365 and Google Workspace) follows the move from Google to
Microsoft 365 or the other way. **Moss365 copies no mail and no files**: the tools of Microsoft and Google do that, and
each step has the link to the maker's guide. Starting changes nothing on the platforms.

### Per person

| Step | How Moss365 knows |
| --- | --- |
| Account | Seen: an active account on the new platform |
| Licence | Seen in Entra; in Google with the part *Google licences*; otherwise tick it |
| Mail copied | Tick it when the batch or the import is done. The sizes on both sides help |
| Mail lives there | Seen: set it with *Mail zit nu in ...*. From then on groups, forwarding and offboarding work with the new mailbox |
| Files copied | Tick it. Not needed when the report says there are no files |
| Checked with the person | Tick it |

Put persons in **waves** with a day, and begin with a few test users. Who does not move (a scanner, a leaver) is set aside
and not counted. The steps are also on the page of the person. Every tick is a line in the change log.

While the migration runs, the MX records do not decide where someone's mail lives: they only say on which side the mail
comes in. The default and the choice per person count.

### For the whole organisation

1. Add the domain on the new platform. Do not change the MX records yet.
2. Make the accounts, with the same addresses.
3. Set up that mail arrives on both sides during the move (two routing subdomains, or split delivery).
4. Copy the mail, calendars and contacts, wave by wave.
5. Make the groups: the tools do not. Moss365 lists which address is still missing.
6. Copy the files.
7. Change the MX records, with SPF and DKIM. *MX-records nu nakijken* sees it.
8. Set the new platform as the default for mail.
9. Clean up later: licences and routing. Moss365 deletes no account.

What Moss365 can see is ticked by itself; the rest you tick.

### The sizes

*Groottes lezen* asks the usage reports of both platforms; these are some days old.

- **Microsoft 365**: the reports of mailboxes and OneDrive, with the permission for reports that Moss365 already has. If
  the tenant hides the names in its reports, there is nothing to link: the message says where to change that.
- **Google**: the part *Google usage* (`admin.reports.usage.readonly`), off by default and only reading.

Only two numbers per person are kept, in the database of this tenant.

### What the tools do not copy

As the makers say it now; look at their guide before you begin.

- From Google to Exchange Online: automatic replies, bookings of rooms, shared calendars and the colours of events; at
  most three addresses per contact.
- From Exchange Online to Google: attachments of events and permissions on calendars.

Guides: [Google Workspace to Microsoft 365](https://learn.microsoft.com/en-us/exchange/mailbox-migration/perform-g-suite-migration),
[files with Migration Manager](https://learn.microsoft.com/en-us/sharepointmigration/mm-google-overview),
[Exchange Online to Google](https://knowledge.workspace.google.com/admin/migrate/use-default-data-import-for-exchange-online),
[OneDrive to Google](https://knowledge.workspace.google.com/admin/migrate/about-migrating-files-from-onedrive).
