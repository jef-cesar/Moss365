using System.Buffers.Binary;

namespace Moss365.Core.Pst;

/// <summary>
/// The lowest layer of an Outlook data file ([MS-PST] 2.2, the Unicode format): blocks of at most 8 KB, the two trees that
/// find them, and the maps of what is in use. The file is written from front to back, so that a large mailbox never has to
/// be in memory; only the index of the blocks is kept, and <see cref="Finish"/> writes it with the header.
/// </summary>
public sealed class PstNodes
{
    /// <summary>The most data in one block: 8 KB without its trailer.</summary>
    public const int BlockData = 8176;

    private const int PageSize = 512;
    private const int PageData = PageSize - 16;
    private const int BlockTrailer = 16;
    private const int Slot = 64;

    /// <summary>The first map, and how much of the file one map covers.</summary>
    private const long FirstMap = 0x4400;

    private const int MapBytes = 496;
    private const int MapSlots = MapBytes * 8;
    private const long MapCovers = (long)MapSlots * Slot;
    private const long DensityList = 0x4200;

    private readonly Stream _file;
    private readonly List<Block> _blocks = new();
    private readonly List<Node> _nodes = new();
    private readonly List<int> _free = new();
    private byte[] _map = new byte[MapBytes];
    private long _section = -1;
    private long _next;
    private ulong _nextBlock = 4;
    private ulong _nextPage = 1;
    private bool _finished;

    private readonly record struct Block(ulong Bid, long Offset, ushort Size);

    private readonly record struct Node(uint Nid, ulong Data, ulong Sub, uint Parent);

    private readonly record struct Leaf(ulong Key, ulong Bid, long Offset);

    /// <param name="file">An empty file that can be written at any position.</param>
    public PstNodes(Stream file)
    {
        _file = file;
        StartSection();
    }

    /// <summary>How large the file is by now, without the index that comes at the end.</summary>
    public long Length => _next;

    // ------------------------------------------------------------------ space

    /// <summary>Begins the next part of the file with its map pages: the allocation map (AMap) and, at their fixed distances,
    /// the older maps that only very old versions of Outlook use but that have to be there.</summary>
    private void StartSection()
    {
        if (_section >= 0)
        {
            CloseSection();
        }

        _section++;
        _map = new byte[MapBytes];
        var start = FirstMap + _section * MapCovers;
        _next = start;
        Use(start, PageSize);
        _next += PageSize;
        if (_section % 8 == 0)
        {
            MapPage(0x83);
            if (_section >= 128 && (_section - 128) % 496 == 0)
            {
                MapPage(0x82);
            }

            if (_section >= 8192 && (_section - 8192) % (496 * 8 * 8) == 0)
            {
                // The specification does not say whether the place of a missing free map stays open: both are filled
                MapPage(0x85);
                MapPage(0x85);
            }
        }
    }

    private void MapPage(byte type)
    {
        var page = new byte[PageSize];
        page.AsSpan(0, PageData).Fill(0xFF);
        PageTrailer(page, type, (ulong)_next, _next, signed: false);
        WriteAt(_next, page);
        Use(_next, PageSize);
        _next += PageSize;
    }

    private void CloseSection()
    {
        var page = new byte[PageSize];
        _map.CopyTo(page, 0);
        var at = FirstMap + _section * MapCovers;
        PageTrailer(page, 0x84, (ulong)at, at, signed: false);
        WriteAt(at, page);
        _free.Add(MapSlots - _map.Sum(b => System.Numerics.BitOperations.PopCount(b)));
    }

    /// <summary>Marks a part of the file as in use: one bit per 64 bytes.</summary>
    private void Use(long at, int size)
    {
        var first = (int)((at - (FirstMap + _section * MapCovers)) / Slot);
        for (var i = first; i < first + size / Slot; i++)
        {
            _map[i / 8] |= (byte)(0x80 >> (i % 8));
        }
    }

