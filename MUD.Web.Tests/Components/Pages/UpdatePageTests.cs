using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Update page (specs/WEB.md "Update page"): the presenter over a fake client (every state), the progress text, the status service behind the banner,
// the policy and route, the menu item, and the markup rules. Pages are rendered with the shared HtmlRenderer harness; there is no browser here.
public class UpdatePresenterTests
{
    private const string Token = "tok";
    private static readonly string Head = new string('b', 40);
    private static readonly string Old = new string('a', 40);

    private static UpdateStatusReply Reply(string state = "", bool running = false, int players = 2, string live = "aaaaaaaaaa", string component = "", string phase = "",
        string ends = "", string result = "", bool canAbort = false, params string[] problems)
    {
        var r = new UpdateStatusReply
        {
            Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "hermes", Branch = "hermes", BranchSource = "config default", LiveRef = "hermes", LiveSha = live,
            State = state, Running = running, PlayersOnline = players, FinishedAt = state is "ok" or "failed" or "cancelled" or "up_to_date" ? "2026-11-29T12:10:00Z" : "",
            Component = component, Phase = phase, CountdownEndsAt = ends, CountdownSeconds = ends.Length > 0 ? 30 : 0, ResultMessage = result, CanAbort = canAbort,
            ConfiguredCountdownSeconds = 30,
        };
        r.Problems.AddRange(problems);
        r.LogTail.Add("build line");
        return r;
    }

    private static DeploymentStatusReply Deployment(string coreState = "out_of_date", string webState = "up_to_date", string head = "", int behind = 3)
    {
        head = head.Length == 0 ? Head : head;
        var d = new DeploymentStatusReply { Result = AdminResult.Ok, Branch = "hermes", HeadCommit = head, HeadSubject = "Fix the thing", FetchedAt = "2026-11-29T12:00:00Z", BranchSource = "config default" };
        d.Components.Add(new ComponentDeployment
        {
            Name = "core", Kind = "core", State = coreState, CommitsBehind = coreState == "up_to_date" ? 0 : behind,
            Running = new RunningInfo { Present = true, Alive = true, Commit = Old }, Deployed = new DeployedInfo { Present = true, Commit = Old },
        });
        d.Components.Add(new ComponentDeployment
        {
            Name = "web", Kind = "web", State = webState, CommitsBehind = webState == "up_to_date" ? 0 : behind,
            Running = new RunningInfo { Present = true, Alive = true, Commit = head }, Deployed = new DeployedInfo { Present = true, Commit = head },
        });
        d.Operations.Add(new OperationInfo { Id = "o2", Component = "web", Kind = "health", State = "ok", FinishedAt = "2026-11-29T11:00:00Z", Message = "healthy at bbbbbbbbbb" });
        return d;
    }

    private static FakeCore Core(UpdateStatusReply? status = null, DeploymentStatusReply? deployment = null) =>
        new() { Deployment = { UpdateStatus = status ?? Reply("ok"), DeploymentStatus = deployment ?? Deployment() } };

    // ---- the sections

