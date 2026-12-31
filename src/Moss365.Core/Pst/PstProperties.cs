using System.Buffers.Binary;
using System.Text;

namespace Moss365.Core.Pst;

/// <summary>The kinds of values Outlook knows ([MS-OXCDATA] 2.11.1), as far as they are written here.</summary>
public static class PstType
{
    public const ushort Integer16 = 0x0002;
    public const ushort Integer32 = 0x0003;
    public const ushort Double = 0x0005;
    public const ushort Boolean = 0x000B;
    public const ushort Integer64 = 0x0014;
    public const ushort String = 0x001F;
    public const ushort Time = 0x0040;
    public const ushort Guid = 0x0048;
    public const ushort Binary = 0x0102;
    public const ushort MultipleInteger32 = 0x1003;
    public const ushort MultipleString = 0x101F;

    /// <summary>The bytes a value takes in a row of a table; what does not fit there is a reference of 4 bytes.</summary>
    public static int Width(ushort type) => type switch
    {
        Boolean => 1,
        Integer16 => 2,
        Double or Integer64 or Time => 8,
        _ => 4,
    };

    /// <summary>Whether the value itself is in the record or the row, or is stored apart.</summary>
    public static bool Inline(ushort type) => type is Boolean or Integer16 or Integer32 or Double or Integer64 or Time;
}

/// <summary>One value, as the bytes that are stored. <see cref="Stored"/> is the block of a large value that is already in the file.</summary>
public readonly record struct PstValue(ushort Type, byte[] Data, ulong Stored = 0, long Size = 0);

/// <summary>The properties of one object (a folder, a message, an attachment, a recipient): a tag is the number of the
/// property and the kind of its value.</summary>
public sealed class PstProperties
{
    private readonly SortedDictionary<ushort, PstValue> _values = new();

    public IReadOnlyDictionary<ushort, PstValue> Values => _values;

    public bool Has(uint tag) => _values.ContainsKey((ushort)(tag >> 16));

    public PstValue? Find(uint tag) => _values.TryGetValue((ushort)(tag >> 16), out var v) && v.Type == (ushort)tag ? v : null;

    /// <summary>The size of all values together.</summary>
    public long Size => _values.Values.Sum(v => v.Stored != 0 ? v.Size : v.Data.Length);

    public PstProperties Set(uint tag, string? value)
        => value is null ? this : Add(tag, PstType.String, Encoding.Unicode.GetBytes(Clean(value)));

    public PstProperties Set(uint tag, int value)
    {
        if ((ushort)tag == PstType.Integer16)
        {
            var two = new byte[2];
            BinaryPrimitives.WriteInt16LittleEndian(two, checked((short)value));
            return Add(tag, PstType.Integer16, two);
        }

        var four = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(four, value);
        return Add(tag, PstType.Integer32, four);
    }

    public PstProperties Set(uint tag, long value)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(data, value);
        return Add(tag, PstType.Integer64, data);
    }

    public PstProperties Set(uint tag, double value)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(data, value);
        return Add(tag, PstType.Double, data);
    }

    public PstProperties Set(uint tag, bool value) => Add(tag, PstType.Boolean, new[] { value ? (byte)1 : (byte)0 });

    public PstProperties Set(uint tag, DateTimeOffset? value)
    {
        // A file time starts in 1601: anything before that has no meaning in Outlook
        if (value is not { } v || v.UtcDateTime.Year < 1602)
        {
            return this;
        }

        var data = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(data, v.UtcDateTime.ToFileTimeUtc());
        return Add(tag, PstType.Time, data);
    }

    public PstProperties Set(uint tag, byte[]? value) => value is null ? this : Add(tag, PstType.Binary, value);

    public PstProperties Set(uint tag, Guid value) => Add(tag, PstType.Guid, value.ToByteArray());

    public PstProperties Set(uint tag, IReadOnlyCollection<string> values)
    {
        if (values.Count == 0)
        {
            return this;
        }

        var texts = values.Select(v => Encoding.Unicode.GetBytes(Clean(v))).ToList();
        var data = new byte[4 + texts.Count * 4 + texts.Sum(t => t.Length)];
        BinaryPrimitives.WriteInt32LittleEndian(data, texts.Count);
        var at = 4 + texts.Count * 4;
        for (var i = 0; i < texts.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4 + i * 4), at);
            texts[i].CopyTo(data, at);
            at += texts[i].Length;
        }

        return Add(tag, PstType.MultipleString, data);
    }

    public PstProperties Set(uint tag, IReadOnlyCollection<int> values)
    {
        if (values.Count == 0)
        {
            return this;
        }

        var data = new byte[values.Count * 4];
        Buffer.BlockCopy(values.ToArray(), 0, data, 0, data.Length);
        return Add(tag, PstType.MultipleInteger32, data);
    }

    /// <summary>A value as it stands in another list of properties.</summary>
    public PstProperties Set(uint tag, PstValue value)
    {
        _values[(ushort)(tag >> 16)] = value;
        return this;
    }

    /// <summary>A value that is already in the file (an attachment).</summary>
    public PstProperties SetStored(uint tag, ulong bid, long size)
    {
        if (bid == 0)
        {
            return Add(tag, (ushort)tag, Array.Empty<byte>());
        }

        _values[(ushort)(tag >> 16)] = new PstValue((ushort)tag, Array.Empty<byte>(), bid, size);
        return this;
    }

    private PstProperties Add(uint tag, ushort type, byte[] data)
    {
        if ((ushort)tag != type)
        {
            throw new ArgumentException($"Property {tag:X8} does not hold a value of kind {type:X4}.", nameof(tag));
        }

        _values[(ushort)(tag >> 16)] = new PstValue(type, data);
        return this;
    }

    /// <summary>A zero ends a text in Outlook, so it cannot be inside one.</summary>
    private static string Clean(string value) => value.Contains('\0') ? value.Replace("\0", string.Empty) : value;
}
