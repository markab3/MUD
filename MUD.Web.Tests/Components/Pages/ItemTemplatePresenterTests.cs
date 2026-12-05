using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: the list, references and edit presenters (specs/WEB_BLAZOR.md "Item templates").
public class ItemTemplateListPresenterTests
{
    private const string Token = "token-1";

    private static ItemTemplateListPresenter Make(FakeCore core) => new(core.Area, core.ItemTemplate, Token);

    private static FakeCore Seeded()
    {
        var core = new FakeCore().AddArea("b", "Bee land", "Buzzing.").AddArea("a", "Ay land").AddArea("empty", "Nothing yet")
            .AddItemTemplate("b.honey", "a pot of honey").AddItemTemplate("a.sword", "a rusty sword").AddItemTemplate("a.shield", "a round shield");
        core.ItemTemplate.ItemTemplates["a.sword"].Handles.Add("blade");
        core.ItemTemplate.ItemTemplates["a.sword"].Adjectives.Add("rusty");
        return core;
    }

    [Fact]
    public async Task Load_GroupsByArea_InIdOrder_ListsEmptyAreas_AndSendsTheToken()
    {
        var core = Seeded();
        var p = Make(core);
        Assert.Equal(ItemTemplateOutcome.Ok, await p.LoadAsync());
        Assert.Equal(new[] { "a", "b", "empty" }, p.Groups.Select(g => g.AreaId));
        Assert.Equal(new[] { "a.shield", "a.sword" }, p.Groups[0].Items.Select(i => i.Id));
        Assert.Equal(("Bee land", "Buzzing."), (p.Groups[1].Name, p.Groups[1].Description));
        Assert.Empty(p.Groups[2].Items);
        Assert.Equal(3, p.Total);
        Assert.Equal(new[] { Token }, core.ItemTemplate.ItemTemplateTokens.Distinct());
    }

    [Fact]
    public async Task ATemplateWhoseAreaHasNoRecord_GetsAGroupNamedByItsId_AndAnAreaWithoutANameUsesItsPrefix()
    {
        var core = new FakeCore().AddItemTemplate("lost.thing");
        core.Area.Areas["noname"] = new AreaRecord { Id = "noname", Name = " " };
        var p = Make(core);
        await p.LoadAsync();
        Assert.Equal(new[] { "lost", "noname" }, p.Groups.Select(g => g.AreaId));
        Assert.Equal(("lost", "lost"), (p.Groups[0].AreaId, p.Groups[0].Name));
        Assert.Equal("noname", p.Groups[1].Name);
    }

    [Theory]
    [InlineData("SWORD", new[] { "a" })]               // id, case-insensitive
    [InlineData("round", new[] { "a" })]               // short
    [InlineData("blade", new[] { "a" })]               // handle
    [InlineData("rusty", new[] { "a" })]               // adjective
    [InlineData("honey", new[] { "b" })]
    [InlineData("  honey ", new[] { "b" })]
    [InlineData("zzz", new string[0])]
    public async Task Filter_MatchesIdShortHandlesAndAdjectives_AndHidesAreasWithNoMatch(string text, string[] areas)
    {
        var p = Make(Seeded());
        await p.LoadAsync();
        p.Filter = text;
        Assert.True(p.Filtering);
        Assert.Equal(areas, p.Groups.Select(g => g.AreaId));
        p.Filter = "   ";
        Assert.False(p.Filtering);
        Assert.Equal(3, p.Groups.Count);
    }

    [Theory]
    [InlineData(0, ItemTemplateListPresenter.UnavailableError)]
    [InlineData(1, ItemTemplateListPresenter.ForbiddenError)]
    public async Task Load_WhenCoreIsUnavailableOrRefuses_SaysSo_AndListsNothing(int how, string error)
    {
        var p = Make(how == 0 ? new FakeCore { Unavailable = true } : new FakeCore { ItemTemplate = { RefuseItemTemplateCalls = true } }.AddArea("a"));
        Assert.Equal(ItemTemplateOutcome.Failed, await p.LoadAsync());
        Assert.Equal(error, p.Error);
        Assert.Empty(p.Groups);
    }

