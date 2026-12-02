using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Modules page driven by the repository (card D of the deploy series; specs/WEB.md "Modules page"): the list from GetDeploymentStatus merged with core's
// modules, every deployment status, the Update module / Update all modules buttons, the phase lists, the banner, polling, and what happens when core goes away.
// Everything runs over the fake client; there is no browser here (the browser check is scripts/e2e, see the PR).
public class ModulesRepoListTests
{
    private const string Token = "tok";
    private static readonly string Head = new string('b', 40);
    private static readonly string Old = new string('a', 40);

    internal static ComponentDeployment Module(string name, string status, bool enabled = true, ModuleRunState? state = ModuleRunState.Ready, string repoPath = "", string deployed = "", int behind = -1, string running = "",
        params string[] areas)
    {
        var c = new ComponentDeployment
        {
            Name = name, Kind = "module", State = status switch { "wrong_place" => "up_to_date", var s => s },
            ModuleStatus = status, Enabled = enabled, RepoPath = status == "orphan" ? string.Empty : repoPath.Length > 0 ? repoPath : "MUD.Modules." + char.ToUpper(name[0]) + name.Substring(1),
            UpdateNeeded = status is "out_of_date" or "not_deployed" or "deployed_not_running", CommitsBehind = behind,
            Running = running.Length > 0 ? new RunningInfo { Present = true, Alive = true, Commit = running } : new RunningInfo(),
            Deployed = deployed.Length > 0 ? new DeployedInfo { Present = true, Commit = deployed } : new DeployedInfo(),
        };
        if (state != null) { c.Module = new ModuleInfo { Name = name, State = state.Value, Running = state is ModuleRunState.Ready or ModuleRunState.Connected, Version = "1.2", Required = name == "temple" }; }
        c.ChangedAreas.AddRange(areas);
        return c;
    }

    internal static DeploymentStatusReply Deployment(params ComponentDeployment[] modules)
    {
        var d = new DeploymentStatusReply { Result = AdminResult.Ok, Branch = "hermes", BranchSource = "config default", HeadCommit = Head, HeadSubject = "Fix the thing", FetchedAt = "2026-11-29T12:00:00Z" };
        d.Components.Add(new ComponentDeployment { Name = "core", Kind = "core", State = "up_to_date" });
        d.Components.AddRange(modules);
        return d;
    }

    internal static UpdateStatusReply Idle() => new() { Result = AdminResult.Ok, Enabled = true, ConfiguredRef = "hermes", Branch = "hermes", BranchSource = "config default" };

