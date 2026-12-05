using MUD.Contracts;
using MUD.Web.Components.Pages;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: the type (food or wand) and the uses on the presenter and the edit page (specs/WEB_BLAZOR.md "Item template pages").
public class ItemTemplateUsableTests
{
    private const string Token = "token-1";

    private static ItemTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, id);

    private static async Task<ItemTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = "bread"; p.Short = "a loaf of bread"; p.Long = "Tasty.";
        return p;
    }

    [Fact]
    public async Task Save_AnOrdinaryItem_SendsNoTypeAndNoUses_EvenIfUsesWereTyped()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Uses = "3"; p.MaxUses = "3";
        Assert.False(p.IsUsable);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((string.Empty, 0, 0), (sent.Usable, sent.Uses, sent.MaxUses));
    }

    [Theory]
    [InlineData("food")]
    [InlineData("wand")]
    public async Task Save_AUsableItem_CarriesTheTypeAndTheUses(string type)
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Usable = type; p.Uses = " 2 "; p.MaxUses = "5";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal((type, 2, 5), (sent.Usable, sent.Uses, sent.MaxUses));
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
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Usable = "wand"; p.Uses = uses; p.MaxUses = max;
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.StartsWith(start, Assert.Single(p.Problems));
        Assert.True(p.UsableProblemsShown);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_AnUnknownType_IsReportedAndNothingIsSent()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Usable = "potion";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.StartsWith("Usable:", Assert.Single(p.Problems));
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
    }

    [Fact]
    public async Task Save_BadUsesOfAnOrdinaryItem_AreNotJudged()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Uses = "-9"; p.MaxUses = "zzz";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
    }

    [Fact]
    public async Task Save_CoresFieldErrors_ShowNextToTheField_AndTheSectionOpens()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Usable = "food"; p.Uses = "1"; p.MaxUses = "1";
        core.ItemTemplate.ItemTemplateResult = AdminResult.Invalid;
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "Usable", Message = "Type must be empty, food or wand." });
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal("Usable: Type must be empty, food or wand.", Assert.Single(p.Problems));
        Assert.True(p.UsableProblemsShown);
        Assert.Equal("food", p.Usable);   // the input stays in the form
    }

    [Fact]
    public async Task Edit_FillsTheTypeAndUsesFromTheRecord_AndAnOldRecordLoadsAsOrdinary()
    {
        var core = new FakeCore().AddArea("t").AddItemTemplate("t.bread", "a loaf of bread").AddItemTemplate("t.rock", "a rock");
        var record = core.ItemTemplate.ItemTemplates["t.bread"];
        record.Usable = "food"; record.Uses = 2; record.MaxUses = 4;
        var food = Make(core, "t.bread");
        await food.LoadAsync();
        Assert.Equal(("food", "2", "4", true), (food.Usable, food.Uses, food.MaxUses, food.IsUsable));

        var rock = Make(core, "t.rock");
        await rock.LoadAsync();
        Assert.Equal((string.Empty, string.Empty, string.Empty, false), (rock.Usable ?? string.Empty, rock.Uses, rock.MaxUses, rock.IsUsable));
    }

    [Fact]
    public void ARecordFromAnOldCore_ParsesAsAnOrdinaryItem()
    {
        var old = ItemTemplateRecord.Parser.ParseFrom(new byte[] { 0x0A, 0x01, (byte)'x' });
        Assert.Equal((string.Empty, 0, 0), (old.Usable, old.Uses, old.MaxUses));
    }

    [Fact]
    public void TheItemUsedHookIsOfferedAmongTheKnownHooks()
    {
        Assert.Contains("item.used", ItemTemplateEditPresenter.KnownHooks);
    }
}
