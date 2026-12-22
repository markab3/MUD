using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Shops on the website (specs/SHOPS.md): the Shop section of the room editor, the Value field of the item template editor and the Gold field of the
// player editor, as presenters over the fakes and as the rendered room page.
public class ShopWebTests
{
    private const string Token = "token-1";

    private static FakeRoomClient ShopRoom(bool isShop)
    {
        var core = new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        if (isShop)
        {
            core.Rooms["t.hall"].Kind = "shop";
            core.Rooms["t.hall"].Shop = new RoomShop { SellPercent = 120, BuyPercent = 40, ItemsInStock = 3 };
            core.Rooms["t.hall"].Shop.StartingStock.Add(new ShopStockLine { Template = "t.sword", Count = 2 });
        }
        return core;
    }

    private static RoomEditPresenter Make(FakeRoomClient core) => new(new FakeAreaClient(), new FakeBehaviorClient(), new FakeGenerationClient(), core, Token, "t.hall");

    [Fact]
    public async Task TheRoomEditorLoadsTheShopAndItsStartingStock_AndARoomWithNoShopIsNotOne()
    {
        var p = Make(ShopRoom(true));
        await p.LoadAsync();
        Assert.True(p.IsShop);
        Assert.Equal(("120", "40", 3), (p.SellPercent, p.BuyPercent, p.ItemsInStock));
        Assert.Equal(("t.sword", "2"), (p.ShopStock.Single().Template, p.ShopStock.Single().Count));

        var plain = Make(ShopRoom(false));
        await plain.LoadAsync();
        Assert.False(plain.IsShop);
        Assert.Empty(plain.ShopStock);
    }

    [Fact]
    public async Task SavingSendsTheShopAsTheFormHoldsIt_AndANonShopSendsTheRoomTypeAndNoShop()
    {
        var core = ShopRoom(true);
        var p = Make(core);
        await p.LoadAsync();
        p.SellPercent = "90";
        p.ShopStock.Add(new ShopStockInput { Template = "t.hat", Count = "4" });
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = core.RoomUpdates.Single();
        Assert.Equal("shop", sent.Kind);
        Assert.True(sent.ShopSet);
        Assert.Equal((90, 40), (sent.Shop.SellPercent, sent.Shop.BuyPercent));
        Assert.Equal(new[] { ("t.sword", 2), ("t.hat", 4) }, sent.Shop.StartingStock.Select(l => (l.Template, l.Count)).ToArray());

        p.IsShop = false;
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal("room", core.RoomUpdates.Last().Kind);
        Assert.False(core.RoomUpdates.Last().ShopSet);
        Assert.Null(core.RoomUpdates.Last().Shop);
        Assert.False(p.IsShop);
    }

    [Fact]
    public async Task APercentOrCountThatIsNotAWholeNumberIsShownAsAProblemAndNothingIsSent()
    {
        var core = ShopRoom(true);
        var p = Make(core);
        await p.LoadAsync();
        p.BuyPercent = "half";
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Equal(new[] { Messages.RoomShopNumbers }, p.Problems);
        Assert.Equal(new[] { "Shop" }, p.ProblemFields);
        Assert.Empty(core.RoomUpdates);
        Assert.Equal(RoomEditSections.Shop, RoomEditSections.SectionOfField("Shop"));
    }

    [Fact]
    public void TheDraftKeepsTheShopSection_AndAnOlderDraftLeavesTheStoredShopAlone()
    {
        var core = ShopRoom(true);
        var p = Make(core);
        p.LoadAsync().GetAwaiter().GetResult();
        p.RememberStored();
        var draft = RoomEditDraft.From(p);
        draft.SellPercent = "75";
        Assert.True(p.OfferDraft(draft));
        p.RestoreDraft();
        Assert.Equal("75", p.SellPercent);

        var older = RoomEditDraft.From(p);
        older.Kind = null; older.ShopSet = false; older.IsShop = false; older.SellPercent = null; older.BuyPercent = null; older.ShopStock = new();
        older.Short = "changed";
        p.OfferDraft(older);
        p.RestoreDraft();
        Assert.True(p.IsShop);
        Assert.Equal("40", p.BuyPercent);
    }

    [Fact]
    public async Task TheItemTemplateEditorSendsTheValueAndLoadsItBack_AndRefusesText()
    {
        var core = new FakeCore().AddArea("t");
        var p = new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, null);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = "gem"; p.Short = "a gem"; p.Long = "Shiny.";
        p.Value = "lots";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains(p.Problems, m => m.StartsWith("Value"));
        Assert.True(p.EquipmentProblemsShown);

        p.Value = "75";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal(75, core.ItemTemplate.ItemTemplates["t.gem"].Value);

