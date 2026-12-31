using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Moss365.Core.Devices;
using Moss365.Core.Localization;
using Moss365.Core.Pst;

namespace Moss365.Core.Mail.Export;

/// <summary>A file of the export, with the hash that shows later that nothing changed in it.</summary>
public sealed record SavedMailboxFile(string Path, long Size, string Sha256);

/// <summary>What is in the file, and what is not. No subjects or names of messages: only counts and the reason.</summary>
public sealed class MailboxExportResult
{
    public List<SavedMailboxFile> Files { get; } = new();
    public int Folders { get; internal set; }
    public int Messages { get; internal set; }
    public int Appointments { get; internal set; }
    public int Contacts { get; internal set; }
    public int Attachments { get; internal set; }

    /// <summary>Attachments that are a link to a file in the cloud; the link is in the text of the message.</summary>
    public int Links { get; internal set; }

    /// <summary>Items that could not be read, and attachments that could not be read (their message is there).</summary>
    public int FailedItems { get; internal set; }
    public int FailedAttachments { get; internal set; }

    /// <summary>What Graph did not give for any item, or null.</summary>
    public string? Note { get; internal set; }

    /// <summary>The first reasons, each once.</summary>
    public List<string> Problems { get; } = new();

    public int Items => Messages + Appointments + Contacts;
    public bool Complete => FailedItems + FailedAttachments == 0;

    internal void Problem(string text)
    {
        if (Problems.Count < 5 && !Problems.Contains(text))
        {
            Problems.Add(text);
        }
    }

    /// <summary>In one text, for the result of the plan and the change log.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { Texts.T.Format("mailbox-export.done", Messages, Appointments, Contacts, Attachments, DeviceAnalysis.Size(Files.Sum(f => f.Size))) };
            if (Files.Count > 1)
            {
                parts.Add(Texts.T.Format("mailbox-export.done.files", Files.Count));
            }

            if (Links > 0)
            {
                parts.Add(Texts.T.Format("mailbox-export.done.links", Links));
            }

            if (!Complete)
            {
                parts.Add(Texts.T.Format("mailbox-export.done.failed", FailedItems, FailedAttachments, string.Join(" ", Problems)));
            }

            if (Note is not null)
            {
                parts.Add(Note);
            }

            return string.Join(" ", parts);
        }
    }
}

/// <summary>
/// Saves a mailbox as an Outlook data file (R22): every folder with its messages, the calendars and the contacts. The file
/// is only there under its own name when it is complete; when it stops halfway nothing is left behind. An item that
/// cannot be read is skipped and counted. A very large mailbox goes on in a next file, because Outlook opens files up to
/// 50 GB.
/// </summary>
public sealed class MailboxSaver
{
    /// <summary>Attachments of a message up to this size are read in one go, a few messages at the same time.</summary>
    internal const long Small = 4 * 1024 * 1024;

    /// <summary>Exchange lets one app read a mailbox with four questions at a time.</summary>
    private const int Ahead = 4;

    /// <summary>So many failures one after the other is not a broken item but a connection that is gone.</summary>
    private const int TooMany = 20;

    /// <summary>So much stays free on the disk: Windows and the other programs also need some.</summary>
    internal const long KeepFree = 1L << 30;

    private readonly IMailboxSource _source;
    private readonly string _path;
    private readonly string _name;
    private readonly long _largest;
    private readonly IProgress<string>? _progress;
    private readonly Func<string, long?> _free;
    private readonly Dictionary<string, MailboxFolder> _folders = new();
    private readonly List<string> _written = new();
    private readonly List<string> _moved = new();
    private readonly MailboxExportResult _result = new();
    private readonly Dictionary<string, uint> _numbers = new();
    private FileStream? _stream;
    private PstFile? _file;
    private OutlookItems? _items;
    private int _expected;
    private int _seen;
    private int _failedInARow;
    private long _reported;
    private long? _checked;

