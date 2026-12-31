using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Moss365.Core.Pst;

namespace Moss365.Core.Mail.Export;

/// <summary>A file that goes with a message or an appointment.</summary>
public sealed record OutlookAttachment(string Name, byte[] Content)
{
    public string? ContentType { get; init; }
    public string? ContentId { get; init; }
    public string? ContentLocation { get; init; }

    /// <summary>Shown inside the text (a logo in a signature), not in the list of attachments.</summary>
    public bool Inline { get; init; }
    public DateTimeOffset? Modified { get; init; }
}

/// <summary>
/// Turns what Microsoft Graph gives (a message, an appointment, a contact) into what Outlook keeps in a data file. Works
/// for one file: named properties get their number there. Nothing is made up: what Graph does not give stays out.
/// </summary>
public sealed partial class OutlookItems
{
    private const int Read = 0x01;
    private const int Unmodified = 0x02;
    private const int Unsent = 0x08;
    private const int FromMe = 0x20;

    public const string MessageFields = "id,subject,body,from,sender,toRecipients,ccRecipients,bccRecipients,replyTo,sentDateTime,receivedDateTime,"
                                        + "createdDateTime,lastModifiedDateTime,importance,isRead,isDraft,hasAttachments,isReadReceiptRequested,"
                                        + "isDeliveryReceiptRequested,flag,categories,internetMessageId,internetMessageHeaders,conversationIndex";

    public const string EventFields = "id,subject,body,organizer,attendees,start,end,isAllDay,location,locations,showAs,importance,sensitivity,categories,"
                                      + "isReminderOn,reminderMinutesBeforeStart,responseStatus,responseRequested,isCancelled,isOrganizer,hasAttachments,"
                                      + "type,createdDateTime,lastModifiedDateTime,originalStartTimeZone,originalEndTimeZone,allowNewTimeProposals";

    public const string ContactFields = "id,displayName,givenName,surname,middleName,nickName,title,generation,initials,fileAs,companyName,department,jobTitle,"
                                        + "officeLocation,profession,manager,assistantName,spouseName,children,birthday,businessHomePage,businessPhones,"
                                        + "homePhones,mobilePhone,emailAddresses,imAddresses,businessAddress,homeAddress,otherAddress,personalNotes,"
                                        + "categories,yomiGivenName,yomiSurname,yomiCompanyName,createdDateTime,lastModifiedDateTime";

    private readonly PstFile _file;
    private readonly PstNames _names;

    public OutlookItems(PstFile file)
    {
        _file = file;
        _names = file.Names;
        // A reader looks for these by name, also in a file without a category or a reminder
        _names.Tag(PstNames.PublicStrings, "Keywords", PstType.MultipleString);
        Common(0x8503, PstType.Boolean);
        Common(0x8506, PstType.Boolean);
    }

    private uint Common(uint number, ushort type) => _names.Tag(PstNames.Common, number, type);

    private uint Appointment(uint number, ushort type) => _names.Tag(PstNames.Appointment, number, type);

    private uint Address(uint number, ushort type) => _names.Tag(PstNames.Address, number, type);

    private uint Task(uint number, ushort type) => _names.Tag(PstNames.Task, number, type);

    // ------------------------------------------------------------------ mail