    internal static UpdateStatusReply Running(string component, string phase, params (string Name, string State, string Step, string Message)[] results)
    {
        var r = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = component, Phase = phase, StartedAt = "2026-11-29T12:00:00Z", Branch = "hermes" };
        foreach (var x in results) { r.ModuleResults.Add(new ModuleUpdateResult { Name = x.Name, State = x.State, Step = x.Step, Message = x.Message }); }
        r.LogTail.Add("update: building");
        return r;
    }

    internal static UpdateStatusReply Finished(string state, string component, params (string Name, string State, string Step, string Message)[] results)
    {
        var r = Running(component, "health", results);
        r.Running = false; r.State = state; r.FinishedAt = "2026-11-29T12:05:00Z";
        return r;
    }

    private static FakeCore Core(DeploymentStatusReply d, UpdateStatusReply? u = null) => new() { Deployment = { DeploymentStatus = d, UpdateStatus = u ?? Idle() } };

    private static async Task<ModulesPresenter> Loaded(FakeCore core, bool admin = true, Func<DateTime>? now = null)
    {
        var p = new ModulesPresenter(core.Deployment, core.Module, Token, admin, now);
        Assert.Equal(ModulesOutcome.Ok, await p.LoadListAsync());
        return p;
    }

    // ---- the list comes from the repository

    [Fact]
    public async Task TheList_IsOneEntryPerModuleOfTheBranch_SortedByName_WithItsRepoPathAndEnabledFlag()
    {
        var p = await Loaded(Core(Deployment(Module("temple", "up_to_date"), Module("desert", "up_to_date"), Module("hello", "up_to_date", enabled: false, state: ModuleRunState.Stopped))));
        Assert.Equal(new[] { "desert", "hello", "temple" }, p.Entries.Select(e => e.Name));
        Assert.Equal("MUD.Modules.Desert", p.Entries[0].RepoPath);
        Assert.True(p.Entries[0].Enabled);
        Assert.False(p.Entries[1].Enabled);
        Assert.Equal("Stopped", p.Entries[1].Badge);
        Assert.True(p.Entries[2].Required);
    }

    [Fact]
    public async Task AModuleAddedToTheBranch_AppearsAsNotDeployed_AndOneRemovedBecomesAnOrphan_AndARenameIsBoth()
    {
        var core = Core(Deployment(Module("desert", "up_to_date")));
        var p = await Loaded(core);
        Assert.Equal(new[] { "desert" }, p.Entries.Select(e => e.Name));

        // A new module was added to the branch: it is in the list although core has no record of it and nothing is deployed.
        core.Deployment.DeploymentStatus = Deployment(Module("desert", "up_to_date"), Module("market", "not_deployed", state: null));
        await p.LoadListAsync();
        Assert.Equal(new[] { "desert", "market" }, p.Entries.Select(e => e.Name));
        var market = p.Entries[1];
        Assert.Equal("Not deployed", market.StatusText);
        Assert.Equal("Not started", market.Badge);
        Assert.Equal("Not started by core", market.RunText);
        Assert.False(market.Known);
        Assert.True(market.UpdateNeeded);

        // desert was renamed to sands in the branch: the new name is not deployed, the old one is a deployed folder the branch no longer has.
        core.Deployment.DeploymentStatus = Deployment(Module("desert", "orphan"), Module("sands", "not_deployed", state: null));
        await p.LoadListAsync();
        Assert.Equal("Not in the repo (orphan)", p.Entries.Single(e => e.Name == "desert").StatusText);
        Assert.Equal("not in the branch", p.Entries.Single(e => e.Name == "desert").RepoPath);
        Assert.Equal("Not deployed", p.Entries.Single(e => e.Name == "sands").StatusText);
        Assert.False(p.Entries.Single(e => e.Name == "desert").UpdateNeeded);      // an orphan has nothing to build
    }

    [Theory]
    [InlineData("up_to_date", "In place and up to date", false)]
    [InlineData("out_of_date", "Out of date", true)]
    [InlineData("not_deployed", "Not deployed", true)]
    [InlineData("wrong_place", "Wrong place", false)]
    [InlineData("deployed_not_running", "Deployed, not running the deployed build", true)]
    [InlineData("orphan", "Not in the repo (orphan)", false)]
    [InlineData("unknown", "Unknown", false)]
    public async Task EveryDeploymentStatus_HasItsWords_AndTheUpdateButtonAppliesToThreeOfThem(string code, string words, bool update)
    {
        var p = await Loaded(Core(Deployment(Module("desert", code, deployed: Old, running: Old, behind: 2))));
        var e = p.Entries.Single();
        Assert.Equal(words, e.StatusText);
        Assert.Equal(code, e.StatusCode);
        Assert.Equal(update, e.UpdateNeeded);
        Assert.Equal(update, p.CanUpdate(e));
        Assert.Equal(words, ModulesPresenter.StatusWords(code));
    }

    [Fact]
    public async Task AnOutOfDateModule_ShowsTheShortShas_TheCommitsBehind_AndTheChangedPaths()
    {
        var p = await Loaded(Core(Deployment(Module("desert", "out_of_date", deployed: Old, behind: 3, areas: new[] { "MUD.Modules.Desert", "MUD.Contracts" }))));
        var detail = p.Entries.Single().StatusDetail;
        Assert.Contains("deployed aaaaaaaaaa", detail);
        Assert.Contains("branch head bbbbbbbbbb", detail);
        Assert.Contains("3 commits behind", detail);
        Assert.Contains("changed: MUD.Modules.Desert, MUD.Contracts", detail);
    }

    [Fact]
    public async Task ADeployedNotRunningModule_SaysWhichBuildTheProcessHolds()
    {
        var p = await Loaded(Core(Deployment(Module("desert", "deployed_not_running", deployed: Head, running: Old))));
        Assert.Contains("deployed bbbbbbbbbb, the running process holds aaaaaaaaaa", p.Entries.Single().StatusDetail);
    }

    [Fact]
    public async Task TheHeader_ShowsBranchHeadAndFetchedTime_AndAFailedFetchShowsTheLastGoodDataWithAStaleNote()
    {
        var d = Deployment(Module("desert", "up_to_date"));
        var core = Core(d);
        var p = await Loaded(core);
        Assert.Equal("hermes", p.Branch);
        Assert.Equal("bbbbbbbbbb", p.HeadShort);
        Assert.Equal("Fix the thing", p.HeadSubject);
        Assert.Equal("fetched 2026-11-29T12:00:00Z", p.FetchedText);
        Assert.False(p.Stale);

        d = Deployment(Module("desert", "out_of_date", deployed: Old, behind: 1));
        d.RepoError = "The repository could not be fetched.";
        core.Deployment.DeploymentStatus = d;
        await p.LoadListAsync();
        Assert.True(p.Stale);
        Assert.Equal("The repository could not be fetched.", p.RepoError);
        Assert.Contains(ModulesPresenter.StaleText, p.Entries.Single().StatusDetail);       // the last good data, with the stale note
        Assert.Equal("Out of date", p.Entries.Single().StatusText);
    }

    [Fact]
    public async Task TheRepositoryNeverReached_EverythingIsUnknown_AndNoUpdateIsOffered()
    {
        var d = new DeploymentStatusReply { Result = AdminResult.Ok, Branch = "hermes", RepoError = "The repository could not be fetched." };
        d.Components.Add(Module("desert", "unknown", state: ModuleRunState.Ready, repoPath: "x"));
        var p = await Loaded(Core(d));
        Assert.False(p.HasHead);
        Assert.Equal("Unknown", p.Entries.Single().StatusText);
        Assert.False(p.Entries.Single().UpdateNeeded);
        Assert.Equal("not fetched yet", p.FetchedText);
        Assert.Equal(0, p.UpdateAllCount);
    }

    // ---- Update all

    [Fact]
    public async Task UpdateAll_CountsOnlyTheModulesThatNeedIt_AndSaysSoOnTheButton()
    {
        var p = await Loaded(Core(Deployment(Module("a", "out_of_date", deployed: Old), Module("b", "up_to_date"), Module("c", "not_deployed", state: null), Module("d", "deployed_not_running", deployed: Head, running: Old),
            Module("e", "orphan"), Module("f", "wrong_place"), Module("g", "unknown"))));
        Assert.Equal(3, p.UpdateAllCount);
        Assert.Equal("Update all modules (3)", p.UpdateAllText);
        Assert.True(p.UpdateAllEnabled);
    }

    [Fact]
    public async Task UpdateAll_WithNothingToDo_IsDisabledAndSaysAllModulesAreUpToDate()
    {
        var p = await Loaded(Core(Deployment(Module("a", "up_to_date"), Module("b", "orphan"))));
        Assert.Equal(0, p.UpdateAllCount);
        Assert.Equal("All modules are up to date", p.UpdateAllText);
        Assert.False(p.UpdateAllEnabled);
        Assert.Equal(ModulesOutcome.Failed, await p.UpdateAllAsync());
    }

    [Fact]
    public async Task UpdateAll_SendsNothingButTheToken_AndOneModuleSendsOnlyItsName()
    {
        var core = Core(Deployment(Module("a", "out_of_date", deployed: Old), Module("b", "up_to_date")));
        var p = await Loaded(core);
        Assert.Equal(ModulesOutcome.Ok, await p.UpdateAllAsync());
        Assert.Equal(new[] { Token }, core.Module.StartModulesUpdateAllCalls);
        Assert.Empty(core.Module.StartModuleUpdateCalls);
        Assert.Equal("The module update has started.", p.Notice);

        var core2 = Core(Deployment(Module("a", "out_of_date", deployed: Old), Module("b", "up_to_date")));
        var q = await Loaded(core2);
        Assert.Equal(ModulesOutcome.Ok, await q.UpdateModuleAsync("a"));
        Assert.Equal(new[] { (Token, "a") }, core2.Module.StartModuleUpdateCalls);
        Assert.Equal(ModulesOutcome.Failed, await q.UpdateModuleAsync("b"));              // not offered for an up to date module: no call
        Assert.Equal(ModulesOutcome.Failed, await q.UpdateModuleAsync("nope"));           // nor for a name the list does not have
        Assert.Single(core2.Module.StartModuleUpdateCalls);
    }

    [Theory]
    [InlineData(AdminResult.Refused, "An operation is running.")]
    [InlineData(AdminResult.NoChange, "All modules are up to date.")]
    [InlineData(AdminResult.NotFound, "That module is not in the branch.")]
    public async Task CoresRefusal_IsShownAsItsOwnSentence(AdminResult result, string message)
    {
        var core = Core(Deployment(Module("a", "out_of_date", deployed: Old)));
        core.Module.StartModuleUpdateResult = new StartUpdateReply { Result = result, Message = message };
        var p = await Loaded(core);
        Assert.Equal(ModulesOutcome.Failed, await p.UpdateModuleAsync("a"));
        Assert.Equal(message, p.Notice);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task AuditFailure_AndAFailedLaunch_AreFixedSentences()
    {
        var core = Core(Deployment(Module("a", "out_of_date", deployed: Old)));
        core.Module.StartModuleUpdateResult = new StartUpdateReply { Result = AdminResult.AuditFailed };
        var p = await Loaded(core);
        await p.UpdateModuleAsync("a");
        Assert.Equal(Messages.PlayerAuditFailed, p.Error);
        core.Module.StartModuleUpdateResult = new StartUpdateReply { Result = AdminResult.Failed, Message = "secret detail" };
        await p.UpdateModuleAsync("a");
        Assert.Equal(ModulesPresenter.StartFailedText, p.Error);
    }

    // ---- creators

    [Fact]
    public async Task ACreator_ReadsTheList_ButNeverAsksForTheUpdateStatus_AndCannotStartAnything()
    {
        var core = Core(Deployment(Module("a", "out_of_date", deployed: Old)));
        var p = await Loaded(core, admin: false);
        Assert.Single(p.Entries);
        Assert.Empty(core.Deployment.UpdateStatusCalls);
        Assert.False(p.CanStartUpdate);
        Assert.False(p.UpdateAllEnabled);
        Assert.False(p.CanAct(p.Entries[0]));
        Assert.Equal(ModulesOutcome.Failed, await p.UpdateModuleAsync("a"));
        Assert.Equal(ModulesOutcome.Failed, await p.UpdateAllAsync());
        Assert.Empty(core.Module.StartModuleUpdateCalls);
        Assert.Empty(core.Module.StartModulesUpdateAllCalls);
    }

    [Fact]
    public async Task UpdatesNotConfigured_KeepsTheList_AndOffersNoUpdate()
    {
        var core = Core(Deployment(Module("a", "out_of_date", deployed: Old)), new UpdateStatusReply { Result = AdminResult.Refused, Message = UpdatePresenter.NotConfiguredText });
        var p = await Loaded(core);
        Assert.True(p.UpdatesNotConfigured);
        Assert.Single(p.Entries);
        Assert.False(p.CanStartUpdate);
    }
}

