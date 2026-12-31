using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Moss365.Core.Pst;

namespace Moss365.Core.Mail.Export;

/// <summary>Someone in a message, an appointment or a contact, in the form Outlook keeps it ([MS-OXCDATA] 2.2.5: an
/// address that stands on its own, without an address book).</summary>
public sealed record OutlookPerson(string Name, string Address)
{
    public const int To = 1;
    public const int Cc = 2;
    public const int Bcc = 3;

    private static readonly byte[] OneOff =
    {
        0x81, 0x2B, 0x1F, 0xA4, 0xBE, 0xA3, 0x10, 0x19, 0x9D, 0x6E, 0x00, 0xDD, 0x01, 0x0F, 0x54, 0x02,
    };

    /// <summary>An address inside Exchange (a colleague who is gone often only has that one) or an e-mail address.</summary>
    public string Type => Address.StartsWith("/O=", StringComparison.OrdinalIgnoreCase) ? "EX" : "SMTP";

    public string? Smtp => Type == "SMTP" && Address.Contains('@') ? Address : null;

    public byte[] SearchKey => Encoding.ASCII.GetBytes($"{Type}:{Address}".ToUpperInvariant() + "\0");

    public byte[] EntryId
    {
        get
        {
            var texts = Encoding.Unicode.GetBytes($"{Clean(Name)}\0{Type}\0{Clean(Address)}\0");
            var id = new byte[24 + texts.Length];
            OneOff.CopyTo(id, 4);
            BinaryPrimitives.WriteUInt16LittleEndian(id.AsSpan(22), 0x9001); // Unicode, without Outlook's own rich text
            texts.CopyTo(id, 24);
            return id;
        }
    }

    private static string Clean(string text) => text.Replace("\0", string.Empty);

    /// <summary>A row in the list of recipients.</summary>
    public PstProperties AsRecipient(int type) => new PstProperties()
        .Set(PstTag.RecipientType, type).Set(PstTag.Responsibility, true).Set(PstTag.ObjectType, 6).Set(PstTag.DisplayType, 0)
        .Set(PstTag.DisplayName, Name).Set(PstTag.RecipientDisplayName, Name).Set(PstTag.SevenBitName, Name)
        .Set(PstTag.AddressType, Type).Set(PstTag.EmailAddress, Address).Set(PstTag.SmtpAddress, Smtp)
        .Set(PstTag.EntryId, EntryId).Set(PstTag.SearchKey, SearchKey).Set(PstTag.SendRichInfo, false).Set(PstTag.RecipientFlags, 1);

    /// <summary>Graph's <c>{ "emailAddress": { "name", "address" } }</c>; null when there is nobody in it.</summary>
    public static OutlookPerson? Of(JsonElement recipient)
        => recipient.ValueKind == JsonValueKind.Object && recipient.TryGetProperty("emailAddress", out var e) ? OfAddress(e) : null;

    /// <summary>Graph's <c>{ "name", "address" }</c>.</summary>
    public static OutlookPerson? OfAddress(JsonElement address)
    {
        if (address.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var mail = Json.Text(address, "address") ?? string.Empty;
        var name = Json.Text(address, "name") ?? string.Empty;
        return mail.Length + name.Length == 0 ? null : new OutlookPerson(name.Length > 0 ? name : mail, mail);
    }

    public static IReadOnlyList<OutlookPerson> List(JsonElement item, string field)
        => Json.Items(item, field).Select(Of).OfType<OutlookPerson>().ToList();

    /// <summary>The names as Outlook shows them in a list.</summary>
    public static string Names(IEnumerable<OutlookPerson> people) => string.Join("; ", people.Select(p => p.Name));

    /// <summary>Several people in one value ([MS-OXCDATA] 2.3.3).</summary>
    public static byte[] Entries(IReadOnlyList<OutlookPerson> people)
    {
        var list = new MemoryStream();
        list.Write(new byte[8]);
        foreach (var id in people.Select(p => p.EntryId))
        {
            list.Write(BitConverter.GetBytes(id.Length));
            list.Write(id);
            list.Write(new byte[(4 - id.Length % 4) % 4]);
        }

        var data = list.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(data, people.Count);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), data.Length - 8);
        return data;
    }
}

/// <summary>Reading what Graph answers: a field that is missing or empty is null.</summary>
internal static class Json
{
    public static string? Text(JsonElement e, string field)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text ? text : null;

    public static bool Yes(JsonElement e, string field)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.True;

    public static long Number(JsonElement e, string field)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    public static DateTimeOffset? Time(JsonElement e, string field) => Moment(Text(e, field));

    /// <summary>Graph's <c>{ "dateTime", "timeZone" }</c>; asked in UTC everywhere, so the zone is not looked at.</summary>
    public static DateTimeOffset? Zoned(JsonElement e, string field) => Moment(Text(Object(e, field), "dateTime"));

    public static DateTimeOffset? Moment(string? text)
        => DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    public static JsonElement Object(JsonElement e, string field)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    public static IEnumerable<JsonElement> Items(JsonElement e, string field)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    public static IReadOnlyList<string> Texts(JsonElement e, string field)
        => Items(e, field).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty).Where(v => v.Length > 0).ToList();
}
