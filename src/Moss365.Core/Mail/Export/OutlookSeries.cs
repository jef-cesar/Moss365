using System.Buffers.Binary;

namespace Moss365.Core.Mail.Export;

/// <summary>
/// The pattern of a repeating appointment as Exchange keeps it ([MS-OXOCAL], RecurrencePattern). It is taken over as it is, except
/// for the occurrences someone moved or changed: Outlook wants a message inside the message for those. They become
/// appointments of their own with everything that is in them, and the pattern then only says that they are not in it.
/// </summary>
public static class OutlookSeries
{
    private const int FixedPart = 22;

    /// <summary>How many occurrences were changed, or null when this is not a pattern that is understood.</summary>
    public static int? Changed(byte[] pattern)
        => Find(pattern) is { } at ? BinaryPrimitives.ReadInt32LittleEndian(pattern.AsSpan(at.Changed)) : null;

    /// <summary>The pattern without the changed occurrences; those stay out of the series as if they were deleted.</summary>
    public static byte[] WithoutChanged(byte[] pattern)
    {
        if (Find(pattern) is not { } at)
        {
            return pattern;
        }

        // Up to the number of changed occurrences, the first and the last day, the four fields after it, and no exceptions
        var output = new byte[at.Changed + 4 + 8 + 16 + 2 + 4 + 4];
        pattern.AsSpan(0, at.Changed).CopyTo(output);
        pattern.AsSpan(at.Days, 8 + 16).CopyTo(output.AsSpan(at.Changed + 4));
        return output;
    }

    /// <summary>Where the number of changed occurrences and the days after them are.</summary>
    private static (int Changed, int Days)? Find(byte[] pattern)
    {
        if (pattern.Length < FixedPart || BinaryPrimitives.ReadUInt16LittleEndian(pattern) != 0x3004)
        {
            return null;
        }

        int? own = BinaryPrimitives.ReadUInt16LittleEndian(pattern.AsSpan(6)) switch
        {
            0 => 0,
            1 or 2 or 4 or 0xA or 0xC => 4,
            3 or 0xB => 8,
            _ => null,
        };
        if (own is not { } extra)
        {
            return null;
        }

        // The end, the number of occurrences and the first day of the week, then the deleted and the changed ones
        if (Skip(pattern, FixedPart + extra + 12) is not { } changed || Skip(pattern, changed) is not { } days || days + 26 > pattern.Length)
        {
            return null;
        }

        return (changed, days);
    }

    private static int? Skip(byte[] pattern, int at)
    {
        if (at + 4 > pattern.Length)
        {
            return null;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(pattern.AsSpan(at));
        return count <= (pattern.Length - at - 4) / 4 ? at + 4 + (int)count * 4 : null;
    }
}
