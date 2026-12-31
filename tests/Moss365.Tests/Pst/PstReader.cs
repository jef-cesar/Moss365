using System.Buffers.Binary;
using System.Text;
using Moss365.Core.Pst;
using Xunit;

namespace Moss365.Tests.Pst;

/// <summary>
/// A small reader of Outlook data files, only for the tests and written from the specification ([MS-PST]), not from the
/// writer. It is stricter than a normal reader: every checksum, signature, count, order and allocation is checked.
/// </summary>
internal sealed class PstReader
{
    public sealed record Entry(uint Nid, ulong Data, ulong Sub, uint Parent);

    private sealed record Place(long Offset, int Size, int References);

    private readonly byte[] _file;
    private readonly Dictionary<ulong, Place> _blocks = new();
    private readonly Dictionary<ulong, int> _used = new();
    private readonly SortedDictionary<long, int> _taken = new();

    public SortedDictionary<uint, Entry> Nodes { get; } = new();
    public Dictionary<ushort, (Guid Set, uint Number, string? Name)> Names { get; } = new();

    public PstReader(byte[] file)
    {
        _file = file;
        Assert.Equal("!BDN", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal(U32(4), Crc(file.AsSpan(8, 471)));
        Assert.Equal(U32(524), Crc(file.AsSpan(8, 516)));
        Assert.Equal("SM", Encoding.ASCII.GetString(file, 8, 2));
        Assert.Equal(23, U16(10));
        Assert.Equal(0, file[513]);
        Assert.Equal(file.Length, (long)U64(184));
        var nextPage = U64(32);
        var nextBlock = U64(516);

        ReadPage(U64(216), (long)U64(224), 0x81, nextPage, (page, level) =>
        {
            var nid = (uint)U64(page);
            Assert.False(Nodes.ContainsKey(nid));
            Nodes.Add(nid, new Entry(nid, U64(page + 8), U64(page + 16), U32(page + 24)));
        });
        ReadPage(U64(232), (long)U64(240), 0x80, nextPage, (page, level) =>
            _blocks.Add(U64(page), new Place((long)U64(page + 8), U16(page + 16), U16(page + 18))));

        foreach (var (bid, place) in _blocks)
        {
            Assert.True(bid < nextBlock);
            Assert.Equal(0, place.Offset % 64);
            var size = (place.Size + 16 + 63) / 64 * 64;
            Assert.InRange(size, 64, 8192);
            Take(place.Offset, size);
            var trailer = (int)place.Offset + size - 16;
            Assert.Equal(place.Size, U16(trailer));
            Assert.Equal(Signature(place.Offset, bid), U16(trailer + 2));
            Assert.Equal(Crc(file.AsSpan((int)place.Offset, place.Size)), U32(trailer + 4));
            Assert.Equal(bid, U64(trailer + 8));
        }

        // Every node, with all that hangs under it
        foreach (var node in Nodes.Values)
        {
            Walk(node.Data, node.Sub);
        }

        foreach (var (bid, place) in _blocks)
        {
            Assert.Equal(place.References, 1 + _used.GetValueOrDefault(bid));
        }

        CheckMaps();
        ReadNames();
    }

    // ------------------------------------------------------------------ pages, blocks and maps

    private void ReadPage(ulong bid, long at, byte type, ulong next, Action<int, int> leaf, int? expected = null, ulong? key = null)
    {
        var p = (int)at;
        Assert.Equal(0, at % 512);
        Assert.True(bid < next);
        Assert.Equal(type, _file[p + 496]);
        Assert.Equal(type, _file[p + 497]);
        Assert.Equal(Signature(at, bid), U16(p + 498));
        Assert.Equal(Crc(_file.AsSpan(p, 496)), U32(p + 500));
        Assert.Equal(bid, U64(p + 504));
        Take(at, 512);
        var (count, most, size, level) = (_file[p + 488], _file[p + 489], _file[p + 490], _file[p + 491]);
        if (expected is { } e)
        {
            Assert.Equal(e, level);
        }

        Assert.InRange(count, 1, most);
        Assert.True(most * size <= 488);
        ulong before = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = p + i * size;
            var k = U64(entry);
            Assert.True(i == 0 || k > before);
            before = k;
            if (i == 0 && key is { } first)
            {
                Assert.Equal(first, k);
            }

            if (level == 0)
            {
                leaf(entry, level);
            }
            else
            {
                ReadPage(U64(entry + 8), (long)U64(entry + 16), type, next, leaf, level - 1, k);
            }
        }
    }

