namespace Moss365.Connections.Google;

/// <summary>
/// Where the Google Cloud CLI is on this PC. A program keeps the PATH it had when it started, so gcloud installed while
/// Moss365 is open was only found after a restart: this also reads the PATH as Windows has it now (of the user and of the
/// PC) and looks in the folders where Google's installer puts it.
/// </summary>
internal static class GcloudLocator
{
    private static readonly string Bin = Path.Combine("google-cloud-sdk", "bin");

    public static string FileName => OperatingSystem.IsWindows() ? "gcloud.cmd" : "gcloud";

    /// <summary>The full path of gcloud, or null when it is not on this PC.</summary>
    public static string? Find() => Find(Folders(Environment.GetEnvironmentVariable, Environment.GetFolderPath), FileName);

    internal static string? Find(IEnumerable<string> folders, string fileName)
        => folders.Select(f => Path.Combine(f, fileName)).FirstOrDefault(File.Exists);

    /// <summary>The folders to look in, in order. Only full paths: a program in the current folder is never started.</summary>
    internal static IEnumerable<string> Folders(Func<string, EnvironmentVariableTarget, string?> variable, Func<Environment.SpecialFolder, string> folder)
    {
        // Outside Windows the user and the machine have no PATH of their own
        var paths = new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(t => (variable("PATH", t) ?? string.Empty).Split(Path.PathSeparator))
            .Select(p => p.Trim().Trim('"'));
        var installed = new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(folder).Where(f => f.Length > 0).Select(f => Path.Combine(f, "Google", "Cloud SDK", Bin));
        var home = folder(Environment.SpecialFolder.UserProfile);
        return paths.Concat(installed).Concat(home.Length > 0 ? new[] { Path.Combine(home, Bin) } : Array.Empty<string>())
            .Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
