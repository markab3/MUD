using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The known commands of a player (learned commands) on the player edit page: the presenter, the rendered section and the layout rules.
public class PlayerKnownCommandsTests
{
    private const string Token = "token-1";

    private static FakePlayerClient Core() => new FakePlayerClient().AddPlayer("Ann");

    private static PlayerEditPresenter Make(FakePlayerClient core) => new(core, Token, AccountRole.Admin, "ann");

    // ---- presenter ----

    [Fact]
    public async Task TheKnownCommandsOfThePlayerAreShownAsWordsOneToALine()
    {
        var core = Core();
        core.Players["ann"].KnownCommands.AddRange(new[] { "hide", "whistle" });
        var p = Make(core);
        await p.LoadAsync();
        Assert.Equal("hide\nwhistle", p.KnownCommands);
    }

    [Fact]
    public async Task APlayerWithNoKnownCommandsShowsAnEmptyBox()
    {
        var p = Make(Core());
        await p.LoadAsync();
        Assert.Equal("", p.KnownCommands);
    }

    [Fact]
    public async Task SaveSendsTheWordsOnePerLine_BlankLinesAndSpacesDropped_InOrder()
    {
        var core = Core();
        var p = Make(core);
        await p.LoadAsync();
        p.KnownCommands = " hide \n\nwhistle\r\n";

        Assert.Equal(PlayerEditOutcome.Ok, await p.SaveAsync());

        Assert.Equal(new[] { "hide", "whistle" }, Assert.Single(core.PlayerUpdates).KnownCommands.ToArray());
        Assert.Equal("hide\nwhistle", p.KnownCommands);
    }

    [Fact]
    public async Task AnEmptyBoxSendsAnEmptyList()
    {
        var core = Core();
        core.Players["ann"].KnownCommands.Add("hide");
        var p = Make(core);
        await p.LoadAsync();
        p.KnownCommands = "";

        await p.SaveAsync();

        Assert.Empty(Assert.Single(core.PlayerUpdates).KnownCommands);
    }

    [Fact]
    public async Task AWordThatIsNotALearnedCommandShowsCoresMessageAndKeepsTheInput()
    {
        var core = Core();
        core.PlayerEditResult = AdminResult.Invalid;
        core.PlayerEditErrors.Add(new FieldError { Field = "KnownCommands", Message = "There is no learned command called look." });
        var p = Make(core);
        await p.LoadAsync();
        p.KnownCommands = "look";

        Assert.Equal(PlayerEditOutcome.Invalid, await p.SaveAsync());

        Assert.Contains("There is no learned command called look.", p.Problems);
        Assert.Equal("look", p.KnownCommands);
    }

    [Fact]
    public void TheDraftKeepsTheKnownCommands()
    {
        var p = Make(Core());
        p.KnownCommands = "hide\nwhistle";
        Assert.Equal("hide\nwhistle", PlayerEditDraft.From(p).KnownCommands);
    }

    // ---- the rendered page ----

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNav : NavigationManager
    {
        public TestNav() { Initialize("http://localhost/", "http://localhost/creator/players/ann"); }
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }

    private sealed class Host : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "cris"), new Claim(ClaimTypes.Role, "Admin"), new Claim(SessionAuthentication.TokenClaim, Token)
            }, "test");
            var state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            b.OpenComponent<CascadingValue<Task<AuthenticationState>>>(0);
            b.AddAttribute(1, "Value", state);
            b.AddAttribute(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent<PlayerEdit>(0);
                inner.AddAttribute(1, "NameKey", "ann");
                inner.CloseComponent();
            }));
            b.CloseComponent();
        }
    }

    private static async Task<string> Render(FakePlayerClient core)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPlayerClient>(core);
        services.AddSingleton<NavigationManager, TestNav>();
        services.AddSingleton<NoticeService>();
        services.AddSingleton<IJSRuntime>(new NoJs());
        services.AddSingleton<DraftStore>();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<Host>()).ToHtmlString());
    }

    [Fact]
    public async Task ThePageHasACollapsibleKnownCommandsSectionWithOneWordPerLineInATextBox()
    {
        var core = Core();
        core.Players["ann"].KnownCommands.AddRange(new[] { "hide", "whistle" });

        var html = await Render(core);

        Assert.Matches(@"<details class=""mud-section mud-collapse"" id=""pe-commands"" open[^>]*><summary><h2>Known commands</h2></summary>", html);
        Assert.Matches(@"<textarea id=""pe-known""[^>]*>hide(&#xA;|\s)whistle</textarea>", html);
        Assert.Contains("<label for=\"pe-known\">", html);
        Assert.Contains("One command word per line", html);
    }

    [Fact]
    public async Task TheSectionStartsClosedWhenThePlayerKnowsNothing()
    {
        var html = await Render(Core());

        var details = Regex.Match(html, @"<details[^>]*id=""pe-commands""[^>]*>").Value;
        Assert.NotEmpty(details);
        Assert.DoesNotContain("open", details);
    }

    [Fact]
    public async Task TheSectionIsInsideTheFormSoThePinnedSaveSendsIt()
    {
        var html = await Render(Core());

        var form = html.IndexOf("<form id=\"pe-form\"", StringComparison.Ordinal);
        var section = html.IndexOf("id=\"pe-commands\"", StringComparison.Ordinal);
        Assert.True(form >= 0 && section > form && section < html.IndexOf("</form>", StringComparison.Ordinal));
    }

    // ---- layout rules (source guards, as UiGuidelinesTests does; the real 360px layout was not seen in a browser) ----

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void TheSectionUsesTheSharedCollapsibleAndFieldClassesWithoutOwnStyles()
    {
        var razor = Read("MUD.Web/Components/Pages/PlayerEdit.razor");
        var start = razor.IndexOf("id=\"pe-commands\"", StringComparison.Ordinal);
        var end = razor.IndexOf("</details>", start, StringComparison.Ordinal);
        var section = razor.Substring(start, end - start);

        Assert.DoesNotContain("style=", section);
        Assert.DoesNotContain("<button", section);
        Assert.Contains("class=\"mud-field\"", section);
        var css = Read("MUD.Web/wwwroot/css/mobile.css");
        // The summary of every .mud-collapse is a bar of 52px (at least the 44px target) with the arrow at the left; the field's textarea is the shared full-width control.
        Assert.Matches(@"\.mud-collapse > summary \{[^}]*min-height: 52px", css);
        Assert.Matches(@"\.mud-field textarea|textarea[^{]*\{[^}]*width: ?100%|\.mud-field :is\([^)]*textarea", css);
    }
}
