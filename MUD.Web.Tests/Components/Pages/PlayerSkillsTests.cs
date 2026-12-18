using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Core.Skills;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The skills of a player on the player edit page: the presenter (present and absent skills, Add, save), the rendered section and the layout rules.
public class PlayerSkillsTests
{
    private const string Token = "token-1";

    private static FakePlayerClient Core() => new FakePlayerClient().AddPlayer("Ann");

    private static PlayerEditPresenter Make(FakePlayerClient core) => new(core, Token, AccountRole.Admin, "ann");

    private static void Has(FakePlayerClient core, string key, int level) => core.Players["ann"].Skills.Add(new PlayerSkill { Key = key, Level = level });

    // ---- presenter ----

    [Fact]
    public async Task OnlyTheStoredSkillsAreHeld_ZeroIncluded_AndTheRestAreAbsentInSkillListOrder()
    {
        var core = Core();
        Has(core, "blunt", 0);
        Has(core, "dodging", 350);
        var p = Make(core);
        await p.LoadAsync();

        Assert.Equal(new[] { "blunt:0", "dodging:350" }, p.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
        Assert.Equal(Skill.All.Where(s => s.Key != "blunt" && s.Key != "dodging").Select(s => s.Key), p.AbsentSkills.Select(s => s.Key));
    }

    [Fact]
    public async Task AddMovesTheSkillIntoTheHeldOnesAtZero_InSkillListOrder_AndNothingIsSentUntilSave()
    {
        var core = Core();
        Has(core, "dodging", 350);
        var p = Make(core);
        await p.LoadAsync();

        p.AddSkill(Skill.Slashing);

        Assert.Equal(new[] { "slashing:0", "dodging:350" }, p.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
        Assert.DoesNotContain(p.AbsentSkills, s => s == Skill.Slashing);
        Assert.Equal(11, p.AbsentSkills.Count());
        Assert.Empty(core.PlayerUpdates);
    }

    [Fact]
    public async Task SaveSendsTheWholeListOfHeldSkills_AddedAtZeroAndThenGivenALevel()
    {
        var core = Core();
        Has(core, "dodging", 350);
        var p = Make(core);
        await p.LoadAsync();
        p.AddSkill(Skill.Slashing);
        p.AddSkill(Skill.Polearm);
        p.Skills.Single(s => s.Key == "polearm").Level = "12";

        Assert.Equal(PlayerEditOutcome.Ok, await p.SaveAsync());

        var sent = Assert.Single(core.PlayerUpdates).Skills.Select(s => s.Key + ":" + s.Level).ToArray();
        Assert.Equal(new[] { "slashing:0", "polearm:12", "dodging:350" }, sent);
        Assert.Equal(new[] { "slashing:0", "polearm:12", "dodging:350" }, p.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
    }

    [Fact]
    public async Task APlayerWithNoSkillsSendsNoSkills_AndAllThirteenAreAbsent()
    {
        var core = Core();
        var p = Make(core);
        await p.LoadAsync();

        Assert.Equal(13, p.AbsentSkills.Count());
        await p.SaveAsync();

        Assert.Empty(Assert.Single(core.PlayerUpdates).Skills);
    }

    [Fact]
    public async Task ACoreSentenceAboutALevelStaysWithTheTypedInputAndNamesTheSkillsRow()
    {
        var core = Core();
        Has(core, "blunt", 5);
        core.PlayerEditResult = AdminResult.Invalid;
        core.PlayerEditErrors.Add(new FieldError { Field = "Skills", Message = "The level of Blunt must be a whole number, 0 or more." });
        var p = Make(core);
        await p.LoadAsync();
        p.Skills[0].Level = "-4";

        Assert.Equal(PlayerEditOutcome.Invalid, await p.SaveAsync());

        Assert.Equal("-4", p.Skills[0].Level);
        Assert.Equal("The level of Blunt must be a whole number, 0 or more.", p.SkillProblem(Skill.Blunt));
        Assert.Null(p.SkillProblem(Skill.Piercing));
    }

    [Fact]
    public void TheDraftKeepsTheSkillsAndTheirTypedLevels()
    {
        var p = Make(Core());
        p.Skills = new List<PlayerSkillEntry> { new() { Key = "blunt", Level = "0" }, new() { Key = "dodging", Level = "x" } };

        var draft = PlayerEditDraft.From(p);

        Assert.Equal(new[] { "blunt:0", "dodging:x" }, draft.Skills.Select(s => s.Key + ":" + s.Level).ToArray());
    }

    [Fact]
    public async Task AddingASkillMakesTheFormDifferFromTheStoredOne_SoTheDraftIsKept()
    {
        var p = Make(Core());
        await p.LoadAsync();
        p.RememberStored();
        Assert.True(p.MatchesStored(p.Snapshot()!));

        p.AddSkill(Skill.Shields);

        Assert.False(p.MatchesStored(p.Snapshot()!));
    }

    [Fact]
    public async Task RestoringADraftBringsBackItsSkills()
    {
        var p = Make(Core());
        await p.LoadAsync();
        p.RememberStored();
        var draft = PlayerEditDraft.From(p);
        draft.Skills.Add(new PlayerSkillEntry { Key = "shields", Level = "40" });
        Assert.True(p.OfferDraft(draft));

        p.RestoreDraft();

        Assert.Equal("shields:40", Assert.Single(p.Skills).Key + ":" + p.Skills[0].Level);
    }

    [Theory]
    [InlineData("0", "beginner")]
    [InlineData("299", "beginner")]
    [InlineData("300", "expert")]
    [InlineData("599", "expert")]
    [InlineData("600", "great master")]
    [InlineData("2147483647", "great master")]
    [InlineData("", "")]
    [InlineData("abc", "")]
    [InlineData("-3", "")]
    public void TheBandWordComesFromTheCore(string level, string word)
    {
        Assert.Equal(word, new PlayerSkillEntry { Key = "blunt", Level = level }.BandWord);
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

    private static string Section(string html)
    {
        var start = html.IndexOf("id=\"pe-skills\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        return html.Substring(start, html.IndexOf("</details>", start, StringComparison.Ordinal) - start);
    }

    [Fact]
    public async Task TheSkillsSectionFollowsKnownCommands_IsInsideTheForm_AndHasAnArrowLeftCollapsibleSummary()
    {
        var html = await Render(Core());

        Assert.Matches(@"<details class=""mud-section mud-collapse"" id=""pe-skills""[^>]*><summary><h2>Skills</h2></summary>", html);
        var commands = html.IndexOf("id=\"pe-commands\"", StringComparison.Ordinal);
        var skills = html.IndexOf("id=\"pe-skills\"", StringComparison.Ordinal);
        Assert.True(commands > 0 && skills > commands);
        Assert.True(skills > html.IndexOf("<form id=\"pe-form\"", StringComparison.Ordinal) && skills < html.IndexOf("</form>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HeldSkillsHaveANumberBoxAndBandWord_AbsentOnesHaveOnlyAnAddButton_AndTheGroupsAreExact()
    {
        var core = Core();
        Has(core, "dodging", 350);
        Has(core, "blunt", 0);

        var section = Section(await Render(core));

        // Held first (skill list order), each with a numeric box and the band word.
        Assert.Matches(@"<label for=""pe-skill-blunt-level"">Blunt</label>\s*<input id=""pe-skill-blunt-level"" type=""number"" inputmode=""numeric"" min=""0"" step=""1"" value=""0""", section);
        Assert.Matches(@"id=""pe-skill-blunt-band"">beginner</span>", section);
        Assert.Matches(@"id=""pe-skill-dodging-level""[^>]*value=""350""", section);
        Assert.Matches(@"id=""pe-skill-dodging-band"">expert</span>", section);
        Assert.True(section.IndexOf("pe-skill-blunt-level", StringComparison.Ordinal) < section.IndexOf("pe-skill-dodging-level", StringComparison.Ordinal));
        // The absent ones: exactly nine Add buttons, in order, after the 'Skills not yet known' heading, and no number box for them.
        var notYet = section.IndexOf("Skills not yet known", StringComparison.Ordinal);
        Assert.True(notYet > section.IndexOf("pe-skill-dodging-level", StringComparison.Ordinal));
        var adds = Regex.Matches(section, @"id=""pe-skill-([a-z-]+)-add""").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(Skill.All.Where(s => s.Key != "blunt" && s.Key != "dodging").Select(s => s.Key), adds);
        Assert.DoesNotContain("pe-skill-piercing-level", section);
        Assert.All(Regex.Matches(section, @"<button[^>]*id=""pe-skill-[a-z-]+-add""[^>]*>Add</button>").Select(m => m.Value), b => Assert.Contains("mud-btn mud-btn-block", b));
        Assert.All(Regex.Matches(section, @"<button[^>]*id=""pe-skill-[a-z-]+-add""[^>]*>").Select(m => m.Value), b => Assert.Contains("type=\"button\"", b));
    }

    [Fact]
    public async Task APlayerWithNoSkillsShowsThirteenAddButtonsAndNoNumberBox_AndTheSectionIsClosed()
    {
        var html = await Render(Core());
        var section = Section(html);

        Assert.Equal(13, Regex.Matches(section, @"id=""pe-skill-[a-z-]+-add""").Count);
        Assert.DoesNotContain("type=\"number\"", section);
        Assert.DoesNotContain("open", Regex.Match(html, @"<details[^>]*id=""pe-skills""[^>]*>").Value);
    }

    [Fact]
    public async Task TheSectionOpensForANonZeroLevel_ButNotForASkillHeldAtZeroOnly()
    {
        var zero = Core();
        Has(zero, "blunt", 0);
        Assert.DoesNotContain("open", Regex.Match(await Render(zero), @"<details[^>]*id=""pe-skills""[^>]*>").Value);

        var some = Core();
        Has(some, "blunt", 1);
        Assert.Contains("open", Regex.Match(await Render(some), @"<details[^>]*id=""pe-skills""[^>]*>").Value);
    }

    [Fact]
    public async Task AProblemNamingASkillIsFoundForItsRow_AndTheMarkupOpensTheSectionOnItAndShowsItInTheErrorStyleUnderTheRow()
    {
        var core = Core();
        Has(core, "blunt", 0);
        core.PlayerEditResult = AdminResult.Invalid;
        core.PlayerEditErrors.Add(new FieldError { Field = "Skills", Message = "The level of Blunt must be a whole number, 0 or more." });
        var p = Make(core);
        await p.LoadAsync();
        await p.SaveAsync();

        Assert.True(p.Problems.Any(p.IsSkillProblem));
        Assert.Equal("The level of Blunt must be a whole number, 0 or more.", p.SkillProblem(Skill.Blunt));

        // The page can only be put in this state by a submit, which the string renderer cannot do; so the markup is guarded in the source.
        var razor = Read("MUD.Web/Components/Pages/PlayerEdit.razor");
        Assert.Contains("id=\"pe-skills\" open=\"@(p.Skills.Any(s => s.IsNonZero) || p.Problems.Any(p.IsSkillProblem))\"", razor);
        Assert.Contains("@if (problem != null) { <span role=\"alert\" class=\"mud-error\">@problem</span> }</div>", razor);
    }

    // ---- layout rules (source guards; the real 360px layout was not seen in a browser) ----

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void TheSkillRowsUseOnlyTheSharedClasses_OneColumnPerRow_AndTheWebProjectCopiesNoBandEdge()
    {
        var razor = Read("MUD.Web/Components/Pages/PlayerEdit.razor");
        var start = razor.IndexOf("id=\"pe-skills\"", StringComparison.Ordinal);
        var section = razor.Substring(start, razor.IndexOf("</details>", start, StringComparison.Ordinal) - start);

        Assert.DoesNotContain("style=", section);
        Assert.DoesNotContain("Cancel", section);
        Assert.Contains("class=\"mud-field\"", section);   // a column: label above input (mobile.css: .mud-field is a flex column, full width)
        Assert.Contains("mud-btn mud-btn-block", section); // an Add button alone on its line is full width, 44px (.mud-btn-block)
        var css = Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Matches(@"\.mud-btn-block \{[^}]*width: 100%;[^}]*min-height: var\(--mud-hit\)", css);
        Assert.Matches(@"\.mud-field \{ display: flex; flex-direction: column", css);
        foreach (var file in new[] { "PlayerEditPresenter.cs", "PlayerSkillEntry.cs", "PlayerEdit.razor" })
        {
            var text = Read("MUD.Web/Components/Pages/" + file);
            Assert.DoesNotContain("300", text);
            Assert.DoesNotContain("600", text);
        }
    }
}