    private void Take(long at, int size)
    {
        Assert.False(_taken.ContainsKey(at));
        _taken.Add(at, size);
    }

    /// <summary>What the maps say is in use is exactly what is in use, and the pages of the maps stand where they belong.</summary>
    private void CheckMaps()
    {
        const long first = 0x4400;
        const long covers = 253952;
        Assert.Equal(0, (_file.Length - first) % covers);
        var parts = (_file.Length - first) / covers;
        Assert.Equal(first + (parts - 1) * covers, (long)U64(192));
        long free = 0;
        var expected = new byte[parts * 496];
        void Mark(long at, int size)
        {
            for (var s = (at - first) / 64; s < (at - first + size) / 64; s++)
            {
                Assert.Equal(0, expected[s / 8] & 0x80 >> (int)(s % 8));
                expected[s / 8] |= (byte)(0x80 >> (int)(s % 8));
            }
        }

        for (long part = 0; part < parts; part++)
        {
            var at = (int)(first + part * covers);
            MapPage(at, 0x84);
            Mark(at, 512);
            if (part % 8 == 0)
            {
                MapPage(at + 512, 0x83);
                Mark(at + 512, 512);
            }

            if (part >= 128 && (part - 128) % 496 == 0)
            {
                MapPage(at + 1024, 0x82);
                Mark(at + 1024, 512);
            }
        }

        foreach (var (at, size) in _taken)
        {
            Mark(at, size);
        }

        for (long part = 0; part < parts; part++)
        {
            var map = _file.AsSpan((int)(first + part * covers), 496);
            Assert.True(map.SequenceEqual(expected.AsSpan((int)(part * 496), 496)), $"map {part}");
            foreach (var b in map)
            {
                free += (8 - System.Numerics.BitOperations.PopCount(b)) * 64;
            }
        }

        Assert.Equal(free, (long)U64(200));
        Assert.Equal(2, _file[248]);
    }

    private void MapPage(int at, byte type)
    {
        Assert.Equal(type, _file[at + 496]);
        Assert.Equal(type, _file[at + 497]);
        Assert.Equal(0, U16(at + 498));
        Assert.Equal(Crc(_file.AsSpan(at, 496)), U32(at + 500));
        Assert.Equal((ulong)at, U64(at + 504));
    }

    private void Walk(ulong data, ulong sub)
    {
        if (data != 0)
        {
            Blocks(data, count: true);
        }

        foreach (var s in Subnodes(sub, count: true).Values)
        {
            Walk(s.Data, s.Sub);
        }
    }

    private ReadOnlySpan<byte> Block(ulong bid, bool count)
    {
        var place = _blocks[bid];
        if (count)
        {
            _used[bid] = _used.GetValueOrDefault(bid) + 1;
        }

        return _file.AsSpan((int)place.Offset, place.Size);
    }

    private List<byte[]> Blocks(ulong bid, bool count = false)
    {
        var data = Block(bid, count);
        if ((bid & 2) == 0)
        {
            return new List<byte[]> { data.ToArray() };
        }

        Assert.Equal(1, data[0]);
        var level = data[1];
        Assert.InRange(level, 1, 2);
        var below = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var total = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        Assert.Equal(8 + below * 8, data.Length);
        var parts = new List<byte[]>();
        for (var i = 0; i < below; i++)
        {
            var child = BinaryPrimitives.ReadUInt64LittleEndian(data[(8 + i * 8)..]);
            Assert.Equal(level == 2, (child & 2) != 0);
            parts.AddRange(Blocks(child, count));
        }

        Assert.Equal(total, parts.Sum(p => (long)p.Length));
        Assert.All(parts.SkipLast(1), p => Assert.Equal(8176, p.Length));
        return parts;
    }

