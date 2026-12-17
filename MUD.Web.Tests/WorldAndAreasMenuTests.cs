using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The World rename, the Areas section of the side menu, the area pages and the four area-scoped list pages (the worldnav card).
// Pages and the shell are rendered with HtmlRenderer over FakeCore, as the other page tests do.
internal static class Harness
{
    public const string Token = "token-1";

    internal sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    internal sealed class TestNav : NavigationManager
    {
        public List<string> Visited { get; } = new();
        public TestNav() { Initialize("http://localhost/", "http://localhost/creator"); }
        public void Go(string path) => Uri = "http://localhost" + path;
        protected override void NavigateToCore(string uri, NavigationOptions options) { Visited.Add(uri); }
    }

    internal sealed class Host<T> : ComponentBase where T : IComponent
    {
        [Parameter] public Dictionary<string, object?> Parameters { get; set; } = new();
        [Parameter] public Action<T>? Capture { get; set; }
        [Parameter] public AccountRole Role { get; set; } = AccountRole.Creator;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            var claims = new List<Claim> { new(ClaimTypes.Name, "creator"), new(SessionAuthentication.TokenClaim, Token), new(ClaimTypes.Role, Role.ToString()) };
            var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))));
            b.OpenComponent<CascadingValue<Task<AuthenticationState>>>(0);
            b.AddAttribute(1, "Value", state);
            b.AddAttribute(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent<T>(0);
                var seq = 1;
                foreach (var kv in Parameters) { inner.AddAttribute(seq++, kv.Key, kv.Value); }
                inner.AddComponentReferenceCapture(seq, o => Capture?.Invoke((T)o));
                inner.CloseComponent();
            }));
            b.CloseComponent();
        }
    }

    internal sealed class Page<T> : IAsyncDisposable where T : ComponentBase
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Func<string> _root;
        public T Component { get; }
        public TestNav Nav { get; }
        public NoticeService Notices { get; }
        public AreaNavService AreaNav { get; }

        private Page(ServiceProvider provider, HtmlRenderer renderer, Func<string> root, T component)
        {
            _provider = provider; _renderer = renderer; _root = root; Component = component;
            Nav = (TestNav)provider.GetRequiredService<NavigationManager>();
            Notices = provider.GetRequiredService<NoticeService>();
            AreaNav = provider.GetRequiredService<AreaNavService>();
        }

        public static async Task<Page<T>> OpenAsync(FakeCore core, Dictionary<string, object?>? parameters = null, string? path = null, AccountRole role = AccountRole.Creator)
        {
            var services = new ServiceCollection();
            core.Register(services);
            services.AddSingleton<IRoomCreationService>(new RoomCreationService(core.Area, core.Room));
            services.AddSingleton<NavigationManager, TestNav>();
            services.AddSingleton<NoticeService>();
            services.AddSingleton<IJSRuntime>(new NoJs());
            services.AddSingleton<DraftStore>();
            services.AddSingleton<AreaNavService>();
            services.AddScoped<UpdateStatusService>();
            services.AddScoped<RoomDirectory>();
            services.AddSingleton(new AssetVersions(new Microsoft.Extensions.FileProviders.NullFileProvider()));
            services.AddAuthorization(WebPolicies.Configure);
            services.AddSupplyValueFromQueryProvider();
            services.AddLogging();
            var provider = services.BuildServiceProvider();
            // Properties bound with SupplyParameterFromQuery come from the address, as the router supplies them.
            var query = (parameters ?? new()).Where(kv => typeof(T).GetProperty(kv.Key)?.GetCustomAttribute<SupplyParameterFromQueryAttribute>() != null).ToList();
            parameters = (parameters ?? new()).Where(kv => query.All(q => q.Key != kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            var qs = string.Join("&", query.Where(q => !string.IsNullOrEmpty(q.Value?.ToString())).Select(q => (typeof(T).GetProperty(q.Key)!.GetCustomAttribute<SupplyParameterFromQueryAttribute>()!.Name ?? q.Key) + "=" + Uri.EscapeDataString(q.Value!.ToString()!)));
            if (path != null || qs.Length > 0) { ((TestNav)provider.GetRequiredService<NavigationManager>()).Go((path ?? "/creator/test") + (qs.Length > 0 ? "?" + qs : string.Empty)); }
            var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
            T? captured = null;
            var root = await renderer.Dispatcher.InvokeAsync(async () =>
                await renderer.RenderComponentAsync<Host<T>>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Parameters"] = parameters ?? new Dictionary<string, object?>(),
                    ["Capture"] = (Action<T>)(c => captured = c),
                    ["Role"] = role,
                })));
            return new Page<T>(provider, renderer, () => root.ToHtmlString(), captured!);
        }

        public Task<string> Html() => _renderer.Dispatcher.InvokeAsync(() => _root());

        public Task Invoke(string method, params object?[] args) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var m = typeof(T).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
            if (m.Invoke(Component, args) is Task t) { await t; }
            typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Component, null);
        });

        public Task Run(Func<Task> action) => _renderer.Dispatcher.InvokeAsync(action);

        // What a live filter does when a typed value settles: the page's Apply callback, its publish action, then the page renders (the filter's Applied callback).
        public Task Settle(string text, string method) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var m = typeof(T).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
            var publish = await (Task<Action?>)m.Invoke(Component, new object?[] { text, CancellationToken.None })!;
            publish?.Invoke();
            typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Component, null);
        });

        public TPresenter Presenter<TPresenter>() => (TPresenter)typeof(T).GetField("_presenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Component)!;

        public ValueTask DisposeAsync() => Dispose();
        private async ValueTask Dispose() { await _renderer.DisposeAsync(); await _provider.DisposeAsync(); }
    }

    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        return dir!.FullName;
    }

    public static string Read(string relative) => File.ReadAllText(Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar)));
}

