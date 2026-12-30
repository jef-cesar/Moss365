using Moss365.Core.Changes;
using Moss365.Core.Localization;
using Moss365.Core.Permissions;
using Moss365.Core.Security;
using Moss365.Core.Storage;

namespace Moss365.UI.Services;

/// <summary>How this tenant signs in to Microsoft 365 (U42): an own app registration, or an app of Microsoft.</summary>
public sealed partial class ManagementState
{
    /// <summary>What Microsoft's shared app allows in this tenant, as last checked here; null = not checked.</summary>
    public SharedApp? SharedApp { get; private set; }

    /// <summary>Chooses how the tenant signs in (role Settings); saved right away and in the change log, because without an
    /// app registration there are no profiles (U43).</summary>
    public void SetMicrosoftSignIn(MicrosoftSignIn mode)
    {
        if (IsHistoric || !Can(Permission.Settings))
        {
            throw new InvalidOperationException(Texts.T["microsoft-signin.not-allowed"]);
        }

        var before = Settings.MicrosoftSignIn;
        if (before == mode)
        {
            return;
        }

        var user = User;
        Settings.MicrosoftSignIn = mode;
        // The kept sign-in belongs to the app that signed in
        Settings.TokenCache?.Clear();
        SharedApp = null;
        SaveSettings();
        ChangeLog.Write(new LogEntry(DateTimeOffset.Now, user, Texts.T["microsoft-signin.title"], "Moss365", "MicrosoftSignIn", Tenant.Id, Tenant.Name,
            Texts.T.Format("microsoft-signin.log", Texts.T[$"microsoft-signin.{mode}"]), new Dictionary<string, string> { ["aanmelden"] = mode.ToString() },
            nameof(ResultStatus.Succeeded), string.Empty, Previous: new Dictionary<string, string> { ["aanmelden"] = before.ToString() }));
        Changed?.Invoke();
    }

    /// <summary>Who is signed in to Microsoft 365 now, or null.</summary>
    public string? MicrosoftSignedInAs => Graph()?.SignedInAs;

    /// <summary>Signs in to Microsoft 365; an error, or null.</summary>
    public async Task<string?> SignInMicrosoftAsync(CancellationToken cancel = default)
    {
        if (Graph() is not { } graph)
        {
            return Texts.T["code.security-card.fill-in-the-entra-details"];
        }

        try
        {
            await graph.SignInAsync(cancel);
            Changed?.Invoke();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    /// <summary>Checks who may use Microsoft's shared app in this tenant, and with which permissions; an error, or null.</summary>
    public async Task<string?> CheckSharedAppAsync(CancellationToken cancel = default)
    {
        if (Graph() is not { } graph)
        {
            return Texts.T["code.security-card.fill-in-the-entra-details"];
        }

        try
        {
            SharedApp = await graph.ReadSharedAppAsync(cancel);
            Changed?.Invoke();
            return SharedApp is null ? Texts.T["shared-app.unknown"] : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }
}
