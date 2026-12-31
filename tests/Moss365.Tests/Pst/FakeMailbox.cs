using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moss365.Connections.Graph;
using Moss365.Core.Mail.Export;

namespace Moss365.Tests.Pst;

/// <summary>A mailbox behind Microsoft Graph, as far as the export asks for it: folders, pages, attachments, and failures.</summary>
internal sealed class FakeMailbox : HttpMessageHandler
{
    public const string Owner = "alex@contoso.com";

    private readonly object _lock = new();
    private readonly Dictionary<string, List<JsonObject>> _items = new();
    private readonly Dictionary<string, List<JsonObject>> _attachments = new();
    private readonly List<(string Path, JsonObject Folder)> _folders = new();

    /// <summary>Contents that only come one by one.</summary>
    public Dictionary<string, byte[]> Contents { get; } = new();
    public Dictionary<string, string[]> Changed { get; } = new();
    public List<string> Requests { get; } = new();
    public List<TimeSpan> Waited { get; } = new();

    /// <summary>An answer in place of the normal one, for a path with its query; null: the normal one.</summary>
    public Func<string, HttpResponseMessage?> Instead { get; set; } = _ => null;

    /// <summary>Runs after every page of items.</summary>
    public Action<string> AfterPage { get; set; } = _ => { };

    public FakeMailbox()
    {
        Folder("mailFolders", "inbox", "Inbox");
        Folder("mailFolders", "deleted", "Deleted Items");
        Folder("calendars", "cal", "Calendar", new() { ["isDefaultCalendar"] = true, ["owner"] = new JsonObject { ["address"] = Owner } });
        _items["contacts"] = new();
        _items["contactFolders/con/contacts"] = _items["contacts"];
    }

    public void Folder(string parent, string id, string name, JsonObject? more = null)
    {
        var f = new JsonObject { ["id"] = id, [parent.StartsWith("calendars", StringComparison.Ordinal) ? "name" : "displayName"] = name };
        foreach (var p in more ?? new())
        {
            f[p.Key] = p.Value?.DeepClone();
        }

        _folders.Add((parent, f));
    }

    public void Add(string folder, JsonObject item, params JsonObject[] attachments)
    {
        lock (_lock)
        {
            var key = folder == "cal" ? "calendars/cal/events" : folder == "contacts" ? "contacts" : folder.StartsWith("con-", StringComparison.Ordinal)
                ? $"contactFolders/{folder}/contacts" : folder == "apart" ? "apart" : $"mailFolders/{folder}/messages";
            if (!_items.TryGetValue(key, out var list))
            {
                _items[key] = list = new();
            }

            list.Add(item);
            _attachments[(string)item["id"]!] = attachments.ToList();
        }
    }

    public void InsertFirst(string folder, JsonObject item) => _items[$"mailFolders/{folder}/messages"].Insert(0, item);

    public GraphMailbox Source() => new(new GraphClient(new HttpClient(this), null), Owner, (time, cancel) =>
    {
        lock (_lock)
        {
            Waited.Add(time);
        }

        return Task.CompletedTask;
    });

    public Task<MailboxExportResult> SaveAsync(string path, IProgress<string>? progress = null, long largest = 45L << 30, CancellationToken cancel = default,
        params MailboxFolderKind[] kinds)
        => new MailboxSaver(Source(), path, "Alex Example", progress, largest).RunAsync(kinds.Length == 0 ? Enum.GetValues<MailboxFolderKind>() : kinds, cancel);

