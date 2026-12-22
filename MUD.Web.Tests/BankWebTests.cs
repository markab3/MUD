using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Banks on the website (specs/BANKS.md): the bank type of the room editor, its read-only Bank section, saving a bank and the sentence before turning a bank that
// holds money into another type, as presenters over the fakes and as the rendered room page.
public class BankWebTests
{
    private const string Token = "token-1";

    private static FakeRoomClient BankRoom(long vault, int accounts)
    {
        var core = new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        core.Rooms["t.hall"].Kind = "bank";
        core.Rooms["t.hall"].Bank = new RoomBank { VaultTotal = vault, Accounts = accounts };
        return core;
    }

    private static RoomEditPresenter Make(FakeRoomClient core) => new(new FakeAreaClient(), new FakeBehaviorClient(), new FakeGenerationClient(), core, Token, "t.hall");

    [Fact]
    public async Task TheRoomEditorLoadsTheBank_AndAPlainRoomIsNotOne()
    {
        var p = Make(BankRoom(30, 2));
        await p.LoadAsync();
        Assert.True(p.IsBank);
        Assert.False(p.IsShop);
        Assert.Equal((30L, 2), (p.VaultTotal, p.Accounts));

        var plain = Make(new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start")));
        await plain.LoadAsync();
        Assert.False(plain.IsBank);
    }

    [Fact]
    public async Task SavingABankSendsTypeBankAndNoShop_AndChoosingBankForAPlainRoomSavesIt()
    {
        var core = BankRoom(0, 0);
        var p = Make(core);
        await p.LoadAsync();
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = core.RoomUpdates.Single();
        Assert.Equal("bank", sent.Kind);
        Assert.False(sent.ShopSet);
        Assert.Null(sent.Shop);

        var plainCore = new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        var plain = Make(plainCore);
        await plain.LoadAsync();
        plain.Kind = "bank";
        Assert.Equal(RoomEditOutcome.Ok, await plain.SaveAsync());
        Assert.Equal("bank", plainCore.RoomUpdates.Single().Kind);
        Assert.Equal("bank", plainCore.Rooms["t.hall"].Kind);
    }

    [Fact]
    public async Task ChangingABankThatHoldsMoneySaysSoBeforeSaving_AnEmptyBankChangesQuietly()
    {
        var p = Make(BankRoom(30, 2));
        await p.LoadAsync();
        Assert.Null(p.KindChangeNote);
        p.Kind = "room";
        Assert.Equal("This bank cannot become a plain room: the vault holds 30 gold in 2 accounts.", p.KindChangeNote);
        p.Kind = "shop";
        Assert.Equal("This bank cannot become a shop: the vault holds 30 gold in 2 accounts.", p.KindChangeNote);
        p.Kind = "bank";
        Assert.Null(p.KindChangeNote);

        var one = Make(BankRoom(5, 1));
        await one.LoadAsync();
        one.Kind = "room";
        Assert.Equal("This bank cannot become a plain room: the vault holds 5 gold in 1 account.", one.KindChangeNote);

        var empty = Make(BankRoom(0, 0));
        await empty.LoadAsync();
        empty.Kind = "room";
        Assert.Null(empty.KindChangeNote);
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
    public async Task TheRoomPageShowsABankSectionWithTheVaultSentence_AndNoShopSection_AndTheBankOptionInTheTypeSelect()
    {
        var core = new FakeCore().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        core.Room.Rooms["t.hall"].Kind = "bank";
        core.Room.Rooms["t.hall"].Bank = new RoomBank { VaultTotal = 30, Accounts = 2 };

        string html = await RenderRoomPage(core);

        Assert.Contains("<summary><h2 id=\"re-bank-h\">Bank</h2></summary>", html);
        Assert.Contains("<option value=\"bank\" selected>Bank</option>", html);
        Assert.Contains("<option value=\"room\">Plain room</option>", html);
        Assert.Contains("<option value=\"shop\">Shop</option>", html);
        Assert.Contains("The vault holds 30 gold in 2 accounts.", html);
        Assert.DoesNotContain("re-shop-h", html);
        // Read-only: the section has no input of its own; the pinned bar saves the form and there is no Cancel.
        var bankSection = html.Substring(html.IndexOf("id=\"re-bank-h\"", StringComparison.Ordinal));
        Assert.DoesNotContain("<input", bankSection.Substring(0, bankSection.IndexOf("</details>", StringComparison.Ordinal)));
        Assert.Contains("id=\"re-save\"", html);
        Assert.DoesNotContain("Cancel", html);
    }

    [Fact]
    public async Task ARoomThatIsNoBankHasNoBankSection_AndOneAccountIsSingular()
    {
        var plain = new FakeCore().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        string plainHtml = await RenderRoomPage(plain);
        Assert.DoesNotContain("re-bank-h", plainHtml);
        Assert.Contains("<option value=\"bank\">Bank</option>", plainHtml);

        var core = new FakeCore().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        core.Room.Rooms["t.hall"].Kind = "bank";
        core.Room.Rooms["t.hall"].Bank = new RoomBank { VaultTotal = 1, Accounts = 1 };
        Assert.Contains("The vault holds 1 gold in 1 account.", await RenderRoomPage(core));
    }
}