    private long Allocate(int size, int align)
    {
        var at = (_next + align - 1) / align * align;
        if (at + size > FirstMap + (_section + 1) * MapCovers)
        {
            StartSection();
            at = (_next + align - 1) / align * align;
        }

        Use(at, size);
        _next = at + size;
        return at;
    }

    // ------------------------------------------------------------------ blocks and nodes

    private ulong AddBlock(ReadOnlySpan<byte> data, bool isInternal = false)
    {
        if (data.Length is 0 or > BlockData)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        var bid = _nextBlock | (isInternal ? 2u : 0u);
        _nextBlock += 4;
        var size = (data.Length + BlockTrailer + Slot - 1) / Slot * Slot;
        var at = Allocate(size, Slot);
        var block = new byte[size];
        data.CopyTo(block);
        var trailer = block.AsSpan(size - BlockTrailer);
        BinaryPrimitives.WriteUInt16LittleEndian(trailer, (ushort)data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(trailer[2..], Signature(at, bid));
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], PstChecksum.Of(data));
        BinaryPrimitives.WriteUInt64LittleEndian(trailer[8..], bid);
        WriteAt(at, block);
        _blocks.Add(new Block(bid, at, (ushort)data.Length));
        return bid;
    }

    /// <summary>The content of a stream (an attachment) without keeping it in memory. Returns the number and the size.</summary>
    public (ulong Bid, long Size) AddData(Stream data)
    {
        var parts = new List<ulong>();
        var buffer = new byte[BlockData];
        long total = 0;
        while (data.ReadAtLeast(buffer, BlockData, throwOnEndOfStream: false) is var read and > 0)
        {
            parts.Add(AddBlock(buffer.AsSpan(0, read)));
            total += read;
        }

        return (parts.Count == 0 ? 0 : Join(parts, total), total);
    }

    /// <summary>Data of any size: one block, or a tree of blocks. Returns 0 for no data.</summary>
    public ulong AddData(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return 0;
        }

        var parts = new List<ulong>();
        for (var at = 0; at < data.Length; at += BlockData)
        {
            parts.Add(AddBlock(data.Slice(at, Math.Min(BlockData, data.Length - at))));
        }

        return Join(parts, data.Length);
    }

    /// <summary>Data that is already cut in blocks (a heap or the rows of a table).</summary>
    public ulong AddData(IReadOnlyList<byte[]> blocks)
        => blocks.Count == 0 ? 0 : Join(blocks.Select(b => AddBlock(b)).ToList(), blocks.Sum(b => (long)b.Length));

    private ulong Join(List<ulong> parts, long total)
    {
        if (parts.Count == 1)
        {
            return parts[0];
        }

        if (total > uint.MaxValue)
        {
            throw new InvalidOperationException("The data of one item is larger than an Outlook data file can hold.");
        }

        const int perBlock = (BlockData - 8) / 8;
        if (parts.Count <= perBlock)
        {
            return IndexBlock(1, parts, total);
        }

        var middle = new List<ulong>();
        var left = total;
        foreach (var chunk in parts.Chunk(perBlock))
        {
            // Every data block of a tree is full, except the last
            var size = Math.Min(left, (long)chunk.Length * BlockData);
            middle.Add(IndexBlock(1, chunk, size));
            left -= size;
        }

        return IndexBlock(2, middle, total);
    }

    /// <summary>XBLOCK (level 1) or XXBLOCK (level 2): the list of the blocks below it.</summary>
    private ulong IndexBlock(byte level, IReadOnlyList<ulong> below, long total)
    {
        var data = new byte[8 + below.Count * 8];
        data[0] = 0x01;
        data[1] = level;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), checked((ushort)below.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)total);
        for (var i = 0; i < below.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8 + i * 8), below[i]);
        }

        return AddBlock(data, isInternal: true);
    }

    /// <summary>The subnodes of a node (attachments, recipients, large values); 0 when there are none.</summary>
    public ulong AddSubnodes(IReadOnlyCollection<PstSubnode> subnodes)
    {
        if (subnodes.Count == 0)
        {
            return 0;
        }

        const int perLeaf = (BlockData - 8) / 24;
        var leaves = new List<(uint Nid, ulong Bid)>();
        foreach (var chunk in subnodes.OrderBy(s => s.Nid).Chunk(perLeaf))
        {
            var data = new byte[8 + chunk.Length * 24];
            data[0] = 0x02;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)chunk.Length);
            for (var i = 0; i < chunk.Length; i++)
            {
                var entry = data.AsSpan(8 + i * 24);
                BinaryPrimitives.WriteUInt64LittleEndian(entry, chunk[i].Nid);
                BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], chunk[i].Data);
                BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], chunk[i].Sub);
            }

            leaves.Add((chunk[0].Nid, AddBlock(data, isInternal: true)));
        }

        if (leaves.Count == 1)
        {
            return leaves[0].Bid;
        }

        const int perIndex = (BlockData - 8) / 16;
        if (leaves.Count > perIndex)
        {
            throw new InvalidOperationException("One item has more parts than an Outlook data file can hold.");
        }

        var index = new byte[8 + leaves.Count * 16];
        index[0] = 0x02;
        index[1] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(2), (ushort)leaves.Count);
        for (var i = 0; i < leaves.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(8 + i * 16), leaves[i].Nid);
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16 + i * 16), leaves[i].Bid);
        }

        return AddBlock(index, isInternal: true);
    }

    public void AddNode(uint nid, ulong data, ulong subnodes = 0, uint parent = 0) => _nodes.Add(new Node(nid, data, subnodes, parent));

    // ------------------------------------------------------------------ the end: trees, maps, header

    /// <summary>Writes the two trees, the last maps and the header. Without this the file cannot be opened.</summary>
    /// <param name="lastIndex">The last number given out per kind of node (rgnid).</param>
    public void Finish(IReadOnlyDictionary<int, uint> lastIndex)
    {
        if (_finished)
        {
            throw new InvalidOperationException("The file is already finished.");
        }

        _finished = true;
        var nodes = Tree(0x81, _nodes.OrderBy(n => n.Nid).ToList(), 32, 15, (n, to) =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(to, n.Nid);
            BinaryPrimitives.WriteUInt64LittleEndian(to[8..], n.Data);
            BinaryPrimitives.WriteUInt64LittleEndian(to[16..], n.Sub);
            BinaryPrimitives.WriteUInt32LittleEndian(to[24..], n.Parent);
        }, n => n.Nid);
        var blocks = Tree(0x80, _blocks, 24, 20, (b, to) =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(to, b.Bid);
            BinaryPrimitives.WriteInt64LittleEndian(to[8..], b.Offset);
            BinaryPrimitives.WriteUInt16LittleEndian(to[16..], b.Size);
            // One for this list and one for the only thing that refers to the block
            BinaryPrimitives.WriteUInt16LittleEndian(to[18..], 2);
        }, b => b.Bid);

        CloseSection();
        var lastMap = FirstMap + _section * MapCovers;
        // A file always holds whole parts
        var end = lastMap + MapCovers;
        _file.SetLength(end);
        WriteDensityList();
        WriteHeader(lastIndex, end, lastMap, nodes, blocks);
        _file.Flush();
    }

    private delegate void WriteEntry<in T>(T item, Span<byte> to);

    /// <summary>A tree of pages: the leaves with the entries, and above them as many levels as needed.</summary>
    private Leaf Tree<T>(byte type, IReadOnlyList<T> items, int size, int perPage, WriteEntry<T> write, Func<T, ulong> key)
    {
        var level = new List<Leaf>();
        for (var at = 0; at < items.Count || at == 0; at += perPage)
        {
            var count = Math.Min(perPage, items.Count - at);
            var page = new byte[PageSize];
            for (var i = 0; i < count; i++)
            {
                write(items[at + i], page.AsSpan(i * size, size));
            }

            level.Add(TreePage(type, page, count, perPage, size, 0, count > 0 ? key(items[at]) : 0));
        }

        const int perIndex = 20;
        for (byte depth = 1; level.Count > 1; depth++)
        {
            var above = new List<Leaf>();
            foreach (var chunk in level.Chunk(perIndex))
            {
                var page = new byte[PageSize];
                for (var i = 0; i < chunk.Length; i++)
                {
                    var to = page.AsSpan(i * 24, 24);
                    BinaryPrimitives.WriteUInt64LittleEndian(to, chunk[i].Key);
                    BinaryPrimitives.WriteUInt64LittleEndian(to[8..], chunk[i].Bid);
                    BinaryPrimitives.WriteInt64LittleEndian(to[16..], chunk[i].Offset);
                }

                above.Add(TreePage(type, page, chunk.Length, perIndex, 24, depth, chunk[0].Key));
            }

            level = above;
        }

        return level[0];
    }

    private Leaf TreePage(byte type, byte[] page, int count, int most, int size, byte depth, ulong key)
    {
        page[488] = (byte)count;
        page[489] = (byte)most;
        page[490] = (byte)size;
        page[491] = depth;
        var bid = _nextPage++;
        var at = Allocate(PageSize, PageSize);
        PageTrailer(page, type, bid, at, signed: true);
        WriteAt(at, page);
        return new Leaf(key, bid, at);
    }

    /// <summary>The parts of the file with the most free space first, for the next one that writes in it.</summary>
    private void WriteDensityList()
    {
        const int most = 119;
        var page = new byte[PageSize];
        var entries = _free.Select((free, i) => (Free: free, Page: i)).Where(e => e.Free > 0 && e.Page < 1 << 20)
            .OrderByDescending(e => e.Free).ThenBy(e => e.Page).Take(most).ToList();
        page[0] = 0x01;
        page[1] = (byte)entries.Count;
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(4), (uint)(_free.Count - 1));
        for (var i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8 + i * 4), (uint)entries[i].Page | (uint)entries[i].Free << 20);
        }

        PageTrailer(page, 0x86, _nextPage++, DensityList, signed: true);
        WriteAt(DensityList, page);
    }

    private void WriteHeader(IReadOnlyDictionary<int, uint> lastIndex, long end, long lastMap, Leaf nodes, Leaf blocks)
    {
        var h = new byte[564];
        "!BDN"u8.CopyTo(h);
        "SM"u8.CopyTo(h.AsSpan(8));
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(10), 23);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(12), 19);
        h[14] = h[15] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(24), 0x0000000100000004);
        BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(32), _nextPage);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), 1);
        for (var kind = 0; kind < 32; kind++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(44 + kind * 4), lastIndex.GetValueOrDefault(kind, PstNid.FirstIndex(kind)));
        }

        var root = h.AsSpan(180);
        BinaryPrimitives.WriteInt64LittleEndian(root[4..], end);
        BinaryPrimitives.WriteInt64LittleEndian(root[12..], lastMap);
        BinaryPrimitives.WriteInt64LittleEndian(root[20..], _free.Sum(f => (long)f) * Slot);
        BinaryPrimitives.WriteUInt64LittleEndian(root[36..], nodes.Bid);
        BinaryPrimitives.WriteInt64LittleEndian(root[44..], nodes.Offset);
        BinaryPrimitives.WriteUInt64LittleEndian(root[52..], blocks.Bid);
        BinaryPrimitives.WriteInt64LittleEndian(root[60..], blocks.Offset);
        root[68] = 0x02;
        h.AsSpan(256, 256).Fill(0xFF);
        h[512] = 0x80;
        BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(516), _nextBlock);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), PstChecksum.Of(h.AsSpan(8, 471)));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(524), PstChecksum.Of(h.AsSpan(8, 516)));
        WriteAt(0, h);
    }

    private static void PageTrailer(byte[] page, byte type, ulong bid, long at, bool signed)
    {
        page[496] = page[497] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(498), signed ? Signature(at, bid) : (ushort)0);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(500), PstChecksum.Of(page.AsSpan(0, PageData)));
        BinaryPrimitives.WriteUInt64LittleEndian(page.AsSpan(504), bid);
    }

    private static ushort Signature(long at, ulong bid)
    {
        var x = (uint)((ulong)at ^ bid);
        return (ushort)(x >> 16 ^ x);
    }

    private void WriteAt(long at, byte[] bytes)
    {
        if (_file.Position != at)
        {
            _file.Position = at;
        }

        _file.Write(bytes);
    }
}

