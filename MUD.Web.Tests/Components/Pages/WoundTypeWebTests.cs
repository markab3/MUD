using System.Net;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Wound type website pages (specs/WEB.md "Wound types pages"): the client calls, the list with its live filter, the one edit page for new and
// existing types (the per-heartbeat select, the id fixed, the delete section) and the menu entry. Rendered with HtmlRenderer over FakeCore.
public class WoundTypeWebTests
{
    private static FakeCore Core()
    {
        var core = new FakeCore();
        core.WoundType.AddWoundType("scratch", "scratch", -10, 0, 0, 15).AddWoundType("gash", "gash", -100, -50, 0, 45)
            .AddWoundType("nasty_slash", "nasty slash", -300, 0, 0, 20, "blood_loss").AddWoundType("blood_loss", "blood loss", -30, -40, 0, 15);
        return core;
    }

    private static Dictionary<string, object?> Q(string? id = null) => new() { ["Id"] = id };

    // ---- list

    [Fact]
    public async Task List_ShowsOneCardPerType_ById_WithEffectsDurationBleedAndVersion_OpenAndNew()
    {
        await using var page = await Harness.Page<WoundTypeList>.OpenAsync(Core());
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Equal(new[] { "blood loss", "gash", "nasty slash", "scratch" }, Regex.Matches(html, "<strong class=\"mud-card-title\">([^<]*)</strong>").Select(m => m.Groups[1].Value));
        Assert.Contains("<dt>Effects</dt><dd>health -100, fatigue -50</dd>", html);
        Assert.Contains("<dt>Effects</dt><dd>health -10</dd>", html);
        Assert.Contains("<dt>Duration</dt><dd>45 heartbeats</dd>", html);
        Assert.Contains("<dt>Each heartbeat</dt><dd>blood_loss</dd>", html);
        Assert.Contains("<dt>Each heartbeat</dt><dd>-</dd>", html);
        Assert.Contains("href=\"/creator/wound-types/edit?id=gash\">Open gash</a>", html);
        Assert.Contains("<a class=\"mud-btn mud-btn-primary mud-btn-block\" id=\"wt-new\" href=\"/creator/wound-types/edit\">New wound type</a>", html);
        Assert.Contains("4 wound types", html);
        Assert.Contains("wt-filter", html);
    }

    [Fact]
    public async Task List_TheLiveFilter_MatchesIdAndName_AndSaysSoWhenNothingMatches()
    {
        await using var page = await Harness.Page<WoundTypeList>.OpenAsync(Core());
        await page.Settle("SLASH", "ApplyFilterAsync");
        var html = await page.Html();
        Assert.Contains(">nasty slash</strong>", html);
        Assert.DoesNotContain(">gash</strong>", html);
        Assert.Contains("1 wound type", html);

        await page.Settle("blood_", "ApplyFilterAsync");
        Assert.Contains(">blood loss</strong>", await page.Html());

        await page.Settle("zzz", "ApplyFilterAsync");
        html = await page.Html();
        Assert.Contains("id=\"wt-nomatch\"", html);
        Assert.DoesNotContain("mud-card-title", html);
    }

    [Fact]
    public async Task List_NoTypes_SaysSo_AndStillOffersNew()
    {
        await using var page = await Harness.Page<WoundTypeList>.OpenAsync(new FakeCore());
        var html = await page.Html();
        Assert.Contains("id=\"wt-empty\"", html);
        Assert.Contains("id=\"wt-new\"", html);
    }

    [Fact]
    public async Task List_CoreUnavailableOrRefused_ShowsAFixedErrorAndNoRows()
    {
        await using var down = await Harness.Page<WoundTypeList>.OpenAsync(new FakeCore { Unavailable = true });
        Assert.Contains(WoundTypeListPresenter.UnavailableError, await down.Html());
        var refusing = Core();
        refusing.RefuseRoomCalls = true;
        await using var refused = await Harness.Page<WoundTypeList>.OpenAsync(refusing);
        var html = await refused.Html();
        Assert.Contains(WoundTypeListPresenter.ForbiddenError, html);
        Assert.DoesNotContain("mud-card-title", html);
    }

