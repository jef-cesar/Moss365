using System.Buffers.Binary;

namespace Moss365.Core.Pst;

/// <summary>
/// The second layer ([MS-PST] 2.3): a heap in the data of a node, with on top of it the two shapes all of Outlook's data
/// has, a list of properties and a table. Values that are too large for the heap become subnodes.
/// </summary>
public sealed class PstHeap
{
    /// <summary>The largest item of a heap; anything larger is a subnode.</summary>
    public const int MostPerItem = 3580;

    private const int MostItems = 2000;
    private readonly PstNodes _nodes;
    private readonly byte _signature;
    private readonly List<Page> _pages = new();
    private readonly List<PstSubnode> _subnodes = new();
    private uint _nextValue = PstNid.FirstIndex(PstNid.Value);

    private sealed class Page
    {
        public byte[] Data = new byte[PstNodes.BlockData];
        public List<ushort> Starts = new();
        public int End;

        /// <summary>What a page with these items takes, with its map at an even position.</summary>
        public int Used(int more = 0, int items = 0) => (End + more + 1) / 2 * 2 + 4 + 2 * (Starts.Count + items + 1);
    }

    private PstHeap(PstNodes nodes, byte signature)
    {
        _nodes = nodes;
        _signature = signature;
        AddPage();
    }

    // ------------------------------------------------------------------ items

    private void AddPage()
    {
        var page = new Page { End = HeaderSize(_pages.Count) };
        _pages.Add(page);
    }

    /// <summary>The first page has the full header; page 8 and every 128th after it say how full the next ones are.</summary>
    private static int HeaderSize(int page) => page == 0 ? 12 : HasLevels(page) ? 66 : 2;

    private static bool HasLevels(int page) => page >= 8 && (page - 8) % 128 == 0;

    private uint Allocate(ReadOnlySpan<byte> data)
    {
        if (data.Length > MostPerItem)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }

        var page = _pages[^1];
        if (page.Used(data.Length, 1) > PstNodes.BlockData || page.Starts.Count >= MostItems)
        {
            Fill(page);
            AddPage();
            page = _pages[^1];
        }