/// <summary>A part of an item that is stored next to it.</summary>
public readonly record struct PstSubnode(uint Nid, ulong Data, ulong Sub);

/// <summary>The numbers of nodes: a kind (5 bits) and an index ([MS-PST] 2.2.2).</summary>
public static class PstNid
{
    public const int Internal = 0x01;
    public const int Folder = 0x02;
    public const int SearchFolder = 0x03;
    public const int Message = 0x04;
    public const int Attachment = 0x05;
    public const int Hierarchy = 0x0D;
    public const int Contents = 0x0E;
    public const int AssociatedContents = 0x0F;
    public const int Value = 0x1F;

    public const uint MessageStore = 0x21;
    public const uint NameMap = 0x61;
    public const uint RootFolder = 0x122;
    public const uint SearchQueue = 0x1E1;
    public const uint SearchActivity = 0x201;
    public const uint HierarchyTemplate = 0x60D;
    public const uint ContentsTemplate = 0x60E;
    public const uint AssociatedTemplate = 0x60F;
    public const uint SearchTemplate = 0x610;
    public const uint AttachmentTable = 0x671;
    public const uint RecipientTable = 0x692;
    public const uint SpamSearchFolder = 0x2223;
    public const uint TopFolder = 0x8022;
    public const uint SearchRoot = 0x8042;
    public const uint DeletedItems = 0x8062;

