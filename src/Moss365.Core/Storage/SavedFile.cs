using System.Security.Cryptography;
using Moss365.Core.Localization;

namespace Moss365.Core.Storage;

/// <summary>A file that was saved in a folder of choice (U38): its path, size and SHA-256.</summary>
public sealed record SavedFile(string Path, long Size, string Sha256)
{
    /// <summary>
    /// Writes a file under a name of its own in a folder of choice: first as ".part", then checked against the MD5 the
    /// source gives (when it gives one), and only then under its real name. Never overwrites a file, and never writes
    /// outside the folder. When it fails, nothing is left behind.
    /// </summary>
    public static async Task<SavedFile> WriteAsync(string folder, string name, string? md5, Func<Stream, CancellationToken, Task> write, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            throw new InvalidOperationException(Texts.T.Format("saved-file.no-folder", folder));
        }

        var target = Free(folder, SafeName(name));
        var part = target + ".part";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var check = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            long size;
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await using var counted = new HashedStream(file, sha, check);
                await write(counted, cancel);
                await counted.FlushAsync(cancel);
                size = counted.Written;
            }

            if (!string.IsNullOrEmpty(md5) && !SameHash(md5, check.GetHashAndReset()))
            {
                throw new InvalidOperationException(Texts.T.Format("saved-file.damaged", System.IO.Path.GetFileName(target)));
            }

            File.Move(part, target);
            return new SavedFile(target, size, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
        }
        catch
        {
            try
            {
                File.Delete(part);
            }
            catch (IOException)
            {
                // The first error says what went wrong
            }

            throw;
        }
    }

    /// <summary>Only the last part of a name, without characters Windows does not take in a file name.</summary>
    internal static string SafeName(string name)
    {
        var last = name.Split('/', '\\').LastOrDefault(p => p.Trim(' ', '.').Length > 0) ?? "export";
        var clean = new string(last.Select(c => c < ' ' || "<>:\"|?*".Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return clean.Length == 0 ? "export" : clean.Length > 150 ? clean[^150..] : clean;
    }

    private static string Free(string folder, string name)
    {
        var path = System.IO.Path.Combine(folder, name);
        for (var n = 2; File.Exists(path) || File.Exists(path + ".part"); n++)
        {
            path = System.IO.Path.Combine(folder, $"{System.IO.Path.GetFileNameWithoutExtension(name)} ({n}){System.IO.Path.GetExtension(name)}");
        }

        return path;
    }

    /// <summary>An MD5 as Google gives it: in hexadecimal (Vault) or in base64 (Cloud Storage).</summary>
    private static bool SameHash(string given, byte[] computed)
        => string.Equals(given, Convert.ToHexString(computed), StringComparison.OrdinalIgnoreCase) || given == Convert.ToBase64String(computed);

    /// <summary>Counts and hashes what goes through it; the file itself is closed by its owner.</summary>
    private sealed class HashedStream(Stream inner, IncrementalHash sha, IncrementalHash md5) : Stream
    {
        public long Written { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Written;
        public override long Position { get => Written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Take(buffer.AsSpan(offset, count));
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Take(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Take(ReadOnlySpan<byte> bytes)
        {
            sha.AppendData(bytes);
            md5.AppendData(bytes);
            Written += bytes.Length;
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
