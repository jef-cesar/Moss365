using System.Globalization;
using System.Text;
using System.Text.Json;
using Moss365.Core.Pst;

namespace Moss365.Core.Mail.Export;

/// <summary>
/// The properties of Outlook that Graph has no field for (the kind of message, the pattern of a series). Graph gives them
/// as "extended properties" when they are asked for by their number; they go into the file as they are.
/// </summary>
public sealed record RawProperty(string Kind, uint Number, Guid? Set = null)
{
    private static readonly IReadOnlyDictionary<string, ushort> Kinds = new Dictionary<string, ushort>
    {
        ["String"] = PstType.String, ["Integer"] = PstType.Integer32, ["Boolean"] = PstType.Boolean, ["Binary"] = PstType.Binary, ["SystemTime"] = PstType.Time,
    };

    /// <summary>What a message brings along: its kind, whether it was answered, and what a meeting request is about.</summary>
    public static readonly IReadOnlyList<RawProperty> OfMessage = new RawProperty[]
    {
        new("String", 0x001A), new("Integer", 0x0036), new("String", 0x003D), new("Integer", 0x0E07), new("Integer", 0x0E08), new("String", 0x1039),
        new("String", 0x1042), new("Integer", 0x1080), new("Integer", 0x1081), new("SystemTime", 0x1082),
        new("Integer", 0x8201, PstNames.Appointment), new("Integer", 0x8205, PstNames.Appointment), new("String", 0x8208, PstNames.Appointment),
        new("SystemTime", 0x820D, PstNames.Appointment), new("SystemTime", 0x820E, PstNames.Appointment), new("Boolean", 0x8215, PstNames.Appointment),
        new("Binary", 0x8216, PstNames.Appointment), new("Integer", 0x8217, PstNames.Appointment), new("Binary", 0x8233, PstNames.Appointment),
        new("String", 0x8234, PstNames.Appointment), new("Binary", 0x0003, PstNames.Meeting), new("Binary", 0x0023, PstNames.Meeting),
    };

    /// <summary>What an appointment brings along: the exact moments, the time zones and the pattern of a series.</summary>
    public static readonly IReadOnlyList<RawProperty> OfEvent = new RawProperty[]
    {
        new("Integer", 0x0E08), new("Integer", 0x8201, PstNames.Appointment), new("SystemTime", 0x820D, PstNames.Appointment),
        new("SystemTime", 0x820E, PstNames.Appointment), new("Binary", 0x8216, PstNames.Appointment), new("Integer", 0x8231, PstNames.Appointment),
        new("String", 0x8232, PstNames.Appointment), new("Binary", 0x8233, PstNames.Appointment), new("String", 0x8234, PstNames.Appointment),
        new("SystemTime", 0x8235, PstNames.Appointment), new("SystemTime", 0x8236, PstNames.Appointment), new("Binary", 0x825E, PstNames.Appointment),
        new("Binary", 0x825F, PstNames.Appointment), new("Binary", 0x8260, PstNames.Appointment), new("SystemTime", 0x8502, PstNames.Common),
        new("SystemTime", 0x8560, PstNames.Common), new("Binary", 0x0003, PstNames.Meeting), new("Binary", 0x0023, PstNames.Meeting),
    };

    /// <summary>What a contact brings along: the numbers Graph has no field for, and the wedding anniversary.</summary>
    public static readonly IReadOnlyList<RawProperty> OfContact = new RawProperty[]
    {
        new("String", 0x3A1A), new("String", 0x3A1E), new("String", 0x3A1F), new("String", 0x3A21), new("String", 0x3A23), new("String", 0x3A24),
        new("String", 0x3A25), new("String", 0x3A2E), new("SystemTime", 0x3A41), new("String", 0x3A57), new("String", 0x802B, PstNames.Address),
    };

    /// <summary>Read for the export itself, not written as they are.</summary>
    private static readonly HashSet<uint> OnlyRead = new() { 0x003D, 0x0E07, 0x0E08 };

    /// <summary>The name Graph knows it by.</summary>
    public string Id => Set is { } set
        ? $"{Kind} {{{set.ToString().ToUpperInvariant()}}} Id 0x{Number:X4}"
        : $"{Kind} 0x{Number:X4}";

    /// <summary>The part of the question to Graph that asks for these properties.</summary>
    public static string Expand(IEnumerable<RawProperty> properties)
        => "singleValueExtendedProperties($filter=" + Uri.EscapeDataString(string.Join(" or ", properties.Select(p => $"id eq '{p.Id}'"))) + ")";

    /// <summary>The value of one property in an answer of Graph, or null.</summary>
    public static string? Find(JsonElement item, uint number, Guid? set = null)
        => All(item).Where(p => p.Property.Number == number && p.Property.Set == set).Select(p => p.Value).FirstOrDefault();

    /// <summary>Puts every property of an answer of Graph in the message.</summary>
    public static void Copy(JsonElement item, PstNames names, PstProperties into)
    {
        foreach (var (property, value) in All(item))
        {
            if (property.Set is null && OnlyRead.Contains(property.Number) || Value(property.Kind, value) is not { } stored)
            {
                continue;
            }

            into.Set(property.Set is { } set ? names.Tag(set, property.Number, stored.Type) : property.Number << 16 | stored.Type, stored);
        }
    }

    private static IEnumerable<(RawProperty Property, string Value)> All(JsonElement item)
    {
        foreach (var e in Json.Items(item, "singleValueExtendedProperties"))
        {
            if (Json.Text(e, "id") is { } id && Json.Text(e, "value") is { } value && Parse(id) is { } property)
            {
                yield return (property, value);
            }
        }
    }

    /// <summary>Graph writes the name back in its own way (small letters, no zeros in front), so it is taken apart.</summary>
    private static RawProperty? Parse(string id)
    {
        var parts = id.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (2 or 4) || !Kinds.ContainsKey(parts[0]))
        {
            return null;
        }

        var last = parts[^1];
        if (!last.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !uint.TryParse(last.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)
            || number > 0xFFFF)
        {
            return null;
        }

        if (parts.Length == 2)
        {
            return new RawProperty(parts[0], number);
        }

        return parts[2].Equals("Id", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(parts[1], out var set) ? new RawProperty(parts[0], number, set) : null;
    }

    private static PstValue? Value(string kind, string value)
    {
        const uint any = 0x00010000;
        var type = Kinds[kind];
        var one = new PstProperties();
        switch (type)
        {
            case PstType.String:
                one.Set(any | type, value);
                break;
            case PstType.Integer32 when int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number):
                one.Set(any | type, number);
                break;
            case PstType.Boolean when bool.TryParse(value, out var yes):
                one.Set(any | type, yes);
                break;
            case PstType.Time:
                one.Set(any | type, Json.Moment(value));
                break;
            case PstType.Binary:
                var data = new byte[value.Length];
                one.Set(any | type, Convert.TryFromBase64String(value, data, out var length) ? data[..length] : null);
                break;
        }

        return one.Find(any | type);
    }
}
