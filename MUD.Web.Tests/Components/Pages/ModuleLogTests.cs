using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Log section of each module on the Modules page (specs/WEB_BLAZOR.md "Modules page: module log"): lazy load, polling, error marking, Show more, unavailable.
public class ModuleLogViewTests
{
    private const string Token = "tok";

    private static FakeModuleClient Client(int lines = 5)
    {
        var c = new FakeModuleClient();
        for (var i = 1; i <= lines; i++) { c.AddLog(i, i % 2 == 0 ? "err" : "out", "line " + i); }
        return c;
    }

    private static ModuleLogLine Line(string source, string text) => new() { Id = 1, Source = source, Text = text };

    [Fact]
    public async Task NothingIsAskedForUntilTheSectionIsOpened_ThenTheNewest200LinesAreLoaded()
    {
        var client = Client(300);
        var view = new ModulesPresenter(new FakeDeploymentClient(), client, Token, true).LogOf("desert");
        Assert.False(view.Loaded);
        Assert.Empty(client.ModuleLogCalls);

        await view.SetOpenAsync(true);
        Assert.Equal(new[] { ("desert", 0L, 200) }, client.ModuleLogCalls);
        Assert.Equal(200, view.Lines.Count);
        Assert.Equal(101, view.Lines[0].Id);
        Assert.True(view.HasOlder);
    }

    [Fact]
    public async Task ReopeningDoesNotLoadAgain()
    {
        var client = Client();
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        await view.SetOpenAsync(false);
        await view.SetOpenAsync(true);
        Assert.Single(client.ModuleLogCalls);
    }

    [Fact]
    public async Task ThePollAsksOnlyForLinesAfterTheLastOneAndAppendsThem_AndOnlyWhileOpen()
    {
        var client = Client(3);
        var view = new ModuleLogView(client, Token, "desert");
        await view.PollAsync();                                  // closed: nothing
        Assert.Empty(client.ModuleLogCalls);

        await view.SetOpenAsync(true);
        client.AddLog(4, "out", "line 4");
        await view.PollAsync();
        Assert.Equal(("desert", 3L, ModuleLogView.KeptLines), client.ModuleLogCalls[1]);
        Assert.Equal(new long[] { 1, 2, 3, 4 }, view.Lines.Select(l => l.Id));

        await view.SetOpenAsync(false);                          // collapsed: polling stops
        client.AddLog(5, "out", "line 5");
        await view.PollAsync();
        Assert.Equal(2, client.ModuleLogCalls.Count);
        Assert.Equal(4, view.Lines.Count);
    }

    [Fact]
    public async Task APresenterPollsOnlyTheLogsThatAreOpen()
    {
        var client = Client(2);
        var p = new ModulesPresenter(new FakeDeploymentClient(), client, Token, true);
        Assert.False(p.AnyLogOpen);
        await p.LogOf("desert").SetOpenAsync(true);
        await p.LogOf("temple").SetOpenAsync(true);
        await p.LogOf("temple").SetOpenAsync(false);
        Assert.True(p.AnyLogOpen);
        client.ModuleLogCalls.Clear();
        await p.PollLogsAsync();
        Assert.Equal(new[] { "desert" }, client.ModuleLogCalls.Select(c => c.Name));
        await p.LogOf("desert").SetOpenAsync(false);
        Assert.False(p.AnyLogOpen);
    }

    [Fact]
    public async Task ShowMoreAsksForTheNewestLinesWith200MoreAndStopsWhenNothingOlderIsLeft()
    {
        var client = Client(450);
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        await view.MoreAsync();
        Assert.Equal(("desert", 0L, 400), client.ModuleLogCalls[1]);
        Assert.Equal(400, view.Lines.Count);
        Assert.True(view.HasOlder);
        await view.MoreAsync();
        Assert.Equal(450, view.Lines.Count);
        Assert.False(view.HasOlder);
    }

    [Fact]
    public async Task RefreshReadsTheNewestLinesAgainFromScratch()
    {
        var client = Client(3);
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        client.AddLog(4, "out", "line 4");
        await view.ReloadAsync();
        Assert.Equal(("desert", 0L, 200), client.ModuleLogCalls[1]);
        Assert.Equal(new long[] { 1, 2, 3, 4 }, view.Lines.Select(l => l.Id));
    }