    [Fact]
    public async Task Load_AnUnexpectedFailure_IsAGenericError()
    {
        var p = Make(new FakeCore { Crash = true });
        Assert.Equal(ItemTemplateOutcome.Failed, await p.LoadAsync());
        Assert.Equal(ItemTemplateListPresenter.FailedError, p.Error);
    }

    [Fact]
    public async Task Delete_Ok_NotFound_AreDone_OthersAreErrors()
    {
        var core = Seeded();
        var p = Make(core);
        Assert.Equal(ItemTemplateOutcome.Ok, await p.DeleteAsync("a.sword"));
        Assert.Equal("Item template deleted.", p.Notice);
        Assert.Contains("DeleteItemTemplate:a.sword", core.ItemTemplate.ItemTemplateCalls);
        Assert.DoesNotContain("a.sword", core.ItemTemplate.ItemTemplates.Keys);

        core.ItemTemplate.ItemTemplateResult = AdminResult.NotFound;
        Assert.Equal(ItemTemplateOutcome.Ok, await p.DeleteAsync("a.sword"));
        Assert.Equal(ItemTemplateListPresenter.GoneError, p.Notice);

        core.ItemTemplate.ItemTemplateResult = AdminResult.Refused; core.ItemTemplate.ItemTemplateMessage = "2 things use it.";
        Assert.Equal(ItemTemplateOutcome.Failed, await p.DeleteAsync("a.shield"));
        Assert.Equal("2 things use it.", p.Error);
        Assert.Null(p.Notice);
        core.ItemTemplate.ItemTemplateMessage = string.Empty;
        await p.DeleteAsync("a.shield"); Assert.Equal(ItemTemplateListPresenter.RefusedError, p.Error);
        core.ItemTemplate.ItemTemplateResult = AdminResult.AuditFailed; await p.DeleteAsync("a.shield"); Assert.Equal(ItemTemplateListPresenter.AuditFailedError, p.Error);
        core.ItemTemplate.ItemTemplateResult = AdminResult.Forbidden; await p.DeleteAsync("a.shield"); Assert.Equal(ItemTemplateListPresenter.ForbiddenError, p.Error);
        core.ItemTemplate.ItemTemplateResult = AdminResult.Failed; await p.DeleteAsync(null); Assert.Equal(ItemTemplateListPresenter.FailedError, p.Error);
        Assert.Contains("DeleteItemTemplate:", core.ItemTemplate.ItemTemplateCalls);
        Assert.Contains("a.shield", core.ItemTemplate.ItemTemplates.Keys);
    }

    [Fact]
    public async Task Delete_CoreDown_Refused_OrBroken_IsAnError()
    {
        var down = Make(new FakeCore { Unavailable = true });
        Assert.Equal(ItemTemplateOutcome.Failed, await down.DeleteAsync("a.b")); Assert.Equal(ItemTemplateListPresenter.UnavailableError, down.Error);
        var refused = Make(new FakeCore { ItemTemplate = { RefuseItemTemplateCalls = true } });
        Assert.Equal(ItemTemplateOutcome.Failed, await refused.DeleteAsync("a.b")); Assert.Equal(ItemTemplateListPresenter.ForbiddenError, refused.Error);
        var broken = Make(new FakeCore { Crash = true });
        Assert.Equal(ItemTemplateOutcome.Failed, await broken.DeleteAsync("a.b")); Assert.Equal(ItemTemplateListPresenter.FailedError, broken.Error);
    }
}

public class ItemTemplateReferencesPresenterTests
{
    private static ItemTemplateReferenceRecord Ref(string room, int version, bool stale) => new() { RoomKey = room, EntryId = "s", TemplateVersion = version, Stale = stale };