public class AreaNavServiceTests
{
    private static (AreaNavService Service, FakeCore Core, Func<DateTime> Clock, Action<TimeSpan> Advance) Make(FakeCore? core = null)
    {
        core ??= new FakeCore().AddArea("b", "Bee").AddArea("a", "Ay");
        var now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        var service = new AreaNavService(core.Area, () => now);
        return (service, core, () => now, d => now += d);
    }

    [Fact]
    public async Task FirstLoad_FetchesTheAreas_AndSendsTheToken()
    {
        var (s, core, _, _) = Make();
        Assert.Equal(AreaNavStatus.NotLoaded, s.Status);
        Assert.True(await s.LoadAsync("tok"));
        Assert.Equal(AreaNavStatus.Ok, s.Status);
        Assert.Equal(2, s.Areas.Count);
        Assert.Equal(new[] { "tok" }, core.Area.AreaTokens.Distinct());
    }

    [Fact]
    public async Task ALoadWithinThirtySeconds_UsesTheCache_AfterThatItFetchesAgain_AndForceAlwaysFetches()
    {
        var (s, core, _, advance) = Make();
        await s.LoadAsync("tok");
        advance(TimeSpan.FromSeconds(29));
        Assert.False(await s.LoadAsync("tok"));
        Assert.Equal(1, s.LoadCount);
        advance(TimeSpan.FromSeconds(2));
        Assert.True(await s.LoadAsync("tok"));
        Assert.Equal(2, s.LoadCount);
        Assert.True(await s.LoadAsync("tok", force: true));
        Assert.Equal(3, s.LoadCount);
        Assert.Equal(3, core.Area.AreaCalls.Count(c => c == "ListAreas"));
    }

    [Fact]
    public async Task Invalidate_RaisesTheEvent_AndMakesTheNextLoadFetch()
    {
        var (s, core, _, _) = Make();
        await s.LoadAsync("tok");
        var raised = 0;
        s.Invalidated += () => raised++;
        core.AddArea("c", "Sea");
        s.Invalidate();
        Assert.Equal(1, raised);
        Assert.True(s.IsStale);
        Assert.True(await s.LoadAsync("tok"));
        Assert.Equal(3, s.Areas.Count);
    }

    [Fact]
    public async Task CoreDownOrRefused_IsUnavailable_NeverThrows_AndNoAreasIsEmpty()
    {
        var (down, _, _, _) = Make(new FakeCore { Unavailable = true });
        Assert.True(await down.LoadAsync("tok"));
        Assert.Equal(AreaNavStatus.Unavailable, down.Status);
        Assert.Empty(down.Areas);
        var (refused, _, _, _) = Make(new FakeCore { Area = { RefuseAreaCalls = true } });
        await refused.LoadAsync("tok");
        Assert.Equal(AreaNavStatus.Unavailable, refused.Status);
        var (crash, _, _, _) = Make(new FakeCore { Crash = true });
        await crash.LoadAsync("tok");
        Assert.Equal(AreaNavStatus.Unavailable, crash.Status);
        var (none, _, _, _) = Make(new FakeCore());
        await none.LoadAsync("tok");
        Assert.Equal(AreaNavStatus.Empty, none.Status);
    }

    [Fact]
    public void TheService_KeepsNoExpandedState()
    {
        var members = typeof(AreaNavService).GetMembers().Select(m => m.Name).ToArray();
        Assert.DoesNotContain("IsExpanded", members);
        Assert.DoesNotContain("Toggle", members);
        Assert.DoesNotContain("Expand", members);
    }
}

public class SideMenuRenderTests
{
    private static async Task<Harness.Page<NavShell>> Shell(FakeCore core, string path = "/character", AccountRole role = AccountRole.Creator)
    {
        var page = await Harness.Page<NavShell>.OpenAsync(core, path: path, role: role);
        return page;
    }

    private static FakeCore Core() => new FakeCore().AddArea("zed", "Zed Land").AddArea("alpha", "Alpha").AddArea("Mid", "The Middle");

