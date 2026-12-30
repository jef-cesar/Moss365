namespace Moss365.Connections;

/// <summary>Puts a script that is embedded in the app in the work folder, where PowerShell can start it.</summary>
internal static class EmbeddedScript
{
    private static readonly SemaphoreSlim One = new(1, 1);

    /// <summary>
    /// Writes the script only when what is there differs, and never twice at the same time: two actions can start
    /// together, and a process of another tenant can be reading the same file.
    /// </summary>
    public static async Task<string> PlaceAsync(string name, string folder, CancellationToken cancel)
    {
        await using var source = typeof(EmbeddedScript).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
        using var memory = new MemoryStream();
        await source.CopyToAsync(memory, cancel);
        var content = memory.ToArray();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        await One.WaitAsync(cancel);
        try
        {
            if (!File.Exists(path) || !(await File.ReadAllBytesAsync(path, cancel)).AsSpan().SequenceEqual(content))
            {
                await File.WriteAllBytesAsync(path, content, cancel);
            }
        }
        finally
        {
            One.Release();
        }

        return path;
    }
}