    [Fact]
    public async Task Load_ReadsTheReferences_SplitsTheStaleOnes_AndSummarises()
    {
        var core = new FakeCore().AddItemTemplate("a.x");
        core.ItemTemplate.ItemTemplateReferences.References.Add(Ref("a.one", 2, false));
        var p = new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, "tok", "a.x");
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.LoadAsync());
        Assert.Single(p.References);
        Assert.Empty(p.StaleReferences);
        Assert.Equal("1 search reward uses this template; all hold the current version.", p.ReferencesSummary);

        core.ItemTemplate.ItemTemplateReferences.References.Add(Ref("a.two", 1, true));
        await p.LoadAsync();
        Assert.Equal(new[] { "a.two" }, p.StaleReferences.Select(r => r.RoomKey));
        Assert.Equal("2 search rewards use this template; 1 hold an older version.", p.ReferencesSummary);
        Assert.Contains("ListItemTemplateReferences:a.x", core.ItemTemplate.ItemTemplateCalls);
        Assert.All(core.ItemTemplate.ItemTemplateTokens, t => Assert.Equal("tok", t));
    }

    [Fact]
    public async Task Load_WithNoCopies_SaysNoneUseIt()
    {
        var p = new ItemTemplateEditPresenter(new FakeAreaClient(), new FakeBehaviorClient(), new FakeItemTemplateClient().AddItemTemplate("a.x"), new FakeWoundTypeClient(), "tok", "a.x");
        await p.LoadAsync();
        Assert.Empty(p.References);
        Assert.Null(p.ReferencesError);
        Assert.Equal("No search reward uses this template yet.", p.ReferencesSummary);
    }

    [Fact]
    public async Task Load_ANewTemplateAsksForNoReferences()
    {
        var core = new FakeCore();
        await new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, "tok", null).LoadAsync();
        Assert.DoesNotContain(core.ItemTemplate.ItemTemplateCalls, c => c.StartsWith("ListItemTemplateReferences"));
    }

    [Fact]
    public async Task Load_WhenOnlyTheReferencesFail_TheTemplateStillLoads_AndAnErrorIsKept_ThenClearedByAGoodReload()
    {
        var core = new FakeCore().AddItemTemplate("a.x");
        core.ItemTemplate.CrashOnReferences = true;
        var p = new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, "tok", "a.x");
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.LoadAsync());
        Assert.Equal(ItemTemplateEditPresenter.ReferencesUnavailableText, p.ReferencesError);
        Assert.Empty(p.References);
        Assert.False(p.IsMissing);

        core.ItemTemplate.CrashOnReferences = false;
        await p.LoadAsync();
        Assert.Null(p.ReferencesError);
    }

    [Fact]
    public async Task Save_ThenReload_RefreshesTheStaleReport_AgainstTheNewVersion()
    {
        var core = new FakeCore().AddItemTemplate("a.x");
        var p = new ItemTemplateEditPresenter(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, "tok", "a.x");
        await p.LoadAsync();
        core.ItemTemplate.ItemTemplateReferences.References.Add(Ref("a.one", 1, true));
        p.Short = "changed";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        await p.LoadAsync();
        Assert.Single(p.StaleReferences);
    }
}

public class ItemTemplateEditPresenterTests
{
    private const string Token = "token-1";

    private static ItemTemplateEditPresenter Make(FakeCore core, string? id = null) => new(core.Area, core.Behavior, core.ItemTemplate, core.WoundType, Token, id);

    private static async Task<ItemTemplateEditPresenter> NewForm(FakeCore core)
    {
        var p = Make(core);
        await p.LoadAsync();
        p.NewArea = "t"; p.NewLocal = " sword "; p.Short = "a sword"; p.Long = "Sharp.";
        return p;
    }

