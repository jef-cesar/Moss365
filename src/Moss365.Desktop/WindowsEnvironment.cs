using System.Diagnostics;
using System.IO;
using Moss365.UI.Services;

namespace Moss365.Desktop;

/// <summary>The folders of the app on Windows; exports go to Documents\Moss365.</summary>
public sealed class WindowsEnvironment : IAppEnvironment
{
    private static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moss365");

    /// <summary>The folder of a previous installation that was migrated at this start, or null.</summary>
    public static string? MigratedOf { get; } = MigrateOldInstallation();

    private static string? MigrateOldInstallation()
    {
        try
        {
            return Moss365.Core.Storage.OldInstallation.MigrateIfNeeded(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Local);
        }
        catch (Exception)
        {
            return null; // Migrating is a convenience; if it fails, the app simply starts empty
        }
    }

    public WindowsEnvironment()
    {
        _ = MigratedOf;
    }

    public string Root => Local;

    /// <summary>Reading without a window (R18): the task in the Windows Task Scheduler.</summary>
    public IUnattendedScheduler? Scheduler { get; } = new WindowsTaskScheduler();

    public string ConfigDefaultPath { get; } = DefaultConfig();

    public string ExportFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Moss365");

    /// <summary>
    /// The bundled organisatie.json next to the exe; if it is missing (e.g. Moss365.exe started straight from the zip),
    /// the copy inside the exe, unpacked in the temporary folder.
    /// </summary>
    private static string DefaultConfig()
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory, "config", "organisatie.json");
        if (File.Exists(besideExe))
        {
            return besideExe;
        }

        try
        {
            using var source = typeof(WindowsEnvironment).Assembly.GetManifestResourceStream("organisatie.json");
            if (source is null)
            {
                return besideExe;
            }

            var temp = Path.Combine(Path.GetTempPath(), "Moss365");
            Directory.CreateDirectory(temp);
            var copy = Path.Combine(temp, "organisatie-meegeleverd.json");
            using (var target = File.Create(copy))
            {
                source.CopyTo(target);
            }

            return copy;
        }
        catch (Exception)
        {
            return besideExe;
        }
    }

    public bool CanChooseFolder => true;

    public string? ChooseFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public bool CanChooseFile => true;

    /// <summary>The window "Save as" (R22). A file that exists is refused here already: Moss365 never overwrites one.</summary>
    public string? ChooseNewFile(string title, string name)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = title,
            FileName = name,
            DefaultExt = ".pst",
            AddExtension = true,
            OverwritePrompt = false,
            Filter = "Outlook (*.pst)|*.pst",
        };
        dialog.FileOk += (_, e) =>
        {
            if (Moss365.Core.Changes.MailboxExportPlans.PathProblem(dialog.FileName) is { } problem)
            {
                System.Windows.MessageBox.Show(problem, "Moss365", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                e.Cancel = true;
            }
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public IDisposable StayAwake() => new Awake();

    /// <summary>Windows does not go to sleep by itself while this exists (the screen may). It holds for a thread, so it has
    /// one of its own.</summary>
    private sealed class Awake : IDisposable
    {
        private const uint Continuous = 0x80000000;
        private const uint SystemRequired = 0x00000001;
        private readonly ManualResetEventSlim _done = new();

        public Awake() => new Thread(() =>
        {
            _ = SetThreadExecutionState(Continuous | SystemRequired);
            _done.Wait();
            _ = SetThreadExecutionState(Continuous);
        }) { IsBackground = true, Name = "Moss365 StayAwake" }.Start();

        public void Dispose() => _done.Set();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
    }

    public void ShowFile(string path)
    {
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        }
        else if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
        }
    }
}