    public static uint Of(int kind, uint index) => index << 5 | (uint)kind;

    /// <summary>The same number for another kind: a folder and its three tables share their index.</summary>
    public static uint As(uint nid, int kind) => nid & ~0x1Fu | (uint)kind;

    /// <summary>The number a new file starts from, per kind.</summary>
    public static uint FirstIndex(int kind) => kind switch
    {
        SearchFolder => 0x4000,
        Message => 0x10000,
        0x08 => 0x8000,
        _ => 0x400,
    };
}

/// <summary>The checksum of [MS-PST] 5.3: CRC-32 that starts at zero and is not inverted at the end.</summary>
public static class PstChecksum
{
    private static readonly uint[][] Tables = Make();

    private static uint[][] Make()
    {
        var tables = new uint[8][];
        tables[0] = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            }

            tables[0][i] = c;
        }

        for (var t = 1; t < 8; t++)
        {
            tables[t] = new uint[256];
            for (var i = 0; i < 256; i++)
            {
                var before = tables[t - 1][i];
                tables[t][i] = before >> 8 ^ tables[0][before & 0xFF];
            }
        }

        return tables;
    }

    public static uint Of(ReadOnlySpan<byte> data)
    {
        // Eight bytes at a time: every byte of a mailbox goes through here
        uint crc = 0;
        while (data.Length >= 8)
        {
            var a = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = Tables[7][a & 0xFF] ^ Tables[6][a >> 8 & 0xFF] ^ Tables[5][a >> 16 & 0xFF] ^ Tables[4][a >> 24]
                  ^ Tables[3][b & 0xFF] ^ Tables[2][b >> 8 & 0xFF] ^ Tables[1][b >> 16 & 0xFF] ^ Tables[0][b >> 24];
            data = data[8..];
        }

        foreach (var x in data)
        {
            crc = crc >> 8 ^ Tables[0][(crc ^ x) & 0xFF];
        }

        return crc;
    }
}
