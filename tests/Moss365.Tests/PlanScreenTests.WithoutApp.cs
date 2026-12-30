using Bunit;
using Moss365.Core.Changes;
using Moss365.Core.Permissions;
using Moss365.Core.Security;
using Moss365.UI.Pages;
using Xunit;

namespace Moss365.Tests;

/// <summary>U42 and U43: a tenant without an app registration on the screens.</summary>
public sealed partial class PlanScreenTests
{
    private sealed partial class FakeFactory
    {
        public SharedApp? Shared { get; set; }
    }

    [Fact]
    public void ChoosingPowerShellNeedsNoClientIdAndTurnsProfilesOff()
    {
        _factory.AppRoles = new[] { "Moss365.Beheerder", "Moss365.Instellingen" };
        _factory.Shared = new SharedApp(true, true, false, 0, new[] { "Directory.Read.All", "User.ReadWrite.All" });
        State.Settings.TenantId = SetupTestData.TenantId;
        State.Settings.ClientId = string.Empty;
        var cut = RenderComponent<Moss365.UI.Pages.Connections>();
        Assert.Contains("Client ID", cut.Markup, StringComparison.Ordinal);
        Assert.False(State.EffectiveSettings.GraphFilled);
        Assert.Empty(cut.FindAll("#onderdelen"));

        cut.Find("input[aria-label='Via PowerShell van Microsoft']").Change(true);

        Assert.Equal(MicrosoftSignIn.PowerShell, State.Settings.MicrosoftSignIn);
        Assert.False(State.SettingsChanged); // saved right away
        Assert.True(State.EffectiveSettings.GraphFilled);
        Assert.DoesNotContain("Client ID", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("zijn er geen profielen", cut.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("#onderdelen")); // the sign-in asks for the permissions of the parts that are on
        Assert.Contains(State.ChangeLog.Recent(5), r => r.ChangeAction == "MicrosoftSignIn" && r.Description.Contains("PowerShell", StringComparison.Ordinal));

        // Who may use Microsoft's shared app
        cut.FindAll("button").First(b => b.TextContent == "Nakijken wie deze app mag gebruiken").Click();
        cut.WaitForAssertion(() => Assert.Contains("staat open voor iedereen in de organisatie, met 2 rechten", cut.Find("#gedeelde-app").TextContent, StringComparison.Ordinal));
        Assert.Contains("Toewijzing vereist", cut.Find("#gedeelde-app").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAnAppRegistrationProfilesDoNotCountAndWithOneTheyDo()
    {
        State.Settings.TenantId = SetupTestData.TenantId;
        State.Settings.ClientId = SetupTestData.TenantId;
        State.Config.SetRoles(RolesMode.Required);
        _factory.AppRoles = Array.Empty<string>();
        Assert.False(State.Can(Permission.Manage));
        // Without the profile Settings nobody turns the profiles off this way
        Assert.Throws<InvalidOperationException>(() => State.SetMicrosoftSignIn(MicrosoftSignIn.PowerShell));

        State.Settings.MicrosoftSignIn = MicrosoftSignIn.MicrosoftClient;
        Assert.Equal(RolesMode.Off, State.RolesMode);
        Assert.True(State.Can(Permission.Manage));
        Assert.Null(State.ProfileMessage);

        State.Settings.MicrosoftSignIn = MicrosoftSignIn.AppRegistration;
        Assert.Equal(RolesMode.Required, State.RolesMode);
        Assert.False(State.Can(Permission.Manage));
    }

    [Fact]
    public void TheWizardSkipsTheAppRegistrationWhenThereIsNone()
    {
        State.Settings.TenantId = SetupTestData.TenantId;
        var cut = RenderComponent<SetUpTenant>();
        Assert.Contains("2. Aanmelden en nakijken", cut.Markup, StringComparison.Ordinal);
        cut.Find("input[aria-label='Met de app van Microsoft voor Graph PowerShell']").Change(true);
        Assert.DoesNotContain("2. Aanmelden en nakijken", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Nu aanmelden", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAppSaysToSignInInTheWindowOfMicrosoft()
    {
        var bar = RenderComponent<Moss365.UI.Components.SignInBar>();
        using var running = new CancellationTokenSource();
        State.SignInEvent.ShowWindow(running);
        bar.WaitForAssertion(() => Assert.Contains("Meld je aan in het venster van Microsoft", bar.Markup, StringComparison.Ordinal));
        bar.Find("button").Click();
        Assert.True(running.IsCancellationRequested);
        State.SignInEvent.Done();
        bar.WaitForAssertion(() => Assert.DoesNotContain("venster van Microsoft", bar.Markup, StringComparison.Ordinal));
    }
}
