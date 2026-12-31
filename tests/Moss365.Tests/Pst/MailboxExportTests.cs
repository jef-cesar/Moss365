using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Moss365.Core.Localization;
using Moss365.Core.Mail.Export;
using Moss365.Core.Pst;
using Xunit;

namespace Moss365.Tests.Pst;

/// <summary>R22: a whole mailbox from Microsoft Graph to an Outlook data file, read back from the file.</summary>
public sealed class MailboxExportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("moss365-pst").FullName;
    private readonly FakeMailbox _box = new();

    private string File_ => Path.Combine(_folder, "Alex.pst");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static JsonObject Person(string name, string address) => new() { ["emailAddress"] = new JsonObject { ["name"] = name, ["address"] = address } };

    private static JsonObject Raw(string id, string value) => new() { ["id"] = id, ["value"] = value };

    private static JsonObject Mail(string id, string subject, string html = "<p>Hello</p>") => new()
    {
        ["id"] = id, ["subject"] = subject, ["body"] = new JsonObject { ["contentType"] = "html", ["content"] = html },
        ["from"] = Person("Robin Example", "robin@contoso.com"), ["toRecipients"] = new JsonArray(Person("Alex Example", "alex@contoso.com")),
        ["sentDateTime"] = "2026-03-04T09:30:00Z", ["receivedDateTime"] = "2026-03-04T09:30:05Z", ["createdDateTime"] = "2026-03-04T09:30:05Z",
        ["lastModifiedDateTime"] = "2026-03-05T10:00:00Z", ["importance"] = "normal", ["isRead"] = true, ["isDraft"] = false, ["hasAttachments"] = false,
    };

    private static JsonObject FileOf(string id, string name, byte[]? content, bool inline = false, string? contentId = null) => new()
    {
        ["@odata.type"] = "#microsoft.graph.fileAttachment", ["id"] = id, ["name"] = name, ["contentType"] = "application/octet-stream", ["isInline"] = inline,
        ["contentId"] = contentId, ["contentBytes"] = content is null ? null : Convert.ToBase64String(content), ["lastModifiedDateTime"] = "2026-03-04T09:00:00Z",
    };

    private PstReader Read(string? path = null) => new(File.ReadAllBytes(path ?? File_));

    private static string Text(object html) => Encoding.UTF8.GetString((byte[])html);

    // ------------------------------------------------------------------ mail

    [Fact]
    public async Task Mail_comes_along_with_everything_that_is_in_it()
    {
        var mail = Mail("m1", "RE: Budget 2026", "<p>See <img src=\"cid:logo@1\"></p>");
        mail["sender"] = Person("Desk", "desk@contoso.com");
        mail["ccRecipients"] = new JsonArray(Person("Kim", "kim@contoso.com"), Person("Sam", "/O=EXCHANGELABS/OU=A/CN=SAM"));
        mail["bccRecipients"] = new JsonArray(Person("", "hidden@contoso.com"));
        mail["replyTo"] = new JsonArray(Person("Team", "team@contoso.com"));
        mail["categories"] = new JsonArray("Blue", "Finance");
        mail["importance"] = "high";
        mail["isRead"] = false;
        mail["hasAttachments"] = true;
        mail["internetMessageId"] = "<abc@contoso.com>";
        mail["conversationIndex"] = "AQHZ";
        mail["internetMessageHeaders"] = new JsonArray(new JsonObject { ["name"] = "Received", ["value"] = "from a" }, new JsonObject { ["name"] = "X-Test", ["value"] = "1" });
        mail["flag"] = new JsonObject
        {
            ["flagStatus"] = "flagged", ["dueDateTime"] = new JsonObject { ["dateTime"] = "2026-04-01T00:00:00.0000000", ["timeZone"] = "UTC" },
        };
        // Graph writes the names back in its own way
        mail["singleValueExtendedProperties"] = new JsonArray(Raw("String 0x1a", "IPM.Note"), Raw("Integer 0x1081", "102"), Raw("Integer 0xe07", "33"), Raw("Integer 0xe08", "20000"));
        var pdf = RandomNumberGenerator.GetBytes(50_000);
        _box.Contents["a3"] = Encoding.ASCII.GetBytes("Received: from b\r\nSubject: Inside\r\n\r\nHi");
        _box.Add("inbox", mail, FileOf("a1", "logo.png", new byte[] { 1, 2, 3 }, inline: true, "logo@1"), FileOf("a2", "Quarterly report.pdf", pdf, inline: true, "other@1"),
            new JsonObject { ["@odata.type"] = "#microsoft.graph.itemAttachment", ["id"] = "a3", ["name"] = "Inside" },
            new JsonObject { ["@odata.type"] = "#microsoft.graph.referenceAttachment", ["id"] = "a4", ["name"] = "Plan.docx" });

        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail);
        var file = Read();
        var m = Assert.Single(file.Messages("Inbox"));
        var p = m.Properties;
        Assert.Equal("\u0001\u0005RE: Budget 2026", p[PstTag.Subject]);
        Assert.Equal("Budget 2026", p[PstTag.ConversationTopic]);
        Assert.Equal("<p>See <img src=\"cid:logo@1\"></p>", Text(p[PstTag.Html]));
        Assert.Equal(65001, p[PstTag.InternetCodepage]);
        Assert.Equal("Robin Example", p[PstTag.SentRepresentingName]);
        Assert.Equal("desk@contoso.com", p[PstTag.SenderAddress]);
        Assert.Equal(new DateTimeOffset(2026, 3, 4, 9, 30, 5, TimeSpan.Zero), p[PstTag.DeliveryTime]);
        Assert.Equal(new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.Zero), p[PstTag.ModificationTime]);
        Assert.Equal("Received: from a\r\nX-Test: 1\r\n", p[PstTag.TransportHeaders]);
        Assert.Equal("<abc@contoso.com>", p[PstTag.InternetMessageId]);
        Assert.Equal(Convert.FromBase64String("AQHZ"), p[PstTag.ConversationIndex]);
        Assert.Equal(2, p[PstTag.Importance]);
        Assert.Equal(102, p[PstTag.LastVerb]);
        Assert.Equal(0x30, p[PstTag.MessageFlags]); // Unread, with attachments, sent by the owner
        Assert.Equal(new[] { "Blue", "Finance" }, p[file.Tag("Keywords", PstType.MultipleString)]);
        Assert.Equal(2, p[PstTag.FlagStatus]);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), p[file.Tag(PstNames.Task, 0x8105, PstType.Time)]);
        Assert.Equal("Team", p[PstTag.ReplyRecipientNames]);
        Assert.Equal(1, BitConverter.ToInt32((byte[])p[PstTag.ReplyRecipientEntries]));

        Assert.Equal(new object[] { 1, 2, 2, 3 }, m.Recipients.Select(r => r[PstTag.RecipientType]));
        Assert.Equal(new[] { "alex@contoso.com", "kim@contoso.com", "/O=EXCHANGELABS/OU=A/CN=SAM", "hidden@contoso.com" }, m.Recipients.Select(r => r[PstTag.EmailAddress]));
        Assert.Equal(new[] { "SMTP", "SMTP", "EX", "SMTP" }, m.Recipients.Select(r => r[PstTag.AddressType]));
        Assert.Equal("Kim; Sam", p[PstTag.DisplayCc]);
        Assert.Equal("hidden@contoso.com", p[PstTag.DisplayBcc]);
        var entry = (byte[])m.Recipients[0][PstTag.EntryId];
        Assert.Equal("Alex Example\0SMTP\0alex@contoso.com\0", Encoding.Unicode.GetString(entry[24..]));

        Assert.Equal(new[] { "logo.png", "Quarterly report.pdf", "Inside.eml" }, m.Attachments.Select(a => a[PstTag.AttachLongFileName]));
        // Only what the text shows is hidden from the list; the report was marked as such by the program that sent it
        Assert.Equal(new object[] { true, false, false }, m.Attachments.Select(a => a[PstTag.AttachmentHidden]));
        Assert.Equal("Quarte~1.pdf", m.Attachments[1][PstTag.AttachFileName]);
        Assert.Equal(pdf, m.Attachments[1][PstTag.AttachData]);
        Assert.Equal(_box.Contents["a3"], m.Attachments[2][PstTag.AttachData]);
        Assert.Equal((1, 0, 0, 2, 1), (result.Messages, result.Appointments, result.Contacts, result.Attachments, result.Links));
        Assert.True(result.Complete);
        Assert.Contains(Texts.T.Format("mailbox-export.done.links", 1), result.Summary);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(File_))).ToLowerInvariant(), Assert.Single(result.Files).Sha256);
        Assert.Contains(_box.Requests, r => r.Contains("orderby=receivedDateTime", StringComparison.Ordinal) && r.Contains("id eq 'Integer 0x0E08'", StringComparison.Ordinal));
        Assert.Equal(new[] { "Alex.pst" }, Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Folders_keep_their_place_and_hidden_ones_only_come_with_mail()
    {
        _box.Folder("mailFolders/inbox/childFolders", "projects", "Projects");
        _box.Folder("mailFolders/projects/childFolders", "2026", "2026 / plans");
        _box.Folder("mailFolders", "find", "Found", new() { ["@odata.type"] = "#microsoft.graph.mailSearchFolder" });
        _box.Folder("mailFolders", "hid1", "PersonMetadata", new() { ["isHidden"] = true });
        _box.Folder("mailFolders", "hid2", "Tucked away", new() { ["isHidden"] = true });
        var odd = Mail("o1", "Something of a program");
        odd["singleValueExtendedProperties"] = new JsonArray(Raw("String 0x1a", "IPM.Contact.PersonMetadata"));
        _box.Add("hid1", odd);
        _box.Add("hid2", Mail("h1", "Moved by a rule"));
        _box.Add("2026", Mail("p1", "Plan"));
        _box.Add("deleted", Mail("d1", "Gone"));

        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail);
        var file = Read();
        var top = file.Table(0x802D).Select(r => (string)r[PstTag.DisplayName]).ToList();
        Assert.Equal(new[] { "Deleted Items", "Inbox", "Tucked away" }, top);
        Assert.Equal("Gone", Assert.Single(file.Messages("Deleted Items")).Properties[PstTag.Subject]);
        Assert.Equal("Moved by a rule", Assert.Single(file.Messages("Tucked away")).Properties[PstTag.Subject]);
        var projects = file.Folder("Inbox/Projects");
        Assert.Equal("2026 / plans", Assert.Single(file.Table(projects & ~0x1Fu | 0x0D))[PstTag.DisplayName]);
        Assert.Equal(3, result.Messages);
        Assert.Equal(5, result.Folders);
        Assert.Equal("Alex Example", file.Properties(0x21)[PstTag.DisplayName]);
    }

    [Fact]
    public async Task Every_page_is_read_and_nothing_twice()
    {
        for (var i = 0; i < 130; i++)
        {
            _box.Add("inbox", Mail("m" + i, "Mail " + i));
        }

        // Mail comes in at the front while the pages are read: the next page starts with one that was already there
        var first = true;
        _box.AfterPage = path =>
        {
            if (first && path == "mailFolders/inbox/messages")
            {
                first = false;
                Shift();
            }
        };
        var progress = new List<string>();
        var result = await _box.SaveAsync(File_, new Now(progress), kinds: MailboxFolderKind.Mail);
        var subjects = Read().Messages("Inbox").Select(m => (string)m.Properties[PstTag.Subject]).ToList();
        Assert.Equal(130, result.Messages);
        Assert.Equal(Enumerable.Range(0, 130).Select(i => "Mail " + i), subjects);
        Assert.Contains(progress, p => p.StartsWith("Inbox: 0", StringComparison.Ordinal) && p.Contains("130", StringComparison.Ordinal));
        Assert.Equal(Texts.T.Format("mailbox-export.checking", "Alex.pst"), progress[^1]);

        void Shift() => _box.InsertFirst("inbox", Mail("m0", "Mail 0"));
    }

    private sealed class Now(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }

    [Fact]
    public async Task Large_attachments_come_one_by_one_and_the_short_list_may_be_refused()
    {
        var content = RandomNumberGenerator.GetBytes(6_000_000);
        _box.Contents["b1"] = content;
        foreach (var id in new[] { "m1", "m2" })
        {
            var mail = Mail(id, "Large");
            mail["hasAttachments"] = true;
            mail["singleValueExtendedProperties"] = new JsonArray(Raw("Integer 0xe08", "8000000"));
            _box.Add("inbox", mail, FileOf("b1", "film.mp4", null));
        }

        _box.Instead = p => p.Contains("/attachments?$select", StringComparison.Ordinal) ? FakeMailbox.Error(HttpStatusCode.BadRequest, "Could not find a property") : null;
        await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail);
        Assert.All(Read().Messages("Inbox"), m => Assert.Equal(content, Assert.Single(m.Attachments)[PstTag.AttachData]));
        Assert.Single(_box.Requests, p => p.Contains("/attachments?$select", StringComparison.Ordinal));
        Assert.Equal(2, _box.Requests.Count(p => p.EndsWith("/attachments/b1/$value", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------ what goes wrong

    [Fact]
    public async Task One_broken_item_does_not_stop_the_rest()
    {
        for (var i = 0; i < 60; i++)
        {
            _box.Add("inbox", Mail("m" + i, "Mail " + i));
        }

        var withFile = Mail("m99", "With a file");
        withFile["hasAttachments"] = true;
        _box.Add("inbox", withFile, FileOf("gone", "a.txt", null));
        // A page with number 7 in it fails when the fields are asked, and so does number 7 on its own
        _box.Instead = p => p.StartsWith("mailFolders/inbox/messages", StringComparison.Ordinal) && p.Contains("subject", StringComparison.Ordinal) && !p.Contains("$skip", StringComparison.Ordinal)
                            || p.StartsWith("messages/m7?", StringComparison.Ordinal) ? FakeMailbox.Error(HttpStatusCode.InternalServerError) : null;
        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail);
        var messages = Read().Messages("Inbox");
        Assert.Equal(60, messages.Count);
        Assert.DoesNotContain("Mail 7", messages.Select(m => m.Properties[PstTag.Subject]));
        Assert.All(messages, m => Assert.Equal("<p>Hello</p>", Text(m.Properties[PstTag.Html])));
        Assert.Equal((60, 1, 1), (result.Messages, result.FailedItems, result.FailedAttachments));
        Assert.False(result.Complete);
        Assert.Contains("The item cannot be opened.", result.Summary);
        Assert.Equal(4, _box.Waited.Count); // Twice for the page, twice for the item: not for minutes
    }

    [Fact]
    public async Task A_busy_graph_is_asked_again()
    {
        _box.Add("inbox", Mail("m1", "One"));
        var times = 0;
        _box.Instead = p => p.StartsWith("mailFolders/inbox/messages", StringComparison.Ordinal) && times++ < 3 ? FakeMailbox.Error(HttpStatusCode.GatewayTimeout) : null;
        Assert.Equal(1, (await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail)).Messages);
        Assert.Equal(new double[] { 5, 15, 30 }, _box.Waited.Select(w => w.TotalSeconds));
    }

    [Fact]
    public async Task Without_the_extra_properties_the_rest_still_comes_along()
    {
        var mail = Mail("m1", "One");
        mail["singleValueExtendedProperties"] = new JsonArray(Raw("String 0x1a", "IPM.Schedule.Meeting.Request"));
        _box.Add("inbox", mail);
        _box.Instead = p => p.Contains("$expand=singleValue", StringComparison.Ordinal) ? FakeMailbox.Error(HttpStatusCode.BadRequest) : null;
        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Mail);
        Assert.Equal("IPM.Note", Assert.Single(Read().Messages("Inbox")).Properties[PstTag.MessageClass]);
        Assert.Contains(Texts.T["mailbox-export.without-raw"], result.Summary);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task When_the_access_or_the_connection_is_gone_nothing_is_left_behind(HttpStatusCode status)
    {
        for (var i = 0; i < 60; i++)
        {
            _box.Add("inbox", Mail("m" + i, "Mail " + i));
        }

        _box.Instead = p => p.Contains("$skip=50", StringComparison.Ordinal) ? FakeMailbox.Error(status, "No access") : null;
        if (status == HttpStatusCode.ServiceUnavailable)
        {
            _box.Instead = p => p.Contains("$skip=50", StringComparison.Ordinal) ? throw new HttpRequestException("No access") : null;
        }

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => _box.SaveAsync(File_));
        Assert.Contains("No access", ex.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Many_failures_one_after_the_other_stop_the_export()
    {
        for (var i = 0; i < 40; i++)
        {
            var mail = Mail("m" + i, "Mail " + i);
            mail["hasAttachments"] = true;
            _box.Add("inbox", mail, FileOf("gone", "a.txt", null));
        }

        await Assert.ThrowsAsync<IOException>(() => _box.SaveAsync(File_));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Stopping_leaves_nothing_and_an_existing_file_stays()
    {
        for (var i = 0; i < 60; i++)
        {
            _box.Add("inbox", Mail("m" + i, "Mail " + i));
        }

        using var stop = new CancellationTokenSource();
        _box.AfterPage = _ => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _box.SaveAsync(File_, cancel: stop.Token));
        Assert.Empty(Directory.GetFiles(_folder));

        File.WriteAllText(File_, "of someone");
        var ex = await Assert.ThrowsAsync<IOException>(() => _box.SaveAsync(File_));
        Assert.Equal(Texts.T.Format("mailbox-export.exists", "Alex.pst"), ex.Message);
        Assert.Equal("of someone", File.ReadAllText(File_));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_very_large_mailbox_goes_on_in_a_next_file()
    {
        _box.Folder("mailFolders/inbox/childFolders", "projects", "Projects");
        for (var i = 0; i < 12; i++)
        {
            var mail = Mail($"m{i}", "Mail " + i);
            mail["hasAttachments"] = true;
            _box.Add(i < 6 ? "inbox" : "projects", mail, FileOf("f" + i, "a.bin", RandomNumberGenerator.GetBytes(400_000)));
        }

        var result = await _box.SaveAsync(File_, largest: 2_500_000, kinds: MailboxFolderKind.Mail);
        Assert.Equal(new[] { "Alex.pst", "Alex (2).pst" }, result.Files.Select(f => Path.GetFileName(f.Path)));
        var (one, two) = (Read(), Read(result.Files[1].Path));
        Assert.Equal(12, one.Messages("Inbox").Count + one.Messages("Inbox/Projects").Count + two.Messages("Inbox/Projects").Count);
        Assert.NotEmpty(two.Messages("Inbox/Projects"));
        Assert.Equal("Alex Example (2)", two.Properties(0x21)[PstTag.DisplayName]);
        Assert.Contains(Texts.T.Format("mailbox-export.done.files", 2), result.Summary);
    }

    // ------------------------------------------------------------------ calendar

    /// <summary>Every week, with occurrence dates that were deleted and changed, as [MS-OXOCAL] writes it out.</summary>
    private static byte[] Pattern(int deleted, int changed)
    {
        var s = new MemoryStream();
        using var w = new BinaryWriter(s, Encoding.Unicode);
        w.Write((ushort)0x3004);
        w.Write((ushort)0x3004);
        w.Write((ushort)0x200B);
        w.Write((ushort)1);
        w.Write((ushort)0);
        w.Write(8640);
        w.Write(1);
        w.Write(0);
        w.Write(0x04); // On Tuesday
        w.Write(0x2022);
        w.Write(10);
        w.Write(1);
        w.Write(deleted);
        for (var i = 0; i < deleted; i++)
        {
            w.Write(223_000_000 + i * 10080);
        }

        w.Write(changed);
        for (var i = 0; i < changed; i++)
        {
            w.Write(223_000_000 + i * 10080 + 1440);
        }

        w.Write(222_000_000);
        w.Write(223_500_000);
        w.Write(0x3006);
        w.Write(0x3009);
        w.Write(600);
        w.Write(660);
        w.Write((ushort)changed);
        for (var i = 0; i < changed; i++)
        {
            w.Write(new byte[14]); // The moments and the flags of a change
        }

        w.Write(0);
        for (var i = 0; i < changed; i++)
        {
            w.Write(new byte[8]);
        }

        w.Write(0);
        return s.ToArray();
    }

    private static JsonObject Event(string id, string subject, string type = "singleInstance") => new()
    {
        ["id"] = id, ["subject"] = subject, ["type"] = type, ["body"] = new JsonObject { ["contentType"] = "text", ["content"] = "Agenda" },
        ["start"] = new JsonObject { ["dateTime"] = "2026-05-05T08:00:00.0000000", ["timeZone"] = "UTC" },
        ["end"] = new JsonObject { ["dateTime"] = "2026-05-05T09:30:00.0000000", ["timeZone"] = "UTC" },
        ["location"] = new JsonObject { ["displayName"] = "Room 1" }, ["showAs"] = "tentative", ["sensitivity"] = "private", ["isReminderOn"] = true,
        ["reminderMinutesBeforeStart"] = 15, ["organizer"] = Person("Robin Example", "robin@contoso.com"), ["isOrganizer"] = false, ["hasAttachments"] = false,
        ["createdDateTime"] = "2026-01-01T08:00:00Z", ["lastModifiedDateTime"] = "2026-01-02T08:00:00Z",
    };

    [Fact]
    public async Task An_appointment_keeps_its_moment_its_people_and_its_answers()
    {
        var meeting = Event("e1", "Review");
        meeting["responseStatus"] = new JsonObject { ["response"] = "accepted", ["time"] = "2026-01-03T00:00:00Z" };
        meeting["attendees"] = new JsonArray(
            new JsonObject { ["type"] = "required", ["emailAddress"] = Person("Alex Example", "alex@contoso.com")["emailAddress"]!.DeepClone(), ["status"] = new JsonObject { ["response"] = "accepted", ["time"] = "2026-01-03T00:00:00Z" } },
            new JsonObject { ["type"] = "optional", ["emailAddress"] = Person("Kim", "kim@contoso.com")["emailAddress"]!.DeepClone(), ["status"] = new JsonObject { ["response"] = "none", ["time"] = "0001-01-01T00:00:00Z" } },
            new JsonObject { ["type"] = "resource", ["emailAddress"] = Person("Room 1", "room1@contoso.com")["emailAddress"]!.DeepClone() });
        _box.Add("cal", meeting);

        var day = Event("e2", "Holiday");
        day["isAllDay"] = true;
        day["start"] = new JsonObject { ["dateTime"] = "2026-07-21T00:00:00.0000000", ["timeZone"] = "UTC" };
        day["end"] = new JsonObject { ["dateTime"] = "2026-07-22T00:00:00.0000000", ["timeZone"] = "UTC" };
        day["originalStartTimeZone"] = "Romance Standard Time";
        day["originalEndTimeZone"] = "Romance Standard Time";
        _box.Add("cal", day);
        _box.Folder("calendars", "shared", "Of somebody else", new() { ["owner"] = new JsonObject { ["address"] = "robin@contoso.com" } });

        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Calendar);
        var file = Read();
        uint A(uint number, ushort type) => file.Tag(PstNames.Appointment, number, type);
        var events = file.Messages("Calendar");
        Assert.Equal(2, events.Count);
        Assert.Equal(2, result.Appointments);
        Assert.Equal("IPF.Appointment", file.Properties(file.Folder("Calendar"))[PstTag.ContainerClass]);
        var p = events[0].Properties;
        Assert.Equal("IPM.Appointment", p[PstTag.MessageClass]);
        Assert.Equal(new DateTimeOffset(2026, 5, 5, 8, 0, 0, TimeSpan.Zero), p[A(0x820D, PstType.Time)]);
        Assert.Equal(new DateTimeOffset(2026, 5, 5, 9, 30, 0, TimeSpan.Zero), p[A(0x820E, PstType.Time)]);
        Assert.Equal(90, p[A(0x8213, PstType.Integer32)]);
        Assert.Equal("Room 1", p[A(0x8208, PstType.String)]);
        Assert.Equal(1, p[A(0x8205, PstType.Integer32)]);
        Assert.Equal(3, p[A(0x8217, PstType.Integer32)]); // A meeting that was received
        Assert.Equal(3, p[A(0x8218, PstType.Integer32)]); // Accepted
        Assert.Equal(false, p[A(0x8223, PstType.Boolean)]);
        Assert.Equal(2, p[PstTag.Sensitivity]);
        Assert.Equal("Agenda", p[PstTag.Body]);
        Assert.Equal(15, p[file.Tag(PstNames.Common, 0x8501, PstType.Integer32)]);
        Assert.Equal(new[] { "robin@contoso.com", "alex@contoso.com", "kim@contoso.com", "room1@contoso.com" }, events[0].Recipients.Select(r => r[PstTag.EmailAddress]));
        Assert.Equal(new object[] { 1, 1, 2, 3 }, events[0].Recipients.Select(r => r[PstTag.RecipientType]));
        Assert.Equal(new object[] { 1, 3, 0, 0 }, events[0].Recipients.Select(r => r[PstTag.RecipientTrackStatus]));
        // The day starts at midnight where it was made: two hours earlier in the summer
        Assert.Equal(true, events[1].Properties[A(0x8215, PstType.Boolean)]);
        Assert.Equal(new DateTimeOffset(2026, 7, 20, 22, 0, 0, TimeSpan.Zero), events[1].Properties[A(0x820D, PstType.Time)]);
        Assert.Empty(events[1].Recipients);
    }

    [Fact]
    public async Task A_series_keeps_its_pattern_and_changed_occurrences_become_appointments()
    {
        JsonArray Series(byte[] pattern) => new(Raw("Binary {00062002-0000-0000-c000-000000000046} Id 0x8216", Convert.ToBase64String(pattern)),
            Raw("SystemTime {00062002-0000-0000-c000-000000000046} Id 0x820d", "2026-05-05T08:15:00Z"), Raw("Integer {00062002-0000-0000-c000-000000000046} Id 0x8231", "2"));
        var series = Event("s1", "Weekly", "seriesMaster");
        series["singleValueExtendedProperties"] = Series(Pattern(deleted: 3, changed: 2));
        _box.Add("cal", series);
        _box.Changed["s1"] = new[] { "x1", "x2" };
        var moved = Event("x1", "Weekly, moved", "exception");
        moved["body"] = new JsonObject { ["contentType"] = "text", ["content"] = "Other agenda" };
        _box.Add("apart", moved);
        _box.Add("apart", Event("x2", "Weekly, in room 2", "exception"));

        // Of this one Graph does not give the changed occurrences: then the pattern stays as it is
        var other = Event("s2", "Monthly", "seriesMaster");
        other["singleValueExtendedProperties"] = Series(Pattern(deleted: 1, changed: 1));
        _box.Add("cal", other);

        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Calendar);
        var file = Read();
        var events = file.Messages("Calendar");
        var pattern = file.Tag(PstNames.Appointment, 0x8216, PstType.Binary);
        Assert.Equal(new[] { "Weekly", "Weekly, moved", "Weekly, in room 2", "Monthly" }, events.Select(e => e.Properties[PstTag.Subject]));
        Assert.Equal(4, result.Appointments);
        Assert.Equal(Pattern(deleted: 3, changed: 0), events[0].Properties[pattern]);
        Assert.Equal(true, events[0].Properties[file.Tag(PstNames.Appointment, 0x8223, PstType.Boolean)]);
        Assert.Equal(new DateTimeOffset(2026, 5, 5, 8, 15, 0, TimeSpan.Zero), events[0].Properties[PstTag.StartDate]);
        Assert.Equal(0x401, events[0].Properties[PstTag.IconIndex]);
        Assert.False(events[1].Properties.ContainsKey(pattern));
        Assert.Equal("Other agenda", events[1].Properties[PstTag.Body]);
        Assert.Equal(Pattern(deleted: 1, changed: 1), events[3].Properties[pattern]);
    }

    [Fact]
    public void A_pattern_that_is_not_understood_stays_as_it_is()
    {
        foreach (var odd in new[] { Array.Empty<byte>(), new byte[40], Pattern(2, 2)[..50], Pattern(1, 1)[..^46] })
        {
            Assert.Null(OutlookSeries.Changed(odd));
            Assert.Same(odd, OutlookSeries.WithoutChanged(odd));
        }

        var huge = Pattern(1, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(38), uint.MaxValue);
        Assert.Null(OutlookSeries.Changed(huge));
        Assert.Equal(1, OutlookSeries.Changed(Pattern(4, 1)));
    }

    // ------------------------------------------------------------------ contacts

    [Fact]
    public async Task A_contact_keeps_its_addresses_and_numbers()
    {
        _box.Folder("contactFolders", "con-1", "Suppliers");
        _box.Add("contacts", new JsonObject
        {
            ["id"] = "c1", ["displayName"] = "Kim Example", ["givenName"] = "Kim", ["surname"] = "Example", ["fileAs"] = "Example, Kim", ["companyName"] = "Fabrikam",
            ["jobTitle"] = "Buyer", ["businessPhones"] = new JsonArray("1", "2"), ["mobilePhone"] = "3", ["children"] = new JsonArray("Bo"), ["birthday"] = "1980-02-03T00:00:00Z",
            ["emailAddresses"] = new JsonArray(new JsonObject { ["name"] = "Kim", ["address"] = "kim@fabrikam.com" }, new JsonObject { ["name"] = "Home", ["address"] = "kim@example.com" }),
            ["businessAddress"] = new JsonObject { ["street"] = "Main Street 1", ["city"] = "Ghent", ["postalCode"] = "9000", ["countryOrRegion"] = "Belgium" },
            ["personalNotes"] = "Calls on Monday", ["singleValueExtendedProperties"] = new JsonArray(Raw("String 0x3a24", "4")),
        });
        _box.Add("con-1", new JsonObject { ["id"] = "c2", ["displayName"] = "Supplier" });
        var result = await _box.SaveAsync(File_, kinds: MailboxFolderKind.Contacts);
        var file = Read();
        uint A(uint number, ushort type) => file.Tag(PstNames.Address, number, type);
        var p = Assert.Single(file.Messages("Contacts")).Properties;
        Assert.Equal("Supplier", Assert.Single(file.Messages("Suppliers")).Properties[PstTag.DisplayName]);
        Assert.Equal(2, result.Contacts);
        Assert.Equal("IPM.Contact", p[PstTag.MessageClass]);
        Assert.Equal("Example, Kim", p[A(0x8005, PstType.String)]);
        Assert.Equal("kim@fabrikam.com", p[A(0x8083, PstType.String)]);
        Assert.Equal("kim@example.com", p[A(0x8093, PstType.String)]);
        Assert.Equal(3, p[A(0x8029, PstType.Integer32)]);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0 }, p[A(0x8028, PstType.MultipleInteger32)]);
        Assert.Equal("Main Street 1\r\n9000 Ghent\r\nBelgium", p[A(0x801B, PstType.String)]);
        Assert.Equal(new object[] { "1", "2", "3", "4" }, new[] { PstTag.BusinessPhone, PstTag.BusinessPhone2, PstTag.MobilePhone, 0x3A24001Fu }.Select(t => p[t]));
        Assert.Equal("Calls on Monday", p[PstTag.Body]);
        Assert.Equal(new[] { "Bo" }, p[PstTag.ChildrenNames]);
        // The folder Contacts has an address of its own; its number is not asked for again
        Assert.Contains(_box.Requests, r => r.StartsWith("contacts?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Whether_the_mailbox_can_be_read()
    {
        Assert.True(await _box.Source().CanReadAsync(default));
        _box.Instead = _ => FakeMailbox.Error(HttpStatusCode.Forbidden);
        Assert.False(await _box.Source().CanReadAsync(default));
    }
}
