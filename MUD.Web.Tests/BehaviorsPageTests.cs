using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Behaviors catalogue page (specs/BEHAVIOR_CATALOGUE.md, WEB_BLAZOR.md): groups by source, filter, entries with hooks and settings tables,
// example block, used-by links, empty and unavailable states, the menu item per role, and the catalogue links on the room and item template pages.
// Rendered with HtmlRenderer over FakeAdminClient (no browser, no database).
public class BehaviorsPageTests
{
    private static BehaviorEntry Entry(string module, string type, string source, BehaviorSourceState state, string title = "", string summary = "", bool meta = true)
    {
        var e = new BehaviorEntry { Module = module, Type = type, Title = title.Length > 0 ? title : type, Summary = summary, Source = source, State = state, HasMetadata = meta, Usage = new BehaviorUsage() };
        return e;
    }

    private static ListBehaviorsReply Reply()
    {
        var reply = new ListBehaviorsReply();
        reply.Sources.Add(new BehaviorSourceInfo { Source = "core", Label = "Built into the game", State = BehaviorSourceState.Available, Described = true });
        reply.Sources.Add(new BehaviorSourceInfo { Source = "module:ghostly", Label = "ghostly", State = BehaviorSourceState.NotStarted, Described = false });
        reply.Sources.Add(new BehaviorSourceInfo { Source = "module:temple", Label = "temple", State = BehaviorSourceState.Running, Version = "1.0.0", Described = true });

        var secret = Entry("secretexit", "SecretExit", "core", BehaviorSourceState.Available, "Secret exit", "A hidden control opens a timed exit.");
        secret.Description = "First paragraph.\nSecond paragraph.";
        secret.Hooks.Add(new MUD.Contracts.BehaviorHookInfo { Hook = "command.entered", Required = true, Note = "Takes the verb." });
        secret.Hooks.Add(new MUD.Contracts.BehaviorHookInfo { Hook = "heartbeat", Required = false, Note = "Closes it." });
        secret.AppliesTo.Add("room");
        secret.Config.Add(new MUD.Contracts.BehaviorConfigField { Name = "discovery", Type = "string", Required = true, Description = "The flag id." });
        secret.Config.Add(new MUD.Contracts.BehaviorConfigField { Name = "open_for_s", Type = "integer", DefaultJson = "60", HasMin = true, Min = 1, HasMax = true, Max = 600, Description = "Seconds open." });
        secret.Config.Add(new MUD.Contracts.BehaviorConfigField { Name = "mode", Type = "string", Description = "A mode.", Values = { "a", "b" } });
        secret.ExampleJson = "{\"discovery\":\"x\",\"open_for_s\":60}";
        secret.Notes = "The exit is never stored.";
        secret.Usage.RoomCount = 52;
        secret.Usage.ItemTemplateCount = 1;
        for (var i = 0; i < 50; i++) { secret.Usage.RoomKeys.Add("t.room" + i.ToString("00")); }
        secret.Usage.ItemTemplateIds.Add("t.sword");
        reply.Behaviors.Add(secret);
        reply.Behaviors.Add(Entry("food", "Food", "core", BehaviorSourceState.Available, "Food", "Lets the holder eat the item."));

        var trap = Entry("temple", "DesertTempleTrap", "module:temple", BehaviorSourceState.Running, "Temple trap", "A trapped room.");
        trap.Config.Add(new MUD.Contracts.BehaviorConfigField { Name = "pit_room", Type = "string", Required = true, Description = "Where they fall." });
        reply.Behaviors.Add(trap);
        reply.Behaviors.Add(Entry("temple", "Bare", "module:temple", BehaviorSourceState.Running, meta: false));

        var dormant = Entry("secretexit", "SecrtExit", "dormant", BehaviorSourceState.Dormant, meta: false);
        dormant.Usage.RoomCount = 1;
        dormant.Usage.RoomKeys.Add("t.typo");
        reply.Behaviors.Add(dormant);
        return reply;
    }

    private static FakeAdminClient Core() => new FakeAdminClient { BehaviorsReply = Reply() };

    private static Task<Harness.Page<Behaviors>> Open(FakeAdminClient core, AccountRole role = AccountRole.Creator, string? path = null) =>
        Harness.Page<Behaviors>.OpenAsync(core, path: path, role: role);

    // ---- the page ----