    public static HttpResponseMessage Error(HttpStatusCode status, string message = "The item cannot be opened.")
        => new(status) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { code = "Error", message } })) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var full = Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri);
        var path = full.Replace($"{GraphClient.Base}/users/{Owner}/", string.Empty);
        lock (_lock)
        {
            Requests.Add(path);
            if (request.Method != HttpMethod.Get)
            {
                throw new InvalidOperationException("The export only reads.");
            }

            return Task.FromResult(Instead(path) ?? Answer(path) ?? Error(HttpStatusCode.NotFound, "Not found: " + path));
        }
    }

    private static HttpResponseMessage Ok(JsonNode node) => new(HttpStatusCode.OK) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };

    private static JsonObject List(IEnumerable<JsonObject> items) => new() { ["value"] = new JsonArray(items.Select(i => (JsonNode)i.DeepClone()).ToArray()) };

    private HttpResponseMessage? Answer(string full)
    {
        var at = full.IndexOf('?');
        var (path, query) = at < 0 ? (full, string.Empty) : (full[..at], full[(at + 1)..]);
        var parts = path.Split('/');
        if (_items.TryGetValue(path, out var list))
        {
            var skip = query.Split('&').Where(q => q.StartsWith("$skip=", StringComparison.Ordinal)).Select(q => int.Parse(q[6..])).FirstOrDefault();
            var top = query.Split('&').Where(q => q.StartsWith("$top=", StringComparison.Ordinal)).Select(q => int.Parse(q[5..])).First();
            var page = List(list.Skip(skip).Take(top).Select(i => Shape(i, query)));
            if (skip + top < list.Count)
            {
                var rest = string.Join('&', query.Split('&').Where(q => !q.StartsWith("$skip=", StringComparison.Ordinal)).Append("$skip=" + (skip + top)));
                page["@odata.nextLink"] = $"{GraphClient.Base}/users/{Owner}/{path}?{rest}";
            }

            AfterPage(path);
            return Ok(page);
        }

        if (path == "mailFolders/deleteditems")
        {
            return Ok(new JsonObject { ["id"] = "deleted" });
        }

        if (path == "contactFolders/contacts")
        {
            return Ok(new JsonObject { ["id"] = "con", ["displayName"] = "Contacts" });
        }

        if (path is "mailFolders" or "calendars" or "contactFolders" || path.EndsWith("/childFolders", StringComparison.Ordinal))
        {
            return Ok(List(_folders.Where(f => f.Path == path).Select(f =>
            {
                var copy = (JsonObject)f.Folder.DeepClone();
                copy["childFolderCount"] = _folders.Count(x => x.Path == $"mailFolders/{copy["id"]}/childFolders");
                copy["totalItemCount"] ??= _items.TryGetValue($"mailFolders/{copy["id"]}/messages", out var m) ? m.Count : 0;
                return copy;
            })));
        }

        if (path.EndsWith("/messages", StringComparison.Ordinal) || path.EndsWith("/events", StringComparison.Ordinal) || path.EndsWith("/contacts", StringComparison.Ordinal))
        {
            return Ok(List(Array.Empty<JsonObject>()));
        }

        if (parts is ["messages" or "events", var owner, "attachments"] && _attachments.TryGetValue(owner, out var files))
        {
            return Ok(List(files.Select(f =>
            {
                var copy = (JsonObject)f.DeepClone();
                if (query.Contains("$select", StringComparison.Ordinal))
                {
                    copy.Remove("contentBytes");
                }

                return copy;
            })));
        }

        if (parts is ["messages" or "events", _, "attachments", var file, "$value"] && Contents.TryGetValue(file, out var content))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }

        if (parts is ["messages" or "events" or "contacts", var id] && _items.Values.SelectMany(l => l).FirstOrDefault(i => (string)i["id"]! == id) is { } item)
        {
            var one = Shape(item, query);
            if (query.Contains("exceptionOccurrences", StringComparison.Ordinal))
            {
                one["exceptionOccurrences"] = new JsonArray(Changed.GetValueOrDefault(id, Array.Empty<string>()).Select(c => (JsonNode)new JsonObject { ["id"] = c }).ToArray());
            }

            return Ok(one);
        }

        return null;
    }

    /// <summary>Only the numbers when only those are asked, and the properties of Outlook only when they are asked for.</summary>
    private static JsonObject Shape(JsonObject item, string query)
    {
        if (query.Split('&').Contains("$select=id"))
        {
            return new JsonObject { ["id"] = (string)item["id"]! };
        }

        var copy = (JsonObject)item.DeepClone();
        if (!query.Contains("singleValueExtendedProperties", StringComparison.Ordinal))
        {
            copy.Remove("singleValueExtendedProperties");
        }

        return copy;
    }
}
