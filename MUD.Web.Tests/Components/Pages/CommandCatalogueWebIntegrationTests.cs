using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Administration;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Integration pass "Command catalogue", website side (docs/integration-tests/command-catalogue.md, cases CC-3x). The real World's real commands, turned into the
// catalogue by core's own AdminApi (the step after the token check, which is covered by the core side tests), handed to the real /creator/commands page through
// the website's client interface. Only the gRPC hop is replaced. Expected results come from specs/WEB.md "Commands page" and specs/COMMAND_CATALOGUE.md.
public class CommandCatalogueWebIntegrationTests
{
    // What AdminApi.ListCommands builds after Mutate has checked the token (private, so it is called by name on an instance made without its constructor, whose
    // repositories the catalogue does not touch; the token and role rules have their own tests).
    private static ListCommandsReply RealCatalogue(out int realCommands)
    {
        var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), null);
        var api = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(AdminApi));
        typeof(AdminApi).GetField("_commands", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, (Func<IEnumerable<MUD.Core.Commands.ICommand>>)(() => world.AllCommands.Commands.Values.ToList()));
        var build = typeof(AdminApi).GetMethod("BuildCommandCatalogue", BindingFlags.NonPublic | BindingFlags.Instance)!;
        realCommands = world.AllCommands.Commands.Values.Distinct().Count();
        return (ListCommandsReply)build.Invoke(api, null)!;
    }

    private static FakeCore Core(ListCommandsReply reply) => new FakeCore { Command = { CommandsReply = reply } };

    [Fact]
    public async Task CC30_TheRealCatalogue_ShowsOneEntryPerRealCommand_UnderBuiltIntoTheGame_WithTheCount()
    {
        var reply = RealCatalogue(out var real);
        Assert.True(real > 60);
        await using var page = await Harness.Page<Commands>.OpenAsync(Core(reply), role: AccountRole.Creator);
        var html = await page.Html();
        Assert.Contains("Built into the game", html);
        Assert.Equal(real, Regex.Matches(html, "<details class=\"mud-collapse mud-bh mud-cmd\"").Count);
        Assert.Contains($"{real} commands", html);
        Assert.Contains($"mud-itemgroup-count\" aria-label=\"{real} commands\">{real}<", html);
        Assert.Empty(reply.Sources.Skip(1));
    }

    [Fact]
    public async Task CC31_EveryKeywordOfEveryRealCommand_IsInTheTitleOfItsEntry_AndTheHelpTextIsShownWithItsAngleBracketsEscaped()
    {
        var reply = RealCatalogue(out _);
        await using var page = await Harness.Page<Commands>.OpenAsync(Core(reply), role: AccountRole.Creator);
        var raw = await page.Html();
        var html = WebUtility.HtmlDecode(raw);
        var missing = new List<string>();
        foreach (var entry in reply.Sources[0].Commands)
        {
            if (!html.Contains("<strong class=\"mud-bh-title\">" + CommandsPresenter.Title(entry) + "</strong>")) { missing.Add(CommandsPresenter.Title(entry)); }
        }
        Assert.True(missing.Count == 0, "no entry title for: " + string.Join("; ", missing));
        // `help <command>` is in the help of the help command; the page must show it as text, not as a tag
        Assert.Contains("Syntax: help <command>", html);
        Assert.DoesNotContain("Syntax: help <command>", raw);
        Assert.Contains("Syntax: help &lt;command&gt;", raw);
    }

    [Fact]
    public async Task CC32_TheCategoryButtons_SplitTheRealCatalogue_AndTheirCountsAddUpToTheWhole()
    {
        var reply = RealCatalogue(out var real);
        var presenter = new CommandsPresenter(Core(reply).Command, "t");
        await presenter.LoadAsync();
        Assert.Equal(real, presenter.MatchCount);
        var total = 0;
        foreach (var category in CommandsPresenter.Categories.Where(c => c != CommandsPresenter.All))
        {
            presenter.Category = category;
            var expected = reply.Sources[0].Commands.Count(e => CommandsPresenter.CategoryText(e.Category) == category);
            Assert.Equal(expected, presenter.MatchCount);
            total += presenter.MatchCount;
        }
        Assert.Equal(real, total);
        presenter.Category = "Admin";
        Assert.Contains("promote", presenter.Groups.SelectMany(g => g.Entries).Select(e => e.Keywords[0]));
        presenter.Category = "Creator"; presenter.Filter = "terraform";
        Assert.Contains("terraform", presenter.Groups.SelectMany(g => g.Entries).Select(e => e.Keywords[0]));
        presenter.Category = "Default";
        Assert.Equal(0, presenter.MatchCount);      // a creator command is not a default one
    }

    [Fact]
    public async Task CC33_AllCommandsHaveAFileShown_NoneSaysPathNotProvided()
    {
        var reply = RealCatalogue(out _);
        await using var page = await Harness.Page<Commands>.OpenAsync(Core(reply), role: AccountRole.Creator);
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.DoesNotContain("<code>" + CommandsPresenter.NoPath + "</code>", html);
        foreach (var file in reply.Sources[0].Commands.Select(e => e.SourceFile).Distinct())
        {
            Assert.Contains("<code>" + file + "</code>", html);
        }
    }
}
