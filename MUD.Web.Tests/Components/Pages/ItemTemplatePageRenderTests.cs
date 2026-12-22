using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: the two pages rendered with HtmlRenderer over FakeCore (specs/WEB_BLAZOR.md "Item templates").
public class ItemTemplatePageRenderTests
{
    private const string Token = "token-1";

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNav : NavigationManager
    {
        public static string? LastNavigation;
        public TestNav() { Initialize("http://localhost/", "http://localhost/creator/items"); }
        protected override void NavigateToCore(string uri, bool forceLoad) { LastNavigation = uri; }
    }

    private sealed class Host<T> : ComponentBase where T : IComponent
    {
        [Parameter] public Dictionary<string, object?> Parameters { get; set; } = new();
        [Parameter] public Action<T>? Capture { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "creator"), new Claim(SessionAuthentication.TokenClaim, Token) }, "test");
            var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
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

    private sealed class Page<T> : IAsyncDisposable where T : ComponentBase
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Func<string> _root;
        private readonly T _component;

        private Page(ServiceProvider provider, HtmlRenderer renderer, Func<string> root, T component) { _provider = provider; _renderer = renderer; _root = root; _component = component; }

        public static async Task<Page<T>> OpenAsync(FakeCore core, Dictionary<string, object?>? parameters = null)
        {
            TestNav.LastNavigation = null;
            var services = new ServiceCollection();
            core.Register(services);
            services.AddSingleton<NavigationManager, TestNav>();
            services.AddSingleton<NoticeService>();
            services.AddSingleton<IJSRuntime>(new NoJs());
            services.AddSingleton<DraftStore>();
            services.AddLogging();
            var provider = services.BuildServiceProvider();
            var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
            T? captured = null;
            var root = await renderer.Dispatcher.InvokeAsync(async () =>
                await renderer.RenderComponentAsync<Host<T>>(ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Parameters"] = new Dictionary<string, object?>(),
                    ["Capture"] = (Action<T>)(c => captured = c),
                })));
            var page = new Page<T>(provider, renderer, () => root.ToHtmlString(), captured!);
            // Query-string parameters cannot be passed as component parameters: set them as the router would, then run the page's parameter hook.
            if (parameters != null && parameters.Count > 0)
            {
                await renderer.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var kv in parameters) { typeof(T).GetProperty(kv.Key)!.SetValue(captured, kv.Value); }
                });
                await page.Invoke("OnParametersSetAsync");
            }
            return page;
        }

        public Task<string> Html() => _renderer.Dispatcher.InvokeAsync(() => _root());

        // Runs a private handler with arguments, then re-renders (what a UI event does).
        public Task Invoke(string method, params object?[] args) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var m = typeof(T).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (m.Invoke(_component, args) is Task t) { await t; }
            typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_component, null);
        });

        public Task Set(string field, object? value) => _renderer.Dispatcher.InvokeAsync(() =>
            typeof(T).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_component, value));

        // What the live filter does when a typed value settles: run the page's Apply callback and publish its result.
        public Task InvokeApply(string text, string method = "ApplyFilterAsync") => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var m = typeof(T).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!;
            var publish = await (Task<Action?>)m.Invoke(_component, new object?[] { text, CancellationToken.None })!;
            publish?.Invoke();
            typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_component, null);
        });

        public T Component => _component;
        public NoticeService Notices => _provider.GetRequiredService<NoticeService>();
        public ItemTemplateEditPresenter Presenter => (ItemTemplateEditPresenter)typeof(T).GetField("_presenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_component)!;
        public ValueTask DisposeAsync() => DisposeAll();
        private async ValueTask DisposeAll() { await _renderer.DisposeAsync(); await _provider.DisposeAsync(); }
    }

    private static FakeCore Seeded()
    {
        var core = new FakeCore().AddArea("a", "Ay land", "The first region.").AddArea("b", "Bee land").AddArea("empty", "Nothing yet")
            .AddItemTemplate("a.sword", "a rusty sword").AddItemTemplate("b.honey", "a pot of honey");
        core.ItemTemplate.ItemTemplates["a.sword"].Handles.Add("blade");
        core.ItemTemplate.ItemTemplates["a.sword"].Version = 3;
        return core;
    }

    // ---- routes and menu

    [Fact]
    public void TheRoutes_AreFixed_AndTheEditRouteEscapesTheId()
    {
        Assert.Equal("/creator/items", WebRoutes.ItemTemplates);
        Assert.Equal("/creator/items/edit", WebRoutes.ItemTemplateEdit());
        Assert.Equal("/creator/items/edit?id=a.sword", WebRoutes.ItemTemplateEdit("a.sword"));
        Assert.Equal("/creator/items/edit?id=a%26b", WebRoutes.ItemTemplateEdit("a&b"));
        Assert.Equal("/creator/items/edit?area=a", WebRoutes.ItemTemplateEdit(null, "a"));
        Assert.Equal("/creator/items/edit?id=a.x", WebRoutes.ItemTemplateEdit("a.x", "a"));
    }

    [Theory]
    [InlineData(typeof(ItemTemplateList), "/creator/items")]
    [InlineData(typeof(ItemTemplateEdit), "/creator/items/edit")]
    public void BothPages_RequireCreatorOrAdmin_OnTheirRoutes(Type type, string route)
    {
        Assert.Equal(WebPolicies.CreatorOrAdmin, type.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal(route, type.GetCustomAttribute<RouteAttribute>()!.Template);
    }

    // ---- the list page

    [Fact]
    public async Task ListPage_GroupsByArea_InNativeDetails_WithNameDescriptionAndCount()
    {
        await using var page = await Page<ItemTemplateList>.OpenAsync(Seeded());
        var html = await page.Html();
        Assert.Contains("<h1>Item templates</h1>", html);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "<details").Count);
        Assert.Contains("data-area=\"a\"", html);
        Assert.Contains("<strong>Ay land</strong>", html);
        Assert.Contains("(a)", html);
        Assert.Contains("The first region.", html);
        Assert.Contains("<span class=\"mud-itemgroup-count\">1</span>", html);
        Assert.Contains("<span class=\"mud-itemgroup-count\">0</span>", html);
        Assert.Contains("a rusty sword", html);
        Assert.Contains("blade", html);
        Assert.Contains("No item templates in this area.", html);
        Assert.Contains("href=\"/creator/items/edit?id=a.sword\"", html);
        Assert.Contains("href=\"/creator/items/edit?area=a\"", html);
        Assert.Contains("id=\"it-new\"", html);
        Assert.DoesNotContain(" open", html.Substring(html.IndexOf("<details", StringComparison.Ordinal), 60));   // collapsed without a filter
        Assert.Contains("id=\"it-filter\"", html);
    }

    [Fact]
    public async Task ListPage_Filter_ShowsOnlyMatchingGroups_Open_AndSaysWhenNothingMatches()
    {
        await using var page = await Page<ItemTemplateList>.OpenAsync(Seeded());
        await page.InvokeApply("honey");
        var html = await page.Html();
        Assert.Contains("a pot of honey", html);
        Assert.DoesNotContain("a rusty sword", html);
        Assert.DoesNotContain("data-area=\"a\"", html);
        Assert.Contains("open data-area=\"b\"", html);

        await page.InvokeApply("nonsense");
        Assert.Contains("No item template matches the filter.", await page.Html());
    }

    [Fact]
    public async Task ListPage_WithNoAreas_SaysToCreateOneFirst_AndShowsLoadErrors()
    {
        await using (var none = await Page<ItemTemplateList>.OpenAsync(new FakeCore()))
        {
            Assert.Contains("There are no areas yet.", await none.Html());
        }
        await using var down = await Page<ItemTemplateList>.OpenAsync(new FakeCore { Unavailable = true });
        Assert.Contains(ItemTemplateListPresenter.UnavailableError, await down.Html());
    }

    [Fact]
    public async Task ListPage_Delete_AsksFirst_ThenDeletes_AndReloads()
    {
        var core = Seeded();
        await using var page = await Page<ItemTemplateList>.OpenAsync(core);
        await page.Invoke("Ask", core.ItemTemplate.ItemTemplates["a.sword"]);
        var html = await page.Html();
        Assert.Contains("Confirm delete", html);
        Assert.Contains(ItemTemplateListPresenter.DeleteConfirm, html);
        Assert.Contains("a.sword", core.ItemTemplate.ItemTemplates.Keys);

        await page.Invoke("CancelDelete");
        Assert.DoesNotContain("Confirm delete", await page.Html());
        await page.Invoke("Ask", core.ItemTemplate.ItemTemplates["a.sword"]);
        await page.Invoke("ConfirmDeleteAsync");
        html = await page.Html();
        Assert.DoesNotContain("a.sword", core.ItemTemplate.ItemTemplates.Keys);
        Assert.Contains("Item template deleted.", html);
        Assert.DoesNotContain("a rusty sword", html);
    }

    [Fact]
    public async Task ListPage_DeleteRefused_ShowsCoresMessage_AndKeepsTheTemplate()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplateResult = AdminResult.Refused; core.ItemTemplate.ItemTemplateMessage = "Two rooms use it.";
        await using var page = await Page<ItemTemplateList>.OpenAsync(core);
        await page.Invoke("Ask", core.ItemTemplate.ItemTemplates["a.sword"]);
        await page.Invoke("ConfirmDeleteAsync");
        var html = await page.Html();
        Assert.Contains("Two rooms use it.", html);
        Assert.Contains("a rusty sword", html);
    }

    [Fact]
    public async Task ListPage_ConfirmWithNothingAsked_DoesNothing()
    {
        var core = Seeded();
        await using var page = await Page<ItemTemplateList>.OpenAsync(core);
        await page.Invoke("ConfirmDeleteAsync");
        Assert.DoesNotContain(core.ItemTemplate.ItemTemplateCalls, c => c.StartsWith("DeleteItemTemplate"));
    }

    // ---- the edit page

    private static Dictionary<string, object?> Query(string? id = null, string? area = null) => new() { ["Id"] = id, ["AreaQuery"] = area };

    [Fact]
    public async Task EditPage_New_HasTheAreaDropdown_ThePrefixKeyRow_TheListInputs_AndAnEmptyPreview()
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query());
        var html = await page.Html();
        Assert.Contains("<h1>New item template</h1>", html);
        Assert.Contains("<select id=\"it-area\"", html);
        Assert.Contains("a - Ay land", html);
        Assert.Contains("Choose an area...", html);
        Assert.Contains("class=\"mud-keyprefix\"", html);
        Assert.Contains("id=\"it-local\"", html);
        foreach (var id in new[] { "it-short", "it-long", "it-handles", "it-adjectives", "it-plurals", "it-components", "it-bh-add" }) { Assert.Contains("id=\"" + id + "\"", html); }
        Assert.Contains("(no short description yet)", html);
        Assert.Contains("With no handles a player cannot name this item.", html);
        Assert.Contains("starts at version 1", html);
        Assert.DoesNotContain("id=\"it-id\"", html);
    }

    [Fact]
    public async Task EditPage_ANewTemplate_IsAPlainItem_WithTheKindSelectAndOnlyTheWeightInEquipment()
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query());
        var html = await page.Html();
        Assert.Contains("<details class=\"mud-section mud-collapse\" id=\"it-kind-section\" open>", html);
        Assert.Contains("<summary><h2>Kind</h2></summary>", html);
        Assert.Contains("<select id=\"it-kind\"", html);
        foreach (var label in new[] { "Plain item", "Food", "Wand", "Weapon", "Shield", "Torch", "Armor", "Clothing", "Pouch", "Knapsack" }) { Assert.Contains(">" + label + "</option>", html); }
        Assert.Contains("<details class=\"mud-section mud-collapse\" id=\"it-equipment\">", html);   // closed: no open attribute
        Assert.Contains("<summary><h2>Equipment</h2></summary>", html);
        Assert.Contains("id=\"it-weight\" type=\"number\"", html);
        Assert.Contains("min=\"0\" max=\"32767\"", html);
        Assert.Contains("= 0 oz", html);
        Assert.DoesNotContain("id=\"it-hands\"", html);
        Assert.DoesNotContain("id=\"it-wearable\"", html);
        Assert.DoesNotContain("id=\"it-slots\"", html);
        Assert.DoesNotContain("id=\"it-uses\"", html);
        Assert.DoesNotContain("id=\"it-maxuses\"", html);
        Assert.DoesNotContain("id=\"it-armor-section\"", html);
        Assert.DoesNotContain("id=\"it-wounds-section\"", html);
        Assert.DoesNotContain("it-usable", html);
    }

    // The sections each kind shows: hands, slots, uses, armor section, weapon section, capacity.
    [Theory]
    [InlineData("", false, false, false, false, false, false)]
    [InlineData("food", false, false, true, false, false, false)]
    [InlineData("wand", true, false, true, false, false, false)]
    [InlineData("weapon", true, false, false, false, true, false)]
    [InlineData("shield", false, false, false, false, false, false)]
    [InlineData("torch", false, false, false, false, false, false)]
    [InlineData("armor", false, true, false, true, false, false)]
    [InlineData("clothing", false, true, false, false, false, false)]
    [InlineData("pouch", false, false, false, false, false, true)]
    [InlineData("knapsack", false, true, false, false, false, true)]
    public async Task EditPage_ShowsOnlyTheFieldsOfTheChosenKind(string kind, bool hands, bool slots, bool uses, bool armor, bool weapon, bool capacity)
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(WithWoundLibrary(Seeded()), Query());
        page.Presenter.Kind = kind;
        await page.Invoke("StateHasChanged");
        var html = await page.Html();
        Assert.Equal(capacity, html.Contains("id=\"it-capacity\"") && html.Contains("id=\"it-capacity-calc\""));
        Assert.Equal(hands, html.Contains("id=\"it-hands\""));
        Assert.Equal(slots, html.Contains("id=\"it-slots\""));
        Assert.Equal(uses, html.Contains("id=\"it-uses\"") && html.Contains("id=\"it-maxuses\""));
        Assert.Equal(armor, html.Contains("id=\"it-armor-section\"") && html.Contains("id=\"it-armor\""));
        Assert.Equal(weapon, html.Contains("id=\"it-wounds-section\"") && html.Contains("id=\"it-polearm\"") && html.Contains("id=\"it-damage\"") && html.Contains("id=\"it-wound-add\""));
        Assert.Matches("<option value=\"" + kind + "\" selected", html);
    }

    [Theory]
    [InlineData("coins", true)]
    [InlineData("pouch", false)]
    [InlineData("", false)]
    public async Task EditPage_ShowsTheCoinsSectionWithACount_OnlyForCoins(string kind, bool coins)
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(WithWoundLibrary(Seeded()), Query());
        page.Presenter.Kind = kind;
        await page.Invoke("StateHasChanged");
        var html = await page.Html();
        Assert.Equal(coins, html.Contains("id=\"it-coins-section\"") && html.Contains("id=\"it-count\" type=\"number\""));
        if (coins)
        {
            Assert.Contains(">Coins</option>", html);
        }
    }

    [Theory]
    [InlineData("weapon", true, false)]
    [InlineData("shield", false, true)]
    [InlineData("armor", false, false)]
    public async Task EditPage_ShowsTheMissLineAndPenetrationForAWeapon_AndTheScalingSectionForAShield(string kind, bool weapon, bool shield)
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(WithWoundLibrary(Seeded()), Query());
        page.Presenter.Kind = kind;
        await page.Invoke("StateHasChanged");
        var html = await page.Html();
        Assert.Equal(weapon, html.Contains("id=\"it-miss-line\"") && html.Contains("id=\"it-penetration\""));
        Assert.Equal(shield, html.Contains("id=\"it-shield-section\"") && html.Contains("id=\"it-scaling\""));
        Assert.Equal(kind == "armor", html.Contains("Armor (percent chance to save)"));
    }

    [Fact]
    public async Task EditPage_AWeapon_HasTheHandsSelectOfOneAndTwo_AndThePolearmCheckboxAndTheDamageSelect()
    {
        var core = WithWoundLibrary(Seeded());
        var sword = core.ItemTemplate.ItemTemplates["a.sword"];
        sword.Kind = "weapon"; sword.Hands = 2; sword.Polearm = true; sword.Damage = "piercing";
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("<select id=\"it-hands\"", html);
        Assert.DoesNotContain("Cannot be wielded", html);
        Assert.Matches("<option value=\"2\" selected", html);
        Assert.Matches("<input id=\"it-polearm\" type=\"checkbox\" checked", html);
        Assert.Contains("<select id=\"it-damage\"", html);
        foreach (var key in new[] { "piercing", "slashing", "cleaving", "blunt" }) { Assert.Contains("<option value=\"" + key + "\"", html); }
        Assert.Matches("<option value=\"piercing\" selected", html);
        Assert.Contains("id=\"it-equipment\" open", html);
    }

    [Fact]
    public async Task EditPage_AFoodTemplate_ShowsTheKindAndTheUses()
    {
        var core = Seeded().AddItemTemplate("a.bread", "a loaf of bread");
        var bread = core.ItemTemplate.ItemTemplates["a.bread"];
        bread.Kind = "food"; bread.Uses = 3; bread.MaxUses = 3;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.bread"));
        var html = await page.Html();
        Assert.Matches("<option value=\"food\" selected", html);
        Assert.Contains("id=\"it-uses\" type=\"number\"", html);
        Assert.Contains("id=\"it-maxuses\" type=\"number\"", html);
        Assert.Contains("item.used hook", html);
    }

    [Fact]
    public async Task EditPage_ChangingTheKindOfAStoredTemplate_SaysWhatIsDropped_BeforeSaving_WithNoDialog()
    {
        var core = WithWoundLibrary(Seeded());
        var sword = core.ItemTemplate.ItemTemplates["a.sword"];
        sword.Kind = "weapon"; sword.Hands = 2; sword.Polearm = true;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        Assert.DoesNotContain("id=\"it-kind-note\"", await page.Html());
        page.Presenter.Kind = "shield";
        await page.Invoke("StateHasChanged");
        var html = await page.Html();
        Assert.Contains("<p class=\"mud-hint\" id=\"it-kind-note\" role=\"status\">Saving this template as shield keeps its weight and descriptions and drops the fields that kind does not own: polearm and damage.</p>", html);
        Assert.DoesNotContain("mud-confirm", html);
        await page.Invoke("SaveAsync");
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("shield", 1, string.Empty), (sent.Kind, sent.Hands, sent.Polearm ? "polearm" : string.Empty));
    }

    [Fact]
    public async Task EditPage_ATemplateWithEquipment_OpensTheSection_ShowsTheHint_TheSlots_AndTheNamesOtherTemplatesUse()
    {
        var core = Seeded().AddItemTemplate("a.plate", "a steel breastplate");
        var plate = core.ItemTemplate.ItemTemplates["a.plate"];
        plate.Kind = "armor"; plate.Weight = 350; plate.Hands = 0; plate.Wearable = true; plate.Slots.AddRange(new[] { "torso armor", "arms" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.plate"));
        var html = await page.Html();
        Assert.Contains("id=\"it-equipment\" open", html);
        Assert.Contains("= 2 lb 3 oz", html);
        Assert.Contains("id=\"it-slots\"", html);
        Assert.Contains("torso armor", html);
        Assert.Contains("Slots other templates use: arms, torso armor", html);
    }

    [Fact]
    public async Task ListPage_ShowsTheEquipmentLine_OnlyForATemplateThatHasOne()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplates["a.sword"].Weight = 40; core.ItemTemplate.ItemTemplates["a.sword"].Hands = 1;
        await using var page = await Page<ItemTemplateList>.OpenAsync(core);
        var html = await page.Html();
        Assert.Contains("<p class=\"mud-muted mud-equipline\">Weight 4 oz; one-handed</p>", html);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(html, "mud-equipline").Count);
    }

    [Fact]
    public async Task EditPage_New_FromAnAreaGroup_StartsWithThatAreaChosen_AndAnUnknownAreaIsIgnored()
    {
        await using (var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query(null, "b")))
        {
            Assert.Equal("b", page.Presenter.NewArea);
            Assert.Contains("<span class=\"mud-keyprefix\" id=\"it-prefix\" aria-hidden=\"true\">b.</span>", await page.Html());
        }
        await using var unknown = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query(null, "nowhere"));
        Assert.Null(unknown.Presenter.NewArea);
    }

    [Fact]
    public async Task EditPage_Existing_ShowsTheFixedIdAreaAndVersion_AndThePreviewOfTheStoredValues()
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("<h1>Edit item template</h1>", html);
        Assert.Contains("id=\"it-id\" value=\"a.sword\" readonly", html);
        Assert.DoesNotContain("id=\"it-area\"", html);
        Assert.Contains("Version: 3.", html);
        Assert.Contains("from 3 to 4", html);
        Assert.Contains("<strong id=\"it-preview-short\">a rusty sword</strong>", html);
        Assert.Contains("Long a.sword", html);
        Assert.Contains("A player can type: &quot;blade&quot;", html);
    }

    private static ItemTemplateReferenceRecord Ref(string room, string entry, int version, bool stale) =>
        new() { RoomKey = room, EntryId = entry, TemplateVersion = version, Stale = stale };

    [Fact]
    public async Task EditPage_Existing_ListsWhereTheTemplateIsUsed_MarksStaleCopies_AndSaysRefreshIsNotAvailable()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplateReferences = new ListItemTemplateReferencesReply { CurrentVersion = 3 };
        core.ItemTemplate.ItemTemplateReferences.References.Add(Ref("a.hall", "s1", 3, false));
        core.ItemTemplate.ItemTemplateReferences.References.Add(Ref("a.vault", "s2", 1, true));
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("id=\"it-refs\"", html);
        Assert.Contains("2 search rewards use this template; 1 hold an older version.", html);
        Assert.Contains("<a href=\"/creator/rooms/a.vault\">a.vault</a> (search s2): version 1 - older than the template&#x27;s version 3", html.Replace("&#39;", "&#x27;"));
        Assert.Contains("(search s1): version 3</li>", html);
        Assert.Contains("refreshing them is not available yet", html);
        Assert.Contains("ListItemTemplateReferences:a.sword", core.ItemTemplate.ItemTemplateCalls);
        // Read-only: no control in the section writes anything.
        var section = html.Substring(html.IndexOf("id=\"it-refs\"", StringComparison.Ordinal), html.IndexOf("id=\"it-preview\"", StringComparison.Ordinal) - html.IndexOf("id=\"it-refs\"", StringComparison.Ordinal));
        Assert.DoesNotContain("<button", section);
        Assert.DoesNotContain("<input", section);
    }

    [Fact]
    public async Task EditPage_Existing_WithNoCopies_SaysSo_AndTheNewFormHasNoUsedBySection()
    {
        await using (var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query("a.sword")))
        {
            var html = await page.Html();
            Assert.Contains("No search reward uses this template yet.", html);
            Assert.DoesNotContain("class=\"mud-refs\"", html);
        }
        await using var fresh = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query());
        Assert.DoesNotContain("id=\"it-refs\"", await fresh.Html());
    }

    [Fact]
    public async Task EditPage_Existing_WhenTheReferencesCannotBeRead_StillShowsTheTemplate_WithANote()
    {
        var core = Seeded();
        core.ItemTemplate.CrashOnReferences = true;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("id=\"it-id\" value=\"a.sword\"", html);
        Assert.Contains("id=\"it-refs-error\"", html);
        Assert.Contains(ItemTemplateEditPresenter.ReferencesUnavailableText, html);
        Assert.DoesNotContain("id=\"it-refs-summary\"", html);
    }

    [Fact]
    public async Task TheUsedByCss_UsesPaletteVariablesOnly_AndAFullSizeTouchTarget()
    {
        var css = await File.ReadAllTextAsync(FindFile("MUD.Web/wwwroot/css/mobile.css"));
        var block = string.Join("\n", css.Split('\n').Where(l => l.TrimStart().StartsWith(".mud-refs")));
        Assert.Contains("min-height: var(--mud-hit)", block);
        Assert.Contains("overflow-wrap: anywhere", block);
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", block);
        Assert.DoesNotMatch(@"rgb|hsl", block);
    }

    [Fact]
    public async Task EditPage_Preview_ListsAdjectiveHandlePairs_AndNotesATruncatedList()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplates["a.sword"].Handles.AddRange(new[] { "sword", "steel", "edge", "iron" });
        core.ItemTemplate.ItemTemplates["a.sword"].Adjectives.AddRange(new[] { "rusty", "old" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("&quot;rusty sword&quot;", html);
        Assert.EndsWith(", ...", System.Text.RegularExpressions.Regex.Match(html, "A player can type:[^<]*").Value);
    }

    [Fact]
    public async Task EditPage_MissingTemplate_ShowsTheMessageAndABackLink()
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query("a.nothing"));
        var html = await page.Html();
        Assert.Contains(ItemTemplateEditPresenter.GoneText, html);
        Assert.Contains("href=\"/creator/items\"", html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task EditPage_Behaviors_ShowTheRowsAsEditorRows_WithHookModuleTypeAndAReadOnlyConfigWhenNothingProvidesThem()
    {
        // The editor card replaced the raw hook/module/type/priority inputs and the hook datalist by catalogue-driven rows.
        var core = Seeded();
        core.ItemTemplate.ItemTemplates["a.sword"].Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "desert", Type = "Trap", Priority = 7, ConfigJson = "{\"dc\":12}" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("Behaviors (1)", html);
        Assert.Contains("desert.Trap", html);
        Assert.Contains("item.take", html);
        Assert.Contains("not in the catalogue (dormant)", html);
        Assert.Contains("&quot;dc&quot;: 12", html);
        Assert.Contains("id=\"it-bh-0-remove\"", html);
        Assert.DoesNotContain("<datalist", html);
        Assert.DoesNotContain("id=\"it-b-hook-0\"", html);
    }

    [Fact]
    public async Task EditPage_AddingAndRemovingBehaviorRows_Works()
    {
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(Seeded(), Query("a.sword"));
        Assert.Contains("Behaviors (0)", await page.Html());
        await page.Invoke("OnParametersSetAsync");   // same query: nothing reloads, nothing breaks
        page.Presenter.AddBehavior();
        await page.Invoke("OnParametersSetAsync");
        Assert.Contains("Behaviors (1)", await page.Html());
        page.Presenter.RemoveBehavior(0);
        await page.Invoke("OnParametersSetAsync");
        Assert.Contains("Behaviors (0)", await page.Html());
    }

    [Fact]
    public async Task EditPage_SaveNew_Creates_AndReturnsToThatAreasItemTemplateList()
    {
        var core = Seeded();
        TestNav.LastNavigation = null;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query());
        var p = page.Presenter;
        p.NewArea = "b"; p.NewLocal = "comb"; p.Short = "a honeycomb"; p.Long = "Sticky.";
        await page.Invoke("SaveAsync");
        Assert.Contains("b.comb", core.ItemTemplate.ItemTemplates.Keys);
        Assert.Equal("/creator/items?area=b", TestNav.LastNavigation);   // the parent list, not the edit page of the new id
        Assert.Equal("Item template created.", page.Notices.Take());     // the list shows it once
    }

    [Fact]
    public async Task EditPage_SaveExisting_Saves_AndReturnsToThatAreasItemTemplateList()
    {
        var core = Seeded();
        TestNav.LastNavigation = null;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        page.Presenter.Short = "a shiny sword";
        await page.Invoke("SaveAsync");
        Assert.Equal("a shiny sword", core.ItemTemplate.ItemTemplates["a.sword"].Short);
        Assert.Equal("/creator/items?area=a", TestNav.LastNavigation);
        Assert.Equal("Item template saved.", page.Notices.Take());
    }

    [Fact]
    public async Task EditPage_CoreInvalid_ListsTheProblems_AndStaysOnThePage()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplateResult = AdminResult.Invalid;
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "Area", Message = "There is no area with that prefix. Create the area first." });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query());
        page.Presenter.NewArea = "a"; page.Presenter.NewLocal = "x"; page.Presenter.Short = "s"; page.Presenter.Long = "l";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("Area: There is no area with that prefix.", html);
        Assert.Null(TestNav.LastNavigation);
        Assert.Contains("value=\"x\"", html);   // the input stays
    }

    [Fact]
    public async Task EditPage_BadJson_IsShownByThePage_AndNothingIsSent()
    {
        var core = Seeded();
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        page.Presenter.Components = "{broken";
        await page.Invoke("SaveAsync");
        Assert.Contains("Component data: is not valid JSON.", await page.Html());
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task EditPage_SaveWithNoChange_SaysNothingChanged_AndStays()
    {
        var core = Seeded();
        core.ItemTemplate.ItemTemplateResult = AdminResult.NoChange;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        await page.Invoke("SaveAsync");
        Assert.Contains("Nothing was changed.", await page.Html());
        Assert.Null(TestNav.LastNavigation);
    }

    [Fact]
    public async Task EditPage_PriorityIsNoLongerInTheForm_ButIsKeptAsStoredOnSave()
    {
        // The editor card (answer 2): the priority input is gone; an existing entry keeps its stored priority, a new one starts at 0.
        var core = Seeded();
        core.ItemTemplate.ItemTemplates["a.sword"].Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "desert", Type = "Trap", Priority = 7, ConfigJson = "{}" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        Assert.DoesNotContain("Priority", await page.Html());
        await page.Invoke("SaveAsync");
        Assert.Equal(7, core.ItemTemplate.ItemTemplateSaves.Last().Behaviors[0].Priority);
    }

    [Fact]
    public async Task EditPage_ASecondSaveWhileBusy_IsIgnored()
    {
        var core = Seeded();
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        await page.Set("_busy", true);
        page.Presenter.Short = "changed";
        await page.Invoke("SaveAsync");
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    // ---- armor, covers and weapon wound bands

    private static FakeCore WithWoundLibrary(FakeCore core)
    {
        core.WoundType.AddWoundType("scratch", "Scratch", health: -10).AddWoundType("gash", "Gash", health: -100);
        return core;
    }

    [Fact]
    public async Task EditPage_AWeaponWithNoBands_HasNoArmorSection_AndAClosedWeaponWoundsSectionWithAnAddButton()
    {
        var core = WithWoundLibrary(Seeded());
        core.ItemTemplate.ItemTemplates["a.sword"].Kind = "weapon"; core.ItemTemplate.ItemTemplates["a.sword"].Hands = 1;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.DoesNotContain("id=\"it-armor-section\"", html);
        Assert.Contains("<details class=\"mud-section mud-collapse\" id=\"it-wounds-section\">", html);   // closed: no open attribute
        Assert.Contains("<summary><h2>Weapon wounds (0)</h2></summary>", html);
        Assert.Contains("No wound bands.", html);
        Assert.Matches("<button type=\"button\" class=\"mud-btn mud-btn-block\" id=\"it-wound-add\"[^>]*>Add wound band</button>", html);
    }

    [Fact]
    public async Task EditPage_AnArmorTemplate_ShowsTheArmorValueAndOneCheckboxPerBodyPart_WithTheCoveredOnesTicked()
    {
        var core = WithWoundLibrary(Seeded());
        var sword = core.ItemTemplate.ItemTemplates["a.sword"];
        sword.Kind = "armor"; sword.Wearable = true; sword.Armor = 12; sword.Covers.AddRange(new[] { "torso", "left arm" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("id=\"it-armor-section\" open", html);
        Assert.Contains("<summary><h2>Armor</h2></summary>", html);
        Assert.Matches("id=\"it-armor\" type=\"number\"[^>]*min=\"0\"[^>]*value=\"12\"", html);
        foreach (var part in ItemTemplateEditPresenter.BodyPartNames)
        {
            Assert.Contains("id=\"it-covers-" + part.Replace(' ', '-') + "\" type=\"checkbox\"", html);
        }
        Assert.Matches("id=\"it-covers-torso\" type=\"checkbox\"[^>]*checked", html);
        Assert.Matches("id=\"it-covers-left-arm\" type=\"checkbox\"[^>]*checked", html);
        Assert.DoesNotMatch("id=\"it-covers-head\" type=\"checkbox\"[^>]*checked", html);
    }

    [Fact]
    public async Task EditPage_AWeaponTemplate_OpensTheSection_AndEachRowHasTheNativeSelectsTheRollsAndARemoveButton()
    {
        var core = WithWoundLibrary(Seeded());
        core.ItemTemplate.ItemTemplates["a.sword"].Kind = "weapon"; core.ItemTemplate.ItemTemplates["a.sword"].Hands = 1; core.ItemTemplate.ItemTemplates["a.sword"].WoundBands.Add(new WoundBandRecord { BodyPart = "head", FirstRoll = 51, LastRoll = 100, WoundType = "gash" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("id=\"it-wounds-section\" open", html);
        Assert.Contains("<summary><h2>Weapon wounds (1)</h2></summary>", html);
        Assert.Contains("<select id=\"it-wound-0-part\"", html);
        Assert.Matches("<option value=\"any\">any</option>", html);
        foreach (var part in ItemTemplateEditPresenter.BodyPartNames) { Assert.Contains("<option value=\"" + part + "\"", html); }
        Assert.Matches("<option value=\"head\" selected", html);
        Assert.Matches("id=\"it-wound-0-first\" type=\"number\"[^>]*min=\"0\" max=\"100\"[^>]*value=\"51\"", html);
        Assert.Matches("id=\"it-wound-0-last\" type=\"number\"[^>]*min=\"0\" max=\"100\"[^>]*value=\"100\"", html);
        Assert.Contains("<select id=\"it-wound-0-wound\"", html);
        Assert.Matches("<option value=\"gash\" selected[^>]*>Gash</option>", html);
        Assert.Contains("<option value=\"scratch\">Scratch</option>", html);
        Assert.Matches("class=\"mud-btn mud-btn-danger mud-btn-block\" id=\"it-wound-0-remove\"[^>]*>Remove band 1</button>", html);
    }

    [Fact]
    public async Task EditPage_ABandWhoseTypeIsNotInTheLibrary_StaysSelectedAndSaysSo()
    {
        var core = WithWoundLibrary(Seeded());
        core.ItemTemplate.ItemTemplates["a.sword"].Kind = "weapon"; core.ItemTemplate.ItemTemplates["a.sword"].Hands = 1; core.ItemTemplate.ItemTemplates["a.sword"].WoundBands.Add(new WoundBandRecord { BodyPart = "any", FirstRoll = 0, LastRoll = 10, WoundType = "gone" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        Assert.Contains("<option value=\"gone\" selected", await page.Html());
        Assert.Contains("gone (not in the library)", await page.Html());
    }

    [Fact]
    public async Task EditPage_AddAndRemoveBand_ChangeTheRows_AndASaveSendsThem()
    {
        var core = WithWoundLibrary(Seeded());
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        page.Presenter.Kind = "weapon";
        page.Presenter.AddWoundBand();
        page.Presenter.AddWoundBand();
        page.Presenter.RemoveWoundBand(0);
        await page.Invoke("SaveAsync");
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Single(sent.WoundBands);
    }

    [Fact]
    public async Task EditPage_ABadBand_ShowsItsSentenceInlineOnTheRow_AndInTheListAtTheTop()
    {
        var core = WithWoundLibrary(Seeded());
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        page.Presenter.Kind = "weapon";
        page.Presenter.AddWoundBand();
        page.Presenter.WoundBands[0].First = "60"; page.Presenter.WoundBands[0].Last = "50";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
        Assert.Contains("id=\"it-wounds-section\" open", html);
        Assert.Matches("<p role=\"alert\" class=\"mud-error\" id=\"it-wound-0-problem\">Wound band 1: the first roll cannot be above the last roll.</p>", html);
        Assert.Contains("<li>Wound band 1: the first roll cannot be above the last roll.</li>", html);
    }

    [Fact]
    public async Task EditPage_ABadArmor_OpensTheArmorSection_AndShowsTheSentence()
    {
        var core = WithWoundLibrary(Seeded());
        core.ItemTemplate.ItemTemplates["a.sword"].Kind = "armor"; core.ItemTemplate.ItemTemplates["a.sword"].Wearable = true;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        page.Presenter.Armor = "-3";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("id=\"it-armor-section\" open", html);
        Assert.Contains("<li>Armor: must be a whole number, 0 or more.</li>", html);
    }

    [Fact]
    public async Task EditPage_AKnapsack_ShowsItsStoredCapacityWithThePoundAndOunceHint_AndTheSlots_InAnOpenEquipmentSection()
    {
        var core = Seeded();
        var pack = core.ItemTemplate.ItemTemplates["a.sword"];
        pack.Kind = "knapsack"; pack.Capacity = 4800; pack.Wearable = true; pack.Slots.Add("back");
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        Assert.Contains("id=\"it-equipment\" open", html);
        Assert.Contains("id=\"it-capacity\" type=\"number\"", html);
        Assert.Contains("required", html.Substring(html.IndexOf("id=\"it-capacity\"", StringComparison.Ordinal), 160));
        Assert.Contains("value=\"4800\"", html);
        Assert.Contains("= 30 lb 0 oz", html);
        Assert.Contains("id=\"it-slots\"", html);
        Assert.DoesNotContain("id=\"it-hands\"", html);
        Assert.Contains("0 holds nothing", html);
    }

    [Fact]
    public async Task EditPage_ACapacityOfZero_IsReportedNextToTheField_AndNothingIsSaved()
    {
        var core = Seeded();
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query());
        page.Presenter.NewArea = "a"; page.Presenter.NewLocal = "pouch"; page.Presenter.Short = "a pouch"; page.Presenter.Long = "Small.";
        page.Presenter.Kind = "pouch";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("<li>Capacity: a pouch or knapsack needs a capacity above 0 (units of 0.1 oz); a capacity of 0 holds nothing.</li>", html);
        Assert.Contains("id=\"it-equipment\" open", html);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    // ---- phone layout rules (palette variables only; touch targets; no fixed widths)

    [Fact]
    public async Task TheCapacityField_IsAnInputInAMudFieldWithNoFixedWidth_InsideTheCollapsibleEquipmentSection()
    {
        var core = Seeded();
        var pack = core.ItemTemplate.ItemTemplates["a.sword"];
        pack.Kind = "pouch"; pack.Capacity = 800;
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        var start = html.IndexOf("id=\"it-equipment\"", StringComparison.Ordinal);
        var markup = html.Substring(start, html.IndexOf("Behaviors (", StringComparison.Ordinal) - start);
        Assert.DoesNotContain("style=", markup);
        Assert.DoesNotContain("<table", markup);
        Assert.Contains("<div class=\"mud-field\"><label for=\"it-capacity\">Capacity</label>", markup);
        Assert.Contains("<summary><h2>Equipment</h2></summary>", markup);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(markup, "class=\"mud-field\"").Count);   // weight, value and capacity, one per line
        Assert.Contains("id=\"it-save\"", html);   // the pinned Save bar
    }

    [Fact]
    public async Task TheArmorAndWoundFields_UseOnlyClassesThatAreAtLeast44pxHigh_AndNothingFixedWide()
    {
        var core = WithWoundLibrary(Seeded());
        var sword = core.ItemTemplate.ItemTemplates["a.sword"];
        sword.Kind = "weapon"; sword.Hands = 1; sword.WoundBands.Add(new WoundBandRecord { BodyPart = "any", FirstRoll = 0, LastRoll = 10, WoundType = "scratch" });
        await using var page = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.sword"));
        var html = await page.Html();
        var markup = html.Substring(html.IndexOf("id=\"it-wounds-section\"", StringComparison.Ordinal), html.IndexOf("Behaviors (", StringComparison.Ordinal) - html.IndexOf("id=\"it-wounds-section\"", StringComparison.Ordinal));
        Assert.DoesNotContain("style=", markup);
        Assert.DoesNotContain("<table", markup);
        // Every control is an input, select or button, which the stylesheet makes 44px high; the checkboxes sit in a .mud-check label of 44px.
        var css = File.ReadAllText(FindFile("MUD.Web/wwwroot/css/mobile.css"));
        Assert.Matches(@"\.mud-btn, [^{]*\binput, select, textarea \{\s*min-height: var\(--mud-hit\)", css);
        Assert.Contains("--mud-hit: 44px;", css);
        Assert.Contains(".mud-check label { display: inline-flex; align-items: center; gap: 8px; min-height: var(--mud-hit); }", css);
        Assert.Matches(@"\.mud-btn-block \{ display: flex; width: 100%; min-height: var\(--mud-hit\);", css);
        // Rows stack their labelled fields one per line (.mud-field is a column that fills the card), so nothing sits side by side at 360px.
        Assert.Matches(@"\.mud-field \{ max-width: 100%; \}", css);
        Assert.Matches(@"\.mud-field textarea, \.mud-field select \{ width: 100%;", css);
        Assert.Contains(".mud-field input { width: 100%; }", css);
        Assert.Matches(@"\.mud-fieldset \{[^}]*min-width: 0;", css);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(markup, "class=\"mud-field\"").Count);   // damage, miss line, penetration + part, first, last, wound type of the one band

        core.AddItemTemplate("a.plate", "a steel breastplate");
        var plate = core.ItemTemplate.ItemTemplates["a.plate"];
        plate.Kind = "armor"; plate.Wearable = true;
        await using var armorPage = await Page<ItemTemplateEdit>.OpenAsync(core, Query("a.plate"));
        var armorHtml = await armorPage.Html();
        var armorMarkup = armorHtml.Substring(armorHtml.IndexOf("id=\"it-armor-section\"", StringComparison.Ordinal), armorHtml.IndexOf("Behaviors (", StringComparison.Ordinal) - armorHtml.IndexOf("id=\"it-armor-section\"", StringComparison.Ordinal));
        Assert.DoesNotContain("style=", armorMarkup);
        Assert.DoesNotContain("<table", armorMarkup);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(armorMarkup, "class=\"mud-field\"").Count);   // the armor value; the covers are a fieldset of 44px checkboxes
    }


    [Fact]
    public void TheNewCss_UsesPaletteVariablesOnly_AndNoHexColoursOrFixedWidths()
    {
        var css = File.ReadAllText(FindFile("MUD.Web/wwwroot/css/mobile.css"));
        var block = css.Substring(css.IndexOf("/* Item templates:", StringComparison.Ordinal));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", block);
        Assert.DoesNotMatch("width:\\s*\\d+px", block);   // no fixed pixel widths in the item rules
        Assert.Contains("var(--mud-text-soft)", block);
    }

    private static string FindFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, relative))) { dir = dir.Parent; }
        return Path.Combine(dir!.FullName, relative);
    }
}