        var again = new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, "t.gem");
        await again.LoadAsync();
        Assert.Equal("75", again.Value);
        Assert.True(again.EquipmentSet);
    }

    [Fact]
    public async Task ThePlayerEditorShowsTheGold_SendsItOnlyWhenChanged_AndRefusesText()
    {
        var core = new FakePlayerClient().AddPlayer("Ann");
        core.Players["ann"].Coins = 12;
        var p = new PlayerEditPresenter(core, Token, AccountRole.Admin, "ann");
        await p.LoadAsync();
        Assert.Equal("12", p.Coins);

        p.Short = "Ann the tall";
        await p.SaveAsync();
        Assert.False(core.PlayerUpdates.Last().HasCoins);

        p.Coins = "500";
        Assert.Equal(PlayerEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal(500, core.PlayerUpdates.Last().Coins);
        Assert.Equal("500", p.Coins);

        p.Coins = "-3";
        Assert.Equal(PlayerEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains("Coins: must be a whole number, 0 or more.", p.Problems);
        Assert.Equal(2, core.PlayerUpdates.Count);
    }

    // ---------------------------------------------------------------- the rendered page

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNav : NavigationManager
    {
        public TestNav() { Initialize("http://localhost/", "http://localhost/creator/rooms/t.hall"); }
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }

    private sealed class Host : ComponentBase
    {
        [Parameter] public string Key { get; set; } = string.Empty;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "creator"), new Claim(SessionAuthentication.TokenClaim, Token) }, "test");
            var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            b.OpenComponent<CascadingValue<Task<AuthenticationState>>>(0);
            b.AddAttribute(1, "Value", state);
            b.AddAttribute(2, "ChildContent", (RenderFragment)(inner => { inner.OpenComponent<RoomEdit>(0); inner.AddAttribute(1, "Key", Key); inner.CloseComponent(); }));
            b.CloseComponent();
        }
    }

    private static async Task<string> RenderRoomPage(FakeCore core)
    {
        var services = new ServiceCollection();
        core.Register(services);
        services.AddSingleton<NavigationManager, TestNav>();
        services.AddSingleton<NoticeService>();
        services.AddSingleton<IJSRuntime>(new NoJs());
        services.AddSingleton<DraftStore>();
        services.AddScoped<RoomDirectory>();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Key"] = "t.hall" }))).ToHtmlString());
    }

    [Fact]
    public async Task TheRoomPageShowsACollapsedShopSectionWithTheStockLineAsANativeSelectOfTheTemplates()
    {
        var core = new FakeCore().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start")).AddItemTemplate("t.sword", "a sword").AddItemTemplate("t.hat", "a hat");
        core.Room.Rooms["t.hall"].Kind = "shop";
        core.Room.Rooms["t.hall"].Shop = new RoomShop { SellPercent = 120, BuyPercent = 40, ItemsInStock = 3 };
        core.Room.Rooms["t.hall"].Shop.StartingStock.Add(new ShopStockLine { Template = "t.sword", Count = 2 });

        string html = await RenderRoomPage(core);

        Assert.Contains("<summary><h2 id=\"re-shop-h\">Shop</h2></summary>", html);
        Assert.Contains("<option value=\"shop\" selected>Shop</option>", html);
        Assert.DoesNotContain("re-isshop", html);
        Assert.Contains("id=\"re-sell\"", html);
        Assert.Contains("value=\"120\"", html);
        Assert.Contains("<select id=\"re-st0-template\"", html);
        Assert.Contains("<option value=\"t.hat\">t.hat - a hat</option>", html);
        Assert.Contains("<option value=\"t.sword\" selected>t.sword - a sword</option>", html);
        Assert.Contains("In stock now: 3.", html);
        // The form is saved by the pinned bar and the section has no Cancel button.
        Assert.Contains("id=\"re-save\"", html);
        Assert.DoesNotContain("Cancel", html);
        var shopSection = html.Substring(html.IndexOf("id=\"re-shop-h\"", StringComparison.Ordinal));
        Assert.StartsWith("id=\"re-shop-h\">Shop</h2></summary>", shopSection);
    }

    [Fact]
    public async Task ARoomThatIsNoShopShowsTheRoomTypeSelectOnPlainRoom_AndNoShopSection()
    {
        var core = new FakeCore().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        string html = await RenderRoomPage(core);
        Assert.Contains("<label for=\"re-kind\">Room type</label>", html);
        Assert.Contains("<option value=\"room\" selected>Plain room</option>", html);
        Assert.Contains("<option value=\"shop\">Shop</option>", html);
        Assert.DoesNotContain("re-shop-h", html);
        Assert.DoesNotContain("id=\"re-sell\"", html);
        // The type select is the first field of the Basics section.
        Assert.True(html.IndexOf("id=\"re-kind\"", StringComparison.Ordinal) < html.IndexOf("id=\"re-short\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChangingAShopToAPlainRoomSaysWhatIsDroppedBeforeSaving_AndKeepsQuietWhenNothingIsDropped()
    {
        var p = Make(ShopRoom(true));
        await p.LoadAsync();
        Assert.Null(p.KindChangeNote);
        p.Kind = "room";
        Assert.Equal("Saving this room as a plain room keeps its descriptions, exits, features and behaviors and drops the fields that type does not own: the shop's prices, starting stock and the stock in the shop (3 in stock now).", p.KindChangeNote);
        p.Kind = "shop";
        Assert.Null(p.KindChangeNote);

        var plain = Make(ShopRoom(false));
        await plain.LoadAsync();
        plain.Kind = "shop";
        Assert.Null(plain.KindChangeNote);
        Assert.Equal(RoomEditOutcome.Ok, await plain.SaveAsync());
    }

    [Fact]
    public async Task AnUnknownRoomTypeIsAProblemAndNothingIsSent()
    {
        var core = ShopRoom(false);
        var p = Make(core);
        await p.LoadAsync();
        p.Kind = "castle";
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Equal(new[] { "Kind" }, p.ProblemFields);
        Assert.Empty(core.RoomUpdates);
    }
}
