using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Commands catalogue page (specs/COMMAND_CATALOGUE.md, WEB_BLAZOR.md): groups by source, entries with category, help text and file, the text and
// category filters, empty and unavailable states, access, the menu item per role and the phone rules. Rendered with HtmlRenderer over FakeCore.
public class CommandsPageTests
{
    private static CommandEntry Entry(string keywords, CommandCategoryKind category, string help, string file = "MUD.Core/Commands/Player/X.cs")
    {
        var e = new CommandEntry { Category = category, HelpText = help, SourceFile = file };
        e.Keywords.AddRange(keywords.Split(' '));
        return e;
    }

    private static ListCommandsReply Reply()
    {
        var reply = new ListCommandsReply();
        var core = new CommandSourceGroup { Source = "core", Label = "Built into the game", State = BehaviorSourceState.Available };
        core.Commands.Add(Entry("quit", CommandCategoryKind.Default, "Leave the game.\r\n \r\nSyntax: quit", "MUD.Core/Commands/Player/QuitCommand.cs"));
        core.Commands.Add(Entry("cd chdir", CommandCategoryKind.Creator, "Change to a room.\r\n \r\nSyntax: cd <room>", "MUD.Core/Commands/Creator/CDCommand.cs"));
        core.Commands.Add(Entry("promote", CommandCategoryKind.Admin, "Give a player a role.", ""));
        reply.Sources.Add(core);
        reply.Sources.Add(new CommandSourceGroup { Source = "module:ghostly", Label = "ghostly", State = BehaviorSourceState.NotStarted });
        var guild = new CommandSourceGroup { Source = "module:thievesguild", Label = "thievesguild", State = BehaviorSourceState.Running };
        guild.Commands.Add(Entry("hide conceal", CommandCategoryKind.Learned, "Hide in the shadows.\r\n \r\nSyntax: hide", "MUD.Modules.ThievesGuild/HideCommand.cs"));
        reply.Sources.Add(guild);
        return reply;
    }

    private static FakeCore Core() => new FakeCore { Command = { CommandsReply = Reply() } };

    private static Task<Harness.Page<Commands>> Open(FakeCore core, AccountRole role = AccountRole.Creator) =>
        Harness.Page<Commands>.OpenAsync(core, role: role);

    // ---- the page ----