    [Fact]
    public async Task Load_ShowsStatusAndBothSections_WithRunningDeployedAndHeadCommits()
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        Assert.Equal(UpdateOutcome.Ok, await p.LoadAsync());
        Assert.True(p.Loaded);
        Assert.True(p.CanStart);
        var c = p.Section("core");
        Assert.Equal("Update Core", c.Title);
        Assert.Equal("Update Core", c.ButtonText);
        Assert.Equal("hermes", c.Branch);
        Assert.Equal("aaaaaaaaaa", c.RunningCommit);
        Assert.Equal("aaaaaaaaaa", c.DeployedCommit);
        Assert.Equal("bbbbbbbbbb", c.HeadCommit);
        Assert.Equal("Fix the thing", c.HeadSubject);
        Assert.Equal("3 commits behind", c.BehindText);
        Assert.Equal("fetched 2026-11-29T12:00:00Z", c.FetchedText);
        Assert.Equal("out of date", c.StateText);
        Assert.True(c.OutOfDate);
        Assert.Equal(new[] { Token }, core.Deployment.UpdateStatusCalls.ToArray());
        var w = p.Section("web");
        Assert.Equal("Update Website", w.ButtonText);
        Assert.Equal("up to date", w.BehindText);
        Assert.False(w.OutOfDate);
    }

    [Theory]
    [InlineData("up_to_date", "up to date")]
    [InlineData("out_of_date", "out of date")]
    [InlineData("deployed_not_running", "deployed, but the running process is older (a restart is needed)")]
    [InlineData("not_deployed", "not deployed")]
    [InlineData("orphan", "not in the branch any more")]
    [InlineData("unknown", "unknown")]
    public async Task TheDerivedState_HasWordsForEveryState(string state, string words)
    {
        var p = new UpdatePresenter(Core(deployment: Deployment(coreState: state)).Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(words, p.Section("core").StateText);
        Assert.Equal(state, p.Section("core").StateCode);
    }

    [Fact]
    public async Task TheOutOfDateSectionOpensByDefault_TheUpToDateOneDoesNot()
    {
        var p = new UpdatePresenter(Core(deployment: Deployment(coreState: "out_of_date", webState: "up_to_date")).Deployment, Token);
        await p.LoadAsync();
        Assert.True(p.SectionOpenByDefault("core"));
        Assert.False(p.SectionOpenByDefault("web"));
        var q = new UpdatePresenter(Core(deployment: Deployment(coreState: "up_to_date", webState: "deployed_not_running")).Deployment, Token);
        await q.LoadAsync();
        Assert.False(q.SectionOpenByDefault("core"));
        Assert.True(q.SectionOpenByDefault("web"));
    }

    [Fact]
    public async Task WithNoDeploymentData_TheSectionsSayUnknown_NotAnError()
    {
        var core = Core();
        core.Deployment.DeploymentStatus = new DeploymentStatusReply { Result = AdminResult.Ok, RepoError = "The repository could not be fetched." };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        var c = p.Section("core");
        Assert.Equal("unknown", c.HeadCommit);
        Assert.Equal("unknown", c.BehindText);
        Assert.Equal("unknown", c.StateText);
        Assert.Contains("The repository could not be fetched.", c.FetchedText);
        Assert.Null(p.Error);
        Assert.True(p.CanStart);
    }

    [Fact]
    public async Task ACommitOneBehind_IsSingular_AndALegacyDeployWithoutACountSaysSo()
    {
        var p = new UpdatePresenter(Core(deployment: Deployment(behind: 1)).Deployment, Token);
        await p.LoadAsync();
        Assert.Equal("1 commit behind", p.Section("core").BehindText);
        var d = Deployment(); d.Components[0].CommitsBehind = -1;
        var q = new UpdatePresenter(Core(deployment: d).Deployment, Token);
        await q.LoadAsync();
        Assert.Equal("behind by an unknown number of commits", q.Section("core").BehindText);
    }

    [Fact]
    public async Task TheLastOperation_IsTheNewestEntryForThatComponent()
    {
        var p = new UpdatePresenter(Core().Deployment, Token);
        await p.LoadAsync();
        Assert.Equal("Health check: ok - healthy at bbbbbbbbbb (2026-11-29T11:00:00Z)", p.Section("web").LastOperation);
        Assert.Equal("none recorded", p.Section("core").LastOperation);
    }

    [Fact]
    public async Task NotConfigured_ShowsTheFixedSentence_AndNoButtonWorks()
    {
        var core = new FakeCore { Deployment = { UpdateStatus = new UpdateStatusReply { Result = AdminResult.Refused, Message = "x", PlayersOnline = -1 } } };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.True(p.NotConfigured);
        Assert.False(p.CanStart);
        Assert.False(p.CanChangeBranch);
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("core"));
        Assert.Equal(UpdateOutcome.Failed, await p.ChangeBranchAsync("release-1"));
        Assert.Empty(core.Deployment.StartUpdateCalls);
        Assert.Empty(core.Deployment.SetBranchCalls);
    }

    // ---- starting

    [Theory]
    [InlineData("core", UpdateComponent.Core)]
    [InlineData("web", UpdateComponent.Web)]
    public async Task Start_SendsTheTokenAndTheFixedComponent_AndSwitchesToRunning(string component, UpdateComponent expected)
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Ok, await p.StartAsync(component));
        Assert.Equal(new[] { (Token, expected) }, core.Deployment.StartUpdateCalls.ToArray());
        Assert.True(p.Running);
        Assert.True(p.ShouldPoll);
        Assert.False(p.CanStart);
        Assert.NotNull(p.Notice);
        Assert.False(p.Busy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("all")]
    [InlineData("core; rm -rf /")]
    [InlineData("CORE")]
    public async Task Start_WithAnythingButTheTwoComponents_SendsNothing(string component)
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync(component));
        Assert.Empty(core.Deployment.StartUpdateCalls);
    }

    [Fact]
    public async Task WhileRunning_BothButtonsAreOff_AndPollingContinues()
    {
        var p = new UpdatePresenter(Core(Reply("running", running: true, component: "core", phase: "build")).Deployment, Token);
        await p.LoadAsync();
        Assert.True(p.Running);
        Assert.False(p.CanStart);
        Assert.False(p.CanChangeBranch);
        Assert.True(p.ShouldPoll);
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("web"));
    }

    [Fact]
    public async Task Start_Refused_ShowsCoresMessage_AsANotice()
    {
        var core = Core();
        core.Deployment.StartUpdateResult = new StartUpdateReply { Result = AdminResult.Refused, Message = "An update is already running." };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("core"));
        Assert.Equal("An update is already running.", p.Notice);
        Assert.False(p.Running);
    }

    [Theory]
    [InlineData(AdminResult.AuditFailed)]
    [InlineData(AdminResult.Failed)]
    public async Task Start_AuditFailedOrFailed_IsAFixedError_NeverCoresDetail(AdminResult result)
    {
        var core = Core();
        core.Deployment.StartUpdateResult = new StartUpdateReply { Result = result, Message = "internal detail" };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("core"));
        Assert.NotNull(p.Error);
        Assert.DoesNotContain("internal detail", p.Error);
        Assert.False(p.Running);
    }

    [Fact]
    public async Task Start_WhenCoreIsUnavailable_OrRefusesTheRole_IsAFixedError()
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        core.Unavailable = true;
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("core"));
        Assert.Equal(Messages.Unavailable, p.Error);
        core.Unavailable = false; core.RefuseModuleCalls = true;
        Assert.Equal(UpdateOutcome.Failed, await p.StartAsync("core"));
        Assert.Equal(Messages.ModuleForbidden, p.Error);
    }

    [Fact]
    public async Task TheConfirmText_NamesTheBranch_TheCountdown_ThePlayers_AndTheAbort()
    {
        var p = new UpdatePresenter(Core(Reply("ok", players: 4)).Deployment, Token);
        await p.LoadAsync();
        var text = p.ConfirmText("core");
        Assert.Contains("latest hermes", text);
        Assert.Contains("30 second warning", text);
        Assert.Contains("4 players are online and will be disconnected after a save.", text);
        Assert.Contains("cancel the restart", text);
        Assert.Contains("website", p.ConfirmText("web"));
        Assert.DoesNotContain("players are online", p.ConfirmText("web"));
    }

    // ---- the restart, circuit loss and resuming

    [Fact]
    public async Task Poll_Running_ThenUnavailable_ThenOk_ShowsRestartingAndThenTheResult()
    {
        var core = Core();
        core.Deployment.UpdateScript.Enqueue(Reply("running", running: true, component: "core", phase: "cutover"));
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        core.Deployment.UpdateScript.Enqueue(Reply("ok", live: "bbbbbbbbbb", component: "core", phase: "health"));
        var p = new UpdatePresenter(core.Deployment, Token);

        Assert.True(await p.PollAsync());
        Assert.True(p.Running); Assert.False(p.Restarting); Assert.Null(p.Error);

        Assert.True(await p.PollAsync());                       // core is gone: this is the restart, not an error
        Assert.True(p.Restarting);
        Assert.Null(p.Error);
        Assert.Equal("Restarting... waiting for the game to come back", p.RunningText);
        Assert.Equal(p.RunningText, p.LastResultText);
        Assert.False(p.CanStart);
        Assert.Contains("restarting", p.BannerText);

        Assert.True(await p.PollAsync());                       // still gone
        Assert.True(p.Restarting); Assert.Null(p.Error);

        Assert.False(await p.PollAsync());                      // back: final state, polling stops
        Assert.False(p.Restarting);
        Assert.False(p.Running);
        Assert.Equal("ok", p.LastState);
        Assert.Equal("hermes bbbbbbbbbb", p.LiveText);
        Assert.True(p.CanStart);
        Assert.Null(p.Error);
        Assert.Null(p.BannerText);
    }

    [Fact]
    public async Task Poll_Running_ThenUnavailable_ThenFailed_ShowsTheProblemsAndTheRollbackCommand()
    {
        var core = Core();
        core.Deployment.UpdateScript.Enqueue(Reply("running", running: true, component: "web", phase: "health"));
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        core.Deployment.UpdateScript.Enqueue(Reply("failed", component: "web", phase: "health", problems: new[] { "planar-realms-web is inactive", "Roll back with: /r/scripts/deploy.sh --rollback" }));
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.PollAsync(); await p.PollAsync();
        Assert.False(await p.PollAsync());
        Assert.Equal("failed", p.LastState);
        Assert.Contains(p.Problems, x => x.Contains("--rollback"));
        Assert.StartsWith("Failed", p.LastResultText);
        Assert.False(p.Restarting);
    }

    [Fact]
    public async Task AfterStart_AnUnreachableCore_IsTheRestart_EvenBeforeAnyPollSawRunning()
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        await p.StartAsync("core");
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        Assert.True(await p.PollAsync());
        Assert.True(p.Restarting);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task ColdLoad_OfACoreThatIsDown_IsAnErrorNotARestart_AndTheButtonsStayOff()
    {
        var p = new UpdatePresenter(new FakeDeploymentClient { Unavailable = true }, Token);
        Assert.Equal(UpdateOutcome.Failed, await p.LoadAsync());
        Assert.Equal(Messages.Unavailable, p.Error);
        Assert.False(p.Restarting);
        Assert.False(p.CanStart);
        Assert.False(p.ShouldPoll);
    }

    [Fact]
    public async Task ReloadedPage_ResumesFromTheOperationsRecord_WhileStillRunning_ShowingThePhase()
    {
        // A brand new presenter (the circuit was lost and the page reloaded) knows nothing; it rebuilds the state from core.
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var p = new UpdatePresenter(Core(Reply("running", running: true, component: "core", phase: "countdown", ends: now.AddSeconds(17).ToString("yyyy-MM-ddTHH:mm:ssZ"), canAbort: true)).Deployment, Token, () => now);
        await p.LoadAsync();
        Assert.True(p.Running);
        Assert.True(p.ShouldPoll);
        Assert.Equal("Running now (core)", p.LastResultText);
        Assert.Equal("restart in 17 s", p.PhaseLine);
        Assert.Equal(17, p.SecondsLeft);
        Assert.Equal(PhaseMark.Current, p.Phases.Single(x => x.Name == "countdown").Mark);
        Assert.True(p.CanAbort);
    }

    [Fact]
    public async Task SessionEnded_DuringTheRestart_SaysSoAndStopsPolling()
    {
        var core = Core();
        core.Deployment.UpdateScript.Enqueue(Reply("running", running: true, component: "core", phase: "cutover"));
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        core.Deployment.UpdateScript.Enqueue(new CoreRefusedException(sessionEnded: true));
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.PollAsync(); await p.PollAsync();
        Assert.False(await p.PollAsync());
        Assert.True(p.SessionEnded);
        Assert.Equal(UpdatePresenter.SessionEndedText, p.Error);
        Assert.False(p.CanStart);
    }

    [Fact]
    public async Task ARefusedRole_OutsideAnUpdate_IsTheForbiddenSentence()
    {
        var p = new UpdatePresenter(new FakeDeploymentClient { RefuseModuleCalls = true }, Token);
        await p.LoadAsync();
        Assert.Equal(Messages.ModuleForbidden, p.Error);
        Assert.False(p.SessionEnded);
    }

    // ---- the finished states

    [Theory]
    [InlineData("ok", "Succeeded (core) at 2026-11-29T12:10:00Z")]
    [InlineData("failed", "Failed (core) at 2026-11-29T12:10:00Z")]
    [InlineData("cancelled", "Cancelled (core) at 2026-11-29T12:10:00Z")]
    public async Task LastResult_ForEachFinalState(string state, string expected)
    {
        var p = new UpdatePresenter(Core(Reply(state, component: "core", phase: "countdown")).Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(expected, p.LastResultText);
    }

    [Fact]
    public async Task UpToDate_ShowsCoresSentence_AndNothingWasBuilt()
    {
        var p = new UpdatePresenter(Core(Reply("up_to_date", component: "web", phase: "check", result: "Already up to date at bbbbbbbbbb")).Deployment, Token);
        await p.LoadAsync();
        Assert.StartsWith("Already up to date at bbbbbbbbbb (website)", p.LastResultText);
        Assert.Equal(PhaseMark.Done, p.Phases.Single(x => x.Name == "check").Mark);
        Assert.All(p.Phases.Where(x => x.Name != "check"), x => Assert.Equal(PhaseMark.Skipped, x.Mark));
        Assert.True(p.CanStart);
    }

    [Fact]
    public async Task Cancelled_ShowsTheReleaseIsBuiltButNotSwitched_AndTheButtonsComeBack()
    {
        var p = new UpdatePresenter(Core(Reply("cancelled", component: "core", phase: "countdown", result: "Restart cancelled. Release r is built but not switched; the game keeps running.")).Deployment, Token);
        await p.LoadAsync();
        Assert.Contains("built but not switched", p.ResultMessage);
        Assert.Equal(PhaseMark.Failed, p.Phases.Single(x => x.Name == "countdown").Mark);
        Assert.True(p.CanStart);
        Assert.False(p.CanAbort);
    }

    // ---- phases

    [Fact]
    public void ThePhaseList_ForCore_HasFivePhases_ForTheWebsiteFour_WithTheCurrentOneMarked()
    {
        var core = UpdateProgress.Phases(Reply("running", running: true, component: "core", phase: "build"));
        Assert.Equal(new[] { "check", "build", "countdown", "cutover", "health" }, core.Select(x => x.Name).ToArray());
        Assert.Equal(new[] { PhaseMark.Done, PhaseMark.Current, PhaseMark.Pending, PhaseMark.Pending, PhaseMark.Pending }, core.Select(x => x.Mark).ToArray());
        var web = UpdateProgress.Phases(Reply("running", running: true, component: "web", phase: "cutover"));
        Assert.Equal(new[] { "check", "build", "cutover", "health" }, web.Select(x => x.Name).ToArray());
        Assert.Equal(PhaseMark.Current, web.Single(x => x.Name == "cutover").Mark);
        Assert.Equal(1, web.Count(x => x.Mark == PhaseMark.Current));
        Assert.Empty(UpdateProgress.Phases(Reply("")));
        Assert.All(UpdateProgress.Phases(Reply("ok", component: "core", phase: "health")), x => Assert.Equal(PhaseMark.Done, x.Mark));
        var failed = UpdateProgress.Phases(Reply("failed", component: "core", phase: "build"));
        Assert.Equal(PhaseMark.Failed, failed.Single(x => x.Name == "build").Mark);
        Assert.Equal(PhaseMark.Skipped, failed.Single(x => x.Name == "health").Mark);
    }

    [Theory]
    [InlineData("check", "Updating core: checking the branch...")]
    [InlineData("build", "Updating core: building...")]
    [InlineData("cutover", "Updating core: restarting...")]
    [InlineData("health", "Updating core: health check")]
    public void TheBannerText_ForEachPhase(string phase, string expected)
    {
        Assert.Equal(expected, UpdateProgress.BannerText(Reply("running", running: true, component: "core", phase: phase), false, DateTime.UtcNow));
    }

    [Fact]
    public void TheBannerCountdown_CountsDownWithTheClock_AndNamesTheWebsite()
    {
        var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var s = Reply("running", running: true, component: "core", phase: "countdown", ends: t.AddSeconds(17).ToString("yyyy-MM-ddTHH:mm:ssZ"));
        Assert.Equal("Updating core: restart in 17 s", UpdateProgress.BannerText(s, false, t));
        Assert.Equal("Updating core: restart in 3 s", UpdateProgress.BannerText(s, false, t.AddSeconds(14)));
        Assert.Equal("Updating core: restart in 0 s", UpdateProgress.BannerText(s, false, t.AddSeconds(40)));
        Assert.StartsWith("Updating website:", UpdateProgress.BannerText(Reply("running", running: true, component: "web", phase: "build"), false, t));
    }

    [Fact]
    public void NoBanner_WhenNothingRuns_NullStatus_OrAFinishedOperation()
    {
        Assert.Null(UpdateProgress.BannerText(null, false, DateTime.UtcNow));
        Assert.Null(UpdateProgress.BannerText(Reply("ok", component: "core"), false, DateTime.UtcNow));
        Assert.Null(UpdateProgress.BannerText(Reply("cancelled", component: "core"), false, DateTime.UtcNow));
        Assert.StartsWith("Updating core: restarting... waiting", UpdateProgress.BannerText(Reply("running", running: true, component: "core"), true, DateTime.UtcNow));
    }

    [Fact]
    public async Task Abort_SendsOnlyTheToken_WhileTheCountdownRuns_AndOnlyThen()
    {
        var core = Core(Reply("running", running: true, component: "core", phase: "countdown", ends: "2026-11-29T12:00:20Z", canAbort: true));
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.True(p.CanAbort);
        Assert.Equal(UpdateOutcome.Ok, await p.AbortAsync());
        Assert.Equal(new[] { Token }, core.Deployment.AbortUpdateCalls.ToArray());
        Assert.Equal("The restart is being cancelled.", p.Notice);
        var building = new UpdatePresenter(Core(Reply("running", running: true, component: "core", phase: "build")).Deployment, Token);
        await building.LoadAsync();
        Assert.False(building.CanAbort);
        Assert.Equal(UpdateOutcome.Failed, await building.AbortAsync());
    }

    [Fact]
    public async Task Abort_Refused_FailedAndUnavailable_AreFixedSentences()
    {
        var core = Core(Reply("running", running: true, component: "core", phase: "countdown", ends: "2026-11-29T12:00:20Z", canAbort: true));
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        core.Deployment.AbortUpdateResult = new AbortUpdateReply { Result = AdminResult.Refused, Message = "The restart is about to happen and can no longer be cancelled." };
        Assert.Equal(UpdateOutcome.Failed, await p.AbortAsync());
        Assert.Equal("The restart is about to happen and can no longer be cancelled.", p.Notice);
        core.Deployment.AbortUpdateResult = new AbortUpdateReply { Result = AdminResult.Failed, Message = "internal detail" };
        await p.AbortAsync();
        Assert.Equal(UpdatePresenter.AbortFailedText, p.Error);
        core.Unavailable = true;
        await p.AbortAsync();
        Assert.Equal(Messages.Unavailable, p.Error);
    }

    // ---- the branch section

    [Theory]
    [InlineData("hermes", null)]
    [InlineData("release-1", null)]
    [InlineData("feature/new-thing_1.2", null)]
    [InlineData("", "Enter a branch name.")]
    [InlineData("-x", "A branch name must not start with a dash.")]
    [InlineData("a..b", "A branch name must not contain two dots in a row.")]
    [InlineData("a b", "A branch name may only use letters, digits and . _ / -")]
    [InlineData("a;b", "A branch name may only use letters, digits and . _ / -")]
    [InlineData("$(id)", "A branch name may only use letters, digits and . _ / -")]
    public void TheBranchPattern_IsCheckedOnThePageToo(string branch, string? problem)
    {
        Assert.Equal(problem, UpdatePresenter.BranchProblem(branch));
    }

    [Fact]
    public void TheBranchPattern_RefusesMoreThanAHundredCharacters()
    {
        Assert.NotNull(UpdatePresenter.BranchProblem(new string('a', 101)));
        Assert.Null(UpdatePresenter.BranchProblem(new string('a', 100)));
    }

    [Fact]
    public void TheBranchConfirmSentence_IsExact()
    {
        Assert.Equal("Change the branch to release-1? Nothing is built or restarted. Core, website and modules will show as out of date until you update each one.", UpdatePresenter.BranchConfirmText("release-1"));
    }

    [Fact]
    public async Task ChangeBranch_Ok_SendsTheBranchOnly_ThenReloadsAndShowsTheNewHead()
    {
        var core = Core();
        core.Deployment.SetBranchResult = new SetUpdateBranchReply { Result = AdminResult.Ok, Branch = "release-1", BranchSource = "set on the website" };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        core.Deployment.UpdateStatus = Reply("ok"); core.Deployment.UpdateStatus.Branch = "release-1"; core.Deployment.UpdateStatus.BranchSource = "set on the website";
        Assert.Equal(UpdateOutcome.Ok, await p.ChangeBranchAsync("  release-1 "));
        Assert.Equal(new[] { (Token, "release-1") }, core.Deployment.SetBranchCalls.ToArray());
        Assert.Equal("release-1", p.ConfiguredRef);
        Assert.Equal("set on the website", p.BranchSource);
        Assert.Equal("release-1", p.Section("core").Branch);
        Assert.Contains("Nothing was built or restarted.", p.BranchNotice);
        Assert.Empty(core.Deployment.StartUpdateCalls);        // changing the branch starts nothing
        Assert.False(p.Running);
        Assert.Equal(2, core.Deployment.UpdateStatusCalls.Count);   // the sections were refreshed after the change
    }

    [Theory]
    [InlineData(AdminResult.NotFound, "That branch does not exist on the remote.")]
    [InlineData(AdminResult.Invalid, "A branch name may only use letters, digits and . _ / - , must not start with a dash, must not contain .. and is at most 100 characters.")]
    [InlineData(AdminResult.Refused, "An operation is running. Change the branch when it has finished.")]
    [InlineData(AdminResult.Failed, "The remote could not be asked, so the branch was not changed.")]
    public async Task ChangeBranch_Refusals_ShowCoresFixedSentence(AdminResult result, string message)
    {
        var core = Core();
        core.Deployment.SetBranchResult = new SetUpdateBranchReply { Result = result, Message = message };
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(UpdateOutcome.Failed, await p.ChangeBranchAsync("nope"));
        Assert.Equal(message, p.BranchError);
        Assert.Null(p.BranchNotice);
        Assert.Equal("hermes", p.ConfiguredRef);
    }

    [Fact]
    public async Task ChangeBranch_AuditFailed_NoChange_AndABadNameNeverLeavesThePage()
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        core.Deployment.SetBranchResult = new SetUpdateBranchReply { Result = AdminResult.AuditFailed, Message = "x" };
        await p.ChangeBranchAsync("release-1");
        Assert.Equal(Messages.PlayerAuditFailed, p.BranchError);
        core.Deployment.SetBranchResult = new SetUpdateBranchReply { Result = AdminResult.NoChange, Message = "That is already the branch." };
        Assert.Equal(UpdateOutcome.Ok, await p.ChangeBranchAsync("hermes"));
        Assert.Equal("That is already the branch.", p.BranchNotice);
        core.Deployment.SetBranchCalls.Clear();
        Assert.Equal(UpdateOutcome.Failed, await p.ChangeBranchAsync("a b"));
        Assert.NotNull(p.BranchError);
        Assert.Empty(core.Deployment.SetBranchCalls);
    }

    [Fact]
    public async Task ChangeBranch_WhenCoreIsUnavailableOrRefusesTheRole_IsAFixedError()
    {
        var core = Core();
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        core.Unavailable = true;
        await p.ChangeBranchAsync("release-1");
        Assert.Equal(Messages.Unavailable, p.BranchError);
        core.Unavailable = false; core.RefuseModuleCalls = true;
        await p.ChangeBranchAsync("release-1");
        Assert.Equal(Messages.ModuleForbidden, p.BranchError);
    }

    [Fact]
    public async Task TheRemoteBranches_ComeFromCore_AndAreEmptyWhenCoreHasNone()
    {
        var core = Core();
        core.Deployment.UpdateStatus.RemoteBranches.AddRange(new[] { "hermes", "release-1" });
        var p = new UpdatePresenter(core.Deployment, Token);
        await p.LoadAsync();
        Assert.Equal(new[] { "hermes", "release-1" }, p.RemoteBranches.ToArray());
        var q = new UpdatePresenter(Core().Deployment, Token);
        await q.LoadAsync();
        Assert.Empty(q.RemoteBranches);
    }

    [Fact]
    public async Task WithoutABranchInTheReply_ThePresenterFallsBackToTheConfiguredRef_ThenToHermes()
    {
        var reply = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "feature/x" };
        var p = new UpdatePresenter(Core(reply).Deployment, Token);
        await p.LoadAsync();
        Assert.Equal("feature/x", p.ConfiguredRef);
        Assert.Equal("config default", p.BranchSource);
    }
}