    /// <summary>Whether a message can have attachments: those inside the text do not count in the field of Graph.</summary>
    public static bool AsksAttachments(JsonElement item)
    {
        var kind = RawProperty.Find(item, 0x001A) ?? string.Empty;
        return Json.Yes(item, "hasAttachments") || kind.Contains("SMIME", StringComparison.OrdinalIgnoreCase)
               || kind.Contains("rpmsg", StringComparison.OrdinalIgnoreCase)
               || Json.Text(Json.Object(item, "body"), "content")?.Contains("cid:", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    /// Whether an attachment is shown inside the text. Some programs mark every attachment as such; Outlook hides those, so
    /// it only counts when the text really refers to it.
    /// </summary>
    public static bool IsShown(JsonElement item, OutlookAttachment a)
        => a.Inline && a.ContentId?.Trim('<', '>') is { Length: > 0 } id && Json.Text(Json.Object(item, "body"), "content") is { } text
           && (text.Contains("cid:" + id, StringComparison.OrdinalIgnoreCase) || text.Contains("cid:" + Uri.EscapeDataString(id), StringComparison.OrdinalIgnoreCase));

    /// <summary>The size of the whole item with its attachments, or 0 when it is not known.</summary>
    public static long SizeOf(JsonElement item)
        => long.TryParse(RawProperty.Find(item, 0x0E08), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0;

    /// <summary>A mail, also a meeting request or a report; not something another program hid in a mail folder.</summary>
    public static bool IsMail(JsonElement item)
        => RawProperty.Find(item, 0x001A) is not { } kind || kind.StartsWith("IPM.Note", StringComparison.OrdinalIgnoreCase)
           || kind.StartsWith("IPM.Schedule", StringComparison.OrdinalIgnoreCase) || kind.StartsWith("REPORT.", StringComparison.OrdinalIgnoreCase);

    public PstItem Message(JsonElement item, IReadOnlyList<OutlookAttachment> attachments)
    {
        var p = new PstProperties();
        RawProperty.Copy(item, _names, p);
        var (subject, topic) = Subject(Json.Text(item, "subject"), RawProperty.Find(item, 0x003D));
        var to = OutlookPerson.List(item, "toRecipients");
        var cc = OutlookPerson.List(item, "ccRecipients");
        var bcc = OutlookPerson.List(item, "bccRecipients");
        p.Set(PstTag.Subject, subject).Set(PstTag.ConversationTopic, topic).Set(PstTag.ConversationIndex, Bytes(Json.Text(item, "conversationIndex")))
            .Set(PstTag.SubmitTime, Json.Time(item, "sentDateTime")).Set(PstTag.DeliveryTime, Json.Time(item, "receivedDateTime"))
            .Set(PstTag.InternetMessageId, Json.Text(item, "internetMessageId")).Set(PstTag.TransportHeaders, Headers(item))
            .Set(PstTag.DisplayTo, OutlookPerson.Names(to)).Set(PstTag.DisplayCc, OutlookPerson.Names(cc)).Set(PstTag.DisplayBcc, OutlookPerson.Names(bcc))
            .Set(PstTag.ReadReceiptRequested, Json.Yes(item, "isReadReceiptRequested")).Set(PstTag.DeliveryReportRequested, Json.Yes(item, "isDeliveryReceiptRequested"));
        Shared(item, p);
        From(p, OutlookPerson.Of(Json.Object(item, "from")), OutlookPerson.Of(Json.Object(item, "sender")));
        var reply = OutlookPerson.List(item, "replyTo");
        if (reply.Count > 0)
        {
            p.Set(PstTag.ReplyRecipientEntries, OutlookPerson.Entries(reply)).Set(PstTag.ReplyRecipientNames, OutlookPerson.Names(reply));
        }

        _ = int.TryParse(RawProperty.Find(item, 0x0E07), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var flags);
        p.Set(PstTag.MessageFlags, (flags & (Unmodified | FromMe)) | (Json.Yes(item, "isRead") ? Read : 0) | (Json.Yes(item, "isDraft") ? Unsent : 0));
        Flag(Json.Object(item, "flag"), p);
        return new PstItem(p)
        {
            Recipients = to.Select(r => r.AsRecipient(OutlookPerson.To)).Concat(cc.Select(r => r.AsRecipient(OutlookPerson.Cc)))
                .Concat(bcc.Select(r => r.AsRecipient(OutlookPerson.Bcc))).ToList(),
            Attachments = Attachments(attachments, p),
        };
    }

    /// <summary>
    /// The subject as Outlook keeps it: a mark in front says how long the "RE: " is, so that a conversation and the
    /// sorting work without it. The second value is the subject without that part.
    /// </summary>
    private static (string Stored, string Topic) Subject(string? subject, string? prefix = null)
    {
        var text = subject ?? string.Empty;
        var length = prefix is { Length: > 0 and < 60 } && text.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : ReplyMark().Match(text).Length;
        return length == 0 ? (text, text) : ($"\u0001{(char)(length + 1)}{text}", text[length..]);
    }

    [GeneratedRegex(@"^[^\d\s:]{1,3}: ", RegexOptions.CultureInvariant)]
    private static partial Regex ReplyMark();

    private static string? Headers(JsonElement item)
    {
        var text = new StringBuilder();
        foreach (var h in Json.Items(item, "internetMessageHeaders"))
        {
            text.Append(Json.Text(h, "name")).Append(": ").Append(Json.Text(h, "value")).Append("\r\n");
        }

        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>Who it is from, and who sent it on behalf of them.</summary>
    private static void From(PstProperties p, OutlookPerson? from, OutlookPerson? sender)
    {
        if ((from ?? sender) is { } f)
        {
            p.Set(PstTag.SentRepresentingName, f.Name).Set(PstTag.SentRepresentingAddressType, f.Type).Set(PstTag.SentRepresentingAddress, f.Address)
                .Set(PstTag.SentRepresentingSmtp, f.Smtp).Set(PstTag.SentRepresentingEntryId, f.EntryId).Set(PstTag.SentRepresentingSearchKey, f.SearchKey);
        }

        if ((sender ?? from) is { } s)
        {
            p.Set(PstTag.SenderName, s.Name).Set(PstTag.SenderAddressType, s.Type).Set(PstTag.SenderAddress, s.Address)
                .Set(PstTag.SenderSmtp, s.Smtp).Set(PstTag.SenderEntryId, s.EntryId).Set(PstTag.SenderSearchKey, s.SearchKey);
        }
    }

    /// <summary>The flag to follow up, with its days.</summary>
    private void Flag(JsonElement flag, PstProperties p)
    {
        switch (Json.Text(flag, "flagStatus"))
        {
            case "flagged":
                p.Set(PstTag.FlagStatus, 2).Set(PstTag.FollowupIcon, 6).Set(PstTag.ToDoItemFlags, 8).Set(Common(0x8530, PstType.String), "Follow up")
                    .Set(Task(0x8101, PstType.Integer32), 0).Set(Task(0x811C, PstType.Boolean), false)
                    .Set(Task(0x8104, PstType.Time), Json.Zoned(flag, "startDateTime")).Set(Task(0x8105, PstType.Time), Json.Zoned(flag, "dueDateTime"));
                break;
            case "complete":
                var done = Json.Zoned(flag, "completedDateTime");
                p.Set(PstTag.FlagStatus, 1).Set(PstTag.ToDoItemFlags, 8).Set(PstTag.FlagCompleteTime, done).Set(Task(0x8101, PstType.Integer32), 2)
                    .Set(Task(0x811C, PstType.Boolean), true).Set(Task(0x810F, PstType.Time), done);
                break;
        }
    }

    /// <summary>What a message, an appointment and a contact have in common.</summary>
    private void Shared(JsonElement item, PstProperties p)
    {
        p.Set(PstTag.CreationTime, Json.Time(item, "createdDateTime")).Set(PstTag.ModificationTime, Json.Time(item, "lastModifiedDateTime"))
            .Set(_names.Tag(PstNames.PublicStrings, "Keywords", PstType.MultipleString), Json.Texts(item, "categories"));
        if (Json.Text(item, "importance") is { } importance)
        {
            p.Set(PstTag.Importance, importance switch { "low" => 0, "high" => 2, _ => 1 });
        }

        var body = Json.Object(item, "body");
        if (Json.Text(body, "content") is { } content)
        {
            if (string.Equals(Json.Text(body, "contentType"), "html", StringComparison.OrdinalIgnoreCase))
            {
                p.Set(PstTag.Html, Encoding.UTF8.GetBytes(content)).Set(PstTag.InternetCodepage, 65001).Set(PstTag.NativeBody, 3);
            }
            else
            {
                p.Set(PstTag.Body, content).Set(PstTag.NativeBody, 1);
            }
        }
    }

    // ------------------------------------------------------------------ attachments

    private IReadOnlyList<PstProperties> Attachments(IReadOnlyList<OutlookAttachment> attachments, PstProperties p)
    {
        if (attachments.Count > 0 && attachments.All(a => a.Inline))
        {
            // No paper clip for a mail that only has the logo of the signature
            p.Set(Common(0x8514, PstType.Boolean), true);
        }

        return attachments.Select(Attachment).ToList();
    }

    private PstProperties Attachment(OutlookAttachment a)
    {
        var name = a.Name.Length == 0 ? "attachment" : a.Name;
        var extension = Path.GetExtension(name);
        var p = new PstProperties().Set(PstTag.DisplayName, name).Set(PstTag.AttachLongFileName, name).Set(PstTag.AttachFileName, ShortName(name, extension))
            .Set(PstTag.AttachExtension, extension.Length == 0 ? null : extension).Set(PstTag.AttachMimeTag, a.ContentType).Set(PstTag.AttachContentId, a.ContentId)
            .Set(PstTag.AttachContentLocation, a.ContentLocation).Set(PstTag.AttachFlags, a.Inline ? 4 : 0).Set(PstTag.AttachmentHidden, a.Inline)
            .Set(PstTag.CreationTime, a.Modified).Set(PstTag.ModificationTime, a.Modified);
        if (a.Content.Length <= 2048)
        {
            return p.Set(PstTag.AttachData, a.Content);
        }

        var (stored, size) = _file.Store(new MemoryStream(a.Content, writable: false));
        return p.SetStored(PstTag.AttachData, stored, size);
    }

    /// <summary>The name of eight letters and three that the format still has a place for.</summary>
    private static string ShortName(string name, string extension)
    {
        var first = name[..^extension.Length];
        return (first.Length <= 8 ? first : first[..6] + "~1") + (extension.Length <= 4 ? extension : extension[..4]);
    }

    private static byte[]? Bytes(string? base64)
    {
        if (base64 is null)
        {
            return null;
        }

        var data = new byte[base64.Length];
        return Convert.TryFromBase64String(base64, data, out var length) ? data[..length] : null;
    }

    // ------------------------------------------------------------------ calendar

    /// <summary>Whether this is a series, and how many of its occurrences were changed (those are asked for apart).</summary>
    public static bool IsSeries(JsonElement item) => Json.Text(item, "type") == "seriesMaster";

    public static byte[]? Pattern(JsonElement item) => Bytes(RawProperty.Find(item, 0x8216, PstNames.Appointment));

    /// <param name="withoutChanged">The changed occurrences come into the file as appointments of their own.</param>
    public PstItem Event(JsonElement item, IReadOnlyList<OutlookAttachment> attachments, bool withoutChanged = false)
    {
        var p = new PstProperties();
        RawProperty.Copy(item, _names, p);
        var series = IsSeries(item) && Pattern(item) is not null;
        if (series && withoutChanged && Pattern(item) is { } pattern)
        {
            p.Set(Appointment(0x8216, PstType.Binary), OutlookSeries.WithoutChanged(pattern));
        }
        else if (!series)
        {
            // An occurrence that stands on its own has no pattern
            p.Set(Appointment(0x8231, PstType.Integer32), 0);
        }

        var start = Moment(item, 0x820D, "start", "originalStartTimeZone");
        var end = Moment(item, 0x820E, "end", "originalEndTimeZone") ?? start;
        var allDay = Json.Yes(item, "isAllDay");
        var organizer = OutlookPerson.Of(Json.Object(item, "organizer"));
        var attendees = Json.Items(item, "attendees").Select(a => (Person: OutlookPerson.Of(a), Type: Json.Text(a, "type"), Status: Json.Object(a, "status")))
            .Where(a => a.Person is not null).Select(a => (Person: a.Person!, a.Type, a.Status)).ToList();
        var meeting = attendees.Count > 0;
        var required = attendees.Where(a => a.Type is not ("optional" or "resource")).Select(a => a.Person).ToList();
        var optional = attendees.Where(a => a.Type == "optional").Select(a => a.Person).ToList();
        var (subject, topic) = Subject(Json.Text(item, "subject"));
        var place = Json.Text(Json.Object(item, "location"), "displayName")
                    ?? string.Join("; ", Json.Items(item, "locations").Select(l => Json.Text(l, "displayName")).OfType<string>());

        Shared(item, p);
        p.Set(PstTag.MessageClass, "IPM.Appointment").Set(PstTag.Subject, subject).Set(PstTag.ConversationTopic, topic)
            .Set(PstTag.IconIndex, 0x400 + (series ? 1 : 0) + (meeting ? 2 : 0)).Set(PstTag.MessageFlags, Read)
            .Set(PstTag.StartDate, start).Set(PstTag.EndDate, end)
            .Set(PstTag.DisplayTo, OutlookPerson.Names(required)).Set(PstTag.DisplayCc, OutlookPerson.Names(optional))
            .Set(PstTag.DeliveryTime, Json.Time(item, "createdDateTime")).Set(PstTag.SubmitTime, Json.Time(item, "createdDateTime"))
            .Set(PstTag.ResponseRequested, meeting && Json.Yes(item, "responseRequested"));
        From(p, organizer, organizer);
        p.Set(Appointment(0x820D, PstType.Time), start).Set(Appointment(0x820E, PstType.Time), end)
            .Set(Common(0x8516, PstType.Time), start).Set(Common(0x8517, PstType.Time), end)
            .Set(Appointment(0x8215, PstType.Boolean), allDay).Set(Appointment(0x8223, PstType.Boolean), series)
            .Set(Appointment(0x8208, PstType.String), place).Set(Appointment(0x8205, PstType.Integer32), Busy(Json.Text(item, "showAs")))
            .Set(Appointment(0x8217, PstType.Integer32), (meeting ? 1 : 0) | (meeting && !Json.Yes(item, "isOrganizer") ? 2 : 0) | (Json.Yes(item, "isCancelled") ? 4 : 0))
            .Set(Appointment(0x8218, PstType.Integer32), meeting ? Response(Json.Text(Json.Object(item, "responseStatus"), "response")) : 0)
            .Set(Common(0x8510, PstType.Integer32), 0x171);
        if (start is { } from && end is { } until)
        {
            p.Set(Appointment(0x8213, PstType.Integer32), (int)Math.Clamp((until - from).TotalMinutes, 0, int.MaxValue));
        }

        if (meeting)
        {
            p.Set(Appointment(0x8238, PstType.String), OutlookPerson.Names(attendees.Select(a => a.Person)))
                .Set(Appointment(0x823B, PstType.String), OutlookPerson.Names(required)).Set(Appointment(0x823C, PstType.String), OutlookPerson.Names(optional))
                .Set(Appointment(0x825A, PstType.Boolean), !Json.Yes(item, "allowNewTimeProposals"));
        }

        var sensitivity = Json.Text(item, "sensitivity") switch { "personal" => 1, "private" => 2, "confidential" => 3, _ => 0 };
        p.Set(PstTag.Sensitivity, sensitivity).Set(Common(0x8506, PstType.Boolean), sensitivity == 2);
        var before = (int)Math.Clamp(Json.Number(item, "reminderMinutesBeforeStart"), 0, int.MaxValue);
        p.Set(Common(0x8503, PstType.Boolean), Json.Yes(item, "isReminderOn")).Set(Common(0x8501, PstType.Integer32), before);

        var recipients = attendees.Select(a => a.Person.AsRecipient(a.Type switch { "optional" => OutlookPerson.Cc, "resource" => OutlookPerson.Bcc, _ => OutlookPerson.To })
            .Set(PstTag.RecipientTrackStatus, Response(Json.Text(a.Status, "response"))).Set(PstTag.RecipientTrackTime, Answered(a.Status))).ToList();
        if (meeting && organizer is not null)
        {
            recipients.Insert(0, organizer.AsRecipient(OutlookPerson.To).Set(PstTag.RecipientFlags, 3).Set(PstTag.RecipientTrackStatus, 1));
        }

        return new PstItem(p) { Recipients = recipients, Attachments = Attachments(attachments, p) };
    }

    private static int Busy(string? showAs) => showAs switch { "free" => 0, "tentative" => 1, "oof" => 3, "workingElsewhere" => 4, _ => 2 };

    private static int Response(string? response) => response switch
    {
        "organizer" => 1, "tentativelyAccepted" => 2, "accepted" => 3, "declined" => 4, "notResponded" => 5, _ => 0,
    };

    private static DateTimeOffset? Answered(JsonElement status) => Json.Text(status, "response") is null or "none" or "notResponded" ? null : Json.Time(status, "time");

    /// <summary>
    /// The exact moment as Exchange keeps it. Graph gives the days of an all-day appointment without a time zone, so
    /// without the exact moment the zone it was made in decides when that day starts.
    /// </summary>
    private static DateTimeOffset? Moment(JsonElement item, uint number, string field, string zoneField)
    {
        if (Json.Moment(RawProperty.Find(item, number, PstNames.Appointment)) is { } exact)
        {
            return exact;
        }

        var moment = Json.Zoned(item, field);
        if (moment is not { } m || !Json.Yes(item, "isAllDay") || Json.Text(item, zoneField) is not { } name)
        {
            return moment;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? new DateTimeOffset(m.DateTime, zone.GetUtcOffset(m.DateTime)) : moment;
    }

    // ------------------------------------------------------------------ contacts

    public PstItem Contact(JsonElement item)
    {
        var p = new PstProperties();
        RawProperty.Copy(item, _names, p);
        var name = Json.Text(item, "displayName") ?? Json.Text(item, "fileAs") ?? Json.Text(item, "companyName") ?? string.Empty;
        var business = Json.Texts(item, "businessPhones");
        var home = Json.Texts(item, "homePhones");
        var children = Json.Texts(item, "children");
        Shared(item, p);
        p.Set(PstTag.MessageClass, "IPM.Contact").Set(PstTag.Subject, name).Set(PstTag.DisplayName, name).Set(PstTag.IconIndex, 0x200)
            .Set(PstTag.MessageFlags, Read).Set(PstTag.Body, Json.Text(item, "personalNotes"))
            .Set(PstTag.GivenName, Json.Text(item, "givenName")).Set(PstTag.Surname, Json.Text(item, "surname"))
            .Set(PstTag.MiddleName, Json.Text(item, "middleName")).Set(PstTag.Nickname, Json.Text(item, "nickName"))
            .Set(PstTag.NamePrefix, Json.Text(item, "title")).Set(PstTag.Generation, Json.Text(item, "generation")).Set(PstTag.Initials, Json.Text(item, "initials"))
            .Set(PstTag.CompanyName, Json.Text(item, "companyName")).Set(PstTag.DepartmentName, Json.Text(item, "department"))
            .Set(PstTag.Title, Json.Text(item, "jobTitle")).Set(PstTag.OfficeLocation, Json.Text(item, "officeLocation"))
            .Set(PstTag.Profession, Json.Text(item, "profession")).Set(PstTag.ManagerName, Json.Text(item, "manager"))
            .Set(PstTag.Assistant, Json.Text(item, "assistantName")).Set(PstTag.SpouseName, Json.Text(item, "spouseName")).Set(PstTag.ChildrenNames, children)
            .Set(PstTag.Birthday, Json.Time(item, "birthday")).Set(PstTag.BusinessHomePage, Json.Text(item, "businessHomePage"))
            .Set(PstTag.BusinessPhone, business.ElementAtOrDefault(0)).Set(PstTag.BusinessPhone2, business.ElementAtOrDefault(1))
            .Set(PstTag.HomePhone, home.ElementAtOrDefault(0)).Set(PstTag.HomePhone2, home.ElementAtOrDefault(1)).Set(PstTag.MobilePhone, Json.Text(item, "mobilePhone"))
            .Set(Address(0x8005, PstType.String), Json.Text(item, "fileAs") ?? name).Set(Address(0x8062, PstType.String), Json.Texts(item, "imAddresses").FirstOrDefault())
            .Set(Address(0x802C, PstType.String), Json.Text(item, "yomiGivenName")).Set(Address(0x802D, PstType.String), Json.Text(item, "yomiSurname"))
            .Set(Address(0x802E, PstType.String), Json.Text(item, "yomiCompanyName"));

        Emails(item, p);
        var work = Json.Object(item, "businessAddress");
        Place(work, p, Address(0x8045, PstType.String), Address(0x8046, PstType.String), Address(0x8047, PstType.String), Address(0x8048, PstType.String),
            Address(0x8049, PstType.String), Address(0x801B, PstType.String));
        Place(Json.Object(item, "homeAddress"), p, PstTag.HomeStreet, PstTag.HomeCity, PstTag.HomeState, PstTag.HomePostalCode, PstTag.HomeCountry, Address(0x801A, PstType.String));
        Place(Json.Object(item, "otherAddress"), p, PstTag.OtherStreet, PstTag.OtherCity, PstTag.OtherState, PstTag.OtherPostalCode, PstTag.OtherCountry,
            Address(0x801C, PstType.String));
        return new PstItem(p);
    }

    /// <summary>Outlook has room for three addresses, each with its own set of properties.</summary>
    private void Emails(JsonElement item, PstProperties p)
    {
        var list = Json.Items(item, "emailAddresses").Select(OutlookPerson.OfAddress).OfType<OutlookPerson>().Where(e => e.Address.Length > 0).Take(3).ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var first = 0x8080u + (uint)i * 0x10;
            p.Set(Address(first, PstType.String), list[i].Name).Set(Address(first + 2, PstType.String), list[i].Type)
                .Set(Address(first + 3, PstType.String), list[i].Address).Set(Address(first + 4, PstType.String), list[i].Address)
                .Set(Address(first + 5, PstType.Binary), list[i].EntryId);
        }

        if (list.Count > 0)
        {
            p.Set(Address(0x8028, PstType.MultipleInteger32), Enumerable.Range(0, list.Count).ToList())
                .Set(Address(0x8029, PstType.Integer32), (1 << list.Count) - 1);
        }
    }

    private static void Place(JsonElement address, PstProperties p, uint street, uint city, uint state, uint postalCode, uint country, uint whole)
    {
        var (s, c, r, z, l) = (Json.Text(address, "street"), Json.Text(address, "city"), Json.Text(address, "state"), Json.Text(address, "postalCode"),
            Json.Text(address, "countryOrRegion"));
        p.Set(street, s).Set(city, c).Set(state, r).Set(postalCode, z).Set(country, l);
        var town = string.Join(" ", new[] { z, c }.OfType<string>());
        var lines = new[] { s, town.Length == 0 ? null : town, r, l }.OfType<string>().ToList();
        p.Set(whole, lines.Count == 0 ? null : string.Join("\r\n", lines));
    }
}
