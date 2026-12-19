using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: armor, covered body parts and weapon wound bands on the presenter, and the phone rules (specs/WEB_BLAZOR.md "Item template pages").
public class ItemTemplateWoundsTests
{
    private const string Token = "token-1";

    private static FakeCore Core()
    {
        var core = new FakeCore().AddArea("t");
        core.WoundType.AddWoundType("scratch", "Scratch", health: -10).AddWoundType("gash", "Gash", health: -100, fatigue: -50);
        return core;
    }

    private static ItemTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, id);

    private static async Task<ItemTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = "sword"; p.Short = "a sword"; p.Long = "Sharp.";
        return p;
    }

    [Fact]
    public async Task Load_OffersTheWoundLibrary_ForTheBandSelects()
    {
        var p = await NewForm(Core());
        Assert.Equal(new[] { "gash", "scratch" }, p.WoundTypes.Select(t => t.Id));
    }

    [Fact]
    public async Task Save_AWearableItem_SendsTheArmorAndTheCoveredParts()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "armor"; p.Armor = " 25 ";
        p.SetCovers("torso", true); p.SetCovers("left arm", true); p.SetCovers("neck", true); p.SetCovers("neck", false);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(25, sent.Armor);
        Assert.Equal(new[] { "torso", "left arm" }, sent.Covers);
    }

    [Fact]
    public async Task Save_ANonWearableItem_SendsNoArmorAndNoCovers_AndTheirProblemsAreNotJudged()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = string.Empty; p.Armor = "abc"; p.SetCovers("head", true);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(0, sent.Armor);
        Assert.Empty(sent.Covers);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("abc")]
    public async Task Save_ABadArmor_IsReportedNextToTheField_AndNothingIsSent(string armor)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "armor"; p.Armor = armor;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Armor: must be a whole number, 0 or more.", Assert.Single(p.Problems));
        Assert.True(p.ArmorProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_AnUnknownBodyPartInCovers_IsReported()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "armor"; p.Covers = new List<string> { "tail" };
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.StartsWith("Covers: each covered body part must be one of: head, neck, torso, left arm, right arm, hands, legs, feet.", Assert.Single(p.Problems));
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_ABodyPartCoveredTwice_IsReported()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "armor"; p.Covers = new List<string> { "head", "head" };
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Covers: a body part is listed twice.", Assert.Single(p.Problems));
    }

    [Fact]
    public async Task Save_WoundBands_AreSentInOrder_ForAWeapon()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.AddWoundBand(); p.AddWoundBand();
        p.WoundBands[0].Part = "torso"; p.WoundBands[0].First = "30"; p.WoundBands[0].Last = "50"; p.WoundBands[0].Wound = "scratch";
        p.WoundBands[1].Part = "any"; p.WoundBands[1].First = "51"; p.WoundBands[1].Last = "100"; p.WoundBands[1].Wound = "gash";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(new[] { ("torso", 30, 50, "scratch"), ("any", 51, 100, "gash") }, sent.WoundBands.Select(b => (b.BodyPart, b.FirstRoll, b.LastRoll, b.WoundType)));
    }

    [Fact]
    public async Task AddWoundBand_StartsAsAnyPartFrom0To100_WithTheFirstTypeOfTheLibrary_AndRemoveTakesItOut()
    {
        var p = await NewForm(Core());
        p.Kind = "weapon"; p.AddWoundBand();
        var row = Assert.Single(p.WoundBands);
        Assert.Equal(("any", "0", "100", "gash", true), (row.Part, row.First, row.Last, row.Wound, row.IsNew));
        Assert.False(p.RemoveWoundBand(5));
        Assert.True(p.RemoveWoundBand(0));
        Assert.Empty(p.WoundBands);
    }

    [Theory]
    [InlineData("tail", "0", "10", "Wound band 1: choose a body part (head, neck, torso, left arm, right arm, hands, legs, feet) or 'any'.")]
    [InlineData("any", "-1", "10", "Wound band 1: the rolls must be whole numbers from 0 to 100.")]
    [InlineData("any", "0", "101", "Wound band 1: the rolls must be whole numbers from 0 to 100.")]
    [InlineData("any", "abc", "10", "Wound band 1: the rolls must be whole numbers from 0 to 100.")]
    [InlineData("any", "", "10", "Wound band 1: the rolls must be whole numbers from 0 to 100.")]
    [InlineData("any", "60", "50", "Wound band 1: the first roll cannot be above the last roll.")]
    public async Task Save_ABadBand_IsReportedOnItsRow_AndNothingIsSent(string part, string first, string last, string message)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.AddWoundBand();
        p.WoundBands[0].Part = part; p.WoundBands[0].First = first; p.WoundBands[0].Last = last;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal(message, Assert.Single(p.Problems));
        Assert.Equal(message, p.WoundBands[0].Problem);
        Assert.True(p.WoundBandProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_TheEqualFirstAndLastRoll_AndTheEdgesOfTheRange_AreAllowed()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.AddWoundBand(); p.AddWoundBand();
        p.WoundBands[0].First = "0"; p.WoundBands[0].Last = "0";
        p.WoundBands[1].First = "100"; p.WoundBands[1].Last = "100";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
    }

    [Fact]
    public async Task Save_CoresOwnFieldErrors_AreShownWithTheirFieldName()
    {
        var core = Core();
        core.ItemTemplate.ItemTemplateResult = AdminResult.Invalid;
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "WoundBands", Message = "each wound band must name a body part." });
        var p = await NewForm(core);
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("WoundBands: each wound band must name a body part.", Assert.Single(p.Problems));
        Assert.True(p.WoundBandProblemsShown);
    }

    [Fact]
    public async Task EditPresenter_FillsAnArmorFromTheStoredTemplate_AndSavesItBack()
    {
        var core = Core().AddItemTemplate("t.plate", "a breastplate");
        var stored = core.ItemTemplate.ItemTemplates["t.plate"];
        stored.Kind = "armor"; stored.Wearable = true; stored.Armor = 40; stored.Covers.AddRange(new[] { "torso", "legs" });
        var p = Make(core, "t.plate");
        await p.LoadAsync();
        Assert.Equal("40", p.Armor);
        Assert.Equal(new[] { "torso", "legs" }, p.Covers);
        Assert.True(p.ArmorSet);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((40, true), (sent.Armor, sent.Wearable));
        Assert.Equal(new[] { "torso", "legs" }, sent.Covers);
    }

    [Fact]
    public async Task EditPresenter_FillsAWeaponsBandsFromTheStoredTemplate_AndSavesThemBack()
    {
        var core = Core().AddItemTemplate("t.sword", "a sword");
        var stored = core.ItemTemplate.ItemTemplates["t.sword"];
        stored.Kind = "weapon"; stored.Hands = 1;
        stored.WoundBands.Add(new WoundBandRecord { BodyPart = "head", FirstRoll = 51, LastRoll = 100, WoundType = "gash" });
        var p = Make(core, "t.sword");
        await p.LoadAsync();
        var row = Assert.Single(p.WoundBands);
        Assert.Equal(("head", "51", "100", "gash"), (row.Part, row.First, row.Last, row.Wound));
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((51, 100), (sent.WoundBands[0].FirstRoll, sent.WoundBands[0].LastRoll));
    }

    [Fact]
    public async Task Save_AWeapon_SendsTheMissLineAndPenetration_AndEmptyMeansTheDefaults()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.Hands = 1; p.MissLine = " 25 "; p.Penetration = "10";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((25, 10, false), (sent.MissLine, sent.Penetration, sent.HasScaling));

        p.MissLine = string.Empty; p.Penetration = string.Empty;
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal((30, 0), (core.ItemTemplate.ItemTemplateSaves[^1].MissLine, core.ItemTemplate.ItemTemplateSaves[^1].Penetration));
    }

    [Theory]
    [InlineData("101", "0", "Miss line: must be a whole number from 0 to 100.")]
    [InlineData("abc", "0", "Miss line: must be a whole number from 0 to 100.")]
    [InlineData("30", "-1", "Penetration: must be a whole number, 0 or more.")]
    public async Task Save_ABadMissLineOrPenetration_IsAProblemAndNothingIsSent(string missLine, string penetration, string problem)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.Hands = 1; p.MissLine = missLine; p.Penetration = penetration;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains(problem, p.Problems);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_AShield_SendsTheScalingPercent_AndOtherKindsSendNone()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "shield"; p.Scaling = "120"; p.MissLine = "5";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((120, false, 0), (sent.Scaling, sent.HasMissLine, sent.Penetration));

        p.Kind = "torch";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.False(core.ItemTemplate.ItemTemplateSaves[^1].HasScaling);
    }

    [Fact]
    public async Task Save_ABadScaling_IsAProblem()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "shield"; p.Scaling = "-5";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Contains("Scaling: must be a whole number, 0 or more.", p.Problems);
    }

    [Fact]
    public async Task EditPresenter_FillsTheStoredMissLinePenetrationAndScaling()
    {
        var core = Core().AddItemTemplate("t.sword", "a sword");
        var stored = core.ItemTemplate.ItemTemplates["t.sword"];
        stored.Kind = "weapon"; stored.Hands = 1; stored.MissLine = 40; stored.Penetration = 35;
        var p = Make(core, "t.sword");
        await p.LoadAsync();
        Assert.Equal(("40", "35"), (p.MissLine, p.Penetration));

        var shield = Core().AddItemTemplate("t.shield", "a shield");
        shield.ItemTemplate.ItemTemplates["t.shield"].Kind = "shield"; shield.ItemTemplate.ItemTemplates["t.shield"].Scaling = 80;
        var q = Make(shield, "t.shield");
        await q.LoadAsync();
        Assert.Equal("80", q.Scaling);
    }

    [Fact]
    public async Task Load_WhenTheLibraryCannotBeRead_TheTemplateStillLoads_WithNoWoundTypes()
    {
        var core = Core();
        core.WoundType.RefuseWoundTypeCalls = true;
        var p = await NewForm(core);
        Assert.Empty(p.WoundTypes);
        Assert.False(p.IsMissing);
    }
}