// The status service behind the banner: 3 s while something runs, 30 s otherwise, the restart is not an error, and only an admin's token is ever used.
public class UpdateStatusServiceTests
{
    private static UpdateStatusReply Running(string phase = "build") => new() { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = phase };

    [Fact]
    public async Task Polls_EveryThreeSeconds_WhileRunning_AndEveryThirtyOtherwise()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), UpdateStatusService.RunningInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), UpdateStatusService.IdleInterval);
        var core = new FakeCore { Deployment = { UpdateStatus = Running() } };
        using var s = new UpdateStatusService(core.Deployment);
        Assert.Equal(TimeSpan.FromSeconds(3), await s.RefreshAsync());
        Assert.Equal("Updating core: building...", s.BannerText);
        core.Deployment.UpdateStatus = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, State = "ok", Component = "core" };
        Assert.Equal(TimeSpan.FromSeconds(30), await s.RefreshAsync());
        Assert.Null(s.BannerText);
    }

    [Fact]
    public async Task CoreGoingAway_MidOperation_IsTheRestart_NotAnError_AndTheBannerSaysSo()
    {
        var core = new FakeCore();
        core.Deployment.UpdateScript.Enqueue(Running("cutover"));
        core.Deployment.UpdateScript.Enqueue(new CoreUnavailableException());
        core.Deployment.UpdateScript.Enqueue(new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, State = "ok", Component = "core", Phase = "health" });
        using var s = new UpdateStatusService(core.Deployment);
        await s.RefreshAsync();
        Assert.False(s.Restarting);
        Assert.Equal(TimeSpan.FromSeconds(3), await s.RefreshAsync());
        Assert.True(s.Restarting);
        Assert.StartsWith("Updating core: restarting... waiting for the game", s.BannerText);
        Assert.Equal(TimeSpan.FromSeconds(30), await s.RefreshAsync());
        Assert.False(s.Restarting);
        Assert.Null(s.BannerText);
    }

    [Fact]
    public async Task CoreDown_WithNoOperationSeen_ShowsNoBanner()
    {
        using var s = new UpdateStatusService(new FakeDeploymentClient { Unavailable = true });
        await s.RefreshAsync();
        Assert.Null(s.BannerText);
        Assert.False(s.Restarting);
    }

    [Fact]
    public async Task ARefusedToken_ShowsNothing_AndStopsAsking()
    {
        var core = new FakeCore { RefuseModuleCalls = true };
        using var s = new UpdateStatusService(core.Deployment);
        s.Start("tok");
        await Task.Delay(300);
        Assert.Null(s.BannerText);
        var calls = core.Deployment.UpdateStatusCalls.Count;
        await Task.Delay(300);
        Assert.Equal(calls, core.Deployment.UpdateStatusCalls.Count);
        Assert.False(s.Active);
    }

    [Fact]
    public async Task StartIsIdempotent_AndAnEmptyTokenNeverStarts()
    {
        var core = new FakeCore { Deployment = { UpdateStatus = Running() } };
        using var s = new UpdateStatusService(core.Deployment);
        s.Start("");
        Assert.False(s.Active);
        s.Start("tok"); s.Start("tok");
        await Task.Delay(200);
        Assert.Equal(1, core.Deployment.UpdateStatusCalls.Count(t => t == "tok"));
    }
}

