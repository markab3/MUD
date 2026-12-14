using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: weight, hands, wearable and slots on the presenters and the list line (specs/WEB_BLAZOR.md "Item template pages").
public class ItemTemplateEquipmentTests
{
    private const string Token = "token-1";

    private static ItemTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, id);

    private static async Task<ItemTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = "plate"; p.Short = "a steel breastplate"; p.Long = "Heavy.";
        return p;
    }

    [Theory]
    [InlineData(0, "0 oz")]
    [InlineData(40, "4 oz")]
    [InlineData(45, "4.5 oz")]
    [InlineData(160, "16 oz")]
    [InlineData(170, "1 lb 1 oz")]
    [InlineData(350, "2 lb 3 oz")]
    [InlineData(6400, "40 lb 0 oz")]
    [InlineData(-5, "0 oz")]
    public void ItemWeight_ReadsTenthsOfAnOunce_AsOuncesOrPoundsAndOunces(int tenths, string text)
    {
        Assert.Equal(text, new ItemWeight(tenths).Text);
    }

    [Fact]
    public async Task Hint_FollowsTheTypedWeight_AndEmptyOrJunkIsZero()
    {
        var p = await NewForm(new FakeCore().AddArea("t"));
        Assert.Equal("= 0 oz", p.WeightHint);
        p.Weight = "40"; Assert.Equal("= 4 oz", p.WeightHint);
        p.Weight = "350"; Assert.Equal("= 2 lb 3 oz", p.WeightHint);
        p.Weight = "abc"; Assert.Equal("= 0 oz", p.WeightHint);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("32768")]
    [InlineData("4.5")]
    [InlineData("abc")]
    public async Task Save_ABadWeight_IsReportedNextToTheField_AndNothingIsSent(string weight)
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Weight = weight;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.StartsWith("Weight:", Assert.Single(p.Problems));
        Assert.True(p.EquipmentProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_BadSlots_AreReported_OnlyWhenWearable_AndNothingIsSent()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Slots = "Torso";   // not wearable: the slots are not sent and not judged
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves.Single().Slots);

        foreach (var slots in new[] { "Torso", "torso  armor", "torso\ntorso", string.Join("\n", Enumerable.Range(0, 9).Select(i => "s" + (char)('a' + i))), new string('x', 31), "torso armor 2" })
        {
            var q = await NewForm(new FakeCore().AddArea("t"));
            q.Kind = "clothing"; q.Slots = slots;
            Assert.Equal(ItemTemplateEditOutcome.Invalid, await q.SaveAsync());
            Assert.All(q.Problems, m => Assert.StartsWith("Slots:", m));
        }
    }

    [Fact]
    public async Task Save_CarriesWeightAndSlots_SlotsOnePerLine_TrimmedAndWithoutBlankLines_AndNoHandsForAWornKind()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Weight = " 350 "; p.Hands = 2; p.Kind = "armor"; p.Slots = " torso armor \r\n\r\narms\n";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((350, 0, true), (sent.Weight, sent.Hands, sent.Wearable));
        Assert.Equal(new[] { "torso armor", "arms" }, sent.Slots);
    }

    [Theory]
    [InlineData("weapon", 2)]
    [InlineData("holdable", 2)]
    [InlineData("wand", 2)]
    [InlineData("shield", 1)]
    public async Task Save_AHeldKindSendsItsHands_AndAShieldAlwaysOne(string kind, int expected)
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Kind = kind; p.Hands = 2; p.Slots = "torso";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((expected, false), (sent.Hands, sent.Wearable));
        Assert.Empty(sent.Slots);
    }

    [Fact]
    public async Task ChoosingAHeldKind_GivesOneHand_AndAHandsOtherThanOneOrTwoIsReported()
    {
        var p = await NewForm(new FakeCore().AddArea("t"));
        p.Kind = "weapon";
        Assert.Equal(1, p.Hands);
        p.Hands = 3;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Hands: choose one-handed or two-handed.", Assert.Single(p.Problems));
        Assert.True(p.EquipmentProblemsShown);
    }

    [Fact]
    public async Task Save_WithNothingSet_SendsDefaults()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        Assert.False(p.EquipmentSet);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((0, 0, false), (sent.Weight, sent.Hands, sent.Wearable));
        Assert.Empty(sent.Slots);
    }

    [Fact]
    public async Task Edit_FillsTheFieldsFromTheRecord_AndTheSectionStartsOpen()
    {
        var core = new FakeCore().AddArea("t").AddItemTemplate("t.plate", "a steel breastplate");
        var record = core.ItemTemplate.ItemTemplates["t.plate"];
        record.Kind = "armor"; record.Weight = 40; record.Hands = 0; record.Wearable = true; record.Slots.AddRange(new[] { "torso armor", "arms" });
        var p = Make(core, "t.plate");
        await p.LoadAsync();
        Assert.Equal(("40", 0, true), (p.Weight, p.Hands, p.Wearable));
        Assert.Equal(new[] { "torso armor", "arms" }, p.SlotList);
        Assert.True(p.EquipmentSet);
    }

    [Fact]
    public async Task Edit_ARecordFromAnOldCoreWithoutTheFields_LoadsAsDefaults_AndTheSectionStartsClosed()
    {
        var core = new FakeCore().AddArea("t").AddItemTemplate("t.rock", "a rock");
        var p = Make(core, "t.rock");
        await p.LoadAsync();
        Assert.Equal((string.Empty, 0, false, string.Empty), (p.Weight, p.Hands, p.Wearable, p.Slots));
        Assert.False(p.EquipmentSet);
    }

    [Fact]
    public async Task KnownSlots_AreTheDistinctSlotsOfWearableTemplates_Sorted_AndAFailureMeansNoSuggestions()
    {
        var core = new FakeCore().AddArea("t").AddItemTemplate("t.a").AddItemTemplate("t.b").AddItemTemplate("t.c");
        core.ItemTemplate.ItemTemplates["t.a"].Wearable = true; core.ItemTemplate.ItemTemplates["t.a"].Slots.AddRange(new[] { "torso", "arms" });
        core.ItemTemplate.ItemTemplates["t.b"].Wearable = true; core.ItemTemplate.ItemTemplates["t.b"].Slots.Add("arms");
        core.ItemTemplate.ItemTemplates["t.c"].Slots.Add("feet");   // not wearable: its slots do not count
        var p = Make(core);
        await p.LoadAsync();
        Assert.Equal(new[] { "arms", "torso" }, p.KnownSlots);
    }

    [Fact]
    public async Task Save_CoresFieldErrors_ShowNextToTheField_AndTheSectionOpens()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Weight = "5";
        core.ItemTemplate.ItemTemplateResult = AdminResult.Invalid;
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "Weight", Message = "Weight cannot be negative." });
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Weight: Weight cannot be negative.", Assert.Single(p.Problems));
        Assert.True(p.EquipmentProblemsShown);
        Assert.Equal("5", p.Weight);   // the input stays in the form
    }

    [Fact]
    public void ListLine_ShowsWeightHandsAndSlots_InOneLine_AndNothingWhenNoneIsSet()
    {
        Assert.Null(ItemTemplateListPresenter.EquipmentLine(new ItemTemplateRecord { Id = "t.a" }));
        var plate = new ItemTemplateRecord { Id = "t.plate", Weight = 350, Wearable = true };
        plate.Slots.AddRange(new[] { "torso armor", "arms" });
        Assert.Equal("Weight 2 lb 3 oz; worn on torso armor, arms", ItemTemplateListPresenter.EquipmentLine(plate));
        Assert.Equal("Weight 4 oz; one-handed", ItemTemplateListPresenter.EquipmentLine(new ItemTemplateRecord { Weight = 40, Hands = 1 }));
        Assert.Equal("two-handed", ItemTemplateListPresenter.EquipmentLine(new ItemTemplateRecord { Hands = 2 }));
        Assert.Equal("wearable", ItemTemplateListPresenter.EquipmentLine(new ItemTemplateRecord { Wearable = true }));
    }

    [Fact]
    public void ARecordFromAnOldCore_ParsesWithDefaults()
    {
        var old = ItemTemplateRecord.Parser.ParseFrom(new byte[] { 0x0A, 0x01, (byte)'x' });
        Assert.Equal((0, 0, false), (old.Weight, old.Hands, old.Wearable));
        Assert.Empty(old.Slots);
    }
}