    /// <param name="path">The file that was chosen; it may not be there yet.</param>
    /// <param name="name">What Outlook shows as the name of the data file.</param>
    /// <param name="free">How much is free where the file goes; null when that is not known.</param>
    public MailboxSaver(IMailboxSource source, string path, string name, IProgress<string>? progress = null, long largest = 45L << 30, Func<string, long?>? free = null)
    {
        _free = free ?? Free;
        _source = source;
        _path = path;
        _name = name;
        _progress = progress;
        _largest = largest;
    }

    /// <summary>What is free on a disk of this PC; a folder on the network does not tell.</summary>
    private static long? Free(string path)
    {
        try
        {
            return OperatingSystem.IsWindows() && Path.GetPathRoot(path) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Stops before the disk is full; asked every few seconds.</summary>
    private void CheckDisk()
    {
        var now = Environment.TickCount64;
        if (_checked is { } before && now - before < 3000)
        {
            return;
        }

        _checked = now;
        if (_free(_path) is { } left && left < KeepFree)
        {
            throw new IOException(Texts.T.Format("mailbox-export.disk-full", DeviceAnalysis.Size(left)));
        }
    }

    /// <summary>The name of a next file: "Name (2).pst".</summary>
    public static string PathOf(string path, int number) => number == 1
        ? path
        : Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
            $"{Path.GetFileNameWithoutExtension(path)} ({number.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(path)}");

    /// <summary>What a file is called until it is complete.</summary>
    public static string Unfinished(string path) => path + ".part";

    public async Task<MailboxExportResult> RunAsync(IReadOnlyCollection<MailboxFolderKind> kinds, CancellationToken cancel)
    {
        try
        {
            var folders = await _source.FoldersAsync(kinds, cancel);
            foreach (var f in folders)
            {
                _folders[f.Id] = f;
            }

            _expected = folders.Sum(f => f.Count ?? 0);
            CheckDisk();
            Open();
            foreach (var f in folders.Where(f => !f.Hidden))
            {
                Number(f);
            }

            foreach (var f in folders)
            {
                cancel.ThrowIfCancellationRequested();
                await FolderAsync(f, cancel);
            }

            _result.Note = _source.Note;
            Close();
            await CompleteAsync(cancel);
            return _result;
        }
        catch
        {
            _stream?.Dispose();
            foreach (var file in _written.Select(Unfinished).Concat(_moved))
            {
                File.Delete(file);
            }

            throw;
        }
    }

    // ------------------------------------------------------------------ files

    private void Open()
    {
        var path = PathOf(_path, _written.Count + 1);
        if (new[] { path, Unfinished(path) }.FirstOrDefault(File.Exists) is { } there)
        {
            throw new IOException(Texts.T.Format("mailbox-export.exists", Path.GetFileName(there)));
        }

        _stream = new FileStream(Unfinished(path), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20);
        _written.Add(path);
        var deleted = _folders.Values.FirstOrDefault(f => f.Deleted);
        _numbers.Clear();
        _file = new PstFile(_stream, _written.Count == 1 ? _name : $"{_name} ({_written.Count.ToString(CultureInfo.InvariantCulture)})", _name,
            deleted?.Name ?? "Deleted Items");
        if (deleted is not null)
        {
            _numbers[deleted.Id] = _file.DeletedItems;
        }

        _items = new OutlookItems(_file);
    }

    private void Close()
    {
        _file!.Finish();
        _stream!.Flush(flushToDisk: true);
        _stream.Dispose();
        _stream = null;
    }

    /// <summary>The folder in the file that is written now, with the folders above it.</summary>
    private uint Number(MailboxFolder folder)
    {
        if (_numbers.TryGetValue(folder.Id, out var number))
        {
            return number;
        }

        var above = folder.Parent is { } p && _folders.TryGetValue(p, out var parent) ? Number(parent) : _file!.TopFolder;
        return _numbers[folder.Id] = _file!.AddFolder(above, folder.Name, folder.Kind switch
        {
            MailboxFolderKind.Calendar => "IPF.Appointment",
            MailboxFolderKind.Contacts => "IPF.Contact",
            _ => "IPF.Note",
        });
    }

    /// <summary>The hash of every file, and only then their own names.</summary>
    private async Task CompleteAsync(CancellationToken cancel)
    {
        foreach (var path in _written)
        {
            _progress?.Report(Texts.T.Format("mailbox-export.checking", Path.GetFileName(path)));
            await using var file = new FileStream(Unfinished(path), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancel)).ToLowerInvariant();
            _result.Files.Add(new SavedMailboxFile(path, file.Length, hash));
        }

        foreach (var path in _written)
        {
            File.Move(Unfinished(path), path, overwrite: false);
            _moved.Add(path);
        }
    }