    [Fact]
    public async Task TheGroups_AreCoreFirst_ThenOneGroupPerModule_ThenDormantLast()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var core = html.IndexOf("Built into the game", StringComparison.Ordinal);
        var ghostly = html.IndexOf("data-source=\"module:ghostly\"", StringComparison.Ordinal);
        var temple = html.IndexOf("data-source=\"module:temple\"", StringComparison.Ordinal);
        var dormant = html.IndexOf("Not provided (dormant)", StringComparison.Ordinal);
        Assert.True(core > 0 && core < ghostly && ghostly < temple && temple < dormant, "core, modules by name, dormant");
        Assert.Contains("class=\"mud-badge mud-badge-ok\">Running</span>", html);
        Assert.Contains("Not started", html);
        Assert.Contains("Dormant", html);
    }

    [Fact]
    public async Task EachBehavior_IsACollapsedDetails_WithTitleModuleTypeStateHooksAndKindsInTheSummary()
    {
        await using var page = await Open(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        var entry = Regex.Match(html, "<details class=\"mud-collapse mud-bh\" id=\"bh-secretexit--SecretExit\"[^>]*>.*?</summary>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(entry);
        Assert.DoesNotContain(" open", entry.Substring(0, entry.IndexOf('>')));
        Assert.Contains("<strong class=\"mud-bh-title\">Secret exit</strong>", entry);
        Assert.Contains("<code class=\"mud-bh-id\">secretexit.SecretExit</code>", entry);
        Assert.Contains("Available</span>", entry);
        Assert.Contains("A hidden control opens a timed exit.", entry);
        Assert.Contains("<span class=\"mud-label mud-label-hook\">command.entered</span>", entry);
        Assert.Contains("<span class=\"mud-label mud-label-hook\">heartbeat</span>", entry);
        Assert.Contains("<span class=\"mud-label mud-label-kind\">room</span>", entry);
    }

    [Fact]
    public async Task TheExpandedContent_HasDescriptionParagraphs_HooksTable_SettingsTable_ExampleNotesAndUsage()
    {
        await using var page = await Open(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        var body = html.Substring(html.IndexOf("id=\"bh-secretexit--SecretExit\"", StringComparison.Ordinal));
        body = body.Substring(0, body.IndexOf("</details>", StringComparison.Ordinal));
        Assert.Contains("<p>First paragraph.</p>", body);
        Assert.Contains("<p>Second paragraph.</p>", body);
        Assert.Contains("<th>Hook</th><th>Required</th><th>Note</th>", body);
        Assert.Contains("<td><code>command.entered</code></td><td>required</td><td>Takes the verb.</td>", body);
        Assert.Contains("<td><code>heartbeat</code></td><td>optional</td><td>Closes it.</td>", body);
        Assert.Contains("<th>Name</th><th>Type</th><th>Required</th><th>Default</th><th>Range or values</th><th>Description</th>", body);
        Assert.Contains("<td><code>discovery</code></td><td>string</td><td>required</td>", body);
        Assert.Contains("<td>60</td><td>1 to 600</td><td>Seconds open.</td>", body);
        Assert.Contains("one of: a, b", body);
        // The same settings are stacked cards for the phone (CSS shows one of the two).
        Assert.Contains("<ul class=\"mud-cardlist mud-cards\">", body);
        Assert.Contains("<dt>Range</dt><dd>1 to 600</dd>", body);
        Assert.Contains("<pre class=\"mud-example\">", body);
        Assert.Contains("&quot;open_for_s&quot;", await page.Html());   // encoded in the markup, decoded for the reader
        Assert.Contains("<p>The exit is never stored.</p>", body);
        Assert.Contains("52 rooms, 1 item template", body);
    }

    [Fact]
    public async Task UsedOn_LinksFiftyRooms_AndItemTemplates_AndSaysHowManyMore()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        Assert.Equal(50, Regex.Matches(html, "href=\"/creator/rooms/t\\.room\\d\\d\"").Count);
        Assert.Contains("and 2 more rooms", html);
        Assert.Contains("href=\"/creator/items/edit?id=t.sword\"", html);
        Assert.Contains("href=\"/creator/rooms/t.typo\"", html);
    }

    [Fact]
    public async Task ABehaviorWithoutMetadata_SaysNoDescriptionProvided_AndShowsNoSettingsTable()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var bare = html.Substring(html.IndexOf("id=\"bh-temple--Bare\"", StringComparison.Ordinal));
        bare = bare.Substring(0, bare.IndexOf("</details>", StringComparison.Ordinal));
        Assert.Contains("No description provided.", bare);
        Assert.DoesNotContain("<h3>Settings</h3>", bare);
        Assert.DoesNotContain("<pre", bare);
    }

    [Fact]
    public async Task AModuleNeverDescribed_ShowsItsGroupWithANote()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        var group = html.Substring(html.IndexOf("data-source=\"module:ghostly\"", StringComparison.Ordinal));
        group = group.Substring(0, group.IndexOf("</section>", StringComparison.Ordinal));
        Assert.Contains(BehaviorsPresenter.NeverDescribed, group);
    }

    [Fact]
    public async Task TheDormantGroup_ExplainsItself_AndListsTheTypoWithItsUsage()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        Assert.Contains(BehaviorsPresenter.DormantNote, html);
        var dormant = html.Substring(html.IndexOf("data-source=\"dormant\"", StringComparison.Ordinal));
        Assert.Contains("SecrtExit", dormant);
        Assert.Contains("1 room, 0 item templates", dormant);
    }

    [Fact]
    public async Task TheBanner_SaysHowToAddOneToday()
    {
        await using var page = await Open(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("id=\"bh-banner\"", html);
        Assert.Contains("`behavior` creator command", html);
        Assert.Contains("adding from the website is coming", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AHash_OpensThatEntryOnly()
    {
        await using var page = await Open(Core(), path: "/creator/behaviors#bh-food--Food");
        var html = await page.Html();
        Assert.Matches("<details class=\"mud-collapse mud-bh\" id=\"bh-food--Food\" open", html);
        Assert.DoesNotMatch("id=\"bh-secretexit--SecretExit\" open", html);
    }

    [Fact]
    public async Task TheFilterBox_Exists_WithTheCount()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        Assert.Contains("id=\"bh-filter\"", html);
        Assert.Contains("5 behaviors", html);
    }

    [Fact]
    public async Task EmptyAndUnavailableStates()
    {
        await using var empty = await Open(new FakeAdminClient());
        Assert.Contains("id=\"bh-empty\"", await empty.Html());

        await using var down = await Open(new FakeAdminClient { Unavailable = true });
        var html = await down.Html();
        Assert.Contains(BehaviorsPresenter.UnavailableError, html);
        Assert.DoesNotContain("mud-bh-title", html);

        var refusing = Core();
        refusing.RefuseModuleCalls = true;
        await using var refused = await Open(refusing);
        Assert.Contains(BehaviorsPresenter.ForbiddenError, await refused.Html());

        var failing = Core();
        failing.BehaviorsFail = true;
        await using var failed = await Open(failing);
        Assert.Contains(BehaviorsPresenter.FailedError, await failed.Html());
    }

    [Fact]
    public async Task WhenUsageCouldNotBeRead_ThePageSaysSo()
    {
        var core = Core();
        core.BehaviorsReply.UsageUnavailable = true;
        await using var page = await Open(core);
        Assert.Contains("id=\"bh-usage-error\"", await page.Html());
    }

    // ---- the presenter ----

    [Fact]
    public async Task TheFilter_MatchesTitleTypeModuleSummaryAndConfigNames_AndDropsEmptyGroups()
    {
        var p = new BehaviorsPresenter(Core(), "t");
        await p.LoadAsync();
        Assert.Equal(5, p.MatchCount);
        p.Filter = "hidden control";        // summary
        Assert.Equal(new[] { "SecretExit" }, p.Groups.SelectMany(g => g.Entries).Select(e => e.Type).ToArray());
        p.Filter = "PIT_ROOM";               // a config name, any case
        Assert.Equal(new[] { "DesertTempleTrap" }, p.Groups.SelectMany(g => g.Entries).Select(e => e.Type).ToArray());
        p.Filter = "Secret exit";            // title
        Assert.Single(p.Groups.SelectMany(g => g.Entries), e => e.Type == "SecretExit");
        p.Filter = "temple";                 // module
        Assert.Equal(2, p.MatchCount);
        Assert.Equal(new[] { "module:temple" }, p.Groups.Select(g => g.Source).ToArray());
        p.Filter = "food";                   // type
        Assert.Equal(new[] { "core" }, p.Groups.Select(g => g.Source).ToArray());
        p.Filter = "zzz-nothing";
        Assert.Empty(p.Groups);
    }

    [Fact]
    public void TheAnchorId_IsStableAndSafe()
    {
        Assert.Equal("bh-secretexit--SecretExit", BehaviorsPresenter.AnchorId("secretexit", "SecretExit"));
        Assert.Equal("bh-a_b--C_D", BehaviorsPresenter.AnchorId("a b", "C\"D"));
        Assert.Equal("/creator/behaviors#bh-temple--DesertTempleTrap", WebRoutes.BehaviorEntry("temple", "DesertTempleTrap"));
    }

    [Fact]
    public void ThePageIsRoutedAndProtected()
    {
        Assert.Equal(WebRoutes.Behaviors, typeof(Behaviors).GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("/creator/behaviors", WebRoutes.Behaviors);
        Assert.Equal(WebPolicies.CreatorOrAdmin, typeof(Behaviors).GetCustomAttribute<AuthorizeAttribute>()!.Policy);
    }

    // ---- the menu ----

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void TheCreatorSection_HasBehaviors_ForCreatorsAndAdminsOnly_InAlphabeticalOrder(bool creatorOrAdmin, bool admin, bool expected)
    {
        var items = NavMenu.SectionsFor(creatorOrAdmin, admin).SelectMany(s => s.Items).ToList();
        Assert.Equal(expected, items.Any(i => i.Label == "Behaviors" && i.Href == WebRoutes.Behaviors));
        if (expected)
        {
            var creator = NavMenu.SectionsFor(true, admin).Single(s => s.Id == "creator").Items.Select(i => i.Label).ToList();
            Assert.Equal(creator.OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList(), creator);
            Assert.Equal("Behaviors", creator[0]);
        }
    }

    // ---- the client ----

    [Fact]
    public async Task ThePresenter_CallsTheCatalogueOnceWithTheToken_AndReportsFixedErrors()
    {
        var core = Core();
        var p = new BehaviorsPresenter(core, "tok");
        Assert.True(await p.LoadAsync());
        Assert.Equal(1, core.BehaviorCalls);
        Assert.Null(p.Error);
        var down = new BehaviorsPresenter(new FakeAdminClient { Unavailable = true }, "tok");
        Assert.False(await down.LoadAsync());
        Assert.Equal(BehaviorsPresenter.UnavailableError, down.Error);
    }
}

// The catalogue links on the room edit page and the item template edit page.
public class BehaviorCatalogueLinkTests
{
    private static ListBehaviorsReply Catalogue()
    {
        var reply = new ListBehaviorsReply();
        reply.Behaviors.Add(new BehaviorEntry { Module = "zeta", Type = "Welcome", Source = "module:zeta", Title = "Welcome", Usage = new BehaviorUsage() });
        return reply;
    }

    private static FakeAdminClient RoomCore(bool catalogue = true)
    {
        var core = new FakeAdminClient().AddRoom("t.hall", "t", 1, 1, 0);
        var room = core.Rooms["t.hall"];
        room.Behaviors.Add(new RoomBehavior { Hook = "living.enter", Module = "zeta", Type = "Welcome", ConfigJson = "{}" });
        room.Behaviors.Add(new RoomBehavior { Hook = "heartbeat", Module = "zeta", Type = "Welcom", ConfigJson = "{}" });
        if (catalogue) { core.BehaviorsReply = Catalogue(); }
        return core;
    }

    [Fact]
    public async Task TheRoomPage_LinksAProvidedBehavior_AndMarksAnUnknownOneDormant()
    {
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(RoomCore(), new() { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("href=\"/creator/behaviors#bh-zeta--Welcome\"", html);
        Assert.Contains(">zeta.Welcome</a>", html);
        Assert.Equal(1, Regex.Matches(html, "not in the catalogue \\(dormant\\)").Count);
        Assert.DoesNotContain("bh-zeta--Welcom\"", html);
    }

    [Fact]
    public async Task TheRoomPage_StillRendersWhenTheCatalogueCannotBeRead_WithPlainTextAndNoDormantLabel()
    {
        var core = RoomCore();
        core.BehaviorsFail = true;
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new() { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("Welcome", html);
        Assert.DoesNotContain("mud-bh-link", html);
        Assert.DoesNotContain("not in the catalogue", html);
    }

    [Fact]
    public async Task TheItemTemplatePage_LinksAProvidedBehavior_AndMarksAnUnknownOneDormant()
    {
        var core = new FakeAdminClient().AddArea("t", "Test");
        core.AddItemTemplate("t.sword", "a sword");
        core.ItemTemplates["t.sword"].Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "zeta", Type = "Welcome", ConfigJson = "{}" });
        core.ItemTemplates["t.sword"].Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "zeta", Type = "Nope", ConfigJson = "{}" });
        core.BehaviorsReply = Catalogue();
        await using var page = await Harness.Page<ItemTemplateEdit>.OpenAsync(core, new() { ["Id"] = "t.sword" });
        var html = await page.Html();
        Assert.Contains("href=\"/creator/behaviors#bh-zeta--Welcome\"", html);
        Assert.Contains("not in the catalogue (dormant)", html);
    }
}