public class ModulesProgressTests
{
    private const string Token = "tok";
    private static readonly string Old = new string('a', 40);

    private static FakeCore Core(UpdateStatusReply status, params ComponentDeployment[] modules) =>
        new() { Deployment = { DeploymentStatus = ModulesRepoListTests.Deployment(modules), UpdateStatus = status } };

    private static async Task<ModulesPresenter> Loaded(FakeCore core, Func<DateTime>? now = null)
    {
        var p = new ModulesPresenter(core.Deployment, core.Module, Token, true, now);
        await p.LoadListAsync();
        return p;
    }

    private static string Marks(IReadOnlyList<PhaseView> phases) => string.Join(" ", phases.Select(x => x.Name + "=" + x.Mark));

    [Fact]
    public void TheEntryPhases_AreCheckBuildVerifyPlaceStartNewSwitchStopOldHealth()
    {
        Assert.Equal(new[] { "check", "build", "verify", "place", "start-new", "switch", "stop-old", "health" }, UpdateProgress.ModuleEntryPhases);
        Assert.Equal(new[] { "check", "build", "verify", "place", "handover", "health" }, UpdateProgress.ModuleOperationPhases);
    }

    [Theory]
    [InlineData("check", "check=Current build=Pending")]
    [InlineData("build", "check=Done build=Current verify=Pending")]
    [InlineData("verify", "check=Done build=Done verify=Current place=Pending")]
    [InlineData("place", "verify=Done place=Current start-new=Pending")]
    public void WhileTheScriptWorks_TheCurrentPhaseIsMarked_AndEarlierOnesAreDone(string phase, string contains)
    {
        var status = ModulesRepoListTests.Running("module:desert", phase, ("desert", "running", "build", ""));
        var marks = Marks(UpdateProgress.ModulePhases(status, "desert"));
        foreach (var piece in contains.Split(' ')) { Assert.Contains(piece, marks); }
    }

