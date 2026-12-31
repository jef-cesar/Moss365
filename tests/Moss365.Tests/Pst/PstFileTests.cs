using System.Security.Cryptography;
using System.Text;
using Moss365.Core.Pst;
using Xunit;

namespace Moss365.Tests.Pst;

/// <summary>R22: the Outlook data file, read back with a reader that checks every rule of the format.</summary>
public sealed class PstFileTests
{
    private static readonly DateTimeOffset Moment = new(2026, 3, 4, 9, 30, 0, TimeSpan.Zero);

    private static PstReader Write(Action<PstFile> fill)
    {
        using var stream = new MemoryStream();
        var pst = new PstFile(stream, "Mailbox of Alex Example", "Top of Outlook data file", "Deleted Items");
        fill(pst);
        pst.Finish();
        return new PstReader(stream.ToArray());
    }

    private static PstProperties Mail(string subject) => new PstProperties().Set(PstTag.Subject, subject).Set(PstTag.DeliveryTime, Moment)
        .Set(PstTag.Html, Encoding.UTF8.GetBytes("<p>" + subject + "</p>")).Set(PstTag.InternetCodepage, 65001);

    private static PstProperties Person(string name, int type = 1) => new PstProperties().Set(PstTag.RecipientType, type).Set(PstTag.DisplayName, name)
        .Set(PstTag.AddressType, "SMTP").Set(PstTag.EmailAddress, "alex@contoso.com").Set(PstTag.SmtpAddress, "alex@contoso.com");