    public Dictionary<uint, (ulong Data, ulong Sub)> Subnodes(ulong bid, bool count = false)
    {
        var found = new Dictionary<uint, (ulong, ulong)>();
        if (bid == 0)
        {
            return found;
        }

        Assert.Equal(2ul, bid & 2);
        var data = Block(bid, count);
        Assert.Equal(2, data[0]);
        var level = data[1];
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        ulong before = 0;
        for (var i = 0; i < entries; i++)
        {
            var entry = data[(8 + i * (level == 0 ? 24 : 16))..];
            var nid = BinaryPrimitives.ReadUInt64LittleEndian(entry);
            Assert.True(i == 0 || nid > before);
            before = nid;
            var second = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            if (level == 0)
            {
                found.Add((uint)nid, (second, BinaryPrimitives.ReadUInt64LittleEndian(entry[16..])));
                continue;
            }

            foreach (var (k, v) in Subnodes(second, count))
            {
                found.Add(k, v);
            }
        }

        return found;
    }

    // ------------------------------------------------------------------ heaps

    public sealed class Heap
    {
        private readonly PstReader _reader;
        private readonly List<byte[]> _pages;
        public Dictionary<uint, (ulong Data, ulong Sub)> Subnodes { get; }
        public uint Root { get; }

        public Heap(PstReader reader, ulong data, ulong sub, byte signature)
        {
            _reader = reader;
            _pages = reader.Blocks(data);
            Subnodes = reader.Subnodes(sub);
            Assert.Equal(0xEC, _pages[0][2]);
            Assert.Equal(signature, _pages[0][3]);
            Root = BinaryPrimitives.ReadUInt32LittleEndian(_pages[0].AsSpan(4));
            for (var i = 0; i < _pages.Count; i++)
            {
                var page = _pages[i];
                var map = BinaryPrimitives.ReadUInt16LittleEndian(page);
                Assert.Equal(0, map % 2);
                var items = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(map));
                var end = map + 4 + 2 * (items + 1);
                Assert.InRange(page.Length - end, 0, 63);
                var last = i == 0 ? 12 : i >= 8 && (i - 8) % 128 == 0 ? 66 : 2;
                for (var n = 0; n <= items; n++)
                {
                    var at = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(map + 4 + 2 * n));
                    Assert.True(n == 0 ? at == last : at >= last && at - last <= 3580);
                    last = at;
                }