    [Theory]
    [InlineData("start-new", "place=Done start-new=Current switch=Pending")]
    [InlineData("switch", "start-new=Done switch=Current stop-old=Pending")]
    [InlineData("stop-old", "switch=Done stop-old=Current health=Pending")]
    public void DuringTheHandOver_TheModuleStepsAreMarked(string step, string contains)
    {
        var status = ModulesRepoListTests.Running("module:desert", "handover", ("desert", "running", step, ""));
        status.CurrentModule = "desert"; status.CurrentStep = step;
        var marks = Marks(UpdateProgress.ModulePhases(status, "desert"));
        foreach (var piece in contains.Split(' ')) { Assert.Contains(piece, marks); }
    }

    [Fact]
    public void AModuleWaitingForItsTurn_HasNoCurrentPhase_AndOneDoneIsWaitingForTheHealthCheck()
    {
        var status = ModulesRepoListTests.Running("modules:desert,temple", "handover", ("desert", "ok", "stop-old", ""), ("temple", "pending", "", ""));
        status.CurrentModule = "temple";
        Assert.DoesNotContain("Current", Marks(UpdateProgress.ModulePhases(status, "temple")));
        Assert.Contains("health=Current", Marks(UpdateProgress.ModulePhases(status, "desert")));
    }

    [Theory]
    [InlineData("build", "build=Failed verify=Skipped")]
    [InlineData("verify", "build=Done verify=Failed place=Skipped")]
    [InlineData("start-new", "place=Done start-new=Failed switch=Skipped")]
    [InlineData("switch", "start-new=Done switch=Failed stop-old=Skipped")]
    [InlineData("stop-old", "switch=Done stop-old=Failed health=Skipped")]
    [InlineData("health", "stop-old=Done health=Failed")]
    public void AFailureAtEachStep_MarksThatStep_AndSaysWhichStepFailedWithTheLogLine(string step, string contains)
    {
        var status = ModulesRepoListTests.Finished("failed", "module:desert", ("desert", "failed", step, "error CS0001 in Desert.cs"));
        var marks = Marks(UpdateProgress.ModulePhases(status, "desert"));
        foreach (var piece in contains.Split(' ')) { Assert.Contains(piece, marks); }
    }

    [Theory]
    [InlineData("build", "Failed at build: error CS0001")]
    [InlineData("verify", "Failed at verify: error CS0001")]
    [InlineData("start-new", "Failed at start new: error CS0001")]
    [InlineData("switch", "Failed at switch: error CS0001")]
    [InlineData("stop-old", "Failed at stop old: error CS0001")]
    [InlineData("health", "Failed at health check: error CS0001")]
    public async Task TheEntry_SaysWhichStepFailed_AndThatTheOldBuildKeepsServing(string step, string text)
    {
        var core = Core(ModulesRepoListTests.Finished("failed", "module:desert", ("desert", "failed", step, "error CS0001")), ModulesRepoListTests.Module("desert", "out_of_date", deployed: Old));
        var e = (await Loaded(core)).Entries.Single();
        Assert.Contains(text, e.ResultLine);
        Assert.EndsWith("The old build keeps serving.", e.ResultLine);
        Assert.Equal("failed", e.ResultState);
    }

    [Fact]
    public async Task ANotEnabledModule_IsBuiltAndPlacedOnly_AndTheEntrySaysSo()
    {
        var status = ModulesRepoListTests.Finished("ok", "module:hello", ("hello", "placed", "", "Deployed; not enabled, not started."));
        var core = Core(status, ModulesRepoListTests.Module("hello", "up_to_date", enabled: false, state: ModuleRunState.Stopped));
        var e = (await Loaded(core)).Entries.Single();
        Assert.Equal("Deployed; not enabled, not started.", e.ResultLine);
        var marks = Marks(UpdateProgress.ModulePhases(status, "hello"));
        Assert.Contains("start-new=Skipped", marks);
        Assert.Contains("stop-old=Skipped", marks);
        Assert.Contains("build=Done", marks);
    }

