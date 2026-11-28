using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Update page (specs/WEB.md "Update page"): the presenter over a fake client, the policy and route, the menu item, and the markup rules.
// No browser here, so the page itself is checked on its source and attributes, as the other pages are.
public class UpdatePresenterTests
{
    private const string Token = "tok";

    private static UpdateStatusReply Reply(string state = "", bool running = false, int players = 2, string live = "aaaaaaaaaa", string remote = "", params string[] problems)
    {
        var r = new UpdateStatusReply
        {
            Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "hermes", LiveRef = "hermes", LiveSha = live, RemoteHead = remote,
            State = state, Running = running, PlayersOnline = players, FinishedAt = state is "ok" or "failed" ? "2026-11-28T12:10:00Z" : "",
        };
        r.Problems.AddRange(problems);
        r.LogTail.Add("build line");
        return r;
    }

    [Fact]
    public async Task Load_ShowsTheStatus_AndTheButtonCanStart()
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok", remote: "aaaaaaaaaa0123456789012345678901234567ff") };
        var p = new UpdatePresenter(core, Token);
        Assert.Equal(UpdateOutcome.Ok, await p.LoadAsync());
        Assert.True(p.Loaded);
        Assert.True(p.CanStart);
        Assert.False(p.NotConfigured);
        Assert.Equal("hermes aaaaaaaaaa", p.LiveText);
        Assert.Equal("aaaaaaaaaa", p.RemoteText);
        Assert.Equal("up to date", p.ComparisonText);
        Assert.Equal("Succeeded at 2026-11-28T12:10:00Z", p.LastResultText);
        Assert.Equal("Not running", p.RunningText);
        Assert.Equal(new[] { "build line" }, p.LogLines.ToArray());
        Assert.Equal(new[] { Token }, core.UpdateStatusCalls.ToArray());
    }

    [Fact]
    public async Task Load_ADifferentRemoteHead_IsANewerCommit_AndAnUnknownOneIsJustUnknown()
    {
        var p = new UpdatePresenter(new FakeAdminClient { UpdateStatus = Reply(remote: "bbbbbbbbbb0123456789012345678901234567ff") }, Token);
        await p.LoadAsync();
        Assert.Equal("bbbbbbbbbb", p.RemoteText);
        Assert.Equal("a newer commit is available", p.ComparisonText);
        var q = new UpdatePresenter(new FakeAdminClient { UpdateStatus = Reply(remote: "") }, Token);
        await q.LoadAsync();
        Assert.Equal("unknown", q.RemoteText);
        Assert.Equal("", q.ComparisonText);
    }

    [Fact]
    public async Task NotConfigured_ShowsTheFixedSentence_AndNoButton()
    {
        var core = new FakeAdminClient { UpdateStatus = new UpdateStatusReply { Result = AdminResult.Refused, Message = "Updating from the website is not configured on this host.", PlayersOnline = -1 } };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        Assert.True(p.NotConfigured);
        Assert.False(p.CanStart);
        Assert.Equal("Updating from the website is not configured on this host.", UpdatePresenter.NotConfiguredText);
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
        Assert.Empty(core.StartUpdateCalls);
    }

    [Fact]
    public async Task WhileRunning_TheButtonIsDisabled_AndPollingContinues()
    {
        var p = new UpdatePresenter(new FakeAdminClient { UpdateStatus = Reply("running", running: true) }, Token);
        await p.LoadAsync();
        Assert.True(p.Running);
        Assert.False(p.CanStart);
        Assert.True(p.ShouldPoll);
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
    }

    [Theory]
    [InlineData(0, "0 players are online and will be disconnected after a save.")]
    [InlineData(1, "1 player is online and will be disconnected after a save.")]
    [InlineData(4, "4 players are online and will be disconnected after a save.")]
    [InlineData(-1, "Players who are online will be disconnected after a save.")]
    public async Task ConfirmText_NamesTheRefAndThePlayerCount(int players, string playersSentence)
    {
        var p = new UpdatePresenter(new FakeAdminClient { UpdateStatus = Reply(players: players) }, Token);
        await p.LoadAsync();
        Assert.Equal("This builds the latest hermes and restarts the game, the website and telnet. " + playersSentence
                     + " It takes several minutes and this page will disconnect while it restarts.", p.ConfirmText);
    }

    [Fact]
    public async Task Start_Ok_SwitchesToRunning_AndSendsOnlyTheToken()
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok") };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Ok, await p.StartAsync());
        Assert.Equal(new[] { Token }, core.StartUpdateCalls.ToArray());
        Assert.True(p.Running);
        Assert.True(p.ShouldPoll);
        Assert.False(p.CanStart);
        Assert.NotNull(p.Notice);
        Assert.False(p.Busy);
    }

    [Fact]
    public async Task Start_Refused_ShowsCoresMessage_AsANotice()
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok"), StartUpdateResult = new StartUpdateReply { Result = AdminResult.Refused, Message = "An update is already running." } };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
        Assert.Equal("An update is already running.", p.Notice);
        Assert.False(p.Running);
    }

    [Theory]
    [InlineData(AdminResult.AuditFailed)]
    [InlineData(AdminResult.Failed)]
    public async Task Start_AuditFailedOrFailed_IsAFixedError_NeverAStackTrace(AdminResult result)
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok"), StartUpdateResult = new StartUpdateReply { Result = result, Message = "internal detail" } };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
        Assert.NotNull(p.Error);
        Assert.DoesNotContain("internal detail", p.Error);
        Assert.False(p.Running);
    }

    [Fact]
    public async Task Start_WhenCoreIsUnavailable_OrRefusesTheRole_IsAFixedError()
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok") };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        core.Unavailable = true;
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
        Assert.Equal(Messages.Unavailable, p.Error);
        core.Unavailable = false; core.RefuseModuleCalls = true;
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync());
        Assert.Equal(Messages.ModuleForbidden, p.Error);
    }

    // The restarts: running, then core is unreachable for a while, then it answers with the final state.
    [Fact]
    public async Task Poll_Running_ThenUnavailable_ThenOk_ShowsRestartingAndThenTheResult()
    {
        var core = new FakeAdminClient();
        core.UpdateScript.Enqueue(Reply("running", running: true));
        core.UpdateScript.Enqueue(new CoreUnavailableException());
        core.UpdateScript.Enqueue(new CoreUnavailableException());
        core.UpdateScript.Enqueue(Reply("ok", live: "bbbbbbbbbb"));
        var p = new UpdatePresenter(core, Token);

        Assert.True(await p.PollAsync());                       // running
        Assert.True(p.Running); Assert.False(p.Restarting); Assert.Null(p.Error);

        Assert.True(await p.PollAsync());                       // core is gone: this is the restart, not an error
        Assert.True(p.Restarting);
        Assert.Null(p.Error);
        Assert.Equal(UpdatePresenter.RestartingText, p.RunningText);
        Assert.Equal(UpdatePresenter.RestartingText, p.LastResultText);
        Assert.False(p.CanStart);

        Assert.True(await p.PollAsync());                       // still gone
        Assert.True(p.Restarting); Assert.Null(p.Error);

        Assert.False(await p.PollAsync());                      // back: final state, polling stops
        Assert.False(p.Restarting);
        Assert.False(p.Running);
        Assert.Equal("ok", p.LastState);
        Assert.Equal("hermes bbbbbbbbbb", p.LiveText);
        Assert.True(p.CanStart);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task Poll_Running_ThenUnavailable_ThenFailed_ShowsTheProblems()
    {
        var core = new FakeAdminClient();
        core.UpdateScript.Enqueue(Reply("running", running: true));
        core.UpdateScript.Enqueue(new CoreUnavailableException());
        core.UpdateScript.Enqueue(Reply("failed", problems: new[] { "planar-realms-web is inactive", "telnet banner missing" }));
        var p = new UpdatePresenter(core, Token);
        await p.PollAsync(); await p.PollAsync();
        Assert.False(await p.PollAsync());
        Assert.Equal("failed", p.LastState);
        Assert.Equal(new[] { "planar-realms-web is inactive", "telnet banner missing" }, p.Problems.ToArray());
        Assert.StartsWith("Failed", p.LastResultText);
        Assert.False(p.Restarting);
    }

    [Fact]
    public async Task AfterStart_AnUnreachableCore_IsTheRestart_EvenBeforeAnyPollSawRunning()
    {
        var core = new FakeAdminClient { UpdateStatus = Reply("ok") };
        var p = new UpdatePresenter(core, Token);
        await p.LoadAsync();
        await p.StartAsync();
        core.UpdateScript.Enqueue(new CoreUnavailableException());
        Assert.True(await p.PollAsync());
        Assert.True(p.Restarting);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task ColdLoad_OfACoreThatIsDown_IsAnErrorNotARestart_AndTheButtonStaysOff()
    {
        var p = new UpdatePresenter(new FakeAdminClient { Unavailable = true }, Token);
        Assert.Equal(UpdateOutcome.Failed, await p.LoadAsync());
        Assert.Equal(Messages.Unavailable, p.Error);
        Assert.False(p.Restarting);
        Assert.False(p.CanStart);
        Assert.False(p.ShouldPoll);
    }

    [Fact]
    public async Task ReloadedPage_ResumesFromTheStatusFile_WhileStillRunning()
    {
        // A brand new presenter (the circuit was lost and the page reloaded) knows nothing; it rebuilds the state from core.
        var p = new UpdatePresenter(new FakeAdminClient { UpdateStatus = Reply("running", running: true) }, Token);
        await p.LoadAsync();
        Assert.True(p.Running);
        Assert.True(p.ShouldPoll);
        Assert.Equal("Running now", p.LastResultText);
    }

    [Fact]
    public async Task SessionEnded_DuringTheRestart_SaysSoAndStopsPolling()
    {
        // Core's session table is lost on a restart: the old token is refused as ended once core is back.
        var core = new FakeAdminClient();
        core.UpdateScript.Enqueue(Reply("running", running: true));
        core.UpdateScript.Enqueue(new CoreUnavailableException());
        core.UpdateScript.Enqueue(new CoreRefusedException(sessionEnded: true));
        var p = new UpdatePresenter(core, Token);
        await p.PollAsync(); await p.PollAsync();
        Assert.False(await p.PollAsync());
        Assert.True(p.SessionEnded);
        Assert.Equal(UpdatePresenter.SessionEndedText, p.Error);
        Assert.False(p.CanStart);
    }

    [Fact]
    public async Task ARefusedRole_OutsideAnUpdate_IsTheForbiddenSentence()
    {
        var p = new UpdatePresenter(new FakeAdminClient { RefuseModuleCalls = true }, Token);
        await p.LoadAsync();
        Assert.Equal(Messages.ModuleForbidden, p.Error);
        Assert.False(p.SessionEnded);
    }

    [Fact]
    public void LastResult_WithNoUpdateYet_SaysSo()
    {
        Assert.Equal("No update has been run from this page yet", new UpdatePresenter(new FakeAdminClient(), Token).LastResultText);
    }
}

public class UpdatePageComponentTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar)));

    private static Type Page() => typeof(IAdminClient).Assembly.GetTypes().Single(t => t.FullName == "MUD.Web.Components.Pages.Update");

    [Fact]
    public void ThePage_IsAdminOnly_OnTheUpdateRoute()
    {
        Assert.Equal(WebPolicies.AdminOnly, Page().GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("/admin/update", Page().GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(WebRoutes.Update, Page().GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public void NoOtherRoleIsAllowedByThePolicy_CreatorsAndPlayersAreForbidden_AnAnonymousUserIsChallenged()
    {
        // The policy itself is covered by CreatorTests (AdminOnly_*): creator and player are Forbidden, anonymous is Challenged, admin passes.
        // Here: the page must name that policy and no weaker one.
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Single(Regex.Matches(src, @"@attribute \[Authorize"));
        Assert.DoesNotContain("CreatorOrAdmin", src);
        Assert.DoesNotContain("AllowAnonymous", src);
    }

    [Fact]
    public void ThePageTitle_AndHeading()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("<PageTitle>Update - Planar Realms</PageTitle>", src);
        Assert.Contains("<h1>Update</h1>", src);
    }

    [Fact]
    public void ThreeCollapsibleSections_StatusUpdateNowAndLog_AllOpen()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        var heads = Regex.Matches(src, @"<details class=""mud-section mud-collapse""( open)?>\s*<summary><h2>([^<]+)</h2>").Select(m => m.Groups[2].Value).ToList();
        Assert.Equal(new[] { "Status", "Update now", "Log" }, heads);
        Assert.Equal("Status", Regex.Match(src, @"<details class=""mud-section mud-collapse"" open>\s*<summary><h2>([^<]+)").Groups[1].Value);
    }

    [Fact]
    public void TheButton_IsFullWidth_Danger_MarkedMutating_AndDisabledUnlessItCanStart()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        var tag = Regex.Matches(src, @"<button\b[^>]*>").Select(m => m.Value).Single(t => t.Contains("id=\"up-start\""));
        Assert.Contains("mud-btn-danger", tag);
        Assert.Contains("mud-btn-block", tag);
        Assert.Contains("data-mutating", tag);
        Assert.Contains("!p.CanStart", tag);
        Assert.Contains("@onclick=\"Ask\"", tag);
    }

    [Fact]
    public void TheButton_OnlyOpensTheConfirmDialog_WhichHasCancelAndUpdate_AndThePageHasNoCancelOfItsOwn()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("<ConfirmDialog", src);
        Assert.Contains("ConfirmText=\"Update\"", src);
        Assert.Contains("Text=\"@p.ConfirmText\"", src);
        Assert.DoesNotContain(">Cancel<", src);
        Assert.DoesNotContain("Cancel</button>", src);
        // Cancel and Update live in the shared dialog.
        var dialog = Read("MUD.Web/Components/Shared/ConfirmDialog.razor");
        Assert.Contains(">Cancel</button>", dialog);
    }

    [Fact]
    public void NotConfigured_ShowsTheSentence_InsteadOfTheSections()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("@UpdatePresenter.NotConfiguredText", src);
        Assert.Matches(@"@if \(p\.Loaded && !p\.NotConfigured\)", src);
    }

    [Fact]
    public void ThePage_PollsAboutEvery3Seconds_WithoutRelyingOnTheCircuit_AndStopsOnDispose()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), UpdatePresenter.PollInterval);
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("PeriodicTimer(UpdatePresenter.PollInterval)", src);
        Assert.Contains("@implements IDisposable", src);
        Assert.Contains("_polling?.Cancel()", src);
    }

    [Fact]
    public void TheLog_IsReadOnly_Monospace_AndScrollsInsideItsOwnBox()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("<pre class=\"mud-updatelog\"", src);
        Assert.DoesNotContain("<textarea", src);
        Assert.DoesNotContain("MarkupString", src);   // log text is encoded by Blazor, never raw html
        var css = Read("MUD.Web/wwwroot/css/mobile.css");
        var rule = Regex.Match(css, @"^\.mud-updatelog \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("font-family: monospace", rule);
        Assert.Contains("overflow: auto", rule);
        Assert.Contains("max-width: 100%", rule);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b|\brgb\(", rule);
    }

    [Fact]
    public void TheMenu_HasUpdateInTheAdminSection_AfterPlayers_ForAdminsOnly()
    {
        var admin = NavMenu.SectionsFor(true, true).Single(s => s.Id == "admin");
        Assert.Equal(new[] { "Players", "Update" }, admin.Items.Select(i => i.Label).ToArray());
        Assert.Equal(WebRoutes.Update, admin.Items.Single(i => i.Label == "Update").Href);
        Assert.DoesNotContain(NavMenu.SectionsFor(true, false).SelectMany(s => s.Items), i => i.Label == "Update");
        Assert.DoesNotContain(NavMenu.SectionsFor(false, false).SelectMany(s => s.Items), i => i.Label == "Update");
    }

    [Fact]
    public void ThePageCannotNameACommand_NoInputOrFormFieldReachesTheClient()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.DoesNotContain("<input", src);
        Assert.DoesNotContain("<form", src);
        Assert.DoesNotContain("@bind", src);
        Assert.DoesNotContain("SupplyParameterFromQuery", src);
        var client = Read("MUD.Web/Services/AdminClient.cs");
        Assert.Contains("Task<StartUpdateReply> StartUpdateAsync(string token, CancellationToken cancellation = default);", client);
    }

    [Fact]
    public void TheWebProject_StillHasNoHostAccess_ThePageAndPresenterRunNoProcessAndTouchNoFile()
    {
        foreach (var f in new[] { "MUD.Web/Components/Pages/Update.razor", "MUD.Web/Pages/UpdatePresenter.cs" })
        {
            var src = Read(f);
            foreach (var banned in new[] { "System.Diagnostics", "Process.Start", "System.IO", "File.", "Directory.", "MongoDB" })
            {
                Assert.DoesNotContain(banned, src);
            }
        }
    }
}