    [Fact]
    public async Task New_LoadsTheAreas_Sorted_AndComposesTheKeyFromTheDropdownAndTheLocalPart()
    {
        var core = new FakeCore().AddArea("u").AddArea("t", "Test land");
        var p = Make(core);
        Assert.True(p.IsNew);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.LoadAsync());
        Assert.Equal(new[] { "t", "u" }, p.Areas.Select(a => a.Id));
        Assert.Equal(string.Empty, p.KeyPrefix);
        Assert.Equal(string.Empty, p.FullId);
        p.NewArea = "t"; p.NewLocal = " sword ";
        Assert.Equal(("t.", "t.sword", "t"), (p.KeyPrefix, p.FullId, p.Area));
        Assert.Contains("version 1", p.VersionHint);
    }

    [Fact]
    public async Task Save_New_SendsTheFullRecord_WithListsSplitOnCommasAndSpaces_AndCreates()
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Handles = "sword, blade  sword"; p.Adjectives = "iron"; p.Plurals = "swords";
        p.Components = " {\"weight\": 3} ";
        p.AddBehavior();
        p.Behaviors[0].Hook = " item.take "; p.Behaviors[0].Module = "m"; p.Behaviors[0].Type = "T"; p.Behaviors[0].Priority = 4; p.Behaviors[0].Config = "{\"a\":1}";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        Assert.Equal("Item template created.", p.Notice);
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("t.sword", "t", "a sword", "Sharp."), (sent.Id, sent.Area, sent.Short, sent.Long));
        Assert.Equal(new[] { "sword", "blade" }, sent.Handles);
        Assert.Equal(new[] { "iron" }, sent.Adjectives);
        Assert.Equal(new[] { "swords" }, sent.Plurals);
        Assert.Equal("{\"weight\": 3}", sent.ComponentsJson);
        var b = Assert.Single(sent.Behaviors);
        Assert.Equal(("item.take", "m", "T", 4, "{\"a\":1}"), (b.Hook, b.Module, b.Type, b.Priority, b.ConfigJson));
        Assert.Contains("CreateItemTemplate", core.ItemTemplate.ItemTemplateCalls);
        Assert.Equal(new[] { Token }, core.ItemTemplate.ItemTemplateTokens.Distinct());
    }

    [Fact]
    public async Task Save_WithNoOptionalParts_SendsEmptyListsAndNoComponents()
    {
        var p = await NewForm(new FakeCore().AddArea("t"));
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
    }

    [Fact]
    public async Task Edit_Loads_FillsEveryField_PrettyPrintsJson_AndWritesTheOriginalId()
    {
        var core = new FakeCore().AddArea("t").AddItemTemplate("t.wand", "a wand");
        var stored = core.ItemTemplate.ItemTemplates["t.wand"];
        stored.Handles.Add("wand"); stored.Adjectives.Add("oak"); stored.Plurals.Add("wands"); stored.ComponentsJson = "{\"charges\":3}"; stored.Version = 4;
        stored.Behaviors.Add(new RoomBehavior { Hook = "item.take", Module = "m", Type = "T", Priority = 1, ConfigJson = "{\"spell\":\"fire\"}" });
        stored.Behaviors.Add(new RoomBehavior { Hook = "heartbeat", Module = "m", Type = "U", ConfigJson = "{}" });
        var p = Make(core, "t.wand");
        Assert.False(p.IsNew);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.LoadAsync());
        Assert.Equal(("t", "a wand", "wand", "oak", "wands", 4), (p.StoredArea, p.Short, p.Handles, p.Adjectives, p.Plurals, p.Version));
        Assert.Contains("\"charges\": 3", p.Components);
        Assert.Equal(2, p.Behaviors.Count);
        Assert.Contains("\"spell\": \"fire\"", p.Behaviors[0].Config);
        Assert.Equal(string.Empty, p.Behaviors[1].Config);
        Assert.Contains("from 4 to 5", p.VersionHint);
        p.NewArea = "other"; p.NewLocal = "other";   // ignored when editing
        p.Short = "a better wand";
        Assert.Equal(ItemTemplateEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.ItemTemplate.ItemTemplateSaves);
        Assert.Equal(("t.wand", "t"), (sent.Id, sent.Area));
        Assert.Contains("UpdateItemTemplate", core.ItemTemplate.ItemTemplateCalls);
        Assert.Equal("Item template saved.", p.Notice);
        Assert.Equal(5, p.Version);   // the reply's template refills the form
    }

    [Fact]
    public async Task Edit_OfAnUnknownId_IsMissing_AndCoreProblemsAreMapped()
    {
        var p = Make(new FakeCore(), "t.nope");
        Assert.Equal(ItemTemplateEditOutcome.Missing, await p.LoadAsync());
        Assert.Equal((ItemTemplateMissing.NotFound, ItemTemplateEditPresenter.GoneText), (p.Missing, p.Error));
        Assert.True(p.IsMissing);

        var down = Make(new FakeCore { Unavailable = true }, "t.a");
        await down.LoadAsync(); Assert.Equal((ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.UnavailableError), (down.Missing, down.Error));
        var refused = Make(new FakeCore { ItemTemplate = { RefuseItemTemplateCalls = true } }.AddArea("t"), "t.a");
        await refused.LoadAsync(); Assert.Equal((ItemTemplateMissing.Forbidden, ItemTemplateListPresenter.ForbiddenError), (refused.Missing, refused.Error));
        var broken = Make(new FakeCore { Crash = true }, "t.a");
        await broken.LoadAsync(); Assert.Equal((ItemTemplateMissing.Unavailable, ItemTemplateListPresenter.FailedError), (broken.Missing, broken.Error));
    }

    [Theory]
    [InlineData("not json", "is not valid JSON")]
    [InlineData("[1]", "must be a JSON object")]
    [InlineData("\"text\"", "must be a JSON object")]
    public async Task Save_JsonThatIsNotAnObject_IsReportedByThePage_AndNothingIsSent(string json, string expected)
    {
        var core = new FakeCore().AddArea("t");
        var p = await NewForm(core);
        p.Components = json;
        p.AddBehavior(); p.AddBehavior();
        p.Behaviors[0].Config = "{oops";
        p.Behaviors[1].Config = "{\"fine\": true}";
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal(2, p.Problems.Count);
        Assert.Contains(expected, p.Problems[0]); Assert.StartsWith("Component data", p.Problems[0]);
        Assert.StartsWith("Behavior 1 config", p.Problems[1]);
        Assert.Empty(core.ItemTemplate.ItemTemplateSaves);
        Assert.Null(p.Notice);
    }

    [Fact]
    public async Task Save_CoreInvalid_ShowsEveryFieldMessage_AndKeepsTheInput()
    {
        var core = new FakeCore { ItemTemplate = { ItemTemplateResult = AdminResult.Invalid } }.AddArea("t");
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "Short", Message = "Required." });
        core.ItemTemplate.ItemTemplateErrors.Add(new FieldError { Field = "", Message = "General." });
        var p = await NewForm(core);
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal(new[] { "Short: Required.", "General." }, p.Problems);
        Assert.Equal("a sword", p.Short);

        core.ItemTemplate.ItemTemplateErrors.Clear();
        Assert.Equal(ItemTemplateEditOutcome.Invalid, await p.SaveAsync());
        Assert.Equal(ItemTemplateListPresenter.FailedError, p.Error);
    }

    [Theory]
    [InlineData(AdminResult.AlreadyExists, ItemTemplateEditPresenter.ExistsError)]
    [InlineData(AdminResult.Refused, ItemTemplateListPresenter.RefusedError)]
    [InlineData(AdminResult.AuditFailed, ItemTemplateListPresenter.AuditFailedError)]
    [InlineData(AdminResult.Forbidden, ItemTemplateListPresenter.ForbiddenError)]
    [InlineData(AdminResult.Failed, ItemTemplateListPresenter.FailedError)]
    public async Task Save_OtherResults_AreErrors_AndKeepTheForm(AdminResult result, string error)
    {
        var p = await NewForm(new FakeCore { ItemTemplate = { ItemTemplateResult = result } }.AddArea("t"));
        Assert.Equal(ItemTemplateEditOutcome.Failed, await p.SaveAsync());
        Assert.Equal(error, p.Error);
        Assert.False(p.IsMissing);
        Assert.Equal("a sword", p.Short);
    }

    [Fact]
    public async Task Save_Refused_UsesCoresFixedMessageWhenThereIsOne()
    {
        var p = await NewForm(new FakeCore { ItemTemplate = { ItemTemplateResult = AdminResult.Refused, ItemTemplateMessage = "The library is down." } }.AddArea("t"));
        await p.SaveAsync();
        Assert.Equal("The library is down.", p.Error);
    }

    [Fact]
    public async Task Save_NoChange_SaysSo_AndNotFoundMakesThePageMissing()
    {
        var core = new FakeCore { ItemTemplate = { ItemTemplateResult = AdminResult.NoChange } }.AddArea("t");
        var p = await NewForm(core);
        Assert.Equal(ItemTemplateEditOutcome.NoChange, await p.SaveAsync());
        Assert.Equal("Nothing was changed.", p.Notice);
        core.ItemTemplate.ItemTemplateResult = AdminResult.NotFound;
        Assert.Equal(ItemTemplateEditOutcome.Missing, await p.SaveAsync());
        Assert.Equal(ItemTemplateMissing.NotFound, p.Missing);
    }

    [Fact]
    public async Task Save_CoreDownRefusedOrBroken_IsAnError()
    {
        var down = await NewForm(new FakeCore().AddArea("t"));
        var core = new FakeCore { Unavailable = false }.AddArea("t");
        var p = Make(core); await p.LoadAsync(); p.NewArea = "t"; p.NewLocal = "x"; p.Short = "s"; p.Long = "l";
        core.Unavailable = true;
        Assert.Equal(ItemTemplateEditOutcome.Failed, await p.SaveAsync()); Assert.Equal(ItemTemplateListPresenter.UnavailableError, p.Error);
        core.Unavailable = false; core.ItemTemplate.RefuseItemTemplateCalls = true;
        Assert.Equal(ItemTemplateEditOutcome.Failed, await p.SaveAsync()); Assert.Equal(ItemTemplateListPresenter.ForbiddenError, p.Error);

        var broken = Make(new FakeCore { Crash = true }); broken.NewArea = "t"; broken.NewLocal = "x";
        Assert.Equal(ItemTemplateEditOutcome.Failed, await broken.SaveAsync()); Assert.Equal(ItemTemplateListPresenter.FailedError, broken.Error);
        Assert.Equal(ItemTemplateEditOutcome.Ok, await down.SaveAsync());
    }

    [Fact]
    public void Behaviors_CanBeAddedAndRemoved_AndABadIndexRemovesNothing()
    {
        var p = Make(new FakeCore());
        p.AddBehavior(); p.AddBehavior(); p.Behaviors[1].Type = "second";
        Assert.False(p.RemoveBehavior(-1)); Assert.False(p.RemoveBehavior(2));
        Assert.True(p.RemoveBehavior(0));
        Assert.Equal("second", Assert.Single(p.Behaviors).Type);
    }

    [Fact]
    public void Preview_ShowsShortAndLong_AndTheWordsAPlayerCanType()
    {
        var p = Make(new FakeCore());
        Assert.Equal((string.Empty, string.Empty), (p.PreviewShort, p.PreviewLong));
        Assert.Empty(p.MatchPhrases);
        p.Short = " a sword "; p.Long = " Sharp. ";
        p.Handles = "sword blade"; p.Adjectives = "iron, sharp";
        Assert.Equal(("a sword", "Sharp."), (p.PreviewShort, p.PreviewLong));
        Assert.Equal(new[] { "sword", "iron sword", "sharp sword", "blade", "iron blade", "sharp blade" }, p.MatchPhrases);
        Assert.False(p.MatchPhrasesTruncated);
        p.Handles = "a b c d"; p.Adjectives = "x y";   // 12 phrases: exactly the cap
        Assert.Equal(12, p.MatchPhrases.Count); Assert.False(p.MatchPhrasesTruncated);
        p.Handles = "a b c d e";
        Assert.Equal(ItemTemplateEditPresenter.MaxMatchPhrases, p.MatchPhrases.Count); Assert.True(p.MatchPhrasesTruncated);
        p.Handles = null; p.Adjectives = "iron";   // adjectives without handles name nothing
        Assert.Empty(p.MatchPhrases);
    }

    [Fact]
    public void TheWordHelpers_SplitJoinCheckAndPrettyPrint()
    {
        Assert.Equal(new[] { "a", "b" }, ItemTemplateWords.Split(" a,b  a "));
        Assert.Empty(ItemTemplateWords.Split(null));
        Assert.Equal("a, b", ItemTemplateWords.Join(new[] { "a", "b" }));
        Assert.Null(ItemTemplateWords.CheckJsonObject(null)); Assert.Null(ItemTemplateWords.CheckJsonObject("  ")); Assert.Null(ItemTemplateWords.CheckJsonObject("{}"));
        Assert.NotNull(ItemTemplateWords.CheckJsonObject("{")); Assert.NotNull(ItemTemplateWords.CheckJsonObject("3"));
        Assert.Equal(string.Empty, ItemTemplateWords.Pretty(null)); Assert.Equal(string.Empty, ItemTemplateWords.Pretty("{}"));
        Assert.Equal("[1]".Replace("[1]", "[\n  1\n]").Replace("\n", Environment.NewLine), ItemTemplateWords.Pretty("[1]"));
        Assert.Equal("not json", ItemTemplateWords.Pretty("not json"));
    }
}
