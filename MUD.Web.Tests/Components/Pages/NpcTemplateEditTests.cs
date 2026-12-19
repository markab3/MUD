using System.Text.RegularExpressions;
using Google.Protobuf;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// The NPC template editor (/creator/npcs/edit): the presenter, the page and the Innate weapons section (specs/WEB_BLAZOR.md "NPC template pages").
public class NpcTemplateEditTests
{
    private const string Token = "token-1";

    private static FakeCore Core()
    {
        var core = new FakeCore().AddArea("a", "Ay land").AddArea("b", "Bee land");
        core.WoundType.AddWoundType("puncture", "Puncture", health: -100).AddWoundType("scratch", "Scratch", health: -10);
        return core;
    }

    private static NpcTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.NpcTemplate, core.WoundType, Token, id);

    private static async Task<NpcTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "a"; p.NewLocal = "wolf"; p.Short = "a grey wolf"; p.Long = "A lean grey wolf.";
        return p;
    }

    private static InnateWeaponRecord Bite()
    {
        var weapon = new InnateWeaponRecord { Name = "bite", Damage = "piercing" };
        weapon.WoundBands.Add(new WoundBandRecord { BodyPart = "any", FirstRoll = 30, LastRoll = 70, WoundType = "puncture" });
        weapon.WoundBands.Add(new WoundBandRecord { BodyPart = "head", FirstRoll = 71, LastRoll = 100, WoundType = "puncture" });
        return weapon;
    }

    // ---- presenter

    [Fact]
    public async Task ANewTemplate_IsCreatedWithTheStatsThatWereTyped_AndNoneForTheEmptyOnes()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Handles = "wolf, hound"; p.MaxHealth = " 400 "; p.Strength = "0";
        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.NpcTemplate.NpcTemplateSaves);
        Assert.Equal(("a.wolf", "a", "a grey wolf"), (sent.Id, sent.Area, sent.Short));
        Assert.Equal(new[] { "wolf", "hound" }, sent.Handles);
        Assert.True(sent.HasMaxHealth); Assert.Equal(400, sent.MaxHealth);
        Assert.True(sent.HasStrength); Assert.Equal(0, sent.Strength);
        Assert.False(sent.HasDexterity); Assert.False(sent.HasExperience);
        Assert.Empty(sent.InnateWeapons);
        Assert.Equal("NPC template created.", p.Notice);
    }

    [Fact]
    public async Task AWordThatIsNotANumber_IsShownAndNothingIsSent()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Strength = "lots"; p.Experience = "-1";
        Assert.Equal(NpcTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains("Strength: must be a whole number, 0 or more.", p.Problems);
        Assert.Contains("Experience: must be a whole number, 0 or more.", p.Problems);
        Assert.Empty(core.NpcTemplate.NpcTemplateSaves);
    }

    [Fact]
    public async Task TheInnateWeapons_AreSentInOrder_WithTheirBands()
    {
        var core = Core();
        var p = await NewForm(core);
        p.AddInnateWeapon();
        p.InnateWeapons[0].Name = " bite "; p.InnateWeapons[0].Damage = "piercing";
        p.AddWoundBand(p.InnateWeapons[0]);
        p.InnateWeapons[0].WoundBands[0].First = "30"; p.InnateWeapons[0].WoundBands[0].Last = "100";
        p.AddInnateWeapon();
        p.InnateWeapons[1].Name = "claw"; p.InnateWeapons[1].Damage = "slashing";
        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.NpcTemplate.NpcTemplateSaves);
        Assert.Equal(new[] { "bite", "claw" }, sent.InnateWeapons.Select(w => w.Name));
        Assert.Equal(new[] { "piercing", "slashing" }, sent.InnateWeapons.Select(w => w.Damage));
        var band = Assert.Single(sent.InnateWeapons[0].WoundBands);
        Assert.Equal(("any", 30, 100, "puncture"), (band.BodyPart, band.FirstRoll, band.LastRoll, band.WoundType));
        Assert.Empty(sent.InnateWeapons[1].WoundBands);
    }

    [Fact]
    public async Task TheKnownSpells_AreSentOnePerLine_AndNoneMeansNone()
    {
        var core = Core();
        var p = await NewForm(core);
        p.KnownSpells = "fire-arrow\n  nebulosity \n\n";
        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal(new[] { "fire-arrow", "nebulosity" }, core.NpcTemplate.NpcTemplateSaves.Single().KnownSpells);

        var q = await NewForm(Core());
        await q.SaveAsync();
        Assert.Empty(q.Problems);
    }

    [Fact]
    public async Task TheStartingStance_IsDodgeByDefault_AndTheChosenWordIsSent()
    {
        var core = Core();
        var p = await NewForm(core);
        Assert.Equal("dodge", p.Stance);
        p.Stance = "parry";
        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal("parry", core.NpcTemplate.NpcTemplateSaves.Single().Stance);
        Assert.Equal(new[] { "dodge", "parry", "block" }, NpcTemplateEditPresenter.Stances);
    }

    [Fact]
    public async Task TheStartingStance_OfAStoredTemplate_IsShown_AndANotSetOneShowsDodge()
    {
        var core = Core().AddNpcTemplate("a.guard", "a guard", "a");
        var q = Make(core, "a.guard");
        await q.LoadAsync();
        Assert.Equal("dodge", q.Stance);
        core.NpcTemplate.NpcTemplates["a.guard"].Stance = "block";
        var r = Make(core, "a.guard");
        await r.LoadAsync();
        Assert.Equal("block", r.Stance);
    }

    [Fact]
    public async Task ARemovedWeaponIsNotSent_AndNoneAtAllMeansTheDefault()
    {
        var core = Core();
        var p = await NewForm(core);
        p.AddInnateWeapon(); p.InnateWeapons[0].Name = "bite";
        Assert.True(p.RemoveInnateWeapon(0));
        Assert.False(p.RemoveInnateWeapon(0));
        await p.SaveAsync();
        Assert.Empty(core.NpcTemplate.NpcTemplateSaves.Single().InnateWeapons);
    }

    [Fact]
    public async Task AWeaponWithNoName_ABadDamage_OrABadBand_IsShownOnItsRow_AndNothingIsSent()
    {
        var core = Core();
        var p = await NewForm(core);
        p.AddInnateWeapon();                                  // no name
        p.AddInnateWeapon(); p.InnateWeapons[1].Name = "claw"; p.InnateWeapons[1].Damage = "sonic";
        p.AddInnateWeapon(); p.InnateWeapons[2].Name = "tail";
        p.AddWoundBand(p.InnateWeapons[2]);
        p.InnateWeapons[2].WoundBands[0].First = "90"; p.InnateWeapons[2].WoundBands[0].Last = "10";
        Assert.Equal(NpcTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains("Innate weapon 1: a weapon needs a name.", p.Problems);
        Assert.Contains(p.Problems, m => m.StartsWith("Innate weapon 2: choose a damage"));
        Assert.Contains("Innate weapon 3, wound band 1: the first roll cannot be above the last roll.", p.Problems);
        Assert.NotNull(p.InnateWeapons[0].Problem);
        Assert.NotNull(p.InnateWeapons[2].WoundBands[0].Problem);
        Assert.True(p.InnateWeaponProblemsShown);
        Assert.Empty(core.NpcTemplate.NpcTemplateSaves);
    }

    [Fact]
    public async Task AnEditLoadsTheStoredTemplate_AndSavingItAgainSendsTheSameInnateWeapons()
    {
        var core = Core();
        var stored = new NpcTemplateRecord { Id = "a.wolf", Area = "a", Short = "a grey wolf", Long = "A lean grey wolf.", Version = 4, MaxHealth = 400 };
        stored.Handles.Add("wolf");
        stored.InnateWeapons.Add(Bite());
        core.NpcTemplate.NpcTemplates["a.wolf"] = stored;
        var p = Make(core, "a.wolf");
        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.LoadAsync());
        Assert.Equal(("a", "400", "wolf", 4), (p.StoredArea, p.MaxHealth, p.Handles, p.Version));
        Assert.Equal(new[] { "bite" }, p.InnateWeapons.Select(w => w.Name));
        Assert.Equal(new[] { "any", "head" }, p.InnateWeapons[0].WoundBands.Select(b => b.Part));
        Assert.Equal(string.Empty, p.Strength);

        Assert.Equal(NpcTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.NpcTemplate.NpcTemplateSaves);
        Assert.Equal(Bite().ToByteArray(), sent.InnateWeapons[0].ToByteArray());
        Assert.False(sent.HasStrength);
        Assert.Equal("NPC template saved.", p.Notice);
    }

    [Fact]
    public async Task AnUnknownIdIsMissing_AndAFailingCoreGivesFixedMessages()
    {
        var core = Core();
        var p = Make(core, "a.nope");
        Assert.Equal(NpcTemplateEditOutcome.Missing, await p.LoadAsync());
        Assert.Equal(NpcTemplateMissing.NotFound, p.Missing);
        Assert.Equal(NpcTemplateEditPresenter.GoneText, p.Error);

        var down = Core(); down.Unavailable = true;
        var q = Make(down, "a.wolf");
        Assert.Equal(NpcTemplateEditOutcome.Missing, await q.LoadAsync());
        Assert.Equal(NpcTemplateListPresenter.UnavailableError, q.Error);

        var refused = Core(); refused.NpcTemplate.RefuseNpcTemplateCalls = true;
        var r = Make(refused, "a.wolf");
        await r.LoadAsync();
        Assert.Equal(NpcTemplateListPresenter.ForbiddenError, r.Error);
    }

    [Fact]
    public async Task CoresInvalidAnswer_IsShownOnTheForm_AndTheInputStays()
    {
        var core = Core();
        core.NpcTemplate.NpcTemplateResult = AdminResult.Invalid;
        core.NpcTemplate.NpcTemplateErrors.Add(new FieldError { Field = "InnateWeapons", Message = "Innate weapon 1: an innate weapon needs a name." });
        var p = await NewForm(core);
        Assert.Equal(NpcTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains("InnateWeapons: Innate weapon 1: an innate weapon needs a name.", p.Problems);
        Assert.True(p.InnateWeaponProblemsShown);
        Assert.Equal("a grey wolf", p.Short);
    }

    [Fact]
    public async Task TheAreaAndKeyOfANewTemplateComeFromTheForm_TheIdOfAnEditNever()
    {
        var core = Core();
        core.NpcTemplate.AddNpcTemplate("a.wolf", "a wolf");
        var p = Make(core, "a.wolf");
        await p.LoadAsync();
        p.NewArea = "b"; p.NewLocal = "other";
        await p.SaveAsync();
        Assert.Equal("a.wolf", core.NpcTemplate.NpcTemplateSaves.Single().Id);
        Assert.Equal("a", core.NpcTemplate.NpcTemplateSaves.Single().Area);
    }

    [Fact]
    public void TheRecordOfAnInnateWeapon_SurvivesTheWire()
    {
        var wolf = new NpcTemplateRecord { Id = "a.wolf" };
        wolf.InnateWeapons.Add(Bite());
        var back = NpcTemplateRecord.Parser.ParseFrom(wolf.ToByteArray());
        Assert.Equal(Bite().ToByteArray(), back.InnateWeapons.Single().ToByteArray());
        // An old client's record has no innate weapons: field 19 is additive.
        Assert.Empty(NpcTemplateRecord.Parser.ParseFrom(new NpcTemplateRecord { Id = "a.rat", MaxHealth = 5 }.ToByteArray()).InnateWeapons);
    }

    // ---- the page

    private static async Task<Harness.Page<NpcTemplateEdit>> Open(FakeCore core, string? id = null, string? area = null)
    {
        var parameters = new Dictionary<string, object?>();
        if (id != null) { parameters["Id"] = id; }
        if (area != null) { parameters["AreaQuery"] = area; }
        return await Harness.Page<NpcTemplateEdit>.OpenAsync(core, parameters);
    }

    private static FakeCore WithWolf()
    {
        var core = Core();
        var stored = new NpcTemplateRecord { Id = "a.wolf", Area = "a", Short = "a grey wolf", Long = "A lean grey wolf.", Version = 2 };
        stored.InnateWeapons.Add(Bite());
        core.NpcTemplate.NpcTemplates["a.wolf"] = stored;
        return core;
    }

    [Fact]
    public async Task ThePage_HasACollapsibleInnateWeaponsSection_ClosedWhenThereAreNone_OpenWhenTheTemplateHasSome()
    {
        await using var none = await Open(Core());
        var html = await none.Html();
        Assert.Matches("<details class=\"mud-section mud-collapse\" id=\"npc-innate-section\">\\s*<summary><h2>Innate weapons \\(0\\)</h2></summary>", html);
        Assert.Contains("No innate weapons: the default fists and feet.", html);
        Assert.Contains("id=\"npc-innate-add\"", html);

        await using var some = await Open(WithWolf(), "a.wolf");
        var opened = await some.Html();
        Assert.Matches("<details class=\"mud-section mud-collapse\" id=\"npc-innate-section\" open[ =>]", opened);
        Assert.Contains("Innate weapons (1)", opened);
        Assert.Contains("id=\"npc-innate-0-name\" value=\"bite\"", opened);
        Assert.Contains("id=\"npc-innate-0-wound-1-part\"", opened);
        Assert.Contains("id=\"npc-innate-0-wound-add\"", opened);
        Assert.Contains("Remove weapon 1", opened);
    }

    [Fact]
    public async Task ThePage_FollowsTheOwnerRules_OnePinnedSaveBarLastOfTheForm_NoCancel_FullWidthButtons()
    {
        await using var page = await Open(WithWolf(), "a.wolf");
        var html = await page.Html();
        Assert.Single(Regex.Matches(html, "class=\"mud-pinbar\""));
        Assert.Contains("form=\"npc-form\"", html);
        Assert.Contains("id=\"npc-save\"", html);
        Assert.True(html.IndexOf("id=\"npc-back\"", StringComparison.Ordinal) < html.IndexOf("class=\"mud-pinbar\"", StringComparison.Ordinal));
        Assert.DoesNotContain("Cancel", html);
        foreach (Match m in Regex.Matches(html, "<button type=\"button\" class=\"mud-btn[^\"]*\" id=\"npc-innate[^\"]*\""))
        {
            Assert.Contains("mud-btn-block", m.Value);
        }
        Assert.Contains("<select id=\"npc-innate-0-damage\"", html);
        Assert.Contains("Remove band 1", html);
    }

    [Fact]
    public async Task ThePage_HasOneNativeStartingStanceSelect_WithThePlainLabel_InsideTheForm_DodgeWhenNotSet()
    {
        await using var page = await Open(Core());
        var html = await page.Html();
        Assert.Single(Regex.Matches(html, "<select id=\"npc-stance\""));
        Assert.Contains("<label for=\"npc-stance\">Starting stance</label>", html);
        Assert.Matches("<option value=\"dodge\" selected>dodge</option>\\s*<option value=\"parry\"[^>]*>parry</option>\\s*<option value=\"block\"[^>]*>block</option>", html);
        var form = html.Substring(html.IndexOf("<form id=\"npc-form\"", StringComparison.Ordinal));
        Assert.True(form.IndexOf("id=\"npc-stance\"", StringComparison.Ordinal) < form.IndexOf("</form>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSectionIsInsideTheFormSoThePinnedSaveSendsIt_AndTheEditorHasNoDelete()
    {
        await using var page = await Open(WithWolf(), "a.wolf");
        var html = await page.Html();
        var form = html.Substring(html.IndexOf("<form id=\"npc-form\"", StringComparison.Ordinal));
        Assert.True(form.IndexOf("id=\"npc-innate-section\"", StringComparison.Ordinal) < form.IndexOf("</form>", StringComparison.Ordinal));
        Assert.DoesNotContain("Delete", html);
    }

    [Fact]
    public async Task TheDisclosureArrowOfTheSection_IsTheOneStyledAtTheLeft_LikeEverySection()
    {
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        Assert.Matches("\\.mud-collapse > summary", css);
        var razor = Harness.Read("MUD.Web/Components/Pages/NpcTemplateEdit.razor");
        Assert.Matches("<details class=\"mud-section mud-collapse\" id=\"npc-innate-section\" open=.*?\\)\">\\s*<summary><h2>Innate weapons", razor);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ANewTemplateStartsInTheAreaOfTheLink_AndOffersTheAreasAndTheKeyPrefix()
    {
        await using var page = await Open(Core(), null, "b");
        var html = await page.Html();
        Assert.Contains("<h1>New NPC template</h1>", html);
        Assert.Matches("<option value=\"b\"[^>]*selected", html);
        Assert.Contains("id=\"npc-prefix\"", html);
        Assert.Contains("A new template starts at version 1.", html);
    }

    [Fact]
    public async Task AnUnknownId_ShowsTheErrorAndALinkBackToTheList()
    {
        await using var page = await Open(Core(), "a.nope");
        var html = await page.Html();
        Assert.Contains(NpcTemplateEditPresenter.GoneText, html);
        Assert.Contains("href=\"/creator/npcs\"", html);
        Assert.DoesNotContain("npc-form", html);
    }

    [Fact]
    public async Task Saving_ReturnsToTheAreasNpcList_WithTheNoticeLeftForIt_AndANewTemplateIsNotReopened()
    {
        var core = Core();
        await using var page = await Open(core, null, "a");
        var presenter = page.Presenter<NpcTemplateEditPresenter>();
        presenter.NewLocal = "wolf"; presenter.Short = "a wolf"; presenter.Long = "A wolf.";
        await page.Invoke("SaveAsync");
        Assert.Equal("/creator/npcs?area=a", Assert.Single(page.Nav.Visited));
        Assert.Equal("NPC template created.", page.Notices.Take());
        Assert.Single(core.NpcTemplate.NpcTemplateSaves);
    }

    [Fact]
    public async Task AFailedSave_StaysOnThePage_AndTellsWhy()
    {
        var core = Core();
        core.NpcTemplate.NpcTemplateResult = AdminResult.AlreadyExists;
        await using var page = await Open(core, null, "a");
        var presenter = page.Presenter<NpcTemplateEditPresenter>();
        presenter.NewLocal = "wolf"; presenter.Short = "a wolf"; presenter.Long = "A wolf.";
        await page.Invoke("SaveAsync");
        Assert.Empty(page.Nav.Visited);
        Assert.Contains(NpcTemplateEditPresenter.ExistsError, await page.Html());
    }

    [Fact]
    public async Task TheListShowsTheNoticeAfterASave_Once()
    {
        var core = Core().AddNpcTemplate("a.wolf", "a wolf");
        await using var page = await Harness.Page<NpcTemplateList>.OpenAsync(core);
        Assert.DoesNotContain("npc-notice", await page.Html());
        // The edit page leaves its notice with the NoticeService; the list takes it when it loads, so it shows once.
        page.Notices.Set("NPC template saved.");
        await using var after = await Harness.Page<NpcTemplateList>.OpenAsync(core);
        Assert.DoesNotContain("npc-notice", await after.Html());   // a new page has its own service: nothing carried over
        var presenter = new NpcTemplateListPresenter(core.Area, core.NpcTemplate, Token) { Notice = page.Notices.Take() };
        Assert.Equal("NPC template saved.", presenter.Notice);
        Assert.Null(page.Notices.Take());
    }
}