        page.Starts.Add((ushort)page.End);
        data.CopyTo(page.Data.AsSpan(page.End));
        page.End += data.Length;
        return (uint)page.Starts.Count << 5 | (uint)(_pages.Count - 1) << 16;
    }

    /// <summary>Every block of a heap except the last is full: what is left becomes an item nobody uses.</summary>
    private static void Fill(Page page)
    {
        while (PstNodes.BlockData - page.Used() > 2)
        {
            var rest = Math.Min(MostPerItem, PstNodes.BlockData - page.Used(items: 1) + page.End % 2);
            page.Starts.Add((ushort)page.End);
            page.End += rest;
        }
    }

    private Span<byte> Item(uint hid)
    {
        var page = _pages[(int)(hid >> 16)];
        var index = (int)(hid >> 5 & 0x7FF) - 1;
        var start = page.Starts[index];
        var end = index + 1 < page.Starts.Count ? page.Starts[index + 1] : page.End;
        return page.Data.AsSpan(start, end - start);
    }

    /// <summary>A value of any size: in the heap, or as a subnode. An empty value has no place at all.</summary>
    private uint Store(PstValue value)
    {
        if (value.Stored == 0 && value.Data.Length <= MostPerItem)
        {
            return value.Data.Length == 0 ? 0 : Allocate(value.Data);
        }

        var nid = PstNid.Of(PstNid.Value, _nextValue++);
        _subnodes.Add(new PstSubnode(nid, value.Stored != 0 ? value.Stored : _nodes.AddData(value.Data), 0));
        return nid;
    }

    private static int Level(int free) => free switch
    {
        >= 3584 => 0,
        >= 2560 => 1,
        >= 2048 => 2,
        >= 1792 => 3,
        >= 1536 => 4,
        >= 1280 => 5,
        >= 1024 => 6,
        >= 768 => 7,
        >= 512 => 8,
        >= 256 => 9,
        >= 128 => 10,
        >= 64 => 11,
        >= 32 => 12,
        >= 16 => 13,
        >= 8 => 14,
        _ => 15,
    };

    /// <summary>Writes the heap; the root is what the reader starts from.</summary>
    private ulong Write(uint root)
    {
        var levels = _pages.Select(p => Level(PstNodes.BlockData - p.Used())).ToList();
        var blocks = new List<byte[]>(_pages.Count);
        for (var i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            var data = page.Data;
            var map = (page.End + 1) / 2 * 2;
            BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)map);
            if (i == 0)
            {
                data[2] = 0xEC;
                data[3] = _signature;
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), root);
                WriteLevels(data.AsSpan(8, 4), levels, 0);
            }
            else if (HasLevels(i))
            {
                WriteLevels(data.AsSpan(2, 64), levels, i);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(map), (ushort)page.Starts.Count);
            for (var n = 0; n < page.Starts.Count; n++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(map + 4 + n * 2), page.Starts[n]);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(map + 4 + page.Starts.Count * 2), (ushort)page.End);
            blocks.Add(i < _pages.Count - 1 ? data : data[..page.Used()]);
        }

        return _nodes.AddData(blocks);
    }

    private static void WriteLevels(Span<byte> to, IReadOnlyList<int> levels, int first)
    {
        for (var i = 0; i < to.Length * 2 && first + i < levels.Count; i++)
        {
            to[i / 2] |= (byte)(levels[first + i] << (i % 2 * 4));
        }
    }

    // ------------------------------------------------------------------ the tree in a heap

    /// <summary>The header of a tree; <see cref="FillTree"/> puts the records under it.</summary>
    private uint StartTree(byte key, byte data) => Allocate(new byte[] { 0xB5, key, data, 0, 0, 0, 0, 0 });

    /// <param name="records">The records one after the other, in the order of their key.</param>
    private void FillTree(uint header, int key, int size, ReadOnlySpan<byte> records)
    {
        if (records.Length == 0)
        {
            return;
        }

        var perItem = MostPerItem / size * size;
        var level = new List<(byte[] Key, uint Hid)>();
        for (var at = 0; at < records.Length; at += perItem)
        {
            var part = records.Slice(at, Math.Min(perItem, records.Length - at));
            level.Add((part[..key].ToArray(), Allocate(part)));
        }

        byte depth = 0;
        for (; level.Count > 1; depth++)
        {
            var above = new List<(byte[] Key, uint Hid)>();
            foreach (var chunk in level.Chunk(MostPerItem / (key + 4)))
            {
                var index = new byte[chunk.Length * (key + 4)];
                for (var i = 0; i < chunk.Length; i++)
                {
                    chunk[i].Key.CopyTo(index, i * (key + 4));
                    BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(i * (key + 4) + key), chunk[i].Hid);
                }

                above.Add((chunk[0].Key, Allocate(index)));
            }

            level = above;
        }

        var to = Item(header);
        to[3] = depth;
        BinaryPrimitives.WriteUInt32LittleEndian(to[4..], level[0].Hid);
    }

    // ------------------------------------------------------------------ a list of properties

    /// <summary>Writes the properties of one object. The subnodes for large values come back, for the node they belong to.</summary>
    public static (ulong Data, List<PstSubnode> Subnodes) WriteProperties(PstNodes nodes, PstProperties properties)
    {
        var heap = new PstHeap(nodes, 0xBC);
        var root = heap.StartTree(2, 6);
        var records = new byte[properties.Values.Count * 8];
        var at = 0;
        foreach (var (id, value) in properties.Values)
        {
            var record = records.AsSpan(at, 8);
            BinaryPrimitives.WriteUInt16LittleEndian(record, id);
            BinaryPrimitives.WriteUInt16LittleEndian(record[2..], value.Type);
            if (PstType.Inline(value.Type) && PstType.Width(value.Type) <= 4)
            {
                value.Data.CopyTo(record[4..]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(record[4..], heap.Store(value));
            }

            at += 8;
        }

        heap.FillTree(root, 2, 8, records);
        return (heap.Write(root), heap._subnodes);
    }

    // ------------------------------------------------------------------ a table

    /// <summary>A table that is filled row by row; the rows are kept as bytes until <see cref="Write"/>.</summary>
    public sealed class Table
    {
        private readonly PstHeap _heap;
        private readonly uint[] _columns;
        private readonly int[] _offsets;
        private readonly int[] _bits;
        private readonly int _bitsAt;
        private readonly int _rowSize;
        private readonly uint _index;
        private readonly uint _info;
        private readonly List<byte[]> _rows = new();
        private readonly List<uint> _ids = new();

        /// <param name="columns">The tags of the columns; the number and the version of the row are always there.</param>
        public Table(PstNodes nodes, IEnumerable<uint> columns)
        {
            _heap = new PstHeap(nodes, 0x7C);
            _columns = columns.Append(PstTag.RowId).Append(PstTag.RowVersion).Distinct().Order().ToArray();
            _offsets = new int[_columns.Length];
            _bits = new int[_columns.Length];
            var ends = new int[3];
            var at = 0;
            var bit = 0;
            foreach (var (width, group) in new[] { (4, 0), (2, 1), (1, 2) })
            {
                // The number of the row is always the first value, its version the second
                foreach (var c in Enumerable.Range(0, _columns.Length)
                             .Where(c => PstType.Width((ushort)_columns[c]) is var w && (width == 4 ? w >= 4 : w == width))
                             .OrderBy(c => _columns[c] == PstTag.RowId ? 0 : _columns[c] == PstTag.RowVersion ? 1 : 2))
                {
                    _offsets[c] = at;
                    _bits[c] = bit++;
                    at += PstType.Width((ushort)_columns[c]);
                }

                ends[group] = at;
            }

            _bitsAt = at;
            _rowSize = at + (_columns.Length + 7) / 8;
            _index = _heap.StartTree(4, 4);
            var info = new byte[22 + 8 * _columns.Length];
            info[0] = 0x7C;
            info[1] = (byte)_columns.Length;
            for (var i = 0; i < 3; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(2 + i * 2), (ushort)ends[i]);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(8), (ushort)_rowSize);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(10), _index);
            for (var c = 0; c < _columns.Length; c++)
            {
                var column = info.AsSpan(22 + c * 8);
                BinaryPrimitives.WriteUInt32LittleEndian(column, _columns[c]);
                BinaryPrimitives.WriteUInt16LittleEndian(column[4..], (ushort)_offsets[c]);
                column[6] = (byte)PstType.Width((ushort)_columns[c]);
                column[7] = (byte)_bits[c];
            }

            _info = _heap.Allocate(info);
        }

        public int Count => _ids.Count;

        /// <summary>Adds a row with the columns the object has.</summary>
        /// <param name="id">The node of the object the row stands for.</param>
        public void Add(uint id, PstProperties properties)
        {
            var row = new byte[_rowSize];
            for (var c = 0; c < _columns.Length; c++)
            {
                var to = row.AsSpan(_offsets[c]);
                var tag = _columns[c];
                if (tag == PstTag.RowId)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(to, id);
                }
                else if (tag == PstTag.RowVersion)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(to, (uint)_ids.Count + 1);
                }
                else if (properties.Find(tag) is not { } value)
                {
                    continue;
                }
                else if (PstType.Inline(value.Type))
                {
                    value.Data.CopyTo(to);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(to, _heap.Store(value));
                }

                row[_bitsAt + _bits[c] / 8] |= (byte)(0x80 >> _bits[c] % 8);
            }

            _rows.Add(row);
            _ids.Add(id);
        }

        /// <summary>Writes the table: the data of its node and the subnodes that go with it.</summary>
        public (ulong Data, List<PstSubnode> Subnodes) Write()
        {
            if (_rows.Count > 0)
            {
                var index = new byte[_ids.Count * 8];
                var at = 0;
                foreach (var (id, row) in _ids.Select((id, row) => (id, row)).OrderBy(r => r.id))
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(at), id);
                    BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(at + 4), (uint)row);
                    at += 8;
                }

                _heap.FillTree(_index, 4, 8, index);
                var rows = WriteRows();
                BinaryPrimitives.WriteUInt32LittleEndian(_heap.Item(_info)[14..], rows);
            }

            return (_heap.Write(_info), _heap._subnodes);
        }

        /// <summary>The rows together: in the heap while they fit, otherwise in blocks with whole rows.</summary>
        private uint WriteRows()
        {
            if (_rows.Count * _rowSize <= MostPerItem)
            {
                return _heap.Allocate(_rows.SelectMany(r => r).ToArray());
            }

            var perBlock = PstNodes.BlockData / _rowSize;
            var parts = new List<byte[]>();
            for (var first = 0; first < _rows.Count; first += perBlock)
            {
                var count = Math.Min(perBlock, _rows.Count - first);
                var block = new byte[first + count < _rows.Count ? PstNodes.BlockData : count * _rowSize];
                for (var i = 0; i < count; i++)
                {
                    _rows[first + i].CopyTo(block, i * _rowSize);
                }

                parts.Add(block);
            }

            var nid = PstNid.Of(PstNid.Value, _heap._nextValue++);
            _heap._subnodes.Add(new PstSubnode(nid, _heap._nodes.AddData(parts), 0));
            return nid;
        }
    }
}