    [Fact]
    public async Task TheSections_AreInOrder_PlayerCreatorAreasAdmin_AndLogOutIsLast()
    {
        await using var page = await Shell(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        var heads = new[] { "mud-nav-player", "mud-nav-creator", "mud-nav-areas", "mud-nav-admin" }.Select(id => html.IndexOf("id=\"" + id + "\"", StringComparison.Ordinal)).ToArray();
        Assert.All(heads, h => Assert.True(h > 0));
        Assert.Equal(heads.OrderBy(h => h), heads);
        Assert.True(html.IndexOf("mud-nav-logout", StringComparison.Ordinal) > heads[3]);
    }

    [Fact]
    public async Task ACreator_SeesNoAdminSection_AndAPlayer_NeitherCreatorNorAreas()
    {
        await using var creator = await Shell(Core());
        var html = await creator.Html();
        Assert.Contains("id=\"mud-nav-areas\"", html);
        Assert.DoesNotContain("id=\"mud-nav-admin\"", html);
        await using var player = await Shell(Core(), role: AccountRole.Player);
        html = await player.Html();
        Assert.DoesNotContain("id=\"mud-nav-creator\"", html);
        Assert.DoesNotContain("id=\"mud-nav-areas\"", html);
        Assert.DoesNotContain("mud-nav-arealink", html);
    }

    [Fact]
    public async Task TheCreatorSection_ListsCreateRoomModulesWorld_AndNoOldLinks()
    {
        await using var page = await Shell(Core());
        var html = await page.Html();
        Assert.Contains(">World</a>", html);
        Assert.Contains("href=\"/creator/world\"", html);
        foreach (var gone in new[] { ">Map</a>", ">Terrain</a>", ">Items</a>", ">NPC templates</a>", "href=\"/creator/map\"" }) { Assert.DoesNotContain(gone, html); }
        var creator = html.Substring(html.IndexOf("id=\"mud-nav-creator\"", StringComparison.Ordinal), html.IndexOf("id=\"mud-nav-areas\"", StringComparison.Ordinal) - html.IndexOf("id=\"mud-nav-creator\"", StringComparison.Ordinal));
        Assert.True(creator.IndexOf("Create room", StringComparison.Ordinal) < creator.IndexOf("Modules", StringComparison.Ordinal));
        Assert.True(creator.IndexOf("Modules", StringComparison.Ordinal) < creator.IndexOf("World", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheAreasHeadingRow_HasTheWordAsALink_AndAPlusLinkLabelledNewArea()
    {
        await using var page = await Shell(Core());
        var html = await page.Html();
        Assert.Matches("<h2 id=\"mud-nav-areas\" class=\"mud-nav-heading\"><a href=\"/creator/areas\"[^>]*>Areas</a></h2>", html);
        Assert.Matches("<a class=\"mud-nav-plus\"[^>]*href=\"/creator/areas/new\"[^>]*aria-label=\"New area\"", html);
        Assert.True(html.IndexOf("mud-nav-headrow", StringComparison.Ordinal) < html.IndexOf("mud-nav-plus", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EachArea_IsAPlainLinkToItsEditPage_SortedById_WithNoButtonsArrowsOrExpandedState()
    {
        await using var page = await Shell(Core());
        var html = await page.Html();
        var list = html.Substring(html.IndexOf("<ul aria-labelledby=\"mud-nav-areas\"", StringComparison.Ordinal));
        list = list.Substring(0, list.IndexOf("</ul>", StringComparison.Ordinal));
        var links = Regex.Matches(list, "<a href=\"([^\"]*)\"[^>]*>\\s*<span class=\"mud-nav-areaname\">([^<]*)</span>").Select(m => (m.Groups[2].Value, m.Groups[1].Value)).ToArray();
        Assert.Equal(new[] { ("Alpha", "/creator/areas/edit?id=alpha"), ("The Middle", "/creator/areas/edit?id=Mid"), ("Zed Land", "/creator/areas/edit?id=zed") }, links);   // alpha, Mid, zed
        Assert.DoesNotContain("<button", list);
        Assert.DoesNotContain("aria-expanded", list);
        Assert.DoesNotContain("aria-controls=\"mud-area-", html);
        Assert.DoesNotContain("mud-nav-arrow", html);
        Assert.DoesNotContain("mud-nav-arealinks", html);
        Assert.DoesNotContain("hidden>", list);
        Assert.Contains("<span class=\"mud-nav-areaid\">(Mid)</span>", html);          // name differs from id: id shown
        Assert.Contains("<span class=\"mud-nav-areaid\">(alpha)</span>", html);          // "Alpha" differs from "alpha": shown
    }

    [Fact]
    public async Task ALinkClick_ClosesTheDrawer_AndOpeningItDoesNotExpandAnything()
    {
        await using var page = await Shell(Core());
        await page.Invoke("Toggle");                     // open the drawer
        Assert.Contains("mud-drawer-wrap mud-open", await page.Html());
        await page.Invoke("CloseForNavigation");          // a link click closes it
        Assert.DoesNotContain("mud-drawer-wrap mud-open", await page.Html());
    }

    [Fact]
    public async Task TheDrawer_ClosesByTheMenuButtonBackdropEscapeAndALink_AndHasNoCloseMenuButton()
    {
        await using var page = await Shell(Core());
        Assert.DoesNotContain("Close menu", await page.Html());
        await page.Invoke("Toggle");
        Assert.Contains("mud-drawer-wrap mud-open", await page.Html());
        await page.Invoke("Toggle");                       // the top-bar menu button
        Assert.DoesNotContain("mud-drawer-wrap mud-open", await page.Html());
        await page.Invoke("Toggle");
        await page.Invoke("CloseAndReturnFocus");          // the backdrop
        Assert.DoesNotContain("mud-drawer-wrap mud-open", await page.Html());
        await page.Invoke("Toggle");
        await page.Invoke("OnKeyDown", new KeyboardEventArgs { Key = "Escape" });
        Assert.DoesNotContain("mud-drawer-wrap mud-open", await page.Html());
        await page.Invoke("Toggle");
        await page.Invoke("CloseForNavigation");           // a link
        Assert.DoesNotContain("mud-drawer-wrap mud-open", await page.Html());
    }

    [Theory]
    [InlineData("/creator/areas/edit?id=alpha", "alpha")]
    [InlineData("/creator/terrain-types?area=alpha", "alpha")]
    [InlineData("/creator/items?area=zed", "zed")]
    public async Task ThePageOfAnArea_MarksOnlyThatAreasLinkCurrent(string path, string area)
    {
        await using var page = await Shell(Core(), path);
        var html = await page.Html();
        Assert.Equal(1, Regex.Matches(html, "aria-current=\"page\"").Count);   // the Player and Creator links are not current on an area page
        Assert.Matches("<a href=\"/creator/areas/edit\\?id=" + area + "\" class=\"mud-nav-arealink active\" aria-current=\"page\"", html);
    }

    [Fact]
    public async Task OnAPageWithNoArea_NoAreaLinkIsCurrent()
    {
        await using var page = await Shell(Core(), "/creator/world");
        var html = await page.Html();
        Assert.DoesNotContain("mud-nav-arealink active", html);
        Assert.DoesNotContain("class=\"mud-nav-arealink\" aria-current", html);
        Assert.Equal(1, Regex.Matches(html, "aria-current=\"page\"").Count);   // only World itself
    }

    [Fact]
    public async Task WhenCoreIsDown_TheHeadingRowAndPlusStay_AndTheListSaysAreasUnavailable()
    {
        await using var page = await Shell(new FakeCore { Area = { RefuseAreaCalls = true } });
        var html = await page.Html();
        Assert.Contains("id=\"mud-nav-newarea\"", html);
        Assert.Contains("<a href=\"/creator/areas\"", html);
        Assert.Contains("<p class=\"mud-nav-note\" id=\"mud-areas-unavailable\">Areas unavailable</p>", html);
        Assert.Contains("<div class=\"mud-nav-areas\" aria-live=\"polite\">", html);
        Assert.DoesNotContain("mud-nav-arealink", html);
        Assert.Contains("href=\"/creator/world\"", html);   // nothing else broke
    }

    [Fact]
    public async Task WithNoAreas_TheListSaysNoAreasYet_BesideThePlus()
    {
        await using var page = await Shell(new FakeCore());
        var html = await page.Html();
        Assert.Contains("<p class=\"mud-nav-note\" id=\"mud-areas-none\">No areas yet</p>", html);
        Assert.Contains("id=\"mud-nav-newarea\"", html);
        Assert.DoesNotContain("Areas unavailable", html);
    }

    [Fact]
    public async Task AnInvalidateEvent_ReloadsTheList_SoANewAreaAppears()
    {
        var core = Core();
        await using var page = await Shell(core);
        Assert.DoesNotContain("New Place", await page.Html());
        core.AddArea("np", "New Place");
        await page.Run(async () => { page.AreaNav.Invalidate(); await Task.Delay(100); });
        Assert.Contains("New Place", await page.Html());
    }

    [Fact]
    public void TheMarkup_HasNoDisclosure_AndTheCssIsPaletteOnly_With44pxLinks()
    {
        var nav = Harness.Read("MUD.Web/Components/Layout/NavShell.razor");
        Assert.DoesNotContain("mud-nav-areabtn", nav);
        Assert.DoesNotContain("aria-controls=\"@panel\"", nav);
        Assert.DoesNotContain("aria-expanded=\"@(open", nav);
        Assert.Contains("aria-label=\"@sec.Action.Label\"", nav);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        var block = css.Substring(css.IndexOf("/* Areas section of the pull-out menu", StringComparison.Ordinal));
        block = block.Substring(0, block.IndexOf("/* Item templates:", StringComparison.Ordinal));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", block);                    // palette variables only
        Assert.DoesNotContain("mud-nav-arrow", block);                                            // no drawn arrows
        Assert.Matches("a\\.mud-nav-arealink \\{[^}]*min-height: var\\(--mud-hit\\)", block);     // 44px targets
        Assert.Matches("\\.mud-nav-areaname \\{[^}]*text-overflow: ellipsis[^}]*white-space: nowrap", block);
        Assert.Matches("a\\.mud-nav-plus \\{[^}]*width: var\\(--mud-hit\\)", block);
        Assert.DoesNotContain("content: \"\\25", block);                      // no font glyph arrows
        var js = Harness.Read("MUD.Web/wwwroot/js/app.js");
        Assert.Contains("e.key !== 'Tab'", js);
    }
}

public class WorldRenameTests
{
    [Fact]
    public void TheWorldPage_IsOnTheWorldRoute_WithTheWorldHeadingAndTitle()
    {
        Assert.Equal("/creator/world", WebRoutes.World);
        Assert.Equal("/creator/world/export", WebRoutes.WorldExport);
        Assert.Equal("/creator/world?area=a&z=2", WebRoutes.WorldFor("a", 2));
        var page = Harness.Read("MUD.Web/Components/Pages/CreatorMap.razor");
        Assert.Contains("@page \"/creator/world\"", page);
        Assert.Contains("<PageTitle>World - Planar Realms</PageTitle>", page);
        Assert.Contains("<h1>World</h1>", page);
    }

    [Fact]
    public void NoVisibleRoomMapOrBackToTheMapTextRemains_InComponentsOrMessages()
    {
        var files = Directory.EnumerateFiles(Path.Combine(Harness.Root(), "MUD.Web", "Components"), "*.razor", SearchOption.AllDirectories)
            .Concat(new[] { Path.Combine(Harness.Root(), "MUD.Web", "Services", "Messages.cs") });
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotContain("Room map", text);
            Assert.DoesNotContain("Back to the map", text);
            Assert.DoesNotContain("the map was reloaded", text);
            Assert.DoesNotContain(">Map<", text);
        }
        Assert.Contains("Back to the world", Harness.Read("MUD.Web/Components/Pages/RoomEdit.razor"));
        Assert.Contains("the world was reloaded", Harness.Read("MUD.Web/Services/Messages.cs"));
    }

    [Fact]
    public async Task RoomEdit_RendersTheOutsideCheckboxTheNightTextsAndTheMessagesInTheRoomSection()
    {
        var core = new FakeCore().AddRoom("t.hall");
        var stored = core.Room.Rooms["t.hall"];
        stored.Outside = true; stored.NightDescription = "A dark hall."; stored.SunsetMessage = "Dusk."; stored.SunriseMessage = "Dawn.";
        stored.Features.Add(new RoomFeature { Short = "a table", Long = "A table.", NightDescription = "A dim table." });
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("id=\"re-outside\" type=\"checkbox\" checked", html);
        Assert.Contains("> Outside</label>", html);
        Assert.Contains("Open to the sky: affected by day and night.", html);
        Assert.Contains("A dark hall.</textarea>", html);
        Assert.Contains("value=\"Dusk.\"", html);
        Assert.Contains("value=\"Dawn.\"", html);
        Assert.Contains("A dim table.</textarea>", html);
        // With the Basics fields, before the Exits section.
        Assert.True(html.IndexOf("id=\"re-outside\"", StringComparison.Ordinal) < html.IndexOf("id=\"re-exits-h\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("id=\"re-outside\"", StringComparison.Ordinal) > html.IndexOf("id=\"re-basics-h\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RoomEdit_RendersTheLightLevelNumberFieldWithItsHint_ShowingTheStoredValue()
    {
        var core = new FakeCore().AddRoom("t.hall");
        core.Room.Rooms["t.hall"].Light = 33;
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("<label for=\"re-light\">Light level</label>", html);
        Assert.Contains("id=\"re-light\" type=\"number\"", html);
        Assert.Contains("min=\"0\" max=\"255\"", html);
        Assert.Contains("value=\"33\"", html);
        Assert.Contains("Dark below 30, average 120, too bright above 210.", html);
        Assert.True(html.IndexOf("id=\"re-light\"", StringComparison.Ordinal) > html.IndexOf("id=\"re-basics-h\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("id=\"re-light\"", StringComparison.Ordinal) < html.IndexOf("id=\"re-exits-h\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RoomEdit_RendersTheCheckboxUnchecked_ForAnIndoorRoom()
    {
        var core = new FakeCore().AddRoom("t.hall");
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("id=\"re-outside\"", html);
        Assert.DoesNotContain("id=\"re-outside\" type=\"checkbox\" checked", html);
    }

    [Fact]
    public async Task RoomEdit_Saving_SendsTheValuesTheFormHolds()
    {
        var core = new FakeCore().AddRoom("t.hall");
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Key"] = "t.hall" });
        var presenter = page.Presenter<RoomEditPresenter>();
        presenter.Outside = true;
        presenter.NightDescription = "A dark hall.";
        await page.Invoke("SaveAsync");
        var sent = Assert.Single(core.Room.RoomUpdates);
        Assert.True(sent.Outside);
        Assert.Equal("A dark hall.", sent.NightDescription);
    }

    [Fact]
    public async Task RoomEdit_SaysSeedMap_ForTheGeneratorsMapFile()
    {
        var core = new FakeCore().AddRoom("t.hall");
        core.Room.Rooms["t.hall"].Gen = new RoomGen { Map = "sample_land", Terrain = "t.grass" };
        await using var page = await Harness.Page<RoomEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Key"] = "t.hall" });
        var html = await page.Html();
        Assert.Contains("seed map <code>sample_land</code>", html);
        Assert.DoesNotContain("map generator", html);
        Assert.Contains("Back to the world", html);
    }

    // ---- the redirects of the old addresses

    private static async Task<(HttpResponseMessage Response, WebApplication App)> StartAndGet(string path)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        LegacyRedirects.Map(app);
        await app.StartAsync();
        var address = app.Urls.First();
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        return (await client.GetAsync(address + path), app);
    }

    [Theory]
    [InlineData("/creator/map", "/creator/world")]
    [InlineData("/creator/map?area=a&z=2&center=a.k&created=1&gx=1&gy=2", "/creator/world?area=a&z=2&center=a.k&created=1&gx=1&gy=2")]
    [InlineData("/creator/map/export?area=a1", "/creator/world/export?area=a1")]
    [InlineData("/creator/map?area=a&export=failed&errors=2&e=x%20y&e=z", "/creator/world?area=a&export=failed&errors=2&e=x%20y&e=z")]
    public async Task TheOldAddresses_RedirectPermanently_KeepingTheQueryString(string from, string to)
    {
        var (response, app) = await StartAndGet(from);
        await using (app)
        {
            Assert.Equal(System.Net.HttpStatusCode.PermanentRedirect, response.StatusCode);   // 308: permanent, method kept
            Assert.Equal(to, response.Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public void TheExportEndpoint_NowLivesOnTheWorldPath()
    {
        Assert.Equal("/creator/world/export?area=a1", WebRoutes.WorldExportFor("a1"));
        Assert.StartsWith("/creator/world?area=", WebRoutes.WorldExportNotice("a1", "failed"));
    }
}

public class AreaPagesTests
{
    private static FakeCore Core() => new FakeCore().AddArea("desert", "Desert", "Dunes.").AddArea("keep", "Keep");

    // ---- the new-area page

    [Fact]
    public async Task NewAreaPage_HasTheFormWithATypedPrefix_ThePinnedSaveBar_AndAFullWidthBackLink_AndNoCancel()
    {
        await using var page = await Harness.Page<AreaNew>.OpenAsync(Core());
        var html = await page.Html();
        Assert.Contains("<h1>New area</h1>", html);
        Assert.DoesNotContain("readonly", html.Substring(html.IndexOf("id=\"ar-id\"", StringComparison.Ordinal), 120));
        Assert.Contains("<label for=\"ar-name\">Name</label>", html);
        Assert.Contains("<label for=\"ar-desc\">Short description</label>", html);
        Assert.Contains("maxlength=\"200\"", html);
        Assert.Matches("<button type=\"submit\" form=\"ar-form\" class=\"mud-btn mud-btn-primary mud-btn-block mud-save\" id=\"ar-save\"", html);
        Assert.Matches("<a class=\"mud-btn mud-btn-block\" id=\"ar-back\" href=\"/creator/areas\">Back to areas</a>", html);
        Assert.Contains("class=\"mud-pinbar\"", html);
        Assert.DoesNotContain("Cancel", html);
    }

    [Fact]
    public async Task NewAreaPage_Save_CreatesTheArea_SetsTheNotice_RefreshesTheMenu_AndGoesToTheHub()
    {
        var core = new FakeCore();
        await using var page = await Harness.Page<AreaNew>.OpenAsync(core);
        var raised = 0;
        page.AreaNav.Invalidated += () => raised++;
        var p = page.Presenter<AreaFormPresenter>();
        p.FormId = "sample_area"; p.FormName = "Sample area"; p.FormDescription = "Tiny.";
        await page.Invoke("SaveAsync");
        Assert.Equal(("Sample area", "Tiny."), (core.Area.Areas["sample_area"].Name, core.Area.Areas["sample_area"].Description));
        Assert.Contains("CreateArea", core.Area.AreaCalls);
        Assert.Equal(new[] { "http://localhost/creator/areas" }, page.Nav.Visited.Select(v => v.StartsWith("http") ? v : "http://localhost" + v));
        Assert.Equal("Area created.", page.Notices.Take());
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task NewAreaPage_Invalid_StaysOnThePage_ShowsCoresMessages_KeepsTheInput_AndDoesNotRefreshTheMenu()
    {
        var core = new FakeCore { Area = { AreaResult = AdminResult.Invalid } };
        core.Area.AreaErrors.Add(new FieldError { Field = "Name", Message = "Name is required." });
        await using var page = await Harness.Page<AreaNew>.OpenAsync(core);
        var raised = 0;
        page.AreaNav.Invalidated += () => raised++;
        page.Presenter<AreaFormPresenter>().FormId = "x";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("Name: Name is required.", html);
        Assert.Contains("value=\"x\"", html);
        Assert.Empty(page.Nav.Visited);
        Assert.Equal(0, raised);
        Assert.Null(page.Notices.Take());
    }

    // ---- the edit-area page

    [Fact]
    public async Task EditAreaPage_ShowsAReadOnlyPrefix_NameAndDescription_ThePinnedBar_AndNoCancel()
    {
        await using var page = await Harness.Page<AreaEdit>.OpenAsync(Core(), new Dictionary<string, object?> { ["Id"] = "desert" });
        var html = await page.Html();
        Assert.Contains("<h1>Edit area</h1>", html);
        var idInput = html.Substring(html.IndexOf("id=\"ar-id\"", StringComparison.Ordinal), 160);
        Assert.Contains("readonly", idInput);
        Assert.Contains("value=\"desert\"", idInput);
        Assert.Contains("value=\"Desert\"", html);
        Assert.Contains("value=\"Dunes.\"", html);
        Assert.Contains("renaming an area means moving its rooms", html);
        Assert.Contains("id=\"ar-save\"", html);
        Assert.Contains("class=\"mud-pinbar\"", html);
        Assert.DoesNotContain("Cancel", html);
    }

    [Fact]
    public async Task EditAreaPage_Save_WritesTheOriginalId_RefreshesTheMenu_AndGoesToTheHubWithANotice()
    {
        var core = Core();
        await using var page = await Harness.Page<AreaEdit>.OpenAsync(core, new Dictionary<string, object?> { ["Id"] = "keep" });
        var raised = 0;
        page.AreaNav.Invalidated += () => raised++;
        var p = page.Presenter<AreaFormPresenter>();
        p.FormId = "renamed"; p.FormName = "New"; p.FormDescription = "new";   // the id typed here is never used
        await page.Invoke("SaveAsync");
        Assert.Equal(new[] { "desert", "keep" }, core.Area.Areas.Keys.OrderBy(k => k));
        Assert.Equal(("New", "new"), (core.Area.Areas["keep"].Name, core.Area.Areas["keep"].Description));
        Assert.Contains("UpdateArea", core.Area.AreaCalls);
        Assert.Single(page.Nav.Visited);
        Assert.Equal("Area saved.", page.Notices.Take());
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task EditAreaPage_AnUnknownOrMissingId_SaysTheAreaDoesNotExist_WithABackLink()
    {
        await using var unknown = await Harness.Page<AreaEdit>.OpenAsync(Core(), new Dictionary<string, object?> { ["Id"] = "nope" });
        var html = await unknown.Html();
        Assert.Contains(AreaListPresenter.GoneError, html);
        Assert.Contains("href=\"/creator/areas\">Back to areas</a>", html);
        Assert.DoesNotContain("id=\"ar-save\"", html);
        await using var none = await Harness.Page<AreaEdit>.OpenAsync(Core());
        Assert.Contains(AreaListPresenter.GoneError, await none.Html());
    }

    [Fact]
    public async Task AreaFormPresenter_NoChange_SaysSo_AndEveryOtherResultKeepsTheForm()
    {
        var p = new AreaFormPresenter(new FakeAreaClient { AreaResult = AdminResult.NoChange }.AddArea("a"), "t");
        await p.LoadAsync("a");
        Assert.Equal(AreaOutcome.Ok, await p.SaveAsync());
        Assert.Equal("Nothing was changed.", p.Notice);
        foreach (var (result, expected) in new[]
        {
            (AdminResult.AlreadyExists, AreaListPresenter.ExistsError), (AdminResult.NotFound, AreaListPresenter.GoneError), (AdminResult.Refused, AreaListPresenter.RefusedError),
            (AdminResult.AuditFailed, AreaListPresenter.AuditFailedError), (AdminResult.Forbidden, AreaListPresenter.ForbiddenError), (AdminResult.Failed, AreaListPresenter.FailedError),
            (AdminResult.Invalid, AreaListPresenter.FailedError),
        })
        {
            var q = new AreaFormPresenter(new FakeAreaClient { AreaResult = result }, "t") { FormId = "a", FormName = "A" };
            Assert.Equal(AreaOutcome.Failed, await q.SaveAsync());
            Assert.Equal(expected, q.Error);
        }
        var down = new AreaFormPresenter(new FakeAreaClient { Unavailable = true }, "t");
        await down.SaveAsync();
        Assert.Equal(AreaListPresenter.UnavailableError, down.Error);
        var refused = new AreaFormPresenter(new FakeAreaClient { RefuseAreaCalls = true }, "t");
        await refused.SaveAsync();
        Assert.Equal(AreaListPresenter.ForbiddenError, refused.Error);
    }

    // ---- the hub

    [Fact]
    public async Task TheHub_HasNoInlineForm_NewAreaIsALinkToTheNewPage_EditIsALinkToTheEditPage_DeleteStaysAConfirmedButton()
    {
        var core = Core();
        await using var page = await Harness.Page<AreaList>.OpenAsync(core);
        var html = await page.Html();
        Assert.DoesNotContain("ar-form-h", html);
        Assert.DoesNotContain("<form", html);
        Assert.Contains("<a class=\"mud-btn mud-btn-primary mud-btn-block\" id=\"ar-new\" href=\"/creator/areas/new\">New area</a>", html);
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/areas/edit\\?id=desert\">Edit</a>").Count);   // table and card
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/areas/edit\\?id=keep\">Edit</a>").Count);
        await page.Invoke("Ask", core.Area.Areas["desert"]);
        Assert.Contains(AreaListPresenter.DeleteConfirm + " (desert)", await page.Html());
    }

    [Fact]
    public async Task TheHub_LinksToTheFourPages_WithTheirCounts_SeedMapsIncluded()
    {
        var core = Core().AddTerrainType("desert.sand", "Sand").AddItemTemplate("desert.cup", "a cup", "desert").AddSeedMap("dunes", "desert").AddSeedMap("oasis", "desert").AddSeedMap("other", "a");
        await using var page = await Harness.Page<AreaList>.OpenAsync(core);
        var html = await page.Html();
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/terrain-types\\?area=desert\">1 terrain type</a>").Count);
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/items\\?area=desert\">1 item template</a>").Count);
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/npcs\\?area=desert\">0 NPC templates</a>").Count);
        Assert.Equal(2, Regex.Matches(html, "href=\"/creator/seed-maps\\?area=desert\">2 seed maps</a>").Count);
        Assert.DoesNotContain("(soon)", html);
    }

    [Fact]
    public async Task TheHub_ADeleteRefreshesTheMenu_AFailedDeleteDoesNot_AndKeepsCoresRefusalVerbatim()
    {
        var core = Core();
        await using var page = await Harness.Page<AreaList>.OpenAsync(core);
        var raised = 0;
        page.AreaNav.Invalidated += () => raised++;
        await page.Invoke("Ask", core.Area.Areas["desert"]);
        await page.Invoke("ConfirmDeleteAsync");
        Assert.Equal(1, raised);
        Assert.DoesNotContain("<td>desert</td>", await page.Html());

        var refusing = new FakeCore { Area = { AreaResult = AdminResult.Refused, AreaMessage = "3 rooms still use this area. Move or delete them first. Nothing was changed." } }.AddArea("t", "T", "", 3);
        await using var page2 = await Harness.Page<AreaList>.OpenAsync(refusing);
        var raised2 = 0;
        page2.AreaNav.Invalidated += () => raised2++;
        await page2.Invoke("Ask", refusing.Area.Areas["t"]);
        await page2.Invoke("ConfirmDeleteAsync");
        Assert.Contains("3 rooms still use this area. Move or delete them first. Nothing was changed.", await page2.Html());
        Assert.Equal(0, raised2);
    }

    [Fact]
    public void TheRoutes_AreFixed_AndEachPageIsAuthorisedForCreatorOrAdmin()
    {
        Assert.Equal("/creator/areas/new", WebRoutes.AreaNew);
        Assert.Equal("/creator/areas/edit?id=a%20b", WebRoutes.AreaEdit("a b"));
        Assert.Equal("/creator/terrain-types", WebRoutes.TerrainTypes);
        Assert.Equal("/creator/seed-maps", WebRoutes.SeedMaps);
        Assert.Equal("/creator/terrain?area=a&new=1", WebRoutes.TerrainNewTypeFor("a"));
        foreach (var (type, route) in new[] { (typeof(AreaNew), WebRoutes.AreaNew), (typeof(AreaEdit), WebRoutes.AreaEditPage), (typeof(TerrainTypeList), WebRoutes.TerrainTypes), (typeof(SeedMapList), WebRoutes.SeedMaps) })
        {
            Assert.Equal(route, type.GetCustomAttribute<RouteAttribute>()!.Template);
            Assert.Equal(WebPolicies.CreatorOrAdmin, type.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        }
    }
}

public class AreaScopedPagesTests
{
    private static FakeCore Core() => new FakeCore().AddArea("a", "Alpha").AddArea("b", "Beta")
        .AddItemTemplate("a.sword", "a sword", "a").AddItemTemplate("b.lamp", "a lamp", "b")
        .AddNpcTemplate("a.guard", "a guard", "a").AddNpcTemplate("b.cook", "a cook", "b")
        .AddTerrainType("a.sand", "Sand", "Dry.").AddTerrainType("a.rock", "Rock").AddTerrainType("b.sea", "Sea");

    // ---- terrain types list

    [Fact]
    public async Task TerrainTypes_ListsOnlyTheAreasTypes_WithCounts_NewAndOpenLinks_AndTheAreaLine()
    {
        var core = Core();
        core.TerrainLibrary.Fragments.Add("a.f1", new FragmentRecord { Id = "a.f1", Terrain = "a.sand", Area = "a" });
        core.TerrainLibrary.Fragments.Add("a.f2", new FragmentRecord { Id = "a.f2", Terrain = "a.sand", Area = "a" });
        core.TerrainLibrary.Fragments.Add("b.f3", new FragmentRecord { Id = "b.f3", Terrain = "b.sea", Area = "b" });
        await using var page = await Harness.Page<TerrainTypeList>.OpenAsync(core, new Dictionary<string, object?> { ["Area"] = "a" });
        var html = await page.Html();
        Assert.Contains("<h1>Terrain types</h1>", html);
        Assert.Matches("(?s)Area: <strong>Alpha</strong>.*<a href=\"/creator/areas\">All areas</a>", html);
        Assert.Contains("2 terrain types", html);
        Assert.DoesNotContain("b.sea", html);
        Assert.True(html.IndexOf("a.rock", StringComparison.Ordinal) < html.IndexOf("a.sand", StringComparison.Ordinal));   // id order
        Assert.Matches("(?s)<dt>Id</dt><dd>a.sand</dd>.*<dt>Fragments</dt><dd>2</dd>\\s*<dt>Feature templates</dt><dd>0</dd>\\s*<dt>Neighbour phrases</dt><dd>0</dd>", html);
        Assert.Contains("<a class=\"mud-btn mud-btn-primary mud-btn-block\" id=\"tt-new\" href=\"/creator/terrain?area=a&amp;new=1\">New terrain type</a>", html);
        Assert.Contains("href=\"/creator/terrain?area=a&amp;terrain=a.sand\">Open a.sand</a>", html);
    }

    [Fact]
    public async Task TerrainTypes_AnAreaWithNone_SaysSo_AndStillOffersNew()
    {
        var core = Core().AddArea("c", "Empty");
        await using var page = await Harness.Page<TerrainTypeList>.OpenAsync(core, new Dictionary<string, object?> { ["Area"] = "c" });
        var html = await page.Html();
        Assert.Contains("No terrain types yet.", html);
        Assert.Contains("id=\"tt-new\"", html);
    }

    [Fact]
    public async Task TerrainTypes_CoreDown_ShowsTheFixedError()
    {
        await using var page = await Harness.Page<TerrainTypeList>.OpenAsync(new FakeCore { Unavailable = true }, new Dictionary<string, object?> { ["Area"] = "a" });
        Assert.Contains(TerrainLibrary.UnavailableError, await page.Html());
    }

    // ---- unknown area, on every area-scoped page

    [Fact]
    public async Task EveryAreaScopedPage_WithAMissingOrUnknownArea_Answers200WithAnUnknownAreaNoticeAndABackLink()
    {
        foreach (var area in new string?[] { null, "", "nope" })
        {
            var q = new Dictionary<string, object?> { ["Area"] = area };
            await using var t = await Harness.Page<TerrainTypeList>.OpenAsync(Core(), q);
            await using var s = await Harness.Page<SeedMapList>.OpenAsync(Core(), q);
            foreach (var html in new[] { await t.Html(), await s.Html() })
            {
                Assert.Contains("Unknown area", html);
                Assert.Contains("href=\"/creator/areas\">Back to areas</a>", html);
                Assert.DoesNotContain("id=\"tt-new\"", html);
            }
        }
        await using var items = await Harness.Page<ItemTemplateList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "nope" });
        Assert.Contains("Unknown area: nope", await items.Html());
        await using var npcs = await Harness.Page<NpcTemplateList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "nope" });
        var npcHtml = await npcs.Html();
        Assert.Contains("Unknown area: nope", npcHtml);
        Assert.DoesNotContain("data-area=", npcHtml);   // no group of another area is shown
    }

    // ---- seed maps (the stub is replaced by the library: the full page tests are in SeedMapWebTests)

    [Fact]
    public async Task SeedMaps_IsNoLongerAPlaceholder_ShowsTheAreaAnEmptyListAndTheNewButton()
    {
        await using var page = await Harness.Page<SeedMapList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "a" });
        var html = await page.Html();
        Assert.Contains("<h1>Seed maps</h1>", html);
        Assert.DoesNotContain("placeholder", html);
        Assert.DoesNotContain("not available yet", html);
        Assert.Contains("Area: <strong>Alpha</strong>", html);
        Assert.Contains("There are no seed maps in this area yet.", html);
        Assert.Contains("id=\"sm-new\"", html);
    }

    // ---- items and NPC templates by area

    [Fact]
    public async Task Items_WithAnAreaParameter_HideOtherAreasGroups_ShowTheAreaLine_AndNewIsPrefilled()
    {
        await using var page = await Harness.Page<ItemTemplateList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "a" });
        var html = await page.Html();
        Assert.Contains("data-area=\"a\"", html);
        Assert.DoesNotContain("data-area=\"b\"", html);
        Assert.DoesNotContain("a lamp", html);
        Assert.Contains("Area: <strong>Alpha</strong>", html);
        Assert.Contains("id=\"it-new\" href=\"/creator/items/edit?area=a\"", html);
        Assert.Contains("a sword", html);
    }

    [Fact]
    public async Task Items_WithoutAnArea_ListsEveryAreasGroup()
    {
        await using var page = await Harness.Page<ItemTemplateList>.OpenAsync(Core());
        var html = await page.Html();
        Assert.Contains("data-area=\"a\"", html);
        Assert.Contains("data-area=\"b\"", html);
    }

    [Fact]
    public async Task Npcs_WithAnAreaParameter_ShowOnlyThatAreasGroup_KeepThePlaceholderNotice_AndTheCount()
    {
        await using var page = await Harness.Page<NpcTemplateList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "b" });
        var html = await page.Html();
        Assert.Contains(NpcTemplateListPresenter.Notice, html);
        Assert.Contains("data-area=\"b\"", html);
        Assert.DoesNotContain("data-area=\"a\"", html);
        Assert.Contains("a cook", html);
        Assert.DoesNotContain("a guard", html);
        Assert.Contains("1 NPC template<", html);
        Assert.Contains("Area: <strong>Beta</strong>", html);
        Assert.DoesNotContain("New NPC", html);   // still a stub: no create or edit
    }

    [Fact]
    public async Task Npcs_WithoutAnArea_ListsEveryAreasGroup()
    {
        await using var page = await Harness.Page<NpcTemplateList>.OpenAsync(Core());
        var html = await page.Html();
        Assert.Contains("data-area=\"a\"", html);
        Assert.Contains("data-area=\"b\"", html);
        Assert.Contains("2 NPC templates", html);
    }

    // ---- the terrain page

    [Fact]
    public async Task TerrainPage_NewParameter_OpensTheNewTerrainTypeSection_AndABackLinkEndsTheContent()
    {
        await using var closed = await Harness.Page<TerrainList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "a" });
        var html = await closed.Html();
        Assert.Matches("<details class=\"mud-section mud-collapse\" id=\"tl-newtype\">", html);
        Assert.Matches("<a class=\"mud-btn mud-btn-block\" id=\"tl-back\" href=\"/creator/terrain-types\\?area=a\">Back to the terrain types</a>", html);

        await using var open = await Harness.Page<TerrainList>.OpenAsync(Core(), new Dictionary<string, object?> { ["Area"] = "a", ["New"] = "1" });
        Assert.Matches("<details class=\"mud-section mud-collapse\" id=\"tl-newtype\" open>", await open.Html());
    }
}