    [Fact]
    public async Task WhenCoreHasRestartedTheIdsStartAgainAndTheShownLinesAreReplaced()
    {
        var client = Client(5);
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        client.LogLines.Clear();
        client.AddLog(1, "core", "fresh");
        // the fake answers lines after 5 only; a restarted core would reuse small ids, so the reply is forced
        client.ModuleLogOverride = new ModuleLogReply { Result = AdminResult.Ok };
        client.ModuleLogOverride.Lines.Add(new ModuleLogLine { Id = 1, Source = "core", Text = "fresh" });
        await view.PollAsync();
        Assert.Equal(new[] { "fresh" }, view.Lines.Select(l => l.Text));
    }

    [Theory]
    [InlineData("err", "just output", true)]
    [InlineData("out", "System.NullReferenceException at X", true)]
    [InlineData("out", "operation FAILED", true)]
    [InlineData("core", "Module handshake refused for 'x'", true)]
    [InlineData("core", "Not granted: timer.schedule", true)]
    [InlineData("out", "all fine", false)]
    [InlineData("core", "Module 'desert' is ready.", false)]
    public void ErrorLinesAreStderrOrNameAnExceptionFailRefusedOrNotGranted(string source, string text, bool error)
    {
        Assert.Equal(error, ModuleLogView.IsError(Line(source, text)));
    }

    [Fact]
    public async Task CoreUnavailableGivesANoticeAndKeepsTheLinesAlreadyShown()
    {
        var client = Client(3);
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        client.Unavailable = true;
        await view.PollAsync();
        Assert.Equal(ModuleLogView.UnavailableText, view.Notice);
        Assert.Equal(3, view.Lines.Count);
        client.Unavailable = false;
        await view.PollAsync();
        Assert.Null(view.Notice);
    }

    [Fact]
    public async Task ARefusalAnUnknownModuleAndAFailedReplyEachGiveANotice_NeverAnException()
    {
        var client = Client(1);
        var view = new ModuleLogView(client, Token, "desert");
        client.RefuseModuleCalls = true;
        await view.SetOpenAsync(true);
        Assert.Equal(ModuleLogView.RefusedText, view.Notice);
        client.RefuseModuleCalls = false;
        client.ModuleLogOverride = new ModuleLogReply { Result = AdminResult.NotFound };
        await view.ReloadAsync();
        Assert.Equal(ModuleLogView.NotFoundText, view.Notice);
        client.ModuleLogOverride = new ModuleLogReply { Result = AdminResult.Refused, Message = "The module supervisor is not running." };
        await view.ReloadAsync();
        Assert.Equal("The module supervisor is not running.", view.Notice);
        client.ModuleLogOverride = new ModuleLogReply { Result = AdminResult.Failed };
        await view.ReloadAsync();
        Assert.Equal(ModuleLogView.FailedText, view.Notice);
        Assert.False(view.Loaded);
    }

    [Fact]
    public async Task OnlyTheNewest1000LinesAreKept()
    {
        var client = Client(1000);
        var view = new ModuleLogView(client, Token, "desert");
        await view.SetOpenAsync(true);
        for (var i = 0; i < 4; i++) { await view.MoreAsync(); }   // 200 -> 1000
        client.AddLog(1001, "out", "x");
        await view.PollAsync();
        Assert.Equal(1000, view.Lines.Count);
        Assert.Equal(2, view.Lines[0].Id);
        Assert.True(view.HasOlder);
    }
}

public class ModuleLogPageMarkupTests
{
    private static FakeCore Core(FakeModuleClient? module = null)
    {
        var core = new FakeCore { Deployment = { DeploymentStatus = ModulesRepoListTests.Deployment(ModulesRepoListTests.Module("desert", "up_to_date"), ModulesRepoListTests.Module("temple", "up_to_date")), UpdateStatus = ModulesRepoListTests.Idle() } };
        return core;
    }

