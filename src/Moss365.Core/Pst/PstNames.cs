using System.Buffers.Binary;
using System.Text;

namespace Moss365.Core.Pst;

/// <summary>
/// The properties that have a name instead of a fixed number (a category, the start of an appointment): a file gives each
/// its own number from 0x8000 and keeps the list in one node ([MS-PST] 2.4.7).
/// </summary>
public sealed class PstNames
{
    public static readonly Guid PublicStrings = new("00020329-0000-0000-C000-000000000046");
    public static readonly Guid Mapi = new("00020328-0000-0000-C000-000000000046");
    public static readonly Guid Common = new("00062008-0000-0000-C000-000000000046");
    public static readonly Guid Appointment = new("00062002-0000-0000-C000-000000000046");
    public static readonly Guid Meeting = new("6ED8DA90-450B-101B-98DA-00AA003F1305");
    public static readonly Guid Address = new("00062004-0000-0000-C000-000000000046");
    public static readonly Guid Task = new("00062003-0000-0000-C000-000000000046");

    private const int Buckets = 251;
    private readonly Dictionary<(Guid Set, uint Number, string? Name), int> _names = new();
    private readonly List<(Guid Set, uint Number, string? Name)> _order = new();

    /// <summary>The tag of a property with a number inside its set.</summary>
    public uint Tag(Guid set, uint number, ushort type) => Find((set, number, null), type);

    /// <summary>The tag of a property with a text as its name.</summary>
    public uint Tag(Guid set, string name, ushort type) => Find((set, 0, name), type);

    private uint Find((Guid, uint, string?) key, ushort type)
    {
        if (!_names.TryGetValue(key, out var index))
        {
            index = _order.Count;
            if (index >= 0x7FFF)
            {
                throw new InvalidOperationException("There is no room for more named properties.");
            }

            _names[key] = index;
            _order.Add(key);
        }

        return (uint)(0x8000 + index) << 16 | type;
    }

    /// <summary>The list as the properties of its node: the sets, the texts, the entries and the table to search them.</summary>
    internal PstProperties Build()
    {
        var sets = new List<Guid>();
        var texts = new MemoryStream();
        var entries = new byte[_order.Count * 8];
        var buckets = new SortedDictionary<int, List<byte[]>>();
        for (var i = 0; i < _order.Count; i++)
        {
            var (set, number, name) = _order[i];
            var guid = set == Mapi ? 1 : set == PublicStrings ? 2 : sets.IndexOf(set) + 3;
            if (guid == 2 && set != PublicStrings)
            {
                sets.Add(set);
                guid = sets.Count + 2;
            }

            var kind = (ushort)(guid << 1 | (name is null ? 0 : 1));
            var value = number;
            var hash = number;
            if (name is not null)
            {
                var text = Encoding.Unicode.GetBytes(name);
                value = (uint)texts.Position;
                hash = PstChecksum.Of(text);
                texts.Write(BitConverter.GetBytes(text.Length));
                texts.Write(text);
                texts.Write(new byte[(4 - text.Length % 4) % 4]);
            }

            Entry(value, kind, i).CopyTo(entries, i * 8);
            var bucket = (int)((hash ^ kind) % Buckets);
            if (!buckets.TryGetValue(bucket, out var list))
            {
                buckets[bucket] = list = new List<byte[]>();
            }

            list.Add(Entry(hash, kind, i));
        }

        var node = new PstProperties().Set(PstTag.NameBuckets, Buckets)
            .Set(PstTag.NameGuids, sets.SelectMany(s => s.ToByteArray()).ToArray())
            .Set(PstTag.NameEntries, entries)
            .Set(PstTag.NameStrings, texts.ToArray());
        foreach (var (bucket, list) in buckets)
        {
            node.Set(PstTag.NameFirstBucket + ((uint)bucket << 16), list.SelectMany(e => e).ToArray());
        }

        return node;
    }

    private static byte[] Entry(uint value, ushort kind, int index)
    {
        var entry = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(entry, value);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), kind);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(6), (ushort)index);
        return entry;
    }
}
