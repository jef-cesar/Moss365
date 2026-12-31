using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moss365.Core.Changes;
using Moss365.Core.Setup;
using Moss365.UI.Components;
using Moss365.UI.Pages;
using Moss365.UI.Services;
using Xunit;

namespace Moss365.Tests;

/// <summary>R22, U45: the window Save as, the plan, how far it is on every page, stopping, and what waits for it.</summary>
public sealed partial class PlanScreenTests
{
    /// <summary>A tenant with the part on, and a window Save as that answers with <paramref name="saveAs"/>.</summary>
    private (ManagementState State, FakeFactory Factory, Bunit.TestContext Context, string Folder) PstTenant(string name, Func<string, string?>? saveAs = null, bool part = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_base, name)).FullName;
        var environment = new FixedEnvironment(Path.Combine(_base, "Inventaris"), Path.Combine(_base, "standaard.json"), Path.Combine(folder, "eigen.json"),
            Scripts: Path.Combine(_base, "scripts-ingebouwd")) { SaveAs = saveAs };
        var factory = new FakeFactory();
        var state = new ManagementState(environment, factory);
        state.Settings.AdServer = "dc.test.internal";
        state.Settings.TenantId = "tenant";
        state.Settings.ClientId = "client";
        state.SaveSettings();
        if (part)
        {
            state.Config.PermissionParts = new List<string> { PermissionParts.MailboxExport };
        }

        var context = new Bunit.TestContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IAppEnvironment>(environment);
        context.Services.AddSingleton<IConnectionFactory>(factory);
        context.Services.AddSingleton(state);
        return (state, factory, context, folder);
    }

    private static AngleSharp.Dom.IElement Starting(IRenderedFragment cut, string text)
        => cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(text, StringComparison.Ordinal));

    [Fact]
    public async Task AMailboxIsSavedWhereTheWindowSaysAndOnEveryPageYouSeeHowFarItIs()
    {
        string? asked = null, chosen = null;
        var (state, f, ctx, folder) = PstTenant("pst-a", name => { asked = name; return chosen; });
        using var _ = ctx;
        using var __ = state;
        var cas = state.Data.Persons.Single(p => p.Ad?.SamAccountName == "cas.vos");
        var page = ctx.RenderComponent<UserDetail>(p => p.Add(x => x.Key, cas.Key));
        var card = page.FindComponent<MailboxExportCard>();
        var bar = ctx.RenderComponent<StatusBar>();
        Assert.DoesNotContain("Mailbox van", bar.Markup, StringComparison.Ordinal);

        // Closing the window without a choice does nothing
        Do(card, () => Starting(card, "Opslaan als PST").Click());
        Assert.StartsWith(cas.Name, asked, StringComparison.Ordinal);
        Assert.EndsWith(".pst", asked, StringComparison.Ordinal);
        Assert.Empty(card.FindAll("section.kb-plan"));
        Assert.DoesNotContain(f.WasRead, r => r.StartsWith("mailbox-toegang", StringComparison.Ordinal));

        chosen = Path.Combine(folder, "cas.pst");
        var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.SaveMailbox = async (w, progress, cancel) =>
        {
            progress?.Report("Postvak IN: 120 berichten");
            await step.Task.WaitAsync(cancel);
            await File.WriteAllTextAsync(w.P("pad"), "pst", cancel);
            return ChangeResult.Ok(w, "120 berichten");
        };
        Do(card, () => Starting(card, "Opslaan als PST").Click());
        card.WaitForAssertion(() => Assert.Contains("beheerder@test.be", card.Find("section.kb-plan").TextContent, StringComparison.Ordinal));
        Assert.Contains("mailbox-toegang:e-cas", f.WasRead);
        Assert.Contains(chosen, card.Find("section.kb-plan").TextContent, StringComparison.Ordinal);
        Assert.Contains("uren duren", card.Markup, StringComparison.Ordinal);
        Confirm(card);

        // Busy: seen on every page, one at a time, and nothing that touches the database starts
        bar.WaitForAssertion(() => Assert.Contains("Postvak IN: 120 berichten", bar.Markup, StringComparison.Ordinal));
        Assert.True(state.AnythingBusy);
        bar.WaitForAssertion(() => Assert.Empty(state.Pending.Everything));
        await Assert.ThrowsAsync<InvalidOperationException>(() => state.ExecuteAsync(new[] { MailboxExportPlans.Build(new MailboxToSave("info@test.be", "Info"), Path.Combine(folder, "info.pst"), new MailboxAccess("b", true)).Plan[0] }, "test", null));
        Assert.Empty(state.TemporaryAccess()); // it is in use, not left over
        var other = ctx.RenderComponent<MailboxExportCard>(p => p.Add(x => x.Mailbox, new MailboxToSave("info@test.be", "Info")));
        Assert.Contains("al een mailbox bewaard", other.Markup, StringComparison.Ordinal);

        step.SetResult();
        bar.WaitForAssertion(() => Assert.Contains("is bewaard", bar.Markup, StringComparison.Ordinal));
        card.WaitForAssertion(() => Assert.Contains("gelukt,", card.Markup, StringComparison.Ordinal));
        Assert.Equal(new[] { ChangeAction.ExchangeAddMailboxPermission, ChangeAction.ExchangeRemoveMailboxPermission }, f.Executed.Select(w => w.ChangeAction));
        Assert.Contains(state.Database.ReadAccess(20), l => l.Details.Contains(chosen, StringComparison.Ordinal));
        Assert.False(state.AnythingBusy);
        Do(bar, () => bar.Find(".kb-status-bewaren button").Click());
        Assert.DoesNotContain("is bewaard", bar.Markup, StringComparison.Ordinal);
        Assert.Contains(card.FindAll("button"), b => b.TextContent.Contains("Verkenner", StringComparison.Ordinal) || b.TextContent.Contains("tonen", StringComparison.OrdinalIgnoreCase));

        // The same name again: refused before anything is asked of Microsoft
        f.WasRead.Clear();
        Do(card, () => Starting(card, "Opslaan als PST").Click());
        card.WaitForAssertion(() => Assert.Contains("cas.pst", card.Find(".kb-fout").TextContent, StringComparison.Ordinal));
        Assert.Empty(f.WasRead);
    }

    [Fact]
    public void StoppingTakesTheAccessAwayAndWhatIsLeftIsShown()
    {
        var (state, f, ctx, folder) = PstTenant("pst-b"); // without a window: the path is typed
        using var _ = ctx;
        using var __ = state;
        f.SaveMailbox = async (w, _, cancel) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancel);
            }
            catch (OperationCanceledException)
            {
            }

            return ChangeResult.Error(w, "gestopt");
        };
        var mailbox = new MailboxToSave("info@test.be", "Info");
        var card = ctx.RenderComponent<MailboxExportCard>(p => p.Add(x => x.Mailbox, mailbox));
        var bar = ctx.RenderComponent<StatusBar>();
        Do(card, () => card.Find("input[aria-label='Bestand']").Input(Path.Combine(folder, "info.pst")));
        Do(card, () => Starting(card, "Plan maken").Click());
        card.WaitForAssertion(() => Assert.NotEmpty(card.FindAll("section.kb-plan")));
        Confirm(card);
        bar.WaitForAssertion(() => Assert.Contains("Mailbox van Info", bar.Markup, StringComparison.Ordinal));
        Do(bar, () => bar.Find(".kb-status-bewaren button").Click());
        bar.WaitForAssertion(() => Assert.Contains("niet volledig bewaard", bar.Markup, StringComparison.Ordinal));
        Assert.Contains(f.Executed, w => w.ChangeAction == ChangeAction.ExchangeRemoveMailboxPermission);
        Assert.Empty(state.TemporaryAccess());

        // The app stopped halfway: the access is still there, and every place that shows it takes it away with a plan
        var give = MailboxExportPlans.Build(mailbox, Path.Combine(folder, "b.pst"), new MailboxAccess("beheerder@test.be", false)).Plan[0];
        state.ExecuteAsync(new[] { give }, "test", null).GetAwaiter().GetResult();
        Assert.Single(state.TemporaryAccess());
        Assert.Empty(state.TemporaryAccess("ander@test.be"));
        f.Executed.Clear();
        var start = ctx.RenderComponent<TemporaryAccessCard>();
        Assert.Contains("Info", start.Find("#tijdelijke-toegang").TextContent, StringComparison.Ordinal);
        Do(start, () => Starting(start, "De toegang wegnemen").Click());
        Confirm(start);
        start.WaitForAssertion(() => Assert.Contains("gelukt,", start.Markup, StringComparison.Ordinal));
        Assert.Equal(ChangeAction.ExchangeRemoveMailboxPermission, Assert.Single(f.Executed).ChangeAction);
        Assert.Empty(state.TemporaryAccess());
    }

    [Fact]
    public async Task LeavingThePageDoesNotStopItAndNothingStaysOpenOnTheNextPage()
    {
        var (state, f, ctx, folder) = PstTenant("pst-e");
        using var _ = ctx;
        using var __ = state;
        var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.SaveMailbox = async (w, _, _) => { await step.Task; return ChangeResult.Ok(w, "klaar"); };
        var plan = MailboxExportPlans.Build(new MailboxToSave("info@test.be", "Info"), Path.Combine(folder, "a.pst"), new MailboxAccess("beheerder@test.be", false)).Plan;
        var view = ctx.RenderComponent<PlanView>(p => p.Add(x => x.Plan, plan).Add(x => x.Context, "Postvak Info").Add(x => x.Run, async (w, c, r) =>
        {
            await state.ExecuteAsync(w, c, r);
            throw new InvalidOperationException("after the page was left");
        }));
        Assert.Single(state.Pending.Everything);
        Confirm(view);
        view.WaitForAssertion(() => Assert.Empty(state.Pending.Everything));
        var saving = state.Saving!;

        // What the router does when another page opens
        Do(view, () => ((IDisposable)view.Instance).Dispose());
        ctx.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo("gebruikers");
        Assert.True(saving.Busy);

        step.SetResult();
        await saving.Done.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ResultStatus.Succeeded, saving.Result!.Status);
        Assert.Equal(ChangeAction.ExchangeRemoveMailboxPermission, f.Executed[^1].ChangeAction);
        await Task.Delay(100);
        Assert.Empty(state.Pending.Everything);
    }

    [Fact]
    public void AtOffboardingTheWindowComesWithTheTickAndCancellingUnticks()
    {
        string? chosen = null;
        var (state, f, ctx, folder) = PstTenant("pst-c", _ => chosen);
        using var _ = ctx;
        using var __ = state;
        f.CanReadMailbox = true;
        var cas = state.Data.Persons.Single(p => p.Ad?.SamAccountName == "cas.vos");
        var page = ctx.RenderComponent<Offboarding>(p => p.Add(x => x.Key, cas.Key));
        Tick(page, "De mailbox bewaren als PST");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#pst-bestand")));

        chosen = Path.Combine(folder, "cas.pst");
        Tick(page, "De mailbox bewaren als PST");
        page.WaitForAssertion(() => Assert.Contains(chosen, page.Find("#pst-bestand").TextContent, StringComparison.Ordinal));
        Tick(page, "Licenties");
        Do(page, () => Starting(page, "Plan maken").Click());
        page.WaitForAssertion(() => Assert.Contains("De mail, de agenda en de contactpersonen bewaren", page.Find("section.kb-plan").TextContent, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.DoesNotContain("tijdelijk toegang geven", page.Find("section.kb-plan").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithThePartOffNothingIsOfferedAndTheEngineRefuses()
    {
        var (state, f, ctx, folder) = PstTenant("pst-d", _ => throw new InvalidOperationException("no window"), part: false);
        using var _ = ctx;
        using var __ = state;
        var mailbox = new MailboxToSave("info@test.be", "Info");
        var card = ctx.RenderComponent<MailboxExportCard>(p => p.Add(x => x.Mailbox, mailbox));
        Assert.Contains("inrichten", card.Find("a").GetAttribute("href"), StringComparison.Ordinal);
        Assert.Empty(card.FindAll("button"));
        Assert.NotEmpty((await state.MailboxExportPlanAsync(mailbox, Path.Combine(folder, "a.pst"))).Errors);

        var plan = MailboxExportPlans.Build(mailbox, Path.Combine(folder, "a.pst"), new MailboxAccess("b", true)).Plan;
        Assert.Equal(ResultStatus.Failed, Assert.Single(await state.ExecuteAsync(plan, "test", null)).Status);
        Assert.Empty(f.Executed);

        // On a date in the past there is nothing to save
        state.Config.PermissionParts = new List<string> { PermissionParts.MailboxExport };
        Assert.Contains("Opslaan", ctx.RenderComponent<MailboxExportCard>(p => p.Add(x => x.Mailbox, mailbox)).Markup, StringComparison.Ordinal);
    }
}
