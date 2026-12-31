using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Moss365.Core.Pst;

/// <summary>A message, an appointment or a contact, ready to be put in a folder.</summary>
public sealed record PstItem(PstProperties Properties)
{
    public IReadOnlyList<PstProperties> Recipients { get; init; } = Array.Empty<PstProperties>();
    public IReadOnlyList<PstProperties> Attachments { get; init; } = Array.Empty<PstProperties>();
}

/// <summary>
/// An Outlook data file (PST) that is written from front to back ([MS-PST] 2.4): folders with their messages. Add every
/// folder and its messages, close the folder when it is complete, and call <see cref="Finish"/>; before that the file
/// cannot be opened. What is not in the file yet is kept small: only the tables of the open folders.
/// </summary>
public sealed class PstFile
{
    private const int HasAttachment = 0x10;
    private const int Read = 0x01;

    /// <summary>What a list in Outlook shows of a text; the message itself keeps all of it.</summary>
    private const int ColumnText = 255;

    private static readonly uint[] ColumnTexts = { PstTag.Subject, PstTag.DisplayTo, PstTag.DisplayCc, PstTag.ConversationTopic, PstTag.SentRepresentingName };

    private readonly PstNodes _nodes;
    private readonly byte[] _key;
    private readonly string _name;
    private readonly SortedDictionary<uint, Folder> _folders = new();
    private uint _nextFolder;
    private uint _nextMessage;

    private sealed class Folder
    {
        public required uint Parent { get; init; }
        public required PstProperties Properties { get; init; }
        public PstHeap.Table? Contents { get; set; }
        public int Count { get; set; }
        public int Unread { get; set; }
        public List<uint> Children { get; } = new();
    }

    /// <param name="file">An empty file that can be written at any position; the caller closes it.</param>
    /// <param name="name">What Outlook shows as the name of the data file.</param>
    /// <param name="topFolder">The name of the folder that holds everything.</param>
    /// <param name="deletedItems">The name of the folder Deleted Items, which every data file has.</param>
    public PstFile(Stream file, string name, string topFolder, string deletedItems)
    {
        _nodes = new PstNodes(file);
        _name = name;
        _key = RandomNumberGenerator.GetBytes(16);
        _nextFolder = 0x401;
        _nextMessage = PstNid.FirstIndex(PstNid.Message) + 1;
        Open(PstNid.RootFolder, PstNid.RootFolder, string.Empty, null);
        TopFolder = AddFolder(PstNid.RootFolder, topFolder);
        AddFolder(PstNid.RootFolder, "Search Root");
        DeletedItems = AddFolder(TopFolder, deletedItems, "IPF.Note");
    }

    public PstNames Names { get; } = new();

    /// <summary>The folder everything of the mailbox goes under.</summary>
    public uint TopFolder { get; }

    public uint DeletedItems { get; }

    /// <summary>How large the file is by now.</summary>
    public long Length => _nodes.Length;

    /// <summary>The number of messages, appointments and contacts so far.</summary>
    public int Items { get; private set; }