    [Fact]
    public async Task List_ShowsTheNoticeOfASaveOnce()
    {
        var core = Core();
        await using var first = await Harness.Page<WoundTypeList>.OpenAsync(core);
        Assert.DoesNotContain("id=\"wt-notice\"", await first.Html());
        await using var edit = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("gash"));
        await edit.Invoke("SaveAsync");   // the notice is set for the list
        Assert.Equal("Wound type saved.", edit.Notices.Take());
        Assert.Null(edit.Notices.Take());
    }

    [Fact]
    public void ListMarkup_NoSaveBar_NoHorizontalScrollThings_AndTheNewButtonIsFullWidth()
    {
        var src = Harness.Read("MUD.Web/Components/Pages/WoundTypeList.razor");
        Assert.DoesNotContain("PinnedSave", src);
        Assert.Contains("class=\"mud-btn mud-btn-primary mud-btn-block\" id=\"wt-new\"", src);
        Assert.Contains("[Authorize(Policy = WebPolicies.CreatorOrAdmin)]", src);
    }

    // ---- access

    [Fact]
    public void BothPages_AreCreatorOrAdminOnly_AndTheMenuOffersTheLinkToCreatorsAndAdminsOnly()
    {
        foreach (var type in new[] { typeof(WoundTypeList), typeof(WoundTypeEdit) })
        {
            var attribute = type.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true).Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
            Assert.Equal(WebPolicies.CreatorOrAdmin, attribute.Policy);
        }
        Assert.DoesNotContain(NavMenu.SectionsFor(false, false).SelectMany(s => s.Items), i => i.Href == WebRoutes.WoundTypes);
        foreach (var admin in new[] { false, true })
        {
            var creator = NavMenu.SectionsFor(true, admin).Single(s => s.Id == "creator").Items.Select(i => i.Label).ToList();
            Assert.Contains("Wound types", creator);
            Assert.Equal(creator.OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList(), creator);
            Assert.Equal(WebRoutes.WoundTypes, NavMenu.SectionsFor(true, admin).SelectMany(s => s.Items).Single(i => i.Label == "Wound types").Href);
        }
        Assert.Equal("/creator/wound-types", WebRoutes.WoundTypes);
        Assert.Equal("/creator/wound-types/edit", WebRoutes.WoundTypeEdit());
        Assert.Equal("/creator/wound-types/edit?id=a%26b", WebRoutes.WoundTypeEdit("a&b"));
    }

    [Fact]
    public async Task TheCalls_CarryTheSessionToken()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeList>.OpenAsync(core);
        Assert.Equal(new[] { Harness.Token }, core.WoundType.WoundTypeTokens.Distinct());
    }

    // ---- edit: new

    [Fact]
    public async Task EditNew_HasATypedId_Name_Effects_Duration_TheSelectOfAllTypes_AndTheTexts()
    {
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(Core(), Q());
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("<h1>New wound type</h1>", html);
        Assert.Matches("<input id=\"wt-id\" value=\"\"[^>]*maxlength=\"64\"", html);
        Assert.DoesNotContain("readonly", Regex.Match(html, "<input id=\"wt-id\"[^>]*>").Value);
        foreach (var id in new[] { "wt-name", "wt-health", "wt-fatigue", "wt-alacrity", "wt-duration", "wt-perheartbeat", "wt-actor", "wt-target", "wt-room", "wt-healed" }) { Assert.Contains("id=\"" + id + "\"", html); }
        var select = Regex.Match(html, "<select id=\"wt-perheartbeat\".*?</select>", RegexOptions.Singleline).Value;
        Assert.Equal(new[] { "blood_loss", "gash", "nasty_slash", "scratch" }, Regex.Matches(select, "<option value=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
        Assert.Equal(5, Regex.Matches(select, "<option").Count);   // None and the four types
        Assert.Contains(">None</option>", select);
        Assert.DoesNotContain("id=\"wt-delete\"", html);   // only an existing type can be deleted
        Assert.Contains("Create wound type", html);
    }

    [Fact]
    public async Task EditNew_Save_Creates_SetsTheNotice_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q());
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = " bruise "; p.FormName = "bruise"; p.Health = "-20"; p.Fatigue = "-5"; p.Alacrity = "0"; p.Duration = "30"; p.PerHeartbeat = "scratch"; p.InflictedTarget = "You are bruised.";
        await page.Invoke("SaveAsync");

        var saved = Assert.Single(core.WoundType.WoundTypeSaves);
        Assert.Equal(("bruise", "bruise", -20, -5, 0, 30, "scratch", "You are bruised."), (saved.Id, saved.Name, saved.Health, saved.Fatigue, saved.Alacrity, saved.Duration, saved.PerHeartbeat, saved.InflictedTarget));
        Assert.Contains("CreateWoundType", core.WoundType.WoundTypeCalls);
        Assert.Equal("Wound type created.", page.Notices.Take());
        Assert.Equal("/creator/wound-types", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task Edit_NotANumber_IsRefusedOnThePage_WithNothingSent()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q());
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = "bruise"; p.FormName = "bruise"; p.Health = "lots";
        await page.Invoke("SaveAsync");
        Assert.Contains(WoundTypeEditPresenter.NumberError, await page.Html());
        Assert.Empty(core.WoundType.WoundTypeSaves);
        Assert.Empty(page.Nav.Visited);
    }

    [Fact]
    public async Task Edit_Invalid_ShowsCoresFieldMessages_StaysOnThePage_AndKeepsTheInput()
    {
        var core = Core();
        core.WoundType.WoundTypeResult = AdminResult.Invalid;
        core.WoundType.WoundTypeErrors.Add(new FieldError { Field = "Duration", Message = "The duration is at least 1 heartbeat." });
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q());
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = "bruise"; p.FormName = "kept name"; p.Duration = "0";
        await page.Invoke("SaveAsync");
        var html = await page.Html();
        Assert.Contains("id=\"wt-problems\"", html);
        Assert.Contains("The duration is at least 1 heartbeat.", html);
        Assert.Contains("value=\"kept name\"", html);
        Assert.Empty(page.Nav.Visited);
    }

    [Theory]
    [InlineData(AdminResult.AlreadyExists, "A wound type with that id already exists.")]
    [InlineData(AdminResult.AuditFailed, "The change was not saved because it could not be recorded. Please try again later.")]
    [InlineData(AdminResult.Forbidden, "You are not allowed to do that.")]
    [InlineData(AdminResult.Failed, "The wound type request could not be completed. Please try again later.")]
    [InlineData(AdminResult.NotFound, "That wound type does not exist.")]
    public async Task Edit_OtherResults_ShowAFixedSentence_AndStay(AdminResult result, string expected)
    {
        var core = Core();
        core.WoundType.WoundTypeResult = result;
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q());
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = "bruise"; p.FormName = "bruise";
        await page.Invoke("SaveAsync");
        Assert.Contains(expected, await page.Html());
        Assert.Empty(page.Nav.Visited);
    }

    // ---- edit: existing

    [Fact]
    public async Task EditExisting_FixesTheId_FillsTheFields_AndOffersTheOtherTypesInTheSelect_WithTheCurrentOneChosen()
    {
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(Core(), Q("nasty_slash"));
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("<h1>Edit wound type</h1>", html);
        Assert.Matches("<input id=\"wt-id\" value=\"nasty_slash\" readonly=\"readonly\"", html);
        Assert.Contains("value=\"nasty slash\"", html);
        Assert.Contains("value=\"-300\"", html);
        Assert.Contains("value=\"20\"", html);
        var select = Regex.Match(html, "<select id=\"wt-perheartbeat\".*?</select>", RegexOptions.Singleline).Value;
        Assert.Equal(new[] { "blood_loss", "gash", "scratch" }, Regex.Matches(select, "<option value=\"([^\"]+)\"").Select(m => m.Groups[1].Value));   // not itself
        Assert.Equal(4, Regex.Matches(select, "<option").Count);   // None and the three others
        Assert.Matches("<option value=\"blood_loss\" selected", select);
        Assert.Contains("Save wound type", html);
    }

    [Fact]
    public async Task EditExisting_Save_SendsTheStoredIdWhateverWasTyped_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("gash"));
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = "other"; p.Health = "-90";
        await page.Invoke("SaveAsync");
        var saved = Assert.Single(core.WoundType.WoundTypeSaves);
        Assert.Equal(("gash", -90), (saved.Id, saved.Health));
        Assert.Contains("UpdateWoundType", core.WoundType.WoundTypeCalls);
        Assert.Equal("Wound type saved.", page.Notices.Take());
        Assert.Equal("/creator/wound-types", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task EditUnknownId_SaysItDoesNotExist_WithTheBackLink_AndNoForm()
    {
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(Core(), Q("nope"));
        var html = await page.Html();
        Assert.Contains("That wound type does not exist.", html);
        Assert.Contains("href=\"/creator/wound-types\"", html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task Edit_CoreUnavailable_ShowsTheFixedError()
    {
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(new FakeCore { Unavailable = true }, Q("gash"));
        Assert.Contains(WoundTypeEditPresenter.UnavailableError, await page.Html());
    }

    // ---- edit: markup rules

    [Fact]
    public async Task Edit_Sections_AreCollapsibleDetails_EffectsOpen_TextsClosed_DeleteIsDanger_NoCancelAndOnePinnedSave()
    {
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(Core(), Q("gash"));
        var html = await page.Html();
        foreach (var heading in new[] { "Wound type", "Effects", "Texts", "Delete" }) { Assert.Contains(">" + heading + "</h2>", html); }
        Assert.Matches("<details class=\"mud-section mud-collapse\" open[^>]*><summary><h2 id=\"wt-effects-h\">", html);
        Assert.Matches("<details class=\"mud-section mud-collapse\"><summary><h2 id=\"wt-texts-h\">", html);
        Assert.Contains("mud-section mud-collapse mud-danger", html);
        Assert.DoesNotContain("Cancel", html);
        Assert.Equal(1, Regex.Matches(html, "form=\"wt-form\"").Count);
        Assert.Contains("<a class=\"mud-btn mud-btn-block\" id=\"wt-back\" href=\"/creator/wound-types\">Back to the wound types</a>", html);
    }

    // ---- the damage type

    [Fact]
    public async Task DamageType_List_ShowsItOnTheCard_AndTheLiveFilterMatchesIt()
    {
        var core = Core();
        core.WoundType.WoundTypes["gash"].DamageType = "slashing";
        core.WoundType.WoundTypes["scratch"].DamageType = "slashing";
        core.WoundType.WoundTypes["blood_loss"].DamageType = "bleeding";
        await using var page = await Harness.Page<WoundTypeList>.OpenAsync(core);
        var html = await page.Html();
        Assert.Contains("<dt>Damage type</dt><dd>slashing</dd>", html);
        Assert.Contains("<dt>Damage type</dt><dd>-</dd>", html);   // nasty_slash has none in this fixture

        await page.Settle("BLEED", "ApplyFilterAsync");
        html = await page.Html();
        Assert.Contains(">blood loss</strong>", html);
        Assert.DoesNotContain(">gash</strong>", html);
        Assert.Contains("1 wound type", html);
    }

    [Fact]
    public async Task DamageType_Edit_ShowsATextFieldWithTheValue_Max30()
    {
        var core = Core();
        core.WoundType.WoundTypes["gash"].DamageType = "slashing";
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("gash"));
        var html = await page.Html();
        Assert.Contains("<label for=\"wt-damagetype\">Damage type</label>", html);
        Assert.Matches("<input id=\"wt-damagetype\" value=\"slashing\"[^>]*maxlength=\"30\"", html);
        await using var fresh = await Harness.Page<WoundTypeEdit>.OpenAsync(Core(), Q());
        Assert.Matches("<input id=\"wt-damagetype\" value=\"\"", await fresh.Html());
    }

    [Fact]
    public async Task DamageType_Edit_SavesItTrimmed_AndCoresSentenceIsShownWhenInvalid()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q());
        var p = page.Presenter<WoundTypeEditPresenter>();
        p.FormId = "thump"; p.FormName = "thump"; p.DamageType = " blunt ";
        await page.Invoke("SaveAsync");
        Assert.Equal("blunt", Assert.Single(core.WoundType.WoundTypeSaves).DamageType);

        var bad = Core();
        bad.WoundType.WoundTypeResult = AdminResult.Invalid;
        bad.WoundType.WoundTypeErrors.Add(new FieldError { Field = "DamageType", Message = "The damage type is required." });
        await using var invalid = await Harness.Page<WoundTypeEdit>.OpenAsync(bad, Q());
        var q = invalid.Presenter<WoundTypeEditPresenter>();
        q.FormId = "thump"; q.FormName = "thump"; q.DamageType = "";
        await invalid.Invoke("SaveAsync");
        var html = await invalid.Html();
        Assert.Contains("The damage type is required.", html);
        Assert.Empty(invalid.Nav.Visited);
    }

    [Fact]
    public void DamageType_PhoneRules_TheFieldIsAnInputOfTheStyledKind_FullWidthAndAtLeast44px_NoFixedWidth()
    {
        var src = Harness.Read("MUD.Web/Components/Pages/WoundTypeEdit.razor");
        var field = Regex.Match(src, "<div class=\"mud-field\"><label for=\"wt-damagetype\">.*?</div>", RegexOptions.Singleline).Value;
        Assert.Contains("<input id=\"wt-damagetype\"", field);
        Assert.DoesNotContain("style=", field);
        Assert.DoesNotContain("type=\"hidden\"", field);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Contains("--mud-hit: 44px;", css);
        Assert.Matches(@"\.mud-btn, [^{]*\binput, select, textarea \{\s*min-height: var\(--mud-hit\)", css);   // every input is 44px high
        Assert.Contains(".mud-field input { width: 100%; }", css);                                          // fills the column, so no horizontal scroll at 360px
        Assert.Matches(@"\.mud-field \{ max-width: 100%; \}", css);
        Assert.DoesNotContain("style=", Harness.Read("MUD.Web/Components/Pages/WoundTypeList.razor"));
    }

    // ---- delete

    [Fact]
    public async Task Delete_AsksInsideItsSection_ThenDeletes_SetsTheNotice_AndReturnsToTheList()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("scratch"));
        Assert.Contains("id=\"wt-delete\"", await page.Html());
        await page.Invoke("AskDelete");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("role=\"alertdialog\" aria-label=\"Confirm delete\"", html);
        Assert.Contains("(scratch)", html);
        var section = Regex.Match(html, "<details class=\"mud-section mud-collapse mud-danger\">.*?</details>", RegexOptions.Singleline).Value;
        Assert.Contains("alertdialog", section);   // the confirmation is inside the Delete section
        Assert.DoesNotContain(core.WoundType.WoundTypeCalls, c => c.StartsWith("DeleteWoundType"));

        await page.Invoke("ConfirmDeleteAsync");

        Assert.Contains("DeleteWoundType:scratch", core.WoundType.WoundTypeCalls);
        Assert.False(core.WoundType.WoundTypes.ContainsKey("scratch"));
        Assert.Equal("Wound type deleted.", page.Notices.Take());
        Assert.Equal("/creator/wound-types", page.Nav.Visited.Single());
    }

    [Fact]
    public async Task Delete_Cancelling_DeletesNothing()
    {
        var core = Core();
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("scratch"));
        await page.Invoke("AskDelete");
        await page.Invoke("CancelDelete");
        Assert.DoesNotContain("alertdialog", await page.Html());
        Assert.True(core.WoundType.WoundTypes.ContainsKey("scratch"));
    }

    [Fact]
    public async Task Delete_RefusedBecauseUsed_ShowsCoresMessageNamingTheUsers_AndStaysOnThePage()
    {
        var core = Core();
        core.WoundType.WoundTypeResult = AdminResult.Refused;
        core.WoundType.WoundTypeMessage = "This wound type is still used by: item template t.sword, wound type nasty_slash. Nothing was changed.";
        await using var page = await Harness.Page<WoundTypeEdit>.OpenAsync(core, Q("blood_loss"));
        await page.Invoke("AskDelete");
        await page.Invoke("ConfirmDeleteAsync");
        var html = WebUtility.HtmlDecode(await page.Html());
        Assert.Contains("This wound type is still used by: item template t.sword, wound type nasty_slash. Nothing was changed.", html);
        Assert.True(core.WoundType.WoundTypes.ContainsKey("blood_loss"));
        Assert.Empty(page.Nav.Visited);
        Assert.DoesNotContain("alertdialog", html);
    }
}
