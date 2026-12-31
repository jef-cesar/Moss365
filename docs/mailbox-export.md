# A mailbox of Exchange Online as PST

Moss365 can save a mailbox of Exchange Online in an Outlook data file (PST): a copy outside Microsoft 365, for example of
someone who leaves (R22, U45 in the [roadmap](roadmap-1.0.md)). It needs no Purview licence, no eDiscovery role and no
Outlook on the PC. For a mailbox in Gmail, see [google.md](google.md): Google makes that export itself, through Vault.

**A mailbox holds personal data**, also of the people who wrote to it. Only save one when your organisation has a legal
ground for it, keep the file where only the right people can open it, and delete it when it is no longer needed. Moss365
notes in the access log who saved which mailbox where.

## Once: turn the part on

Saving a mailbox needs two extra permissions, and only a tenant that uses it asks for them (U25): *Tenant inrichten*, the
part **Een mailbox bewaren als PST** (in the script: `Register-App.ps1 -Onderdelen mailbox-export`).

| Permission (delegated) | What for |
| --- | --- |
| `Mail.Read.Shared` | Reading mail in mailboxes that the administrator has access to |
| `Contacts.Read.Shared` | Reading the contacts in them |

The calendar is read with `Calendars.Read.Shared`, which Moss365 already has. All of them are delegated: they never open a
mailbox that the signed-in administrator has no access to, and they cannot change anything.

## Saving a mailbox

Only an administrator (*Beheerder*) can do it, in three places:

- on the page of a **person** whose mail is in Exchange Online;
- on the page of a **shared mailbox**, a room or another mailbox;
- at **offboarding**, with *De mailbox bewaren als PST*.

1. Choose *Opslaan als PST*. Windows asks where the file goes and how it is called. An existing file is never overwritten.
2. Moss365 asks whether you can read this mailbox now, and shows the plan. Without access it has three steps:

   | Step | What happens |
   | --- | --- |
   | 1 | You get *Full Access* to the mailbox **for a while** |
   | 2 | Moss365 waits until the access works (it can take up to an hour) and saves the mailbox |
   | 3 | Your access is **taken away again**, also when saving failed or you stopped it |

   When you already have access, only the saving is left, and your access stays as it is.
3. Confirm. Saving can take hours. You can go on working on other pages: the bar at the bottom shows how far it is, with
   *Stoppen*. Leave Moss365 open; Windows does not go to sleep in the meantime.

The change log keeps every step, the place of the file and its SHA-256. Nothing of the mailbox itself is kept in the
database of the tenant, and nothing in the mailbox changes.

### When something goes wrong

- **You stop it, or the disk gets full**: the unfinished file is removed. Moss365 stops while there is still 1 GB free.
- **A message cannot be read**: the rest is saved, the result says how many are missing, and the step counts as failed, so
  that nothing follows that can take the mailbox away.
- **You close Moss365**: it asks first, then stops the saving and takes the access away before it closes.
- **The PC stops, or Exchange cannot be reached**: the access can stay behind. The start screen then shows *Tijdelijke
  toegang die er nog staat*, with a button that takes it away. An unfinished file is called `<name>.pst.part` and can be
  deleted.
- While a mailbox is being saved, Moss365 does not update itself, does not change the encryption of the tenant and does
  not go to a date in the past. One mailbox at a time per tenant.

## At offboarding

Tick *De mailbox bewaren als PST* and choose the place. The account is closed first. What can make the mailbox disappear
waits: **the licences, the groups that give a licence and the move to another OU only follow once the file is complete.**
When the mailbox cannot be saved now, those steps are not ticked and the screen says why.

## What is in the file

| In the file | Not in the file |
| --- | --- |
| Every mail folder, also *Verwijderde items* and *Concepten*, with the messages, attachments, attached messages, categories, flags, headers and Bcc | The online archive |
| The calendars of the person, with all-day and repeating appointments, their exceptions, attendees and reminders | Tasks, notes and journals; calendars that others share |
| The contacts, in their folders | Contact groups and photos of contacts |
| The link to a file in the cloud | The file behind that link |
| | Items that were also removed from *Verwijderde items*, rules, signatures and a few hidden properties of Outlook |

A mailbox above 45 GB becomes several files (`<name> (2).pst`), because Outlook opens at most 50 GB by default. Open a
file in Outlook with *Bestand > Openen en exporteren > Outlook-gegevensbestand openen*.

When an organisation needs proof for a court or a complete copy with everything that was deleted, use the export of
Microsoft Purview eDiscovery instead: that is what it is made for, and it needs its own role and licence.

## How it works

- `Connections/Graph/GraphMailbox.cs` reads the folders, items and attachments with Microsoft Graph v1.0, page by page,
  waits when Microsoft asks it to, and goes on after a lost connection.
- `Core/Mail/Export` turns them into Outlook items; `Core/Pst` writes the file format that Microsoft publishes ([MS-PST]).
- `Core/Changes/MailboxExportPlans.cs` makes the plan; `ManagementState.MailboxExport.cs` follows it on every page.

**Not used**: `exportItems` of Graph (Microsoft says its output is not meant to be read by others, only to be imported
again), and Purview (a licence and a role of its own).

**Tested** with a made-up mailbox, read back with two independent readers of PST files. **Not yet tested** with Outlook
itself and a real mailbox (issue 19), nor whether an administrator without a mailbox of their own can read another one
through Graph.