    /// <summary>The fast checksum gives the same as the one the specification writes out, byte by byte.</summary>
    [Fact]
    public void Fast_checksum_is_the_one_of_the_format()
    {
        var data = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7 + i / 256)).ToArray();
        foreach (var size in new[] { 0, 1, 7, 8, 9, 471, 516, 5000 })
        {
            Assert.Equal(PstReader.Crc(data.AsSpan(0, size)), PstChecksum.Of(data.AsSpan(0, size)));
        }

    }

    [Fact]
    public void Empty_file_has_every_node_outlook_asks_for()
    {
        var file = Write(_ => { });
        foreach (var nid in new uint[]
                 {
                     0x21, 0x61, 0x122, 0x12D, 0x12E, 0x12F, 0x1E1, 0x201, 0x60D, 0x60E, 0x60F, 0x610, 0x671, 0x692, 0x2223, 0x8022, 0x802D, 0x802E,
                     0x802F, 0x8042, 0x804D, 0x804E, 0x804F, 0x8062, 0x806D, 0x806E, 0x806F,
                 })
        {
            Assert.True(file.Nodes.ContainsKey(nid), nid.ToString("X"));
        }

        var store = file.Properties(0x21);
        Assert.Equal("Mailbox of Alex Example", store[PstTag.DisplayName]);
        var key = (byte[])store[PstTag.RecordKey];
        Assert.Equal(16, key.Length);
        Assert.Equal(new byte[4].Concat(key).Concat(new byte[] { 0x22, 0x80, 0, 0 }), (byte[])store[PstTag.TopFolderEntryId]);
        Assert.Equal(new byte[4].Concat(key).Concat(new byte[] { 0x62, 0x80, 0, 0 }), (byte[])store[PstTag.DeletedItemsEntryId]);
        Assert.Equal(0x122u, file.Nodes[0x122].Parent);
        Assert.Equal(new[] { "Top of Outlook data file", "Search Root", "SPAM Search Folder 2" }, file.Table(0x12D).Select(r => (string)r[PstTag.DisplayName]));
        Assert.Empty(file.Table(0x60E));
        Assert.Equal(0x8022u, file.Nodes[0x8062].Parent);
        // The columns the format prescribes, with the number and the version of the row
        Assert.Equal(new[] { 27, 13, 14, 18, 14, 6 }, new uint[] { 0x60E, 0x60D, 0x60F, 0x610, 0x692, 0x671 }
            .Select(n => file.Table(file.Nodes[n].Data, file.Nodes[n].Sub).Columns.Length));
    }

    [Fact]
    public void Folders_keep_their_place_and_their_counts()
    {
        var file = Write(pst =>
        {
            var inbox = pst.AddFolder(pst.TopFolder, "Inbox", "IPF.Note");
            var project = pst.AddFolder(inbox, "Project é中", "IPF.Note");
            pst.AddFolder(pst.TopFolder, "Calendar", "IPF.Appointment");
            pst.Add(project, new PstItem(Mail("One").Set(PstTag.MessageFlags, 0)));
            pst.Add(project, new PstItem(Mail("Two").Set(PstTag.MessageFlags, 1)));
            pst.CloseFolder(project);
            pst.Add(pst.DeletedItems, new PstItem(Mail("Gone")));
        });

        Assert.Equal(new[] { "Deleted Items", "Inbox", "Calendar" }, file.Table(0x802D).Select(r => (string)r[PstTag.DisplayName]));
        var row = file.Table(file.Folder("Inbox") & ~0x1Fu | 0x0D).Single();
        Assert.Equal((2, 1, false, "IPF.Note"), ((int)row[PstTag.ContentCount], (int)row[PstTag.UnreadCount], (bool)row[PstTag.Subfolders], (string)row[PstTag.ContainerClass]));
        Assert.True((bool)file.Properties(file.Folder("Inbox"))[PstTag.Subfolders]);
        Assert.Equal(new[] { "One", "Two" }, file.Messages("Inbox/Project é中").Select(m => (string)m.Properties[PstTag.Subject]));
        Assert.Single(file.Messages("Deleted Items"));
        Assert.Empty(file.Messages("Calendar"));
    }

    [Fact]
    public void Message_with_recipients_attachments_and_named_properties_comes_back_the_same()
    {
        var large = new byte[2_500_000];
        new Random(7).NextBytes(large);
        var body = new string('x', 50_000);
        var file = Write(pst =>
        {
            var inbox = pst.AddFolder(pst.TopFolder, "Inbox", "IPF.Note");
            var keywords = pst.Names.Tag(PstNames.PublicStrings, "Keywords", PstType.MultipleString);
            var start = pst.Names.Tag(PstNames.Appointment, 0x820D, PstType.Time);
            var whole = pst.Names.Tag(PstNames.Common, 0x8516, PstType.Time);
            Assert.Equal(start, pst.Names.Tag(PstNames.Appointment, 0x820D, PstType.Time));
            var (stored, size) = pst.Store(new MemoryStream(large));
            var id = pst.Add(inbox, new PstItem(Mail("Large").Set(PstTag.Html, Encoding.UTF8.GetBytes(body)).Set(keywords, new[] { "Red category", "Blå", string.Empty })
                .Set(start, Moment).Set(whole, Moment.AddHours(1)).Set(PstTag.Birthday, (DateTimeOffset?)null))
            {
                Recipients = new[] { Person("Alex Example"), Person("Robin Sample", 2) },
                Attachments = new[]
                {
                    new PstProperties().Set(PstTag.AttachLongFileName, "report.bin").Set(PstTag.AttachFileName, "report.bin").SetStored(PstTag.AttachData, stored, size),
                    new PstProperties().Set(PstTag.AttachLongFileName, "empty.txt").Set(PstTag.AttachData, Array.Empty<byte>()),
                },
            });
            Assert.Equal(id & 0x1F, 4u);
        });

        var message = file.Messages("Inbox").Single();
        Assert.Equal(body, Encoding.UTF8.GetString((byte[])message.Properties[PstTag.Html]));
        Assert.Equal(new[] { "Red category", "Blå", string.Empty }, (string[])message.Properties[file.Tag("Keywords", PstType.MultipleString)]);
        Assert.Equal(Moment, message.Properties[file.Tag(PstNames.Appointment, 0x820D, PstType.Time)]);
        Assert.Equal(Moment.AddHours(1), message.Properties[file.Tag(PstNames.Common, 0x8516, PstType.Time)]);
        Assert.DoesNotContain(PstTag.Birthday, message.Properties.Keys);
        Assert.Equal(0x11, message.Properties[PstTag.MessageFlags]);
        Assert.True((int)message.Properties[PstTag.MessageSize] > large.Length);
        Assert.Equal(16, ((byte[])message.Properties[PstTag.SearchKey]).Length);
        Assert.Equal(new[] { ("Alex Example", 1), ("Robin Sample", 2) }, message.Recipients.Select(r => ((string)r[PstTag.DisplayName], (int)r[PstTag.RecipientType])));
        Assert.Equal(SHA256.HashData(large), SHA256.HashData((byte[])message.Attachments[0][PstTag.AttachData]));
        Assert.Equal("report.bin", message.Attachments[0][PstTag.AttachLongFileName]);
        Assert.Empty((byte[])message.Attachments[1][PstTag.AttachData]);
        Assert.Equal(-1, message.Attachments[0][PstTag.RenderingPosition]);
    }

    /// <summary>More than one map, a heap of many blocks, a tree with several levels: the sizes at which something changes.</summary>
    [Fact]
    public void Folder_with_thousands_of_messages_keeps_every_one()
    {
        const int count = 6000;
        var file = Write(pst =>
        {
            var inbox = pst.AddFolder(pst.TopFolder, "Inbox", "IPF.Note");
            for (var i = 0; i < count; i++)
            {
                pst.Add(inbox, new PstItem(Mail($"Message {i} " + new string('s', i % 400)).Set(PstTag.MessageFlags, i % 2))
                {
                    Recipients = Enumerable.Range(0, i % 1000 == 3 ? 400 : i % 3).Select(n => Person($"Person {n}")).ToList(),
                });
            }
        });

        var messages = file.Messages("Inbox");
        Assert.Equal(count, messages.Count);
        for (var i = 0; i < count; i++)
        {
            var subject = $"Message {i} " + new string('s', i % 400);
            Assert.Equal(subject, messages[i].Properties[PstTag.Subject]);
            // The list shows at most 255 characters
            Assert.Equal(subject[..Math.Min(255, subject.Length)], messages[i].Row[PstTag.Subject]);
            Assert.Equal(i % 1000 == 3 ? 400 : i % 3, messages[i].Recipients.Count);
        }
    }

    [Theory]
    [InlineData(8176)]
    [InlineData(8177)]
    [InlineData(8176 * 1021)]
    [InlineData(8176 * 1021 + 1)]
    [InlineData(8176 * 1021 * 2 + 5)]
    public void Attachment_of_every_size_comes_back_the_same(int size)
    {
        var data = new byte[size];
        new Random(size).NextBytes(data);
        var file = Write(pst =>
        {
            var (stored, length) = pst.Store(new MemoryStream(data));
            Assert.Equal(size, length);
            pst.Add(pst.DeletedItems, new PstItem(Mail("A")) { Attachments = new[] { new PstProperties().SetStored(PstTag.AttachData, stored, length) } });
        });
        Assert.Equal(SHA256.HashData(data), SHA256.HashData((byte[])file.Messages("Deleted Items").Single().Attachments.Single()[PstTag.AttachData]));
    }

    /// <summary>The older maps come back at fixed distances: a file of more than 32 MB has the first of its second kind.</summary>
    [Fact]
    public void Large_file_has_the_older_maps_where_they_belong()
    {
        var data = new byte[33_000_000];
        var file = Write(pst =>
        {
            var (stored, length) = pst.Store(new MemoryStream(data));
            pst.Add(pst.DeletedItems, new PstItem(Mail("A")) { Attachments = new[] { new PstProperties().SetStored(PstTag.AttachData, stored, length) } });
        });
        Assert.Equal(data.Length, ((byte[])file.Messages("Deleted Items").Single().Attachments.Single()[PstTag.AttachData]).Length);
    }

    [Fact]
    public void Value_of_the_wrong_kind_and_a_closed_folder_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new PstProperties().Set(PstTag.Subject, 1));
        using var stream = new MemoryStream();
        var pst = new PstFile(stream, "x", "Top", "Deleted Items");
        pst.CloseFolder(pst.DeletedItems);
        Assert.Throws<InvalidOperationException>(() => pst.Add(pst.DeletedItems, new PstItem(Mail("late"))));
        pst.Finish();
        Assert.Throws<InvalidOperationException>(pst.Finish);
    }

    [Fact]
    public void Text_with_a_zero_in_it_is_not_cut_off()
        => Assert.Equal("ab", Write(pst => pst.Add(pst.DeletedItems, new PstItem(Mail("a\0b")))).Messages("Deleted Items").Single().Properties[PstTag.Subject]);
}