    // ------------------------------------------------------------------ folders and items

    private sealed record Ready(JsonElement Item, IReadOnlyList<OutlookAttachment> Attachments, IReadOnlyList<Ready> Changed)
    {
        public bool WithoutChanged { get; init; }
        public int Links { get; init; }
        public int Failed { get; init; }
        public string? Problem { get; init; }
        public bool Large { get; init; }
    }

    private async Task FolderAsync(MailboxFolder folder, CancellationToken cancel)
    {
        Report(folder, always: true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var ahead = new Queue<Task<Ready>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var written = 0;
        try
        {
            await foreach (var entry in _source.ItemsAsync(folder, cancel))
            {
                if (entry.Problem is { } problem)
                {
                    _seen++;
                    _result.FailedItems++;
                    Failed(problem);
                    continue;
                }

                // A page shifts when mail comes in while reading: nothing is written twice
                if (Json.Text(entry.Item, "id") is not { } id || !seen.Add(id) || folder.Hidden && !OutlookItems.IsMail(entry.Item))
                {
                    continue;
                }

                ahead.Enqueue(PrepareAsync(folder, id, entry.Item, stop.Token));
                if (ahead.Count >= Ahead)
                {
                    written += await WriteAsync(folder, await ahead.Dequeue(), cancel);
                }
            }

            while (ahead.Count > 0)
            {
                written += await WriteAsync(folder, await ahead.Dequeue(), cancel);
            }
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(ahead.Select(t => t.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)));
        }

        if (!folder.Hidden || written > 0)
        {
            _result.Folders++;
        }

        if (_numbers.TryGetValue(folder.Id, out var number))
        {
            _file!.CloseFolder(number);
        }
    }

    /// <summary>Everything a small item needs, so that several can be read at the same time; the attachments of a large
    /// one wait until it is its turn, so that they are in memory one by one.</summary>
    private async Task<Ready> PrepareAsync(MailboxFolder folder, string id, JsonElement item, CancellationToken cancel)
    {
        if (OutlookItems.SizeOf(item) > Small)
        {
            return new Ready(item, Array.Empty<OutlookAttachment>(), Array.Empty<Ready>()) { Large = true };
        }

        var ready = await AttachmentsAsync(folder, id, item, small: true, cancel);
        return folder.Kind == MailboxFolderKind.Calendar ? await SeriesAsync(folder, id, ready, cancel) : ready;
    }

    private async Task<Ready> SeriesAsync(MailboxFolder folder, string id, Ready ready, CancellationToken cancel)
    {
        if (!OutlookItems.IsSeries(ready.Item) || OutlookItems.Pattern(ready.Item) is not { } pattern || OutlookSeries.Changed(pattern) is not > 0)
        {
            return ready;
        }

        try
        {
            var changed = new List<Ready>();
            foreach (var e in await _source.ChangedAsync(id, cancel))
            {
                changed.Add(await AttachmentsAsync(folder, Json.Text(e, "id") ?? string.Empty, e, OutlookItems.SizeOf(e) <= Small, cancel));
            }

            // Only when they are all here the pattern goes without them
            return changed.Count >= OutlookSeries.Changed(pattern) ? ready with { Changed = changed, WithoutChanged = true } : ready;
        }
        catch (MailboxItemException)
        {
            // The pattern itself still says when they are and what they are called
            return ready;
        }
    }

