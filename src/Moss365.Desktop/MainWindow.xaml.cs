using System.Windows;
using Moss365.Core.Changes;
using Moss365.UI.Services;
using Moss365.Connections;
using Microsoft.Extensions.DependencyInjection;

namespace Moss365.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        var environment = new WindowsEnvironment();

        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddSingleton<IAppEnvironment>(environment);

        // One state per tenant, each with its own connections, tokens and sign-in (R3); the screens get the open tenant.
        // Switching reloads the page, which gives the screens a new scope with the other tenant.
        var hub = new TenantHub(environment, (tenant, key) =>
        {
            var signIn = new SignInStatus();
            return new ManagementState(environment, new ConnectionFactory(signIn), signIn, tenant, key);
        }, new Moss365.Connections.Check.WindowsKeyProtector());
        if (!UnlockAtStart(hub))
        {
            hub.Dispose();
            Loaded += (_, _) => Close();
            return;
        }

        // The language of the interface (R15): the choice of this Windows user, else the Windows display language, else English
        Moss365.UI.Pages.LanguagePage.System = System.Globalization.CultureInfo.CurrentUICulture;
        UiText.Start(hub.App, Moss365.UI.Pages.LanguagePage.System);

        App.LogError = ex =>
        {
            var current = hub.CurrentTenant.Id;
            hub.Opened.FirstOrDefault(s => s.Tenant.Id == current)?.Log.Error("Onverwachte fout {Plaats}", UnexpectedError.ForLog(ex));
        };
        services.AddSingleton(hub);
        services.AddSingleton(new AppUpdates(new Moss365.Connections.Updates.VelopackUpdater(), hub));
        services.AddScoped(sp => sp.GetRequiredService<TenantHub>().Current);
        var provider = services.BuildServiceProvider();
        Resources.Add("services", provider);

        InitializeComponent();
        Closing += (_, e) => e.Cancel = !_mayClose && !CanClose(hub);
        Closed += (_, _) => hub.Dispose();
    }

    /// <summary>
    /// An encrypted tenant with a password (or whose key Windows cannot open) asks for its password or recovery key
    /// before the screens start. Cancel opens another tenant that needs nothing, if there is one.
    /// </summary>
    private static bool UnlockAtStart(TenantHub hub)
    {
        var tenant = hub.CurrentTenant;
        while (hub.NeedsUnlock(tenant))
        {
            var method = hub.Encryption(tenant.Id)?.Method;
            var secret = UnlockDialog.Ask(tenant.Name, method == Moss365.Core.Storage.EncryptionMethod.Password);
            if (secret is null)
            {
                if (hub.FirstOpenable() is { } other)
                {
                    hub.Switch(other.Id);
                    return true;
                }

                return false;
            }

            if (!hub.Unlock(tenant.Id, secret))
            {
                MessageBox.Show("Dat wachtwoord of die herstelsleutel past niet.", "Moss365", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        return true;
    }

    private bool _mayClose;
    private bool _stopping;

    /// <summary>Stops the saving of a mailbox (R22) and closes once its plan took the access away again.</summary>
    private async Task StopAndCloseAsync(TenantHub hub, IReadOnlyList<ManagementState> saving)
    {
        _stopping = true;
        IsEnabled = false;
        foreach (var s in saving)
        {
            s.StopSaving();
        }

        // Exchange can take a while; what is left then is shown at the next start
        var done = Task.WhenAll(saving.Select(s => s.Saving?.Done ?? Task.CompletedTask));
        await Task.WhenAny(done, Task.Delay(TimeSpan.FromMinutes(3)));
        _stopping = false;
        IsEnabled = true;
        if (!done.IsCompleted || CanClose(hub))
        {
            _mayClose = true;
            Close();
        }
    }

    /// <summary>If something is still open in any tenant (not saved, plan ready, form filled in), ask first.</summary>
    private bool CanClose(TenantHub hub)
    {
        if (_stopping)
        {
            return false;
        }

        if (hub.Opened.Where(s => s.Saving is { Busy: true }).ToList() is { Count: > 0 } saving)
        {
            var question = Moss365.Core.Localization.Texts.T.Format("mailbox-export.close", string.Join(", ", saving.Select(s => s.Saving!.Name)));
            if (MessageBox.Show(this, question, "Moss365", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                _ = StopAndCloseAsync(hub, saving);
            }

            return false;
        }

        var open = hub.Opened.SelectMany(s => s.Pending.Everything.Select(i => i with { Screen = $"{s.Tenant.Name}: {(i.Screen.Length > 0 ? i.Screen : i.FilePath)}" })).ToList();
        if (open.Count == 0)
        {
            return true;
        }

        var list = string.Join(Environment.NewLine, open.Select(i => $"- {(i.Screen.Length > 0 ? i.Screen : i.FilePath)}: {i.Text}"));
        return MessageBox.Show(this, $"Er staat nog iets open:{Environment.NewLine}{list}{Environment.NewLine}{Environment.NewLine}Toch sluiten? Wat niet bewaard is, gaat verloren.",
            "Moss365", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