public class UpdatePageComponentTests
{
    private static string Read(string relative) => Harness.Read(relative);

    private static Type Page() => typeof(ISessionClient).Assembly.GetTypes().Single(t => t.FullName == "MUD.Web.Components.Pages.Update");

    private static FakeCore Core(string coreState = "out_of_date", string webState = "up_to_date", UpdateStatusReply? status = null)
    {
        var d = new DeploymentStatusReply { Result = AdminResult.Ok, Branch = "hermes", HeadCommit = new string('b', 40), HeadSubject = "Fix the thing", FetchedAt = "2026-11-29T12:00:00Z" };
        d.Components.Add(new ComponentDeployment { Name = "core", Kind = "core", State = coreState, CommitsBehind = 3, Running = new RunningInfo { Present = true, Alive = true, Commit = new string('a', 40) }, Deployed = new DeployedInfo { Present = true, Commit = new string('a', 40) } });
        d.Components.Add(new ComponentDeployment { Name = "web", Kind = "web", State = webState, CommitsBehind = 0, Running = new RunningInfo { Present = true, Alive = true, Commit = new string('b', 40) }, Deployed = new DeployedInfo { Present = true, Commit = new string('b', 40) } });
        var u = status ?? new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "hermes", Branch = "hermes", BranchSource = "config default", PlayersOnline = 2, ConfiguredCountdownSeconds = 30 };
        return new FakeCore { Deployment = { UpdateStatus = u, DeploymentStatus = d } };
    }

    [Fact]
    public void ThePage_IsAdminOnly_OnTheUpdateRoute()
    {
        Assert.Equal(WebPolicies.AdminOnly, Page().GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("/admin/update", Page().GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(WebRoutes.Update, Page().GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public void TheBanner_IsInsideAnAdminOnlyAuthorizeView_AndOnlyAnAdminsCircuitStartsTheService()
    {
        var src = Read("MUD.Web/Components/Shared/UpdateBanner.razor");
        Assert.Contains("<AuthorizeView Policy=\"@WebPolicies.AdminOnly\">", src);
        Assert.Contains("AccountRole.Admin", src);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", src);
        Assert.Contains("href=\"@WebRoutes.Update\"", src);
        Assert.Contains("<UpdateBanner />", Read("MUD.Web/Components/Layout/MainLayout.razor"));
        Assert.Contains("AddScoped<UpdateStatusService>", Read("MUD.Web/Program.cs"));
    }

    [Fact]
    public async Task TheBanner_IsShownToAnAdmin_WhileAnOperationRuns_WithTheLink()
    {
        var core = Core(status: new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "build", Branch = "hermes" });
        await using var page = await Harness.Page<MUD.Web.Components.Shared.UpdateBanner>.OpenAsync(core, role: AccountRole.Admin);
        var html = string.Empty;
        for (var i = 0; i < 40 && !html.Contains("mud-update-banner"); i++) { await Task.Delay(50); html = await page.Html(); }
        Assert.Contains("id=\"mud-update-banner\"", html);
        Assert.Contains("Updating core: building...", html);
        Assert.Contains("aria-live=\"polite\"", html);
        Assert.Contains("href=\"/admin/update\"", html);
    }

    [Theory]
    [InlineData(AccountRole.Creator)]
    [InlineData(AccountRole.Player)]
    public async Task TheBanner_IsNeverShownToACreatorOrAPlayer_AndTheirCircuitNeverAsksCore(AccountRole role)
    {
        var core = Core(status: new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "build" });
        await using var page = await Harness.Page<MUD.Web.Components.Shared.UpdateBanner>.OpenAsync(core, role: role);
        await Task.Delay(400);
        var html = await page.Html();
        Assert.DoesNotContain("mud-update-banner", html);
        Assert.DoesNotContain("Updating", html);
        Assert.Empty(core.Deployment.UpdateStatusCalls);
    }

    [Fact]
    public async Task TheBanner_IsAbsentWhenNothingRuns()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Shared.UpdateBanner>.OpenAsync(core, role: AccountRole.Admin);
        await Task.Delay(300);
        Assert.DoesNotContain("mud-update-banner", await page.Html());
    }

    [Fact]
    public async Task ThePage_ShowsTheSectionsInOrder_CoreWebsiteBranch_AndTheOutOfDateOneIsOpen()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core("out_of_date", "up_to_date"), role: AccountRole.Admin);
        var html = await page.Html();
        var heads = Regex.Matches(html, @"<details[^>]*>\s*<summary><h2>([^<]+)</h2>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "Update Core", "Update Website", "Branch", "Log" }, heads);
        Assert.Matches(@"<details[^>]*id=""up-sec-core""[^>]*\bopen\b", html);
        Assert.DoesNotMatch(@"<details[^>]*id=""up-sec-web""[^>]*\bopen\b", html);
        Assert.DoesNotMatch(@"<details[^>]*id=""up-sec-branch""[^>]*\bopen\b", html);
        Assert.Contains("aaaaaaaaaa", html);
        Assert.Contains("bbbbbbbbbb - Fix the thing (3 commits behind, fetched 2026-11-29T12:00:00Z)", html);
        Assert.Contains(">Update Core</button>", html);
        Assert.Contains(">Update Website</button>", html);
        Assert.Contains(">Change branch</button>", html);
    }

    [Fact]
    public async Task EachButton_IsFullWidth_AndDisabledWhileAnOperationRuns()
    {
        var running = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "build", Branch = "hermes" };
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(status: running), role: AccountRole.Admin);
        var html = await page.Html();
        foreach (var id in new[] { "up-start-core", "up-start-web", "up-branch-change" })
        {
            var tag = Regex.Matches(html, @"<button\b[^>]*>").Select(m => m.Value).Single(t => t.Contains($"id=\"{id}\""));
            Assert.Contains("mud-btn-block", tag);
            Assert.Contains("disabled", tag);
        }
        Assert.Contains("id=\"up-phases\"", html);
        Assert.Contains("aria-current=\"step\"", html);
    }

    [Fact]
    public async Task TheButtons_AreEnabledWhenNothingRuns()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        foreach (var id in new[] { "up-start-core", "up-start-web", "up-branch-change" })
        {
            var tag = Regex.Matches(html, @"<button\b[^>]*>").Select(m => m.Value).Single(t => t.Contains($"id=\"{id}\""));
            Assert.DoesNotContain("disabled", tag);
            Assert.Contains("data-mutating", tag);
        }
    }

    [Fact]
    public async Task TheAbortButton_ShowsOnlyWhileTheCountdownCanBeCancelled_AndIsNotAFormCancel()
    {
        var countdown = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "countdown", CanAbort = true, CountdownEndsAt = DateTime.UtcNow.AddSeconds(20).ToString("yyyy-MM-ddTHH:mm:ssZ"), CountdownSeconds = 30, Branch = "hermes" };
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(status: countdown), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("id=\"up-abort\"", html);
        Assert.Contains(">Abort restart</button>", html);
        Assert.DoesNotContain(">Cancel<", html);
        await using var idle = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(), role: AccountRole.Admin);
        Assert.DoesNotContain("up-abort", await idle.Html());
    }

    [Fact]
    public async Task TheBranchSection_HasATextInput_ANativeSelectOfRemoteBranches_AndTheCurrentBranchWithItsSource()
    {
        var status = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Branch = "release-1", BranchSource = "set on the website", ConfiguredRef = "release-1" };
        status.RemoteBranches.AddRange(new[] { "hermes", "release-1" });
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(status: status), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Matches(@"<input[^>]*id=""up-branch-input""[^>]*type=""text""|<input[^>]*type=""text""[^>]*id=""up-branch-input""", html);
        Assert.Contains("value=\"release-1\"", html);
        Assert.Contains("<select", html);
        Assert.Contains("Branches on the remote", html);
        Assert.Contains("<option value=\"hermes\"", html);
        Assert.Contains("(set on the website)", html);
    }

    [Fact]
    public async Task WithNoRemoteBranches_TheSelectIsLeftOut_TheTextBoxRemains()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.DoesNotContain("<select", html);
        Assert.Contains("id=\"up-branch-input\"", html);
    }

    [Fact]
    public async Task NotConfigured_ShowsTheSentence_InsteadOfTheSections()
    {
        var core = new FakeCore { Deployment = { UpdateStatus = new UpdateStatusReply { Result = AdminResult.Refused, Message = "x" } } };
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("Updating from the website is not configured on this host.", html);
        Assert.DoesNotContain("up-start-core", html);
        Assert.DoesNotContain("up-branch-change", html);
    }

    [Fact]
    public async Task WhileTheGameRestarts_ThePageSaysRestartingWaiting_NotAnError()
    {
        var core = Core(status: new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "cutover", Branch = "hermes" });
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Update>.OpenAsync(core, role: AccountRole.Admin);
        core.Unavailable = true;
        await page.Run(async () => { await page.Presenter<UpdatePresenter>().PollAsync(); });
        var html = await page.Invoke("OnParametersSet").ContinueWith(_ => page.Html()).Unwrap();
        Assert.Contains("Restarting... waiting for the game to come back", html);
        Assert.DoesNotContain("class=\"mud-error\"", html);
    }

    [Fact]
    public void TheConfirmationDialogs_KeepTheirCancel_AndThePageHasNoCancelOfItsOwn()
    {
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Equal(2, Regex.Matches(src, "<ConfirmDialog").Count);
        Assert.DoesNotContain(">Cancel<", src);
        Assert.Contains(">Cancel</button>", Read("MUD.Web/Components/Shared/ConfirmDialog.razor"));
        Assert.Contains("@UpdatePresenter.NotConfiguredText", src);
    }

    [Fact]
    public void ThePage_PollsEvery3SecondsWhileRunning_And60WhileIdle_WithoutRelyingOnTheCircuit_AndStopsOnDispose()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), UpdatePresenter.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), UpdatePresenter.HeadRefreshInterval);
        var src = Read("MUD.Web/Components/Pages/Update.razor");
        Assert.Contains("PeriodicTimer(UpdatePresenter.PollInterval)", src);
        Assert.Contains("PeriodicTimer(UpdatePresenter.HeadRefreshInterval)", src);
        Assert.Contains("@implements IDisposable", src);
        Assert.Contains("_polling?.Cancel()", src);
        Assert.Contains("_headTimer?.Cancel()", src);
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
    public void TheBannerAndPhaseCss_UsesPaletteVariablesOnly_44pxTargets_AndWrapsAt360px()
    {
        var css = Read("MUD.Web/wwwroot/css/mobile.css");
        foreach (var name in new[] { "mud-updatebanner", "mud-updatebanner-link", "mud-phase" })
        {
            var rule = Regex.Match(css, @"^\." + name + @" \{[^}]*\}", RegexOptions.Multiline).Value;
            Assert.NotEmpty(rule);
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b|\brgb\(", rule);
            Assert.Contains("min-height: var(--mud-hit)", rule);
        }
        var banner = Regex.Match(css, @"^\.mud-updatebanner \{[^}]*\}", RegexOptions.Multiline).Value;
        Assert.Contains("flex-wrap: wrap", banner);
        Assert.Contains("overflow-wrap: anywhere", banner);
        Assert.Contains("max-width: 100%", banner);
    }

    [Fact]
    public void TheMenu_HasUpdateInTheAdminSection_AfterPlayers_ForAdminsOnly()
    {
        var admin = NavMenu.SectionsFor(true, true).Single(s => s.Id == "admin");
        Assert.Equal(new[] { "Players", "Style guide", "Update", "Usage" }, admin.Items.Select(i => i.Label).ToArray());
        Assert.Equal(WebRoutes.Update, admin.Items.Single(i => i.Label == "Update").Href);
        Assert.DoesNotContain(NavMenu.SectionsFor(true, false).SelectMany(s => s.Items), i => i.Label == "Update");
        Assert.DoesNotContain(NavMenu.SectionsFor(false, false).SelectMany(s => s.Items), i => i.Label == "Update");
    }

    [Fact]
    public void TheClient_CarriesAComponentEnumAndNoFreeTextForTheUpdate()
    {
        var client = Read("MUD.Web/Services/DeploymentClient.cs");
        Assert.Contains("Task<StartUpdateReply> StartUpdateAsync(string token, UpdateComponent component, CancellationToken cancellation = default);", client);
        Assert.Contains("Task<AbortUpdateReply> AbortUpdateAsync(string token, CancellationToken cancellation = default);", client);
        Assert.Contains("Task<SetUpdateBranchReply> SetUpdateBranchAsync(string token, string branch,", client);
        Assert.Equal(typeof(UpdateComponent), typeof(StartUpdateRequest).GetProperty("Component")!.PropertyType);
    }

    [Fact]
    public void TheWebProject_StillHasNoHostAccess_ThePageServiceAndPresenterRunNoProcessAndTouchNoFile()
    {
        foreach (var f in new[] { "MUD.Web/Components/Pages/Update.razor", "MUD.Web/Components/Pages/UpdatePresenter.cs", "MUD.Web/Components/Shared/UpdateProgress.cs", "MUD.Web/Services/UpdateStatusService.cs", "MUD.Web/Components/Shared/UpdateBanner.razor" })
        {
            var src = Read(f);
            foreach (var banned in new[] { "System.Diagnostics", "Process.Start", "System.IO", "File.", "Directory.", "MongoDB" })
            {
                Assert.DoesNotContain(banned, src);
            }
        }
    }
}
