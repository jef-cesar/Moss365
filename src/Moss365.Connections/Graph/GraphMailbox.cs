using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Moss365.Core.Localization;
using Moss365.Core.Mail.Export;

namespace Moss365.Connections.Graph;

/// <summary>
/// Reads a whole mailbox through Microsoft Graph with the sign-in of the administrator, who has full access to it (R22).
/// Only reads. A question that fails because Graph is busy or the connection is gone is asked again, with longer and
/// longer waits; an item that stays unreadable is a <see cref="MailboxItemException"/> or an entry with the reason.
/// </summary>
public sealed class GraphMailbox : IMailboxSource
{
    /// <summary>The text as it was sent: without this Graph takes parts out of the HTML.</summary>
    private const string AsSent = "outlook.allow-unsafe-html";

    private const string MailFolderFields = "id,displayName,parentFolderId,childFolderCount,totalItemCount,isHidden";

    private const string AttachmentFields = "id,name,contentType,size,isInline,lastModifiedDateTime,"
                                            + "microsoft.graph.fileAttachment/contentId,microsoft.graph.fileAttachment/contentLocation";

    private static readonly TimeSpan[] Waits = new[] { 5, 15, 30, 60, 120, 300 }.Select(s => TimeSpan.FromSeconds(s)).ToArray();

    private readonly GraphClient _client;
    private readonly string _user;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;

    /// <summary>Whether Graph gives the properties of Outlook with every item, and the short list of attachments.</summary>
    private bool _raw = true;
    private bool _fields = true;
    private string? _contacts;

    public GraphMailbox(GraphClient client, string mailbox, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _client = client;
        _user = "/users/" + Uri.EscapeDataString(mailbox);
        _wait = wait ?? Task.Delay;
    }

    public string? Note => _raw ? null : Texts.T["mailbox-export.without-raw"];