    [Fact]
    public async Task TheGroups_AreCoreFirst_ThenOneGroupPerModule_WithTheStateWordAndTheCount()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var core = html.IndexOf("Built into the game", StringComparison.Ordinal);
        var ghostly = html.IndexOf("data-source=\"module:ghostly\"", StringComparison.Ordinal);
        var guild = html.IndexOf("data-source=\"module:thievesguild\"", StringComparison.Ordinal);
        Assert.True(core > 0 && core < ghostly && ghostly < guild, "core, then the modules by name");
        Assert.Contains("class=\"mud-badge mud-badge-ok\">Running</span>", html);
        Assert.Contains("Not started", html);
        Assert.Matches("mud-itemgroup-count\" aria-label=\"3 commands\">3<", html);
        Assert.Matches("mud-itemgroup-count\" aria-label=\"1 command\">1<", html);
        Assert.Contains("This module provides no commands.", html);
    }

    [Fact]
    public async Task EachCommand_IsACollapsedDetails_TitledWithAllItsKeywords_AndSummarisedByTheFirstHelpLine()
    {
        await using var page = await Open(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        var entry = Regex.Match(html, "<details class=\"mud-collapse mud-bh mud-cmd\"[^>]*>(?:(?!</details>).)*?<strong class=\"mud-bh-title\">cd, chdir</strong>.*?</summary>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(entry);
        Assert.DoesNotContain(" open", entry.Substring(0, entry.IndexOf('>')));
        Assert.Contains("<span class=\"mud-bh-summary\">Change to a room.</span>", entry);
        Assert.Contains("<strong class=\"mud-bh-title\">hide, conceal</strong>", html);
    }

    [Fact]
    public async Task TheOpenEntry_ShowsTheCategoryInWords_TheFullHelpTextWithItsLineBreaks_AndTheFile()
    {
        await using var page = await Open(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("<p><strong>Category:</strong> Creator</p>", html);
        Assert.Contains("<p><strong>Category:</strong> Learned</p>", html);
        Assert.Contains("<code>MUD.Core/Commands/Creator/CDCommand.cs</code>", html);
        Assert.Contains("<code>MUD.Modules.ThievesGuild/HideCommand.cs</code>", html);
        // The help is one pre block that keeps the line breaks as they came.
        Assert.Contains("<pre class=\"mud-cmd-help\">Change to a room.\r\n \r\nSyntax: cd <room></pre>", html);
        // A command with no captured file says so.
        Assert.Contains("<code>" + CommandsPresenter.NoPath + "</code>", html);
    }

    [Fact]
    public async Task TheFilterBox_Exists_WithTheCount_AndTheCategoryRowHasFiveChoices()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        Assert.Contains("id=\"cmd-filter\"", html);
        Assert.Contains("4 commands", html);
        foreach (var id in new[] { "all", "default", "learned", "creator", "admin" }) { Assert.Contains("id=\"cmd-cat-" + id + "\"", html); }
        Assert.Contains("id=\"cmd-cat-all\" class=\"mud-btn mud-btn-primary\" aria-pressed=\"true\"", html);
    }

    [Fact]
    public async Task TheLiveFilter_OnThePage_ChangesWhatTheGroupsShow_WithoutAnyOtherAction()
    {
        await using var page = await Open(Core());
        await page.Settle("conceal", "ApplyFilterAsync");
        var html = await page.Html();
        Assert.Contains("1 command", html);
        Assert.DoesNotContain("Leave the game.", html);
        Assert.Contains("hide, conceal", html);
        await page.Settle("zzz-nothing", "ApplyFilterAsync");
        Assert.Contains("id=\"cmd-nomatch\"", await page.Html());
    }

    [Fact]
    public async Task EmptyAndUnavailableStates()
    {
        await using var empty = await Open(new FakeCore());
        Assert.Contains("id=\"cmd-empty\"", await empty.Html());

        await using var down = await Open(new FakeCore { Unavailable = true });
        var html = await down.Html();
        Assert.Contains(CommandsPresenter.UnavailableError, html);
        Assert.DoesNotContain("mud-bh-title", html);

        var refusing = Core();
        refusing.RefuseModuleCalls = true;
        await using var refused = await Open(refusing);
        Assert.Contains(CommandsPresenter.ForbiddenError, await refused.Html());

        var failing = Core();
        failing.Command.CommandsFail = true;
        await using var failed = await Open(failing);
        Assert.Contains(CommandsPresenter.FailedError, await failed.Html());
    }

    // ---- access and menu ----

    [Fact]
    public void ThePageIsRoutedAndProtected_AndTheTitleIsInTheSiteStyle()
    {
        Assert.Equal(WebRoutes.Commands, typeof(Commands).GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("/creator/commands", WebRoutes.Commands);
        Assert.Equal(WebPolicies.CreatorOrAdmin, typeof(Commands).GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    [Fact]
    public void ThePageTitle_IsCommandsPlanarRealms()
    {
        // The harness has no head outlet, so the source is read, as the style guide test does.
        Assert.Contains("<PageTitle>Commands - Planar Realms</PageTitle>", File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Pages", "Commands.razor")));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void TheCreatorSection_HasCommandsNextToBehaviors_ForCreatorsAndAdminsOnly(bool creatorOrAdmin, bool admin, bool expected)
    {
        var items = NavMenu.SectionsFor(creatorOrAdmin, admin).SelectMany(s => s.Items).ToList();
        Assert.Equal(expected, items.Any(i => i.Label == "Commands" && i.Href == WebRoutes.Commands));
        if (expected)
        {
            var creator = NavMenu.SectionsFor(true, admin).Single(s => s.Id == "creator").Items.Select(i => i.Label).ToList();
            Assert.Equal(creator.OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList(), creator);
            Assert.Equal(creator.IndexOf("Behaviors") + 1, creator.IndexOf("Commands"));
        }
    }

    [Fact]
    public void TheCommandMarkup_KeepsTheArrowAtTheLeft_TitleFirstCountLast_AndOneColumnAfterTheArrow()
    {
        var src = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "Components", "Pages", "Commands.razor"));
        Assert.True(src.IndexOf("mud-itemgroup-title", StringComparison.Ordinal) < src.IndexOf("mud-itemgroup-count", StringComparison.Ordinal));
        Assert.Matches("<summary>\\s*<span class=\"mud-bh-main\">", src);
    }

    // ---- phone rules ----

    [Fact]
    public void TheCategoryButtons_AreFullHeightTargets_AndTheHelpWrapsInsteadOfScrollingSideways()
    {
        var css = File.ReadAllText(Path.Combine(Harness.Root(), "MUD.Web", "wwwroot", "css", "mobile.css"));
        // The shared button rule gives every .mud-btn the 44px target; the category row only wraps.
        Assert.Matches(@"\.mud-btn, [^{]*\{\s*min-height: var\(--mud-hit\)", css);
        Assert.Matches(@"\.mud-actions \{ flex-wrap: wrap; \}", css);
        Assert.Matches(@"\.mud-cmd-help \{[^}]*white-space: pre-wrap;[^}]*overflow-wrap: anywhere;", css);
        Assert.Contains("--mud-hit: 44px", css);
    }

    // ---- the presenter ----

    [Fact]
    public async Task TheFilter_MatchesKeywordCategoryAndHelpText_AndDropsEmptyGroups()
    {
        var p = new CommandsPresenter(Core().Command, "t");
        await p.LoadAsync();
        Assert.Equal(4, p.MatchCount);
        p.Filter = "CHDIR";
        Assert.Equal(new[] { "cd chdir" }, p.Groups.SelectMany(g => g.Entries).Select(CommandsPresenter.Title).Select(t => t.Replace(", ", " ")).ToArray());
        p.Filter = "learned";                // the category word
        Assert.Equal(new[] { "module:thievesguild" }, p.Groups.Select(g => g.Source).ToArray());
        p.Filter = "shadows";                // help text
        Assert.Equal(1, p.MatchCount);
        p.Filter = "zzz-nothing";
        Assert.Empty(p.Groups);
    }

    [Fact]
    public async Task TheCategoryChoice_NarrowsTheList_AndAllShowsEverything()
    {
        var p = new CommandsPresenter(Core().Command, "t");
        await p.LoadAsync();
        Assert.Equal(new[] { "All", "Default", "Learned", "Creator", "Admin" }, CommandsPresenter.Categories.ToArray());
        p.Category = "Admin";
        Assert.Equal(1, p.MatchCount);
        Assert.Equal(new[] { "core" }, p.Groups.Select(g => g.Source).ToArray());
        p.Category = "Default";
        Assert.Equal(1, p.MatchCount);
        p.Category = "Admin"; p.Filter = "role";     // both apply together
        Assert.Equal(1, p.MatchCount);
        p.Filter = "quit";
        Assert.Equal(0, p.MatchCount);
        p.Category = "All"; p.Filter = string.Empty;
        Assert.Equal(4, p.MatchCount);
        Assert.Equal(3, p.Groups.Count);     // the module with no commands still shows when nothing narrows the list
    }

    [Fact]
    public void TheSummary_IsTheFirstLineWithText_AndTheCategoryIsInWords()
    {
        Assert.Equal("Leave the game.", CommandsPresenter.Summary(Entry("quit", CommandCategoryKind.Default, "Leave the game.\r\n \r\nSyntax: quit")));
        Assert.Equal("Second.", CommandsPresenter.Summary(Entry("x", CommandCategoryKind.Default, "\r\n \r\nSecond.")));
        Assert.Equal(string.Empty, CommandsPresenter.Summary(Entry("x", CommandCategoryKind.Default, "")));
        Assert.Equal(new[] { "Default", "Learned", "Creator", "Admin" }, new[] { CommandCategoryKind.Default, CommandCategoryKind.Learned, CommandCategoryKind.Creator, CommandCategoryKind.Admin }.Select(CommandsPresenter.CategoryText).ToArray());
    }

    [Fact]
    public async Task ThePresenter_CallsTheCatalogueOnceWithTheToken_AndReportsFixedErrors()
    {
        var core = Core();
        var p = new CommandsPresenter(core.Command, "tok");
        Assert.True(await p.LoadAsync());
        Assert.Equal(1, core.Command.CommandCalls);
        Assert.Null(p.Error);
        var down = new CommandsPresenter(new FakeCommandClient { Unavailable = true }, "tok");
        Assert.False(await down.LoadAsync());
        Assert.Equal(CommandsPresenter.UnavailableError, down.Error);
    }
}