    /// <summary>The number of a message as Outlook refers to it.</summary>
    public byte[] EntryId(uint nid)
    {
        var id = new byte[24];
        _key.CopyTo(id, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(id.AsSpan(20), nid);
        return id;
    }

    // ------------------------------------------------------------------ folders

    /// <param name="containerClass">What the folder holds: IPF.Note (mail), IPF.Appointment, IPF.Contact.</param>
    public uint AddFolder(uint parent, string name, string? containerClass = null)
    {
        var nid = PstNid.Of(PstNid.Folder, _nextFolder++);
        Open(nid, parent, name, containerClass);
        _folders[parent].Children.Add(nid);
        return nid;
    }

    private void Open(uint nid, uint parent, string name, string? containerClass) => _folders.Add(nid, new Folder
    {
        Parent = parent,
        Properties = new PstProperties().Set(PstTag.DisplayName, name).Set(PstTag.ContainerClass, containerClass),
    });

    /// <summary>Writes the list of the messages of a folder; after this no message can be added to it.</summary>
    public void CloseFolder(uint nid)
    {
        var folder = _folders[nid];
        if (folder.Properties.Has(PstTag.ContentCount))
        {
            return;
        }

        folder.Properties.Set(PstTag.ContentCount, folder.Count).Set(PstTag.UnreadCount, folder.Unread);
        AddTable(PstNid.As(nid, PstNid.Contents), folder.Contents ?? new PstHeap.Table(_nodes, PstTag.Contents));
        folder.Contents = null;
    }

    // ------------------------------------------------------------------ messages

    /// <summary>Puts the content of an attachment in the file; the result is for <see cref="PstProperties.SetStored"/>.</summary>
    public (ulong Stored, long Size) Store(Stream content) => _nodes.AddData(content);

    public uint Add(uint folder, PstItem item)
    {
        var into = _folders[folder];
        if (into.Properties.Has(PstTag.ContentCount))
        {
            throw new InvalidOperationException("The folder is already closed.");
        }

        var p = item.Properties;
        var now = DateTimeOffset.UtcNow;
        Default(p, PstTag.MessageClass, () => p.Set(PstTag.MessageClass, "IPM.Note"));
        Default(p, PstTag.MessageStatus, () => p.Set(PstTag.MessageStatus, 0));
        Default(p, PstTag.CreationTime, () => p.Set(PstTag.CreationTime, now));
        Default(p, PstTag.ModificationTime, () => p.Set(PstTag.ModificationTime, now));
        Default(p, PstTag.SearchKey, () => p.Set(PstTag.SearchKey, RandomNumberGenerator.GetBytes(16)));
        Default(p, PstTag.Importance, () => p.Set(PstTag.Importance, 1));
        Default(p, PstTag.Sensitivity, () => p.Set(PstTag.Sensitivity, 0));
        var flags = p.Find(PstTag.MessageFlags) is { } f ? BinaryPrimitives.ReadInt32LittleEndian(f.Data) : Read;
        flags = item.Attachments.Count > 0 ? flags | HasAttachment : flags & ~HasAttachment;
        p.Set(PstTag.MessageFlags, flags);

        var subnodes = new List<PstSubnode>();
        AddRecipients(item, subnodes);
        var size = p.Size + item.Recipients.Sum(r => r.Size) + AddAttachments(item, subnodes);
        p.Set(PstTag.MessageSize, (int)Math.Min(size, int.MaxValue));

        var nid = PstNid.Of(PstNid.Message, _nextMessage++);
        var (data, large) = PstHeap.WriteProperties(_nodes, p);
        subnodes.AddRange(large);
        _nodes.AddNode(nid, data, _nodes.AddSubnodes(subnodes), folder);

        into.Contents ??= new PstHeap.Table(_nodes, PstTag.Contents);
        into.Contents.Add(nid, ForTable(p));
        into.Count++;
        into.Unread += (flags & Read) == 0 ? 1 : 0;
        Items++;
        return nid;
    }

    private static void Default(PstProperties properties, uint tag, Action set)
    {
        if (!properties.Has(tag))
        {
            set();
        }
    }

    private void AddRecipients(PstItem item, List<PstSubnode> subnodes)
    {
        var table = new PstHeap.Table(_nodes, PstTag.Recipients.Concat(PstTag.MoreOfRecipients));
        for (var i = 0; i < item.Recipients.Count; i++)
        {
            table.Add((uint)i + 1, item.Recipients[i]);
        }

        var (data, large) = table.Write();
        subnodes.Add(new PstSubnode(PstNid.RecipientTable, data, _nodes.AddSubnodes(large)));
    }

    private long AddAttachments(PstItem item, List<PstSubnode> subnodes)
    {
        if (item.Attachments.Count == 0)
        {
            return 0;
        }

        long total = 0;
        var table = new PstHeap.Table(_nodes, PstTag.Attachments);
        for (var i = 0; i < item.Attachments.Count; i++)
        {
            var a = item.Attachments[i];
            Default(a, PstTag.RenderingPosition, () => a.Set(PstTag.RenderingPosition, -1));
            Default(a, PstTag.AttachMethod, () => a.Set(PstTag.AttachMethod, 1));
            a.Set(PstTag.AttachSize, (int)Math.Min(a.Size, int.MaxValue));
            total += a.Size;
            var nid = PstNid.Of(PstNid.Attachment, PstNid.FirstIndex(PstNid.Attachment) + (uint)i);
            var (data, large) = PstHeap.WriteProperties(_nodes, a);
            subnodes.Add(new PstSubnode(nid, data, _nodes.AddSubnodes(large)));
            table.Add(nid, a);
        }

        var (rows, more) = table.Write();
        subnodes.Add(new PstSubnode(PstNid.AttachmentTable, rows, _nodes.AddSubnodes(more)));
        return total;
    }

    /// <summary>The same properties, with the long texts cut off for the list.</summary>
    private static PstProperties ForTable(PstProperties p)
    {
        if (!ColumnTexts.Any(t => p.Find(t)?.Data.Length > ColumnText * 2))
        {
            return p;
        }

        var row = new PstProperties();
        foreach (var tag in PstTag.Contents)
        {
            if (p.Find(tag) is not { } value)
            {
                continue;
            }

            row.Set(tag, value.Type == PstType.String && value.Data.Length > ColumnText * 2 ? value with { Data = value.Data[..(ColumnText * 2)] } : value);
        }

        return row;
    }

    // ------------------------------------------------------------------ the end

    /// <summary>Writes what belongs to the whole file. After this it can be opened, and nothing can be added.</summary>
    public void Finish()
    {
        foreach (var nid in _folders.Keys)
        {
            CloseFolder(nid);
            _folders[nid].Properties.Set(PstTag.Subfolders, _folders[nid].Children.Count > 0 || nid == PstNid.RootFolder);
        }

        var spam = new PstProperties().Set(PstTag.DisplayName, "SPAM Search Folder 2").Set(PstTag.ContentCount, 0).Set(PstTag.UnreadCount, 0)
            .Set(PstTag.Subfolders, false);
        AddProperties(PstNid.SpamSearchFolder, spam, PstNid.RootFolder);
        foreach (var (nid, folder) in _folders)
        {
            AddProperties(nid, folder.Properties, folder.Parent);
            var below = new PstHeap.Table(_nodes, PstTag.Hierarchy);
            foreach (var child in folder.Children)
            {
                below.Add(child, _folders[child].Properties);
            }

            if (nid == PstNid.RootFolder)
            {
                below.Add(PstNid.SpamSearchFolder, spam);
            }

            AddTable(PstNid.As(nid, PstNid.Hierarchy), below);
            AddTable(PstNid.As(nid, PstNid.AssociatedContents), new PstHeap.Table(_nodes, PstTag.Associated));
        }

        AddTable(PstNid.HierarchyTemplate, new PstHeap.Table(_nodes, PstTag.Hierarchy));
        AddTable(PstNid.ContentsTemplate, new PstHeap.Table(_nodes, PstTag.Contents));
        AddTable(PstNid.AssociatedTemplate, new PstHeap.Table(_nodes, PstTag.Associated));
        AddTable(PstNid.SearchTemplate, new PstHeap.Table(_nodes, PstTag.Search));
        AddTable(PstNid.AttachmentTable, new PstHeap.Table(_nodes, PstTag.Attachments));
        AddTable(PstNid.RecipientTable, new PstHeap.Table(_nodes, PstTag.Recipients));
        _nodes.AddNode(PstNid.SearchQueue, 0);
        _nodes.AddNode(PstNid.SearchActivity, 0);
        AddProperties(PstNid.NameMap, Names.Build(), 0);
        AddProperties(PstNid.MessageStore, new PstProperties().Set(PstTag.RecordKey, _key).Set(PstTag.DisplayName, _name)
            .Set(PstTag.ReplicationFlags, 0).Set(PstTag.ValidFolderMask, 0x89).Set(PstTag.TopFolderEntryId, EntryId(TopFolder))
            .Set(PstTag.DeletedItemsEntryId, EntryId(DeletedItems)).Set(PstTag.FinderEntryId, EntryId(PstNid.SearchRoot)).Set(PstTag.Password, 0), 0);
        var last = _nextFolder - 1;
        _nodes.Finish(new Dictionary<int, uint>
        {
            [PstNid.Folder] = last,
            [PstNid.Hierarchy] = last,
            [PstNid.Contents] = last,
            [PstNid.AssociatedContents] = last,
            [PstNid.Message] = _nextMessage - 1,
        });
    }

    private void AddProperties(uint nid, PstProperties properties, uint parent)
    {
        var (data, large) = PstHeap.WriteProperties(_nodes, properties);
        _nodes.AddNode(nid, data, _nodes.AddSubnodes(large), parent);
    }

    private void AddTable(uint nid, PstHeap.Table table)
    {
        var (data, large) = table.Write();
        _nodes.AddNode(nid, data, _nodes.AddSubnodes(large));
    }
}