    /// <summary>Whether the signed-in administrator can read this mailbox now.</summary>
    public async Task<bool> CanReadAsync(CancellationToken cancel)
    {
        try
        {
            await _client.GetAsync($"{_user}/mailFolders/inbox/messages?$top=1&$select=id", cancel);
            return true;
        }
        catch (GraphError ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ folders

    public async Task<IReadOnlyList<MailboxFolder>> FoldersAsync(IReadOnlyCollection<MailboxFolderKind> kinds, CancellationToken cancel)
    {
        var output = new List<MailboxFolder>();
        if (kinds.Contains(MailboxFolderKind.Mail))
        {
            var deleted = S(await AskAsync($"{_user}/mailFolders/deleteditems?$select=id", cancel), "id");
            await MailAsync($"{_user}/mailFolders", null, deleted, output, cancel);
        }

        if (kinds.Contains(MailboxFolderKind.Calendar))
        {
            output.AddRange(await CalendarsAsync(cancel));
        }

        if (kinds.Contains(MailboxFolderKind.Contacts))
        {
            var main = await ContactsAsync(cancel);
            output.Add(main);
            await ContactsAsync($"{_user}/contactFolders", null, output, cancel);
            _contacts = main.Id;
        }

        return output;
    }

    private async Task MailAsync(string path, string? parent, string deleted, List<MailboxFolder> output, CancellationToken cancel)
    {
        foreach (var f in await ListAsync($"{path}?includeHiddenFolders=true&$top=100&$select={MailFolderFields}", cancel))
        {
            // A search folder only shows what is in the other folders
            if (S(f, "@odata.type").EndsWith("mailSearchFolder", StringComparison.OrdinalIgnoreCase) || output.Any(o => o.Id == S(f, "id")))
            {
                continue;
            }

            var id = S(f, "id");
            var count = f.TryGetProperty("totalItemCount", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0;
            var hidden = Yes(f, "isHidden");
            output.Add(new MailboxFolder(id, S(f, "displayName"), parent, MailboxFolderKind.Mail, hidden ? null : count, hidden, id == deleted));
            if (f.TryGetProperty("childFolderCount", out var below) && below.ValueKind == JsonValueKind.Number && below.GetInt32() > 0)
            {
                await MailAsync($"{_user}/mailFolders/{Uri.EscapeDataString(id)}/childFolders", id, deleted, output, cancel);
            }
        }
    }

    /// <summary>The calendars of this person; one that somebody else shares with them belongs to that mailbox.</summary>
    private async Task<IEnumerable<MailboxFolder>> CalendarsAsync(CancellationToken cancel)
    {
        var all = await ListAsync($"{_user}/calendars?$top=100&$select=id,name,isDefaultCalendar,owner", cancel);
        static string Owner(JsonElement c) => c.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.Object ? S(o, "address") : string.Empty;
        var own = all.Where(c => Yes(c, "isDefaultCalendar")).Select(Owner).FirstOrDefault() ?? string.Empty;
        return all.Where(c => own.Length == 0 || Owner(c) is var o && (o.Length == 0 || o.Equals(own, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c => Yes(c, "isDefaultCalendar"))
            .Select(c => new MailboxFolder(S(c, "id"), S(c, "name"), null, MailboxFolderKind.Calendar)).ToList();
    }

    /// <summary>The folder Contacts itself is not in the list of folders; its contacts have an address of their own.</summary>
    private async Task<MailboxFolder> ContactsAsync(CancellationToken cancel)
    {
        try
        {
            var main = await AskAsync($"{_user}/contactFolders/contacts?$select=id,displayName", cancel);
            return new MailboxFolder(S(main, "id"), S(main, "displayName"), null, MailboxFolderKind.Contacts);
        }
        catch (GraphError ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            var one = await AskAsync($"{_user}/contacts?$top=1&$select=id,parentFolderId", cancel);
            var id = one.GetProperty("value").EnumerateArray().Select(c => S(c, "parentFolderId")).FirstOrDefault();
            return new MailboxFolder(string.IsNullOrEmpty(id) ? "contacts" : id, Texts.T["mailbox-export.contacts"], null, MailboxFolderKind.Contacts);
        }
    }

    private async Task ContactsAsync(string path, string? parent, List<MailboxFolder> output, CancellationToken cancel)
    {
        foreach (var f in await ListAsync($"{path}?$top=100&$select=id,displayName", cancel))
        {
            var id = S(f, "id");
            if (output.Any(o => o.Id == id))
            {
                continue;
            }

            output.Add(new MailboxFolder(id, S(f, "displayName"), parent, MailboxFolderKind.Contacts));
            await ContactsAsync($"{_user}/contactFolders/{Uri.EscapeDataString(id)}/childFolders", id, output, cancel);
        }
    }

    // ------------------------------------------------------------------ items

    private static (string Items, string Fields, string Raw) Of(MailboxFolderKind kind) => kind switch
    {
        MailboxFolderKind.Calendar => ("events", OutlookItems.EventFields, RawProperty.Expand(RawProperty.OfEvent)),
        MailboxFolderKind.Contacts => ("contacts", OutlookItems.ContactFields, RawProperty.Expand(RawProperty.OfContact)),
        _ => ("messages", OutlookItems.MessageFields, RawProperty.Expand(RawProperty.OfMessage)),
    };

    private string Fields(MailboxFolderKind kind)
    {
        var (_, fields, raw) = Of(kind);
        return $"$select={fields}" + (_raw ? $"&$expand={raw}" : string.Empty);
    }

    public async IAsyncEnumerable<MailboxEntry> ItemsAsync(MailboxFolder folder, [EnumeratorCancellation] CancellationToken cancel)
    {
        var items = Of(folder.Kind).Items;
        var place = folder.Kind switch { MailboxFolderKind.Calendar => "calendars", MailboxFolderKind.Contacts => "contactFolders", _ => "mailFolders" };
        // The oldest first: what comes in while reading is then at the end
        var order = folder.Kind == MailboxFolderKind.Mail ? "&$orderby=receivedDateTime" : string.Empty;
        var from = folder.Kind == MailboxFolderKind.Contacts && folder.Id == _contacts ? items : $"{place}/{Uri.EscapeDataString(folder.Id)}/{items}";
        string First() => $"{_user}/{from}?$top=50{order}&{Fields(folder.Kind)}";
        for (var next = First(); next is not null;)
        {
            JsonElement page;
            List<MailboxEntry>? apart = null;
            try
            {
                page = await AskAsync(next, cancel);
            }
            catch (GraphError ex) when (_raw && ex.Status == HttpStatusCode.BadRequest)
            {
                // This Graph does not take the question for the properties of Outlook: everything else still comes along
                _raw = false;
                next = First();
                continue;
            }
            catch (GraphError ex) when (ex.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            {
                (page, apart) = await ApartAsync(next, folder.Kind, items, cancel);
            }

            var more = S(page, "@odata.nextLink");
            foreach (var entry in apart ?? page.GetProperty("value").EnumerateArray().Select(e => new MailboxEntry(e)))
            {
                yield return entry;
            }

            next = more.Length == 0 ? null : apart is null ? more : Again(more, next);
        }
    }

    /// <summary>
    /// One item that Graph cannot give spoils the whole page. Then only the numbers of that page are asked, and every item
    /// on its own: the one that is broken is reported, the rest is saved.
    /// </summary>
    private async Task<(JsonElement Page, List<MailboxEntry> Items)> ApartAsync(string address, MailboxFolderKind kind, string items, CancellationToken cancel)
    {
        var page = await AskAsync(Change(address, "$select=id", null), cancel);
        var output = new List<MailboxEntry>();
        foreach (var id in page.GetProperty("value").EnumerateArray().Select(e => S(e, "id")))
        {
            try
            {
                output.Add(new MailboxEntry(await AskAsync($"{_user}/{items}/{Uri.EscapeDataString(id)}?{Fields(kind)}", cancel)));
            }
            catch (GraphError ex) when (ex.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                output.Add(new MailboxEntry(default, ex.Message));
            }
        }

        return (page, output);
    }

    /// <summary>The next page after a page of only numbers, with every field again.</summary>
    private static string Again(string next, string original)
    {
        string? Part(string name) => original[(original.IndexOf('?', StringComparison.Ordinal) + 1)..].Split('&').FirstOrDefault(p => Is(p, name));
        return Change(next, Part("$select") ?? "$select=id", Part("$expand"));
    }

    private static bool Is(string part, string name) => Uri.UnescapeDataString(part.Split('=')[0]).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static string Change(string address, string select, string? expand)
    {
        var at = address.IndexOf('?', StringComparison.Ordinal);
        var parts = address[(at + 1)..].Split('&').Where(p => !Is(p, "$select") && !Is(p, "$expand")).Append(select);
        return address[..(at + 1)] + string.Join('&', expand is null ? parts : parts.Append(expand));
    }

    public async Task<IReadOnlyList<JsonElement>> ChangedAsync(string series, CancellationToken cancel) => await ItemAsync(async () =>
    {
        var master = await AskAsync($"{_user}/events/{Uri.EscapeDataString(series)}?$select=id,exceptionOccurrences&$expand=exceptionOccurrences", cancel);
        var output = new List<JsonElement>();
        if (master.TryGetProperty("exceptionOccurrences", out var changed) && changed.ValueKind == JsonValueKind.Array)
        {
            foreach (var id in changed.EnumerateArray().Select(e => S(e, "id")))
            {
                output.Add(await AskAsync($"{_user}/events/{Uri.EscapeDataString(id)}?{Fields(MailboxFolderKind.Calendar)}", cancel));
            }
        }

        return output;
    });

    // ------------------------------------------------------------------ attachments

    private string Attachments(MailboxFolder folder, string item) => $"{_user}/{Of(folder.Kind).Items}/{Uri.EscapeDataString(item)}/attachments";

    public async Task<IReadOnlyList<MailboxAttachment>> AttachmentsAsync(MailboxFolder folder, string item, bool small, CancellationToken cancel) => await ItemAsync(async () =>
    {
        var path = Attachments(folder, item);
        if (small || !_fields)
        {
            return (await ListAsync(path, cancel)).Select(Attachment).ToList();
        }

        try
        {
            return (await ListAsync($"{path}?$select={AttachmentFields}", cancel)).Select(Attachment).ToList();
        }
        catch (GraphError ex) when (ex.Status == HttpStatusCode.BadRequest)
        {
            _fields = false;
            return (await ListAsync(path, cancel)).Select(Attachment).ToList();
        }
    });

    private static MailboxAttachment Attachment(JsonElement a)
    {
        var kind = S(a, "@odata.type");
        var content = kind.EndsWith("fileAttachment", StringComparison.OrdinalIgnoreCase) && a.TryGetProperty("contentBytes", out var c)
                      && c.ValueKind == JsonValueKind.String && c.TryGetBytesFromBase64(out var bytes) ? bytes : null;
        var file = new OutlookAttachment(S(a, "name"), content ?? Array.Empty<byte>())
        {
            ContentType = Empty(S(a, "contentType")),
            ContentId = Empty(S(a, "contentId")),
            ContentLocation = Empty(S(a, "contentLocation")),
            Inline = Yes(a, "isInline"),
            Modified = DateTimeOffset.TryParse(S(a, "lastModifiedDateTime"), System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null,
        };
        return new MailboxAttachment(S(a, "id"), file, content is not null, kind.EndsWith("referenceAttachment", StringComparison.OrdinalIgnoreCase),
            kind.EndsWith("itemAttachment", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<OutlookAttachment> ContentAsync(MailboxFolder folder, string item, MailboxAttachment attachment, CancellationToken cancel) => await ItemAsync(async () =>
    {
        var content = await RetryAsync(() => _client.GetBytesAsync($"{Attachments(folder, item)}/{Uri.EscapeDataString(attachment.Id)}/$value", cancel), cancel);
        var file = attachment.File with { Content = content };
        if (!attachment.IsItem)
        {
            return file;
        }

        // A message, an appointment or a contact inside a message: Graph gives it as a file that Outlook opens by itself
        var (extension, type) = Encoding.ASCII.GetString(content, 0, Math.Min(content.Length, 32)).TrimStart('?', ' ', '\r', '\n') switch
        {
            var s when s.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase) => (".vcf", "text/vcard"),
            var s when s.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) => (".ics", "text/calendar"),
            _ => (".eml", "message/rfc822"),
        };
        return file.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? file : file with { Name = file.Name + extension, ContentType = type };
    });

    /// <summary>What Graph refuses for one item does not stop the export; losing the access or the connection does.</summary>
    private static async Task<T> ItemAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (GraphError ex) when (ex.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
        {
            throw new MailboxItemException(ex.Message, ex);
        }
    }

    // ------------------------------------------------------------------ asking

    private Task<JsonElement> AskAsync(string path, CancellationToken cancel) => RetryAsync(() => _client.GetAsync(path, AsSent, cancel), cancel);

    private async Task<List<JsonElement>> ListAsync(string path, CancellationToken cancel)
    {
        var output = new List<JsonElement>();
        for (var next = path; next.Length > 0;)
        {
            var page = await AskAsync(next, cancel);
            output.AddRange(page.GetProperty("value").EnumerateArray());
            next = S(page, "@odata.nextLink");
        }

        return output;
    }

    private async Task<T> RetryAsync<T>(Func<Task<T>> ask, CancellationToken cancel)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ask();
            }
            catch (Exception ex) when (attempt < Times(ex, cancel))
            {
                await _wait(Waits[attempt], cancel);
            }
        }
    }

    /// <summary>How often it is worth asking again: often when Graph is busy or cannot be reached, twice when Graph itself
    /// fails (that can be one broken item), never when it says no.</summary>
    private static int Times(Exception ex, CancellationToken cancel) => cancel.IsCancellationRequested ? 0 : ex switch
    {
        GraphError { Status: HttpStatusCode.InternalServerError } => 2,
        GraphError { Status: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout } => Waits.Length,
        HttpRequestException or IOException or TimeoutException or OperationCanceledException => Waits.Length,
        _ => 0,
    };

    private static string S(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static bool Yes(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Empty(string text) => text.Length == 0 ? null : text;
}