                Assert.InRange(map - last, 0, 1);
            }
        }

        public byte[] Item(uint hid)
        {
            if (hid == 0)
            {
                return Array.Empty<byte>();
            }

            Assert.Equal(0u, hid & 0x1F);
            var page = _pages[(int)(hid >> 16)];
            var index = (int)(hid >> 5 & 0x7FF);
            var map = BinaryPrimitives.ReadUInt16LittleEndian(page);
            Assert.InRange(index, 1, BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(map)));
            var start = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(map + 2 + index * 2));
            var end = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(map + 4 + index * 2));
            return page[start..end];
        }

        public List<byte[]> Parts(uint hnid) => (hnid & 0x1F) == 0
            ? new List<byte[]> { Item(hnid) }
            : Subnodes[hnid] is { Data: not 0 } s ? _reader.Blocks(s.Data) : new List<byte[]>();

        public byte[] Value(uint hnid) => Parts(hnid).SelectMany(p => p).ToArray();

        /// <summary>The records of a tree in the heap, in order.</summary>
        public List<byte[]> Records(uint header, int key, int data)
        {
            var h = Item(header);
            Assert.Equal(8, h.Length);
            Assert.Equal(new byte[] { 0xB5, (byte)key, (byte)data }, h[..3]);
            var found = new List<byte[]>();
            var root = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
            if (root != 0)
            {
                Level(root, h[3]);
            }

            var keys = found.Select(r => key == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(r) : BinaryPrimitives.ReadUInt32LittleEndian(r)).ToList();
            Assert.Equal(keys.Order().Distinct(), keys);
            return found;

            void Level(uint hid, int depth)
            {
                foreach (var record in Item(hid).Chunk(depth == 0 ? key + data : key + 4))
                {
                    Assert.Equal(depth == 0 ? key + data : key + 4, record.Length);
                    if (depth == 0)
                    {
                        found.Add(record);
                    }
                    else
                    {
                        Level(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(key)), depth - 1);
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ properties and tables

    public Dictionary<uint, object> Properties(ulong data, ulong sub)
    {
        var heap = new Heap(this, data, sub, 0xBC);
        var found = new Dictionary<uint, object>();
        foreach (var record in heap.Records(heap.Root, 2, 6))
        {
            var type = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(2));
            var tag = (uint)BinaryPrimitives.ReadUInt16LittleEndian(record) << 16 | type;
            var raw = record[4..];
            found.Add(tag, Decode(type, type is 0x0B or 2 or 3 ? raw : heap.Value(BinaryPrimitives.ReadUInt32LittleEndian(raw))));
        }

        return found;
    }

    public Dictionary<uint, object> Properties(uint nid) => Properties(Nodes[nid].Data, Nodes[nid].Sub);

    public (uint[] Columns, List<Dictionary<uint, object>> Rows) Table(ulong data, ulong sub)
    {
        var heap = new Heap(this, data, sub, 0x7C);
        var info = heap.Item(heap.Root);
        Assert.Equal(0x7C, info[0]);
        var count = info[1];
        Assert.Equal(22 + 8 * count, info.Length);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(8));
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(6));
        Assert.Equal(bits + (count + 7) / 8, size);
        var columns = Enumerable.Range(0, count).Select(i => (Tag: BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(22 + i * 8)),
            At: BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(26 + i * 8)), Size: (int)info[28 + i * 8], Bit: (int)info[29 + i * 8])).ToList();
        Assert.Equal(columns.Select(c => c.Tag).Order().Distinct(), columns.Select(c => c.Tag));
        Assert.Equal(Enumerable.Range(0, count), columns.Select(c => c.Bit).Order());
        Assert.Contains((0x67F20003u, (ushort)0, 4, 0), columns);
        Assert.Contains((0x67F30003u, (ushort)4, 4, 1), columns);
        Assert.Equal(bits, columns.Sum(c => c.Size));
        var hnid = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(14));
        var parts = hnid == 0 ? new List<byte[]>() : heap.Parts(hnid);
        var perBlock = 8176 / size;
        var index = heap.Records(BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(10)), 4, 4);
        var rows = new List<Dictionary<uint, object>>();
        foreach (var (id, at) in index.Select(r => (BinaryPrimitives.ReadUInt32LittleEndian(r), (int)BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(4)))).OrderBy(r => r.Item2))
        {
            Assert.Equal(rows.Count, at);
            var row = parts[at / perBlock].AsSpan(at % perBlock * size, size);
            var found = new Dictionary<uint, object>();
            foreach (var c in columns)
            {
                var raw = row.Slice(c.At, c.Size).ToArray();
                if ((row[bits + c.Bit / 8] & 0x80 >> c.Bit % 8) == 0)
                {
                    Assert.All(raw, b => Assert.Equal(0, b));
                    continue;
                }

                var type = (ushort)c.Tag;
                found.Add(c.Tag, Decode(type, type is 0x1F or 0x102 or 0x101F or 0x1003 or 0x48 ? heap.Value(BinaryPrimitives.ReadUInt32LittleEndian(raw)) : raw));
            }

            Assert.Equal((int)id, found[0x67F20003]);
            rows.Add(found);
        }

        return (columns.Select(c => c.Tag).ToArray(), rows);
    }

    public List<Dictionary<uint, object>> Table(uint nid) => Table(Nodes[nid].Data, Nodes[nid].Sub).Rows;

    private static object Decode(ushort type, byte[] raw) => type switch
    {
        0x02 => (int)BinaryPrimitives.ReadInt16LittleEndian(raw),
        0x03 => BinaryPrimitives.ReadInt32LittleEndian(raw),
        0x05 => BinaryPrimitives.ReadDoubleLittleEndian(raw),
        0x0B => raw[0] != 0,
        0x14 => BinaryPrimitives.ReadInt64LittleEndian(raw),
        0x1F => Encoding.Unicode.GetString(raw),
        0x40 => DateTimeOffset.FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(raw)).ToUniversalTime(),
        0x48 => new Guid(raw),
        0x101F => Enumerable.Range(0, BinaryPrimitives.ReadInt32LittleEndian(raw)).Select(i =>
        {
            var n = BinaryPrimitives.ReadInt32LittleEndian(raw);
            var start = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(4 + i * 4));
            var end = i + 1 < n ? BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(8 + i * 4)) : raw.Length;
            return Encoding.Unicode.GetString(raw[start..end]);
        }).ToArray(),
        _ => raw,
    };

    // ------------------------------------------------------------------ named properties

    private void ReadNames()
    {
        var map = Properties(0x61);
        Assert.Equal(251, map[0x00010003]);
        var sets = ((byte[])map[0x00020102]).Chunk(16).Select(g => new Guid(g)).ToList();
        var texts = (byte[])map[0x00040102];
        var buckets = 0;
        foreach (var e in ((byte[])map[0x00030102]).Chunk(8))
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(e);
            var kind = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(4));
            var index = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(6));
            Assert.Equal(Names.Count, index);
            var set = (kind >> 1) switch { 1 => new Guid("00020328-0000-0000-C000-000000000046"), 2 => new Guid("00020329-0000-0000-C000-000000000046"), var g => sets[g - 3] };
            var text = (kind & 1) == 0 ? null : texts[((int)value + 4)..((int)value + 4 + BinaryPrimitives.ReadInt32LittleEndian(texts.AsSpan((int)value)))];
            Names.Add((ushort)(0x8000 + index), (set, text is null ? value : 0, text is null ? null : Encoding.Unicode.GetString(text)));

            // The same entry stands in its bucket, with a checksum in place of the position of the text
            var hash = text is null ? value : Crc(text);
            var bucket = ((byte[])map[0x10000102 + ((hash ^ kind) % 251 << 16)]).Chunk(8);
            Assert.Contains(bucket, b => BinaryPrimitives.ReadUInt32LittleEndian(b) == hash && b.AsSpan(4).SequenceEqual(e.AsSpan(4)));
            buckets++;
        }

        Assert.Equal(buckets, map.Where(p => p.Key >= 0x10000102).Sum(p => ((byte[])p.Value).Length / 8));
    }

    public uint Tag(Guid set, uint number, ushort type) => (uint)Names.Single(n => n.Value == (set, number, null)).Key << 16 | type;

    public uint Tag(string name, ushort type) => (uint)Names.Single(n => n.Value.Name == name).Key << 16 | type;

    // ------------------------------------------------------------------ folders and messages

    /// <summary>The folder with this path under the top of the file, for example "Inbox/Projects".</summary>
    public uint Folder(string path)
    {
        var at = 0x8022u;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            at = (uint)(int)Table(at & ~0x1Fu | 0x0D).Single(r => (string)r[0x3001001F] == name)[0x67F20003];
        }

        return at;
    }

    public List<Message> Messages(string path)
    {
        var folder = Folder(path);
        var rows = Table(folder & ~0x1Fu | 0x0E);
        var properties = Properties(folder);
        Assert.Equal(rows.Count, properties[0x36020003]);
        Assert.Equal(rows.Count(r => ((int)r[0x0E070003] & 1) == 0), properties[0x36030003]);
        return rows.Select(r =>
        {
            var node = Nodes[(uint)(int)r[0x67F20003]];
            Assert.Equal(folder, node.Parent);
            var sub = Subnodes(node.Sub);
            var recipients = Table(sub[0x692].Data, sub[0x692].Sub).Rows;
            var attachments = sub.TryGetValue(0x671, out var t)
                ? Table(t.Data, t.Sub).Rows.Select(a => sub[(uint)(int)a[0x67F20003]]).Select(a => Properties(a.Data, a.Sub)).ToList()
                : new List<Dictionary<uint, object>>();
            Assert.Equal(sub.Keys.Count(k => (k & 0x1F) == 5), attachments.Count);
            return new Message(r, Properties(node.Data, node.Sub), recipients, attachments);
        }).ToList();
    }

    public sealed record Message(Dictionary<uint, object> Row, Dictionary<uint, object> Properties, List<Dictionary<uint, object>> Recipients,
        List<Dictionary<uint, object>> Attachments);

    // ------------------------------------------------------------------ numbers

    private ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_file.AsSpan(at));

    private uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(at));

    private ulong U64(int at) => BinaryPrimitives.ReadUInt64LittleEndian(_file.AsSpan(at));

    private static ushort Signature(long at, ulong bid)
    {
        var x = (uint)((ulong)at ^ bid);
        return (ushort)((x >> 16) ^ (x & 0xFFFF));
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        var c = (uint)i;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        return c;
    }).ToArray();

    /// <summary>One byte at a time, as the specification writes it.</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (var b in data)
        {
            crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
        }

        return crc;
    }
}