    private async Task<Ready> AttachmentsAsync(MailboxFolder folder, string id, JsonElement item, bool small, CancellationToken cancel)
    {
        var ready = new Ready(item, Array.Empty<OutlookAttachment>(), Array.Empty<Ready>());
        if (folder.Kind == MailboxFolderKind.Contacts || !OutlookItems.AsksAttachments(item))
        {
            return ready;
        }

        var files = new List<OutlookAttachment>();
        int links = 0, failed = 0;
        string? problem = null;
        try
        {
            foreach (var a in await _source.AttachmentsAsync(folder, id, small, cancel))
            {
                if (a.IsLink)
                {
                    links++;
                    continue;
                }

                try
                {
                    files.Add(a.HasContent ? a.File : await _source.ContentAsync(folder, id, a, cancel));
                }
                catch (MailboxItemException ex)
                {
                    failed++;
                    problem = ex.Message;
                }
            }
        }
        catch (MailboxItemException ex)
        {
            failed++;
            problem = ex.Message;
        }

        return ready with { Attachments = files.Select(a => a with { Inline = OutlookItems.IsShown(item, a) }).ToList(), Links = links, Failed = failed, Problem = problem };
    }

    private async Task<int> WriteAsync(MailboxFolder folder, Ready ready, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (ready.Large)
        {
            var id = Json.Text(ready.Item, "id")!;
            ready = await AttachmentsAsync(folder, id, ready.Item, small: false, cancel);
            if (folder.Kind == MailboxFolderKind.Calendar)
            {
                ready = await SeriesAsync(folder, id, ready, cancel);
            }
        }

        CheckDisk();
        if (_file!.Length > _largest)
        {
            Close();
            Open();
        }

        var count = Add(folder, ready);
        foreach (var changed in ready.Changed)
        {
            count += Add(folder, changed);
        }

        _seen++;
        Report(folder);
        return count;
    }

    private int Add(MailboxFolder folder, Ready ready)
    {
        if (ready.Failed > 0)
        {
            _result.FailedAttachments += ready.Failed;
            Failed(ready.Problem!);
        }
        else
        {
            _failedInARow = 0;
        }

        _result.Links += ready.Links;
        _result.Attachments += ready.Attachments.Count(a => !a.Inline);
        var number = Number(folder);
        switch (folder.Kind)
        {
            case MailboxFolderKind.Calendar:
                _file!.Add(number, _items!.Event(ready.Item, ready.Attachments, ready.WithoutChanged));
                _result.Appointments++;
                break;
            case MailboxFolderKind.Contacts:
                _file!.Add(number, _items!.Contact(ready.Item));
                _result.Contacts++;
                break;
            default:
                _file!.Add(number, _items!.Message(ready.Item, ready.Attachments));
                _result.Messages++;
                break;
        }

        return 1;
    }

    private void Failed(string problem)
    {
        _result.Problem(problem);
        if (++_failedInARow >= TooMany)
        {
            throw new IOException(Texts.T.Format("mailbox-export.too-many", TooMany, problem));
        }
    }

    /// <summary>At most a few times per second: the screen cannot keep up with every message.</summary>
    private void Report(MailboxFolder folder, bool always = false)
    {
        if (_progress is null || !always && Environment.TickCount64 - _reported < 400)
        {
            return;
        }

        _reported = Environment.TickCount64;
        _progress.Report(Texts.T.Format("mailbox-export.progress", folder.Name, _seen, Math.Max(_expected, _seen), DeviceAnalysis.Size(_file?.Length ?? 0)));
    }
}