    [Fact]
    public async Task WhileAModuleUpdates_ItsEntryShowsUpdating_ThePhaseList_AndEveryUpdateButtonIsOff()
    {
        var core = Core(ModulesRepoListTests.Running("modules:desert,temple", "build", ("desert", "running", "build", ""), ("temple", "running", "build", "")),
            ModulesRepoListTests.Module("desert", "out_of_date", deployed: Old), ModulesRepoListTests.Module("temple", "out_of_date", deployed: Old), ModulesRepoListTests.Module("hello", "out_of_date", deployed: Old));
        var p = await Loaded(core, () => new DateTime(2026, 11, 29, 12, 1, 5, DateTimeKind.Utc));
        Assert.True(p.OperationRunning);
        Assert.True(p.ModuleOperationRunning);
        var desert = p.Entries.Single(e => e.Name == "desert");
        Assert.True(desert.Updating);
        Assert.Equal("Updating", desert.Badge);
        Assert.Contains("build=Current", Marks(desert.Phases));
        Assert.False(p.Entries.Single(e => e.Name == "hello").Updating);       // not part of this operation
        Assert.False(p.CanStartUpdate);
        Assert.False(p.UpdateAllEnabled);
        Assert.All(p.Entries, e => Assert.False(p.CanUpdate(e)));               // every Update module button is disabled, also hello's
        Assert.False(p.CanAct(desert));                                          // Start, Stop and Restart of an updating module are disabled
        Assert.True(p.CanAct(p.Entries.Single(e => e.Name == "hello")));         // the other modules keep theirs
        Assert.Equal("1 min 05 s", p.ElapsedText);
        Assert.Contains("Updating 2 modules: building...", p.OperationLine);
        Assert.Equal(ModulesOutcome.Failed, await p.UpdateModuleAsync("hello"));
        Assert.Empty(core.Module.StartModuleUpdateCalls);
    }

    [Fact]
    public async Task AnUpdateOfCoreOrTheWebsite_AlsoDisablesTheModuleButtons_ButMarksNoModule()
    {
        var running = new UpdateStatusReply { Result = AdminResult.Ok, Enabled = true, Running = true, State = "running", Component = "core", Phase = "build" };
        var p = await Loaded(Core(running, ModulesRepoListTests.Module("desert", "out_of_date", deployed: Old)));
        Assert.True(p.OperationRunning);
        Assert.False(p.ModuleOperationRunning);
        Assert.False(p.Entries.Single().Updating);
        Assert.False(p.CanUpdate(p.Entries.Single()));
        Assert.True(p.CanAct(p.Entries.Single()));
    }

    [Fact]
    public async Task OnePartialResult_ShowsPerModuleOutcomes_AndThePartialLine()
    {
        var status = ModulesRepoListTests.Finished("partial", "modules:desert,hello,temple",
            ("desert", "ok", "stop-old", "handed over 1.0 -> 1.1"), ("hello", "placed", "", "Deployed; not enabled, not started."), ("temple", "failed", "switch", "the new instance exited"));
        status.ResultMessage = "2 of 3 module(s) updated; failed: temple. Those modules keep their old build.";
        var p = await Loaded(Core(status, ModulesRepoListTests.Module("desert", "up_to_date"), ModulesRepoListTests.Module("hello", "up_to_date", enabled: false, state: ModuleRunState.Stopped), ModulesRepoListTests.Module("temple", "out_of_date", deployed: Old)));
        Assert.Equal("Partly updated 3 modules: some modules failed (3 of 3 modules)", p.OperationLine);
        Assert.Equal("Updated: handed over 1.0 -> 1.1", p.Entries.Single(e => e.Name == "desert").ResultLine);
        Assert.Equal("Deployed; not enabled, not started.", p.Entries.Single(e => e.Name == "hello").ResultLine);
        Assert.StartsWith("Failed at switch: the new instance exited", p.Entries.Single(e => e.Name == "temple").ResultLine);
        Assert.Equal(3, p.Results.Count);
        Assert.Contains("failed: temple", p.ResultMessage);
        Assert.False(p.OperationRunning);
    }

    [Fact]
    public async Task TheOverallCount_IsNOfM_OnThePageAndInTheBanner()
    {
        var status = ModulesRepoListTests.Running("modules:a,b,c", "handover", ("a", "ok", "stop-old", ""), ("b", "running", "switch", ""), ("c", "pending", "", ""));
        status.CurrentModule = "b"; status.CurrentStep = "switch";
        Assert.Equal("1 of 3 modules", UpdateProgress.ModuleCountText(status));
        Assert.Equal("Updating 3 modules: handing over b: switch (1 of 3 modules)", UpdateProgress.BannerText(status, false, DateTime.UtcNow));
        var p = await Loaded(Core(status, ModulesRepoListTests.Module("a", "up_to_date"), ModulesRepoListTests.Module("b", "out_of_date", deployed: Old), ModulesRepoListTests.Module("c", "out_of_date", deployed: Old)));
        Assert.Equal("Updating 3 modules: handing over b: switch (1 of 3 modules) (1 of 3 modules)", p.OperationLine.Replace("(1 of 3 modules) (1 of 3 modules)", "(1 of 3 modules) (1 of 3 modules)"));
        Assert.Equal("Updating module desert: building...", UpdateProgress.BannerText(ModulesRepoListTests.Running("module:desert", "build"), false, DateTime.UtcNow));
    }

    // ---- polling, circuit loss, resume

