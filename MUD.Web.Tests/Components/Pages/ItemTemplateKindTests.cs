using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: the kind and the fields each kind owns, on the presenter (specs/ITEM_KINDS.md, specs/WEB_BLAZOR.md "Item template pages").
public class ItemTemplateKindTests
{
    private const string Token = "token-1";

    private static ItemTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, id);

    private static async Task<ItemTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = "thing"; p.Short = "a thing"; p.Long = "Some thing.";
        return p;
    }

    // Everything a form can hold, set, so a save shows which of it the kind sends.
    private static void FillEverything(ItemTemplateEditPresenter p)
    {
        p.Weight = "40"; p.Hands = 2; p.Slots = "torso armor"; p.Armor = "7"; p.SetCovers("torso", true);
        p.Polearm = true; p.Damage = "piercing"; p.Uses = "2"; p.MaxUses = "4"; p.Capacity = "800";
        p.AddWoundBand(); p.WoundBands[0].Part = "any"; p.WoundBands[0].First = "0"; p.WoundBands[0].Last = "100"; p.WoundBands[0].Wound = "gash";
    }

    private static FakeCore Core()
    {
        var core = new FakeCore().AddArea("t");
        core.WoundType.AddWoundType("gash", "Gash", health: -100);
        return core;
    }

    [Fact]
    public void TheChoices_AreThePlainItemAndTheNineKinds_InOrder()
    {
        Assert.Equal(new[] { "", "food", "wand", "weapon", "shield", "torch", "armor", "clothing", "pouch", "knapsack", "coins" }, ItemKindChoice.All.Select(k => k.Value));
        Assert.Equal(new[] { "Plain item", "Food", "Wand", "Weapon", "Shield", "Torch", "Armor", "Clothing", "Pouch", "Knapsack", "Coins" }, ItemKindChoice.All.Select(k => k.Label));
    }

    [Theory]
    // kind, hands sent, weapon fields, slots, armor, uses, capacity
    [InlineData("", 0, false, false, false, false, false)]
    [InlineData("food", 0, false, false, false, true, false)]
    [InlineData("wand", 2, false, false, false, true, false)]
    [InlineData("weapon", 2, true, false, false, false, false)]
    [InlineData("shield", 1, false, false, false, false, false)]
    [InlineData("torch", 1, false, false, false, false, false)]
    [InlineData("armor", 0, false, true, true, false, false)]
    [InlineData("clothing", 0, false, true, false, false, false)]
    [InlineData("pouch", 0, false, false, false, false, true)]
    [InlineData("knapsack", 0, false, true, false, false, true)]
    public async Task Save_SendsOnlyTheFieldsTheKindOwns(string kind, int hands, bool weapon, bool slots, bool armor, bool uses, bool capacity)
    {
        var core = Core();
        var p = await NewForm(core);
        FillEverything(p);
        p.Kind = kind;
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((kind, 40), (sent.Kind, sent.Weight));
        Assert.Equal(hands, sent.Hands);
        Assert.Equal(weapon ? 1 : 0, sent.WoundBands.Count);
        Assert.Equal(weapon, sent.Polearm && sent.Damage == "piercing");
        Assert.Equal(slots, sent.Wearable && sent.Slots.Count == 1);
        Assert.Equal(armor, sent.Armor == 7 && sent.Covers.Count == 1);
        Assert.Equal(uses, sent.Uses == 2 && sent.MaxUses == 4);
        if (!weapon) { Assert.Equal((false, string.Empty), (sent.Polearm, sent.Damage)); }
        if (!slots) { Assert.False(sent.Wearable); Assert.Empty(sent.Slots); }
        if (!armor) { Assert.Equal(0, sent.Armor); Assert.Empty(sent.Covers); }
        if (!uses) { Assert.Equal((0, 0), (sent.Uses, sent.MaxUses)); }
        Assert.Equal(capacity ? 800 : 0, sent.Capacity);
    }

    [Theory]
    [InlineData("-1", "3", "Uses:")]
    [InlineData("1.5", "3", "Uses:")]
    [InlineData("abc", "3", "Uses:")]
    [InlineData("1", "-3", "Maximum uses:")]
    [InlineData("1", "x", "Maximum uses:")]
    [InlineData("4", "3", "Uses: cannot be more")]
    public async Task Save_BadUses_AreReportedNextToTheField_AndNothingIsSent(string uses, string max, string start)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "wand"; p.Uses = uses; p.MaxUses = max;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.StartsWith(start, Assert.Single(p.Problems));
        Assert.True(p.KindProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_BadUsesOfAKindThatHasNone_AreNotJudged()
    {
        var p = await NewForm(Core());
        p.Kind = "armor"; p.Uses = "-9"; p.MaxUses = "zzz";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
    }

    [Fact]
    public async Task Save_AnUnknownKind_IsReportedAndNothingIsSent()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "potion";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Kind: choose one of plain item, food, wand, weapon, shield, torch, armor, clothing, pouch, knapsack, coins.", Assert.Single(p.Problems));
        Assert.True(p.KindProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Theory]
    [InlineData(true, 1, "slashing", "Polearm: a polearm needs two hands.")]
    [InlineData(false, 1, "stabbing", "Damage: choose one of piercing, slashing, cleaving, blunt.")]
    public async Task Save_APolearmWithOneHandOrADamageThatIsNotAStoredKey_IsReported_AndAnEmptyOneIsAllowed(bool polearm, int hands, string damage, string message)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "weapon"; p.Hands = hands; p.Polearm = polearm; p.Damage = damage;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal(message, Assert.Single(p.Problems));
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);

        p.Polearm = false; p.Damage = null;
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
    }

    [Fact]
    public async Task Save_CoresFieldErrors_ShowNextToTheField_AndTheInputStaysInTheForm()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "food"; p.Uses = "1"; p.MaxUses = "1";
        core.ItemTemplate.ItemTemplateResult = AdminResult.Invalid;
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "Kind", Message = "Kind must be empty, food, wand." });
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Kind: Kind must be empty, food, wand.", Assert.Single(p.Problems));
        Assert.True(p.KindProblemsShown);
        Assert.Equal("food", p.Kind);
    }

    [Fact]
    public async Task Edit_FillsTheKindAndItsFieldsFromTheRecord_AndAnOldRecordLoadsAsAPlainItem()
    {
        var core = Core().AddItemTemplate("t.bread", "a loaf of bread").AddItemTemplate("t.rock", "a rock").AddItemTemplate("t.sword", "a sword");
        var bread = core.ItemTemplate.ItemTemplates["t.bread"];
        bread.Kind = "food"; bread.Uses = 2; bread.MaxUses = 4;
        var sword = core.ItemTemplate.ItemTemplates["t.sword"];
        sword.Kind = "weapon"; sword.Hands = 2; sword.Polearm = true; sword.Damage = "slashing";
        var food = Make(core, "t.bread");
        await food.LoadAsync();
        Assert.Equal(("food", "2", "4"), (food.Kind, food.Uses, food.MaxUses));
        var weapon = Make(core, "t.sword");
        await weapon.LoadAsync();
        Assert.Equal(("weapon", 2, true, "slashing"), (weapon.Kind, weapon.Hands, weapon.Polearm, weapon.Damage));

        var rock = Make(core, "t.rock");
        await rock.LoadAsync();
        Assert.Equal((string.Empty, string.Empty, string.Empty), (rock.Kind, rock.Uses, rock.MaxUses));
    }

    [Fact]
    public async Task ChangingTheKindOfAStoredTemplate_SaysWhatItDrops_AndKeepsTheSharedFields()
    {
        var core = Core().AddItemTemplate("t.plate", "a breastplate");
        var plate = core.ItemTemplate.ItemTemplates["t.plate"];
        plate.Kind = "armor"; plate.Weight = 350; plate.Wearable = true; plate.Armor = 12; plate.Slots.Add("torso armor"); plate.Covers.Add("torso");
        var p = Make(core, "t.plate");
        await p.LoadAsync();
        Assert.Null(p.KindChangeNote);

        p.Kind = "clothing";
        Assert.Equal("Saving this template as clothing keeps its weight and descriptions and drops the fields that kind does not own: armor value and covered body parts.", p.KindChangeNote);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("clothing", 350, 0, true), (sent.Kind, sent.Weight, sent.Armor, sent.Wearable));
        Assert.Equal(new[] { "torso armor" }, sent.Slots);
        Assert.Empty(sent.Covers);
        Assert.Equal("a breastplate", sent.Short);

        p.Kind = "weapon";
        Assert.Contains("slots", p.KindChangeNote);   // the form was refilled from core's reply, which holds the clothing's slots only
        Assert.DoesNotContain("armor value", p.KindChangeNote);
        p.Kind = "clothing";   // back to the stored kind: nothing is dropped
        Assert.Null(p.KindChangeNote);
    }

    [Theory]
    [InlineData("pouch")]
    [InlineData("knapsack")]
    public async Task Save_AContainerNeedsACapacityAboveZero_AndJunkIsReported(string kind)
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = kind;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Capacity: a pouch or knapsack needs a capacity above 0 (units of 0.1 oz); a capacity of 0 holds nothing.", Assert.Single(p.Problems));
        Assert.True(p.EquipmentProblemsShown);

        p.Capacity = "0";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Single(p.Problems);

        p.Capacity = "-5";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Capacity: must be a whole number, 0 or more (units of 0.1 oz).", Assert.Single(p.Problems));
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);

        p.Capacity = " 4800 ";
        Assert.Equal("= 30 lb 0 oz", p.CapacityHint);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal((kind, 4800), (Assert.Single(core.ItemTemplate.ItemTemplateSaves).Kind, core.ItemTemplate.ItemTemplateSaves[0].Capacity));
    }

    [Fact]
    public async Task ACapacityIsNotJudgedOrSent_ForAKindThatIsNotAContainer()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "torch"; p.Capacity = "zzz";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal(0, Assert.Single(core.ItemTemplate.ItemTemplateSaves).Capacity);
    }

    [Fact]
    public async Task ChangingAPouchToAKnapsack_KeepsTheCapacity_AndChangingItToATorchDropsIt()
    {
        var core = Core().AddItemTemplate("t.bag", "a bag");
        var bag = core.ItemTemplate.ItemTemplates["t.bag"];
        bag.Kind = "pouch"; bag.Capacity = 800; bag.Weight = 40;
        var p = Make(core, "t.bag");
        await p.LoadAsync();
        Assert.Equal("800", p.Capacity);

        p.Kind = "knapsack";
        Assert.Null(p.KindChangeNote);
        p.Slots = "back";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("knapsack", 800, 40, true), (sent.Kind, sent.Capacity, sent.Weight, sent.Wearable));
        Assert.Equal(new[] { "back" }, sent.Slots);

        p.Kind = "torch";
        Assert.Equal("Saving this template as torch keeps its weight and descriptions and drops the fields that kind does not own: slots, capacity.", p.KindChangeNote);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var torch = core.ItemTemplate.ItemTemplateSaves[1];
        Assert.Equal(("torch", 0, 1, 40, false), (torch.Kind, torch.Capacity, torch.Hands, torch.Weight, torch.Wearable));
    }

    [Fact]
    public async Task TheKindChangeNote_IsNotShownForANewTemplate_OrWhenNothingIsDropped()
    {
        var p = await NewForm(Core());
        FillEverything(p);
        p.Kind = "shield";
        Assert.Null(p.KindChangeNote);

        var core = Core().AddItemTemplate("t.rock", "a rock");
        var rock = Make(core, "t.rock");
        await rock.LoadAsync();
        rock.Kind = "shield";
        Assert.Null(rock.KindChangeNote);
    }

    [Fact]
    public async Task ACoinsTemplate_SendsItsCount_AndOtherKindsSendNone()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "coins"; p.Count = "12";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("coins", 12), (sent.Kind, sent.Count));
    }

    [Fact]
    public async Task ACoinsTemplate_WithABadCount_IsReportedAndNothingIsSent()
    {
        var core = Core();
        var p = await NewForm(core);
        p.Kind = "coins"; p.Count = "0";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Count: must be a whole number, 1 or more.", Assert.Single(p.Problems));
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
        p.Kind = "pouch"; p.Capacity = "100";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(0, sent.Count);
    }

    [Fact]
    public async Task ALoadedCoinsTemplate_ShowsItsCount()
    {
        var core = Core().AddItemTemplate("t.pile", "a pile");
        var pile = core.ItemTemplate.ItemTemplates["t.pile"];
        pile.Kind = "coins"; pile.Count = 40;
        var p = Make(core, "t.pile");
        await p.LoadAsync();
        Assert.Equal("40", p.Count);
    }

    [Fact]
    public void ARecordFromAnOldCore_ParsesAsAPlainItem()
    {
        var old = ItemTemplateRecord.Parser.ParseFrom(new byte[] { 0x0A, 0x01, (byte)'x' });
        Assert.Equal((string.Empty, string.Empty, string.Empty, 0, 0), (old.Kind, old.Polearm ? "polearm" : string.Empty, old.Damage, old.Uses, old.MaxUses));
    }

    [Fact]
    public void TheItemUsedHookIsOfferedAmongTheKnownHooks()
    {
        Assert.Contains("item.used", ItemTemplateEditPresenter.KnownHooks);
    }

    [Fact]
    public void TheListText_IsTheLabelOfTheKind_AndAnUnknownWordIsShownAsItIs()
    {
        Assert.Equal("Plain item", ItemTemplateListPresenter.KindText(new ItemTemplateRecord()));
        Assert.Equal("Weapon", ItemTemplateListPresenter.KindText(new ItemTemplateRecord { Kind = "weapon" }));
        Assert.Equal("Knapsack", ItemTemplateListPresenter.KindText(new ItemTemplateRecord { Kind = "knapsack" }));
        Assert.Equal("holdable", ItemTemplateListPresenter.KindText(new ItemTemplateRecord { Kind = "holdable" }));
        Assert.Equal("mystery", ItemTemplateListPresenter.KindText(new ItemTemplateRecord { Kind = "mystery" }));
    }
}
