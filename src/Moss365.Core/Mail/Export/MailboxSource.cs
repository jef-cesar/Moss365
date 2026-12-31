using System.Text.Json;

namespace Moss365.Core.Mail.Export;

public enum MailboxFolderKind
{
    Mail,
    Calendar,
    Contacts,
}

/// <summary>A folder of a mailbox, with the folder it is in (null: at the top).</summary>
/// <param name="Count">How many items Graph says are in it, or null when it does not say.</param>
/// <param name="Hidden">Outlook does not show it; it only comes along when there is mail in it.</param>
/// <param name="Deleted">This is Deleted Items.</param>
public sealed record MailboxFolder(string Id, string Name, string? Parent, MailboxFolderKind Kind, int? Count = null, bool Hidden = false, bool Deleted = false);

/// <summary>An item of a folder, or the reason why this one could not be read.</summary>
public readonly record struct MailboxEntry(JsonElement Item, string? Problem = null);

/// <summary>A file that goes with an item. The content is there already for a small one; a link to a file in the cloud has none.</summary>
/// <param name="IsItem">A message, an appointment or a contact that was attached.</param>
public sealed record MailboxAttachment(string Id, OutlookAttachment File, bool HasContent, bool IsLink = false, bool IsItem = false);

/// <summary>What the export reads from. A failure of one item is a <see cref="MailboxItemException"/>; anything else stops the export.</summary>
public interface IMailboxSource
{
    /// <summary>What could not be asked for at all, for the result; null when everything could.</summary>
    string? Note => null;

    /// <summary>Every folder of the kinds that were asked for, each after the folder it is in.</summary>
    Task<IReadOnlyList<MailboxFolder>> FoldersAsync(IReadOnlyCollection<MailboxFolderKind> kinds, CancellationToken cancel);

    IAsyncEnumerable<MailboxEntry> ItemsAsync(MailboxFolder folder, CancellationToken cancel);

    /// <param name="small">The whole item is small, so the content may come along in one answer.</param>
    Task<IReadOnlyList<MailboxAttachment>> AttachmentsAsync(MailboxFolder folder, string item, bool small, CancellationToken cancel);

    /// <summary>The content of one attachment, with a name that fits it (an attached message is a file of its own).</summary>
    Task<OutlookAttachment> ContentAsync(MailboxFolder folder, string item, MailboxAttachment attachment, CancellationToken cancel);

    /// <summary>The occurrences of a series that were moved or changed.</summary>
    Task<IReadOnlyList<JsonElement>> ChangedAsync(string series, CancellationToken cancel);
}

/// <summary>One item or attachment could not be read; the export goes on without it and says so.</summary>
public sealed class MailboxItemException : Exception
{
    public MailboxItemException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