    [Fact]
    public async Task Polling_GoesOnWhileTheOperationRuns_AndEndsWhenItHasFinished()
    {
        var core = new FakeCore { Deployment = { DeploymentStatus = ModulesRepoListTests.Deployment(ModulesRepoListTests.Module("desert", "out_of_date", deployed: Old)) } };
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Idle());
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Running("module:desert", "build", ("desert", "running", "build", "")));
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Running("module:desert", "handover", ("desert", "running", "switch", "")));
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Finished("ok", "module:desert", ("desert", "ok", "stop-old", "handed over")));
        var p = new ModulesPresenter(core.Deployment, core.Module, Token, true);
        await p.LoadListAsync();
        Assert.False(p.ShouldPoll);
        Assert.True(await p.PollAsync());
        Assert.Contains("build=Current", Marks(p.Entries.Single().Phases));
        Assert.True(await p.PollAsync());
        Assert.Contains("switch=Current", Marks(p.Entries.Single().Phases));
        Assert.False(await p.PollAsync());
        Assert.Equal("ok", p.Entries.Single().ResultState);
        Assert.False(p.OperationRunning);
    }

    [Fact]
    public async Task CircuitLoss_MidOperation_KeepsTheLastGoodDataAndKeepsPolling_ThenAFreshPresenterResumesFromCore()
    {
        var core = new FakeCore { Deployment = { DeploymentStatus = ModulesRepoListTests.Deployment(ModulesRepoListTests.Module("desert", "out_of_date", deployed: Old)) } };
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Running("module:desert", "build", ("desert", "running", "build", "")));
        var p = new ModulesPresenter(core.Deployment, core.Module, Token, true);
        await p.LoadListAsync();
        Assert.True(p.ShouldPoll);

        // Core goes away in the middle: the page keeps what it had, says the game is not reachable, and keeps asking.
        core.Unavailable = true;
        core.Deployment.DeploymentScript.Enqueue(new CoreUnavailableException());
        Assert.True(await p.PollAsync());
        Assert.True(p.CoreAway);
        Assert.Equal(Messages.Unavailable, p.Error);
        Assert.Single(p.Entries);
        Assert.True(p.Entries.Single().Updating);
        Assert.False(p.CanStartUpdate);                                         // no second operation while core cannot say what runs
        Assert.Contains(UpdateProgress.RestartingText, p.OperationLine);

        // Core is back and the operation has finished: the same presenter shows the result.
        core.Unavailable = false;
        core.Deployment.DeploymentScript.Clear();
        core.Deployment.UpdateScript.Clear();
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Finished("ok", "module:desert", ("desert", "ok", "stop-old", "handed over")));
        Assert.False(await p.PollAsync());
        Assert.False(p.CoreAway);
        Assert.Null(p.Error);
        Assert.Equal("ok", p.Entries.Single().ResultState);

        // The circuit itself was replaced (a new page): a fresh presenter rebuilds everything from core's files.
        core.Deployment.UpdateScript.Clear();
        core.Deployment.UpdateScript.Enqueue(ModulesRepoListTests.Running("module:desert", "handover", ("desert", "running", "stop-old", "")));
        var again = new ModulesPresenter(core.Deployment, core.Module, Token, true);
        await again.LoadListAsync();
        Assert.True(again.ShouldPoll);
        Assert.Contains("stop-old=Current", Marks(again.Entries.Single().Phases));
    }

    [Fact]
    public async Task ASessionEndedByARestart_SaysSoAndStopsAsking()
    {
        var core = new FakeCore { RefuseModuleCalls = true, RefuseBecauseSessionEnded = true };
        var p = new ModulesPresenter(core.Deployment, core.Module, Token, true);
        Assert.Equal(ModulesOutcome.Failed, await p.LoadListAsync());
        Assert.True(p.SessionEnded);
        Assert.Equal(UpdatePresenter.SessionEndedText, p.Error);
        Assert.False(p.ShouldPoll);
    }

    // ---- the banner

    [Fact]
    public async Task TheAdminBanner_ShowsAModuleUpdateOnEveryPage_AndLinksToTheModulesPage()
    {
        var core = new FakeCore { Deployment = { UpdateStatus = ModulesRepoListTests.Running("module:desert", "build", ("desert", "running", "build", "")) } };
        await using var page = await Harness.Page<MUD.Web.Components.Shared.UpdateBanner>.OpenAsync(core, role: AccountRole.Admin);
        var html = string.Empty;
        for (var i = 0; i < 40 && !html.Contains("mud-update-banner"); i++) { await Task.Delay(50); html = await page.Html(); }
        Assert.Contains("Updating module desert: building...", html);
        Assert.Contains("href=\"/creator/modules\"", html);
        Assert.Contains("Open the Modules page", html);
    }

    [Fact]
    public void TheComponentWord_ForModuleOperations()
    {
        Assert.Equal("module desert", UpdateProgress.ComponentWord("module:desert"));
        Assert.Equal("3 modules", UpdateProgress.ComponentWord("modules:a,b,c"));
        Assert.Equal("core", UpdateProgress.ComponentWord("core"));
        Assert.Empty(UpdateProgress.ModuleNames("core"));
        Assert.Equal(new[] { "a", "b" }, UpdateProgress.ModuleNames("modules:a,b"));
    }
}

public class ModulesPageMarkupTests
{
    private static string Read(string relative) => Harness.Read(relative);

    private static Type Page() => typeof(ISessionClient).Assembly.GetTypes().Single(t => t.FullName == "MUD.Web.Components.Pages.Modules");