    [Fact]
    public async Task EachModuleHasAClosedLogSectionThatLoadsNothingYet()
    {
        var core = Core();
        core.Module.AddLog(1, "out", "hi");
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Creator);
        var html = await page.Html();
        Assert.Matches(@"<details[^>]*id=""mod-modlog-desert""(?![^>]*\bopen\b)[^>]*>\s*<summary><h2>Log</h2></summary>", html);
        Assert.Contains("id=\"mod-modlog-temple\"", html);
        Assert.Empty(core.Module.ModuleLogCalls);
        Assert.DoesNotContain("mod-modlog-lines-desert", html);
    }

    [Fact]
    public async Task AnOpenedLogShowsLinesWithSourceLabelsErrorMarkingTheLostOnRestartNoteAndFullWidthButtons()
    {
        var core = Core();
        core.Module.AddLog(1, "core", "process started: pid 5, build abc").AddLog(2, "out", "all fine").AddLog(3, "err", "boom <b>x</b>").AddLog(4, "core", "Module handshake refused for 'desert'");
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Creator);
        await page.Run(async () => { var p = Presenter(page); await p.LogOf("desert").SetOpenAsync(true); });
        await page.Invoke("RefreshLogAsync", "desert");
        var html = await page.Html();
        Assert.Contains(ModuleLogView.LostOnRestartText, html);
        Assert.Matches(@"<div class=""mud-logline"" data-source=""out""><span class=""mud-logsrc"">out</span>", html);
        Assert.Matches(@"<div class=""mud-logline mud-error"" data-source=""err"">", html);
        Assert.Matches(@"<div class=""mud-logline mud-error"" data-source=""core"">[^\n]*refused", html);
        Assert.Contains("boom &lt;b&gt;x&lt;/b&gt;", html);              // plain text, never markup
        Assert.Matches(@"<button[^>]*mud-btn-block[^>]*id=""mod-modlog-refresh-desert""|<button[^>]*id=""mod-modlog-refresh-desert""[^>]*mud-btn-block", html);
        Assert.DoesNotContain("mod-modlog-more-desert", html);           // nothing older
    }

    [Fact]
    public async Task ShowMoreAppearsOnlyWhenOlderLinesExist_AndAnUnavailableCoreShowsANoticeInTheSectionWithoutBreakingThePage()
    {
        var core = Core();
        for (var i = 1; i <= 250; i++) { core.Module.AddLog(i, "out", "l" + i); }
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Modules>.OpenAsync(core, role: AccountRole.Admin);
        await page.Run(() => Presenter(page).LogOf("desert").SetOpenAsync(true));
        await page.Invoke("RefreshLogAsync", "desert");
        Assert.Contains("id=\"mod-modlog-more-desert\"", await page.Html());

        core.Module.Unavailable = true;
        await page.Invoke("RefreshLogAsync", "desert");
        var html = await page.Html();
        Assert.Contains(ModuleLogView.UnavailableText, html);
        Assert.Contains("id=\"mod-desert\"", html);
        Assert.Contains("id=\"mod-temple\"", html);
    }

    [Fact]
    public void TheMarkupAndCss_PutTheArrowLeft_WrapTheLines_ScrollInsideTheBox_AndUseThePaletteErrorColour_AndTheOldLogIsCalledUpdateLog()
    {
        var src = Harness.Read("MUD.Web/Components/Pages/Modules.razor");
        Assert.Contains("<summary><h2>Update log</h2></summary>", src);
        Assert.Contains("<summary><h2>Log</h2></summary>", src);
        Assert.DoesNotContain("MarkupString", src);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Matches(@"\.mud-modlog-lines \{[^}]*overflow-y: auto[^}]*overflow-x: hidden", css);
        Assert.Matches(@"\.mud-logline \{[^}]*white-space: pre-wrap[^}]*overflow-wrap: anywhere", css);
        Assert.Matches(@"\.mud-modlog-lines \{[^}]*font-family: monospace", css);
        Assert.Contains(".mud-error { color: var(--mud-red); }", css);
        Assert.Contains(".mud-collapse > summary::before", css);          // the shared arrow, at the left of the label
        var js = Harness.Read("MUD.Web/wwwroot/js/app.js");
        Assert.Contains("visibilityState", js);
    }

    private static ModulesPresenter Presenter(dynamic page)
    {
        object component = page.Component;
        return (ModulesPresenter)component.GetType().GetField("_presenter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(component)!;
    }
}