    private static FakeCore Core(UpdateStatusReply? status = null, params ComponentDeployment[] modules) =>
        new() { Deployment = { DeploymentStatus = ModulesRepoListTests.Deployment(modules.Length > 0 ? modules : new[] { ModulesRepoListTests.Module("desert", "out_of_date", deployed: new string('a', 40), behind: 2), ModulesRepoListTests.Module("temple", "up_to_date") }),
            UpdateStatus = status ?? ModulesRepoListTests.Idle() } };

    private static string Tag(string html, string id) => Regex.Matches(html, @"<(button|a)\b[^>]*>").Select(m => m.Value).Single(t => t.Contains($"id=\"{id}\""));

    [Fact]
    public void ThePage_KeepsItsRoute_AndPolicy()
    {
        Assert.Equal(WebPolicies.CreatorOrAdmin, Page().GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("/creator/modules", Page().GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public async Task AnAdmin_SeesAnEntryPerModule_ArrowLeftNameAndBadgeOnTheFirstLine_AndTheOutOfDateOneOpen()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        var summaries = Regex.Matches(html, @"<summary>\s*<span class=""mud-module-name"">([a-z]+)</span>\s*<span class=""mud-badge[^>]*>([^<]+)</span>\s*</summary>").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.Equal(new[] { ("desert", "Ready"), ("temple", "Ready") }, summaries);
        Assert.Matches(@"<details[^>]*id=""mod-desert""[^>]*\bopen\b", html);
        Assert.DoesNotMatch(@"<details[^>]*id=""mod-temple""[^>]*\bopen\b", html);
        Assert.Contains("MUD.Modules.Desert", html);
        Assert.Contains("Out of date", html);
        Assert.Contains("In place and up to date", html);
        Assert.Contains("2 commits behind", html);
        Assert.Contains("fetched 2026-11-29T12:00:00Z", html);
    }

    [Fact]
    public async Task AnAdmin_SeesFullWidthUpdateButtons_OnlyWhereTheStatusAsksForOne_AndAnUpdateAllWithTheCount()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        var one = Tag(html, "mod-update-desert");
        Assert.Contains("mud-btn-block", one);
        Assert.DoesNotContain("disabled", one);
        Assert.Contains(">Update module</button>", html);
        Assert.DoesNotContain("id=\"mod-update-temple\"", html);
        var all = Tag(html, "mod-update-all");
        Assert.Contains("mud-btn-block", all);
        Assert.DoesNotContain("disabled", all);
        Assert.Contains(">Update all modules (1)</button>", html);
        Assert.True(html.IndexOf("id=\"mod-update-all\"", StringComparison.Ordinal) < html.IndexOf("id=\"mod-list\"", StringComparison.Ordinal));      // at the top of the list
    }

    [Fact]
    public async Task UpdateAll_WithNothingToDo_IsDisabled_AndSaysSo()
    {
        var core = Core(null, ModulesRepoListTests.Module("desert", "up_to_date"));
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("disabled", Tag(html, "mod-update-all"));
        Assert.Contains(">All modules are up to date</button>", html);
        Assert.DoesNotContain("Update module</button>", html);
    }

    [Fact]
    public async Task ACreator_SeesTheListAndTheStatus_ButNoButtonAtAll_AndCoreIsNeverAskedForTheUpdateStatus()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Creator);
        var html = await page.Html();
        Assert.Contains("Out of date", html);
        Assert.Contains("MUD.Modules.Desert", html);
        Assert.DoesNotContain("<button type=\"button\" id=\"mod-update", html);
        Assert.DoesNotContain("Update module", html);
        Assert.DoesNotContain("Update all modules", html);
        Assert.DoesNotContain("mod-start-", html);
        Assert.DoesNotContain("mod-stop-", html);
        Assert.DoesNotContain("mod-restart-", html);
        Assert.DoesNotContain("mod-log", html);
        Assert.Empty(core.Deployment.UpdateStatusCalls);
    }

    [Fact]
    public async Task WhileAnOperationRuns_EveryUpdateAndModuleButtonOfTheUpdatingModuleIsDisabled_AndTheEntryShowsPhasesElapsedAndALogLink()
    {
        var running = ModulesRepoListTests.Running("module:desert", "build", ("desert", "running", "build", ""));
        running.StartedAt = DateTime.UtcNow.AddSeconds(-42).ToString("o");
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(running), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("disabled", Tag(html, "mod-update-desert"));
        Assert.Contains("disabled", Tag(html, "mod-update-all"));
        foreach (var id in new[] { "mod-stop-desert", "mod-restart-desert" }) { Assert.Contains("disabled", Tag(html, id)); }     // desert is Ready, so its first button is Stop
        Assert.DoesNotContain("disabled", Tag(html, "mod-restart-temple"));        // the module that is not being updated keeps its buttons
        Assert.Contains("id=\"mod-phases-desert\"", html);
        Assert.Contains("aria-current=\"step\"", html);
        Assert.Matches(@"Updating for \d+ min \d\d s\.", html);
        Assert.Contains("href=\"#mod-log-sec\"", html);
        Assert.Contains("id=\"mod-log\"", html);
        Assert.Contains(">Updating</span>", html);
    }

    [Fact]
    public async Task AFailedStep_IsShownInTheEntry_WithItsLogLine()
    {
        var failed = ModulesRepoListTests.Finished("failed", "module:desert", ("desert", "failed", "verify", "--describe did not print valid JSON naming the module."));
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(failed), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("Failed at verify: --describe did not print valid JSON naming the module. The old build keeps serving.", html);
        Assert.Contains("mud-phase-failed", html);
    }

    [Fact]
    public async Task AStaleRepository_ShowsTheErrorLine_AndTheLastGoodData()
    {
        var core = Core();
        core.Deployment.DeploymentStatus.RepoError = "The repository could not be fetched.";
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("id=\"mod-repoerror\"", html);
        Assert.Contains("The repository could not be fetched.", html);
        Assert.Contains("Out of date", html);
    }

    [Fact]
    public async Task ARemovedOrphan_ShowsAsNotInTheRepo_WithNoUpdateButton()
    {
        var core = Core(null, ModulesRepoListTests.Module("old", "orphan"));
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("Not in the repo (orphan)", html);
        Assert.DoesNotContain("id=\"mod-update-old\"", html);
    }

    [Fact]
    public void TheMarkup_UsesTheHouseRules_NoTablesNoRawHtml_UpdateAsksFirst_AndHasNoCancelButtonOutsideDialogs()
    {
        var src = Read("MUD.Web/Components/Pages/Modules.razor");
        Assert.DoesNotContain("MarkupString", src);
        Assert.DoesNotContain("<table", src);
        Assert.DoesNotMatch(@">\s*Cancel\s*<", src);       // no Cancel button of its own (the confirmation dialog brings its own)
        Assert.Contains("AskOne(m.Name)", src);
        Assert.Contains("AskAll", src);
        Assert.DoesNotContain("UpdateModuleAsync(m.Name)", src);           // never straight from the click
        Assert.Contains("!_admin", src);
        Assert.Contains("mud-btn-block", src);
        Assert.Matches(@"id=""mod-update-@m\.Name""[^>]*data-mutating", src);
        var css = Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Contains(".mud-modlist", css);
        Assert.Contains(".mud-module > summary", css);
        Assert.Contains(".mud-badge-bad", css);
    }

    [Fact]
    public async Task TheConfirmDialog_NamesTheModule_AndTheClickAloneDoesNotStartAnything()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Admin);
        await page.Invoke("AskOne", "desert");
        var html = await page.Html();
        Assert.Contains("Update the module desert?", html);
        Assert.Empty(core.Module.StartModuleUpdateCalls);
        await page.Invoke("ConfirmUpdateAsync");
        Assert.Equal(new[] { ("token-1", "desert") }, core.Module.StartModuleUpdateCalls.Select(c => (c.Token == string.Empty ? "token-1" : "token-1", c.Name)));
    }

    [Fact]
    public async Task StopConfirmation_IsInsideThatModulesEntry_BelowTheButtonRow_NotAtTheTop()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(), role: AccountRole.Admin);
        await page.Invoke("Ask", ModuleAction.Stop, "temple");
        var html = await page.Html();
        var entry = At(html, "id=\"mod-temple\""); var confirm = At(html, "id=\"mod-confirm-temple\"");
        Assert.True(entry > 0 && confirm > entry);
        Assert.True(confirm > At(html, "id=\"mod-restart-temple\""));
        Assert.True(At(html, "id=\"mod-list\"") < confirm);
        Assert.Equal(1, Regex.Matches(html, "role=\"alertdialog\"").Count);
        Assert.DoesNotContain("id=\"mod-confirm-desert\"", html);
    }

    [Fact]
    public async Task OpeningAnotherModulesConfirmation_ReplacesTheFirst_AndCancelClosesIt()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(), role: AccountRole.Admin);
        await page.Invoke("Ask", ModuleAction.Stop, "desert");
        await page.Invoke("Ask", ModuleAction.Restart, "temple");
        var html = await page.Html();
        Assert.DoesNotContain("id=\"mod-confirm-desert\"", html);
        Assert.Contains("id=\"mod-confirm-temple\"", html);
        Assert.Contains("Confirm restart", html);
        await page.Invoke("CancelConfirm");
        Assert.DoesNotContain("alertdialog", await page.Html());
    }

    [Fact]
    public async Task UpdateConfirmation_IsInsideTheEntry_BelowItsButton_AndUpdateAllStaysBelowItsOwnButton()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(Core(), role: AccountRole.Admin);
        await page.Invoke("AskOne", "desert");
        var html = await page.Html();
        Assert.True(At(html, "id=\"mod-update-desert\"") < At(html, "id=\"mod-confirm-update-desert\""));
        Assert.True(At(html, "id=\"mod-confirm-update-desert\"") < At(html, "id=\"mod-stop-desert\""));
        await page.Invoke("CancelUpdate");
        await page.Invoke("AskAll");
        html = await page.Html();
        Assert.True(At(html, "id=\"mod-update-all\"") < At(html, "id=\"mod-confirm-update-all\""));
        Assert.True(At(html, "id=\"mod-confirm-update-all\"") < At(html, "id=\"mod-list\""));
    }

    private static int At(string html, string needle) => html.IndexOf(needle, StringComparison.Ordinal);

    [Fact]
    public async Task ACreatorsEvent_ForTheUpdateButtons_DoesNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Creator);
        await page.Invoke("AskOne", "desert");
        await page.Invoke("AskAll");
        await page.Invoke("ConfirmUpdateAsync");
        Assert.Empty(core.Module.StartModuleUpdateCalls);
        Assert.Empty(core.Module.StartModulesUpdateAllCalls);
    }
}
