using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The room pages of the Blazor UI (WEB_BLAZOR.md 4.1): RoomEditPageTests, CreatorPageTests, CreatorMapPageTests and CreatorMapColourTests
// ported from the Razor page models to the presenters. Same arrangement over the fakes in Support, same expected sentences and calls.
// HTTP status codes become RoomEditMissing values (WEB_BLAZOR.md 7.3).
public class RoomEditPresenterTests
{
    private const string Token = "token-1";

    private static (RoomEditPresenter P, FakeRoomClient Core) Make(string key, FakeRoomClient? core = null, FakeGenerationClient? generation = null)
    {
        core ??= new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        return (new RoomEditPresenter(new FakeAreaClient(), new FakeBehaviorClient(), generation ?? new FakeGenerationClient(), core, Token, key), core);
    }

    [Fact]
    public async Task Load_UnknownRoom_IsMissingNotFound()
    {
        var (p, _) = Make("t.nope");
        Assert.Equal(RoomEditOutcome.Missing, await p.LoadAsync());
        Assert.Equal(RoomEditMissing.NotFound, p.Missing);
        Assert.Equal(Messages.RoomNotFound, p.Error);
    }

    [Fact]
    public async Task Load_LoadsValues_AndSendsTheCircuitToken()
    {
        var (p, core) = Make("t.hall");
        await p.LoadAsync();
        Assert.Equal("short t.hall", p.Short);
        Assert.Equal("long t.hall", p.Long);
        Assert.Equal(1, p.X);
        Assert.Single(p.Exits);
        Assert.Equal(new[] { Token }, core.RoomTokens);
    }

    [Fact]
    public async Task Load_UnplacedRoom_LoadsBlankCoordinates()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall", "t", null, null, null));
        await p.LoadAsync();
        Assert.Null(p.X); Assert.Null(p.Y); Assert.Null(p.Z);
    }

    [Fact]
    public async Task Load_WhenCoreIsUnavailable_IsMissingWithAFixedMessage()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { Unavailable = true });
        await p.LoadAsync();
        Assert.Equal(RoomEditMissing.Unavailable, p.Missing);
        Assert.Equal(Messages.Unavailable, p.Error);
    }

    [Fact]
    public async Task Load_WhenCoreRefusesTheSession_IsMissingForbidden()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { RefuseRoomCalls = true });
        await p.LoadAsync();
        Assert.Equal(RoomEditMissing.Forbidden, p.Missing);
        Assert.Equal(Messages.RoomForbidden, p.Error);
    }

    [Fact]
    public async Task Save_Success_SendsTheWholeForm_ReloadsFromCoreReply_AndShowsNotice()
    {
        var (p, core) = Make("t.hall");
        await p.LoadAsync();
        p.Short = "edited";
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.RoomUpdates);
        Assert.Equal("t.hall", sent.Key);
        Assert.Equal("edited", sent.ShortDescription);
        Assert.Equal("long t.hall", sent.LongDescription);
        Assert.Equal(1, sent.X);
        Assert.Equal(new[] { Token }, core.RoomTokens.Distinct());
        Assert.Equal("edited", p.Short);
        Assert.Equal("Saved. The running game has the change now.", p.Notice);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task Load_ShowsTheOutsideFlagTheNightTextsAndTheMessages()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        var stored = core.Rooms["t.hall"];
        stored.Outside = true; stored.NightDescription = "dark hall"; stored.SunsetMessage = "dusk"; stored.SunriseMessage = "dawn";
        var feature = new RoomFeature { Short = "a table", Long = "A table.", NightDescription = "dim table" };
        stored.Features.Add(feature);
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        Assert.True(p.Outside);
        Assert.Equal("dark hall", p.NightDescription);
        Assert.Equal("dusk", p.SunsetMessage);
        Assert.Equal("dawn", p.SunriseMessage);
        Assert.Equal("dim table", p.Features.Single().NightDescription);
    }

    [Fact]
    public async Task Save_SendsTheOutsideFlagTheNightTextsAndTheMessages_AndTheFeatureNightText()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        core.Rooms["t.hall"].Features.Add(new RoomFeature { Short = "a table", Long = "A table." });
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        p.Outside = true;
        p.NightDescription = "  A dark hall.  ";
        p.SunsetMessage = "Dusk.";
        p.SunriseMessage = "Dawn.";
        p.Features[0].NightDescription = "A dim table.";
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.RoomUpdates);
        Assert.True(sent.HasOutside); Assert.True(sent.Outside);
        Assert.Equal("A dark hall.", sent.NightDescription);
        Assert.Equal("Dusk.", sent.SunsetMessage);
        Assert.Equal("Dawn.", sent.SunriseMessage);
        Assert.Equal("A dim table.", sent.Features.Single().NightDescription);
        Assert.Equal("A dark hall.", core.Rooms["t.hall"].NightDescription);
        Assert.True(p.Outside);
    }

    [Fact]
    public async Task Save_AnEmptiedNightTextIsSentEmpty_SoCoreClearsIt()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        core.Rooms["t.hall"].NightDescription = "dark hall";
        core.Rooms["t.hall"].Outside = true;
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        p.NightDescription = "";
        p.Outside = false;
        await p.SaveAsync();
        var sent = Assert.Single(core.RoomUpdates);
        Assert.True(sent.HasNightDescription); Assert.Equal("", sent.NightDescription);
        Assert.True(sent.HasOutside); Assert.False(sent.Outside);
        Assert.Equal("", core.Rooms["t.hall"].NightDescription);
        Assert.False(core.Rooms["t.hall"].Outside);
    }

    [Fact]
    public async Task Light_LoadsTheStoredLevel_Defaults120_AndIsSentOnSave()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        Assert.Equal(120, p.Light);
        p.Light = 255;
        Assert.Equal(RoomEditOutcome.Ok, await p.SaveAsync());
        var sent = Assert.Single(core.RoomUpdates);
        Assert.True(sent.HasLight); Assert.Equal(255, sent.Light);
        Assert.Equal(255, core.Rooms["t.hall"].Light);
    }

    [Fact]
    public async Task Light_AnEmptyFieldBlocksTheSaveWithAPlainSentence_AndSendsNothing()
    {
        var (p, core) = Make("t.hall");
        await p.LoadAsync();
        p.Light = null;
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Equal(Messages.RoomLightInvalid, Assert.Single(p.Problems));
        Assert.Equal("Light level must be a whole number from 0 to 255.", Messages.RoomLightInvalid);
        Assert.Empty(core.RoomUpdates);
    }

    [Fact]
    public async Task Light_ADraftFromBeforeTheLightLevelLeavesTheStoredLevelAlone()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        core.Rooms["t.hall"].Light = 40;
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        p.RememberStored(); Assert.True(p.OfferDraft(new RoomEditDraft { Short = "changed", Long = "long t.hall" })); p.RestoreDraft();
        Assert.Equal(40, p.Light);
    }

    [Fact]
    public async Task ADraftFromBeforeTheNewFields_RestoresWithoutTouchingThem()
    {
        var core = new FakeRoomClient().AddRoom("t.hall");
        core.Rooms["t.hall"].Outside = true;
        core.Rooms["t.hall"].NightDescription = "dark hall";
        var (p, _) = Make("t.hall", core);
        await p.LoadAsync();
        p.RememberStored();
        Assert.True(p.OfferDraft(new RoomEditDraft { Short = "changed", Long = "long t.hall" }));
        p.RestoreDraft();
        Assert.Equal("changed", p.Short);
        Assert.True(p.Outside);
        Assert.Equal("dark hall", p.NightDescription);
    }

    [Fact]
    public async Task TheDraftKeepsTheNewFields()
    {
        var (p, _) = Make("t.hall");
        await p.LoadAsync();
        p.RememberStored();
        p.Outside = true; p.NightDescription = "dark"; p.SunsetMessage = "s"; p.SunriseMessage = "r";
        var draft = p.Snapshot()!;
        Assert.True(draft.Outside); Assert.Equal("dark", draft.NightDescription);
        Assert.False(p.MatchesStored(draft));
    }

    [Fact]
    public async Task Save_BlankCoordinates_AreSentAsAbsent()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall", "t", 1, 1, 0));
        await p.LoadAsync();
        p.X = null; p.Y = null; p.Z = null;
        await p.SaveAsync();
        var sent = Assert.Single(core.RoomUpdates);
        Assert.False(sent.HasX); Assert.False(sent.HasY); Assert.False(sent.HasZ);
        Assert.Null(p.X);
    }

    [Fact]
    public async Task Save_TwoEditsInARow_BothApply_LastWriteWins()
    {
        var (p, core) = Make("t.hall");
        await p.LoadAsync();
        p.Short = "first";
        await p.SaveAsync();
        p.Short = "second";
        await p.SaveAsync();
        Assert.Equal(2, core.RoomUpdates.Count);
        Assert.Equal("second", core.Rooms["t.hall"].ShortDescription);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task Save_NoChange_ShowsNotice()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { RoomEditResult = AdminResult.NoChange }.AddRoom("t.hall"));
        await p.LoadAsync();
        await p.SaveAsync();
        Assert.Equal("Nothing was changed.", p.Notice);
    }

    [Fact]
    public async Task Save_Invalid_ShowsCoreFieldErrors_AndKeepsTheUsersInput()
    {
        var core = new FakeRoomClient { RoomEditResult = AdminResult.Invalid }.AddRoom("t.hall");
        core.RoomEditErrors.Add(new FieldError { Field = "Short", Message = "Short is too long." });
        var (p, _) = Make("t.hall", core);
        p.Short = "my input";
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Contains("Short is too long.", p.Problems);
        Assert.Equal("my input", p.Short);
    }

    [Theory]
    [InlineData(AdminResult.AuditFailed, Messages.RoomAuditFailed)]
    [InlineData(AdminResult.Forbidden, Messages.RoomForbidden)]
    [InlineData(AdminResult.Failed, Messages.RoomSaveFailed)]
    public async Task Save_OtherResults_ShowFixedMessages(AdminResult result, string expected)
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { RoomEditResult = result }.AddRoom("t.hall"));
        await p.SaveAsync();
        Assert.Equal(expected, p.Error);
    }

    [Fact]
    public async Task Save_NotFound_IsMissing()
    {
        var (p, _) = Make("t.gone", new FakeRoomClient { RoomEditResult = AdminResult.NotFound });
        await p.SaveAsync();
        Assert.Equal(RoomEditMissing.NotFound, p.Missing);
    }

    [Fact]
    public async Task Save_WhenCoreRefusesTheRole_ShowsForbidden_AndNothingIsWritten()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient { RefuseRoomCalls = true }.AddRoom("t.hall"));
        p.Short = "x";
        await p.SaveAsync();
        Assert.Equal(Messages.RoomForbidden, p.Error);
        Assert.Empty(core.RoomUpdates);
    }

    [Fact]
    public async Task Save_WhenCoreIsUnavailable_ShowsAFixedMessage_AndKeepsTheInput()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { Unavailable = true });
        p.Short = "typed";
        await p.SaveAsync();
        Assert.Equal(Messages.Unavailable, p.Error);
        Assert.Equal("typed", p.Short);
    }

    [Fact]
    public async Task Save_AlwaysTargetsTheRouteKey()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall").AddRoom("t.other", "t", 2, 2, 0));
        p.Short = "x"; p.Long = "y"; p.Area = "t";
        await p.SaveAsync();
        Assert.All(core.RoomUpdates, u => Assert.Equal("t.hall", u.Key));
        Assert.Equal("short t.other", core.Rooms["t.other"].ShortDescription);
    }

    [Fact]
    public void ThePresenter_HasNoSetterForTheKey_AndNoRevisionOrPasswordState()
    {
        var props = typeof(RoomEditPresenter).GetProperties();
        Assert.Null(props.Single(x => x.Name == "Key").SetMethod);
        Assert.False(props.Single(x => x.Name == "GenMap").SetMethod?.IsPublic ?? false);
        Assert.False(props.Single(x => x.Name == "GenTerrain").SetMethod?.IsPublic ?? false);
        Assert.DoesNotContain(props, x => x.Name is "Rev" or "Password" or "Items");
        Assert.Equal(new[] { "Area", "BehaviorEdits", "BuyPercent", "ConfirmDangling", "Exits", "Features", "IsShop", "Kind", "Light", "Long", "NewArea", "NewLocalKey", "NightDescription", "Notice", "Outside", "SellPercent", "ShopStock", "Short", "SunriseMessage", "SunsetMessage", "X", "Y", "Z" },
            props.Where(x => x.SetMethod?.IsPublic == true).Select(x => x.Name).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task Save_MoreExitRowsThanTheLimit_AreCut()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall"));
        p.Exits = Enumerable.Range(0, RoomEditPresenter.MaxFormExits + 5).Select(i => new ExitInput { Dir = "d" + i, To = "t.x" }).ToList();
        await p.SaveAsync();
        Assert.Equal(RoomEditPresenter.MaxFormExits, Assert.Single(core.RoomUpdates).Exits.Count);
    }

    [Fact]
    public void ErrorMessages_AreFixedStrings_WithNoPlaceholdersForInput()
    {
        foreach (var s in new[] { Messages.RoomNotFound, Messages.RoomSaveFailed, Messages.RoomAuditFailed, Messages.RoomForbidden, Messages.Unavailable })
        {
            Assert.DoesNotContain("{", s);
        }
    }

    [Fact]
    public async Task AddExit_And_RemoveExit_ChangeTheFormOnly_NoWrite()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start")));
        await p.LoadAsync();
        var calls = core.RoomTokens.Count;
        p.AddExit();
        Assert.Equal(2, p.Exits.Count);
        p.RemoveExit(0);
        Assert.Single(p.Exits);
        p.RemoveExit(9); // out of range: ignored
        Assert.Single(p.Exits);
        Assert.Empty(core.RoomUpdates); Assert.Empty(core.RoomCreates); Assert.Empty(core.RoomDeletes);
        Assert.Equal(calls, core.RoomTokens.Count); // the row edits do not call core at all
    }

    [Fact]
    public async Task AddExit_StopsAtTheLimit()
    {
        var (p, _) = Make("t.hall");
        for (var i = 0; i < RoomEditPresenter.MaxFormExits + 3; i++) { p.AddExit(); }
        Assert.Equal(RoomEditPresenter.MaxFormExits, p.Exits.Count);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Delete_Refused_ShowsCoresSentence_AndKeepsTheRoom()
    {
        var core = new FakeRoomClient { RoomEditResult = AdminResult.Refused, RoomEditMessage = "The default room can never be deleted." }.AddRoom("t.start");
        var (p, _) = Make("t.start", core);
        Assert.Equal(RoomEditOutcome.Problem, await p.DeleteAsync());
        Assert.Equal("The default room can never be deleted.", p.Error);
        Assert.True(core.Rooms.ContainsKey("t.start"));
        Assert.Equal("short t.start", p.Short); // the form shows the stored values again
    }

    [Fact]
    public async Task Delete_Refused_WithoutASentence_ShowsAFixedMessage()
    {
        var (p, _) = Make("t.start", new FakeRoomClient { RoomEditResult = AdminResult.Refused }.AddRoom("t.start"));
        await p.DeleteAsync();
        Assert.Equal(Messages.RoomSaveFailed, p.Error);
    }

    private static (RoomEditPresenter P, FakeGenerationClient Generation) Generated(string key = "t.gen")
    {
        var core = new FakeRoomClient().AddRoom("t.gen").AddRoom("t.hand");
        core.Rooms["t.gen"].Gen = new RoomGen { Map = "t", Terrain = "forest", Seed = "s", LibVersion = 1 };
        var generation = new FakeGenerationClient();
        return (Make(key, core, generation).P, generation);
    }

    [Fact]
    public async Task Load_ShowsGenerationInfo_OnlyForGeneratedRooms()
    {
        var (gen, _) = Generated();
        await gen.LoadAsync();
        Assert.True(gen.IsGenerated);
        Assert.Equal(("t", "forest"), (gen.GenMap, gen.GenTerrain));
        var (hand, _) = Make("t.hand", new FakeRoomClient().AddRoom("t.hand"));
        await hand.LoadAsync();
        Assert.False(hand.IsGenerated);
    }

    [Fact]
    public void RegenWarning_MentionsHandEdits()
    {
        Assert.Contains("hand edits", Messages.RegenWarning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Regen replaces the description of this room, ALL features (including ones you added by hand) and properties with new generator output. Your hand edits to them are lost. Exits and occupants stay. Continue?", Messages.RegenWarning);
    }

    [Fact]
    public async Task Regen_CallsCoreForThatRoomOnly_AndShowsTheCounts()
    {
        var (p, core) = Generated();
        core.GenerationResult = new GenerationReply { Result = AdminResult.Ok, UpdatedCount = 1, UnchangedCount = 0 };
        await p.RegenAsync();
        Assert.Equal(new[] { ("regen", "t.gen") }, core.GenerationCalls);
        Assert.Equal("Regenerated: 1 room replaced, 0 unchanged.", p.Notice);
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task Update_ShowsTheFeatureCounts()
    {
        var (p, core) = Generated();
        core.GenerationResult = new GenerationReply { Result = AdminResult.Ok, UpdatedCount = 2, UnchangedCount = 3, DeletedTemplateCount = 1 };
        await p.UpdateAsync();
        Assert.Equal(new[] { ("update", "t.gen") }, core.GenerationCalls);
        Assert.Equal("Updated: 2 features updated, 3 already current, 1 whose template was deleted (left as they are).", p.Notice);
    }

    [Fact]
    public async Task Regen_NoChange_IsANoticeNotAnError()
    {
        var (p, core) = Generated();
        core.GenerationResult = new GenerationReply { Result = AdminResult.NoChange, UnchangedCount = 1 };
        await p.RegenAsync();
        Assert.Null(p.Error);
        Assert.Equal("Regenerated: 0 room replaced, 1 unchanged.", p.Notice);
    }

    [Fact]
    public async Task Regen_OfARoomThatIsNotGenerated_ShowsAFixedError()
    {
        var (p, core) = Generated("t.hand");
        var reply = new GenerationReply { Result = AdminResult.Ok };
        reply.Rooms.Add(new RoomGenLine { Key = "t.hand", Outcome = RoomGenOutcome.RoomGenNotGenerated, Detail = "secret detail" });
        core.GenerationResult = reply;
        await p.RegenAsync();
        Assert.Equal(Messages.RoomNotGenerated, p.Error);
        Assert.Null(p.Notice);
    }

    [Theory]
    [InlineData(AdminResult.Refused, "The terrain library is not available right now. Nothing was changed.")]
    [InlineData(AdminResult.AuditFailed, Messages.RoomAuditFailed)]
    [InlineData(AdminResult.Forbidden, Messages.RoomForbidden)]
    [InlineData(AdminResult.Failed, Messages.RegenFailed)]
    public async Task Regen_Failures_ShowFixedMessages_NeverCoreText(AdminResult result, string expected)
    {
        var (p, core) = Generated();
        core.GenerationResult = new GenerationReply { Result = result, Errors = { "stored value leak" } };
        await p.RegenAsync();
        Assert.Equal(expected, p.Error);
    }

    [Fact]
    public async Task Update_Failure_ShowsTheUpdateSentence()
    {
        var (p, core) = Generated();
        core.GenerationResult = new GenerationReply { Result = AdminResult.Failed };
        await p.UpdateAsync();
        Assert.Equal(Messages.UpdateFailed, p.Error);
    }

    [Fact]
    public async Task Regen_WhenCoreIsDown_IsUnavailable_AndWhenTheSessionEnded_IsForbidden()
    {
        var (down, _) = Make("t.gen", generation: new FakeGenerationClient { Unavailable = true });
        await down.RegenAsync();
        Assert.Equal(RoomEditMissing.Unavailable, down.Missing);
        var (refused, _) = Make("t.gen", generation: new FakeGenerationClient { RefuseRoomCalls = true });
        await refused.UpdateAsync();
        Assert.Equal(RoomEditMissing.Forbidden, refused.Missing);
    }

    [Fact]
    public async Task Delete_Success_ReportsDeleted()
    {
        var (p, core) = Make("t.hall");
        Assert.Equal(RoomEditOutcome.Deleted, await p.DeleteAsync());
        Assert.Equal(new[] { "t.hall" }, core.RoomDeletes);
        Assert.False(core.Rooms.ContainsKey("t.hall"));
        Assert.Equal(Messages.RoomDeleted, p.Notice);
    }

    [Fact]
    public async Task Move_Success_ReportsTheNewKey()
    {
        var (p, core) = Make("t.hall");
        p.NewArea = " u "; p.NewLocalKey = "vault";
        Assert.Equal(RoomEditOutcome.Moved, await p.MoveAsync());
        Assert.Equal("u.vault", p.NewKey);
        Assert.Equal(WebRoutes.Prefix + "/creator/rooms/u.vault", WebRoutes.RoomEdit(p.NewKey!));
        Assert.Equal(new[] { ("t.hall", "u", "vault") }, core.RoomMoves);
        Assert.True(core.Rooms.ContainsKey("u.vault"));
    }

    [Fact]
    public async Task Move_AlreadyExists_ShowsFixedError_AndKeepsTheRoom()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient { RoomEditResult = AdminResult.AlreadyExists }.AddRoom("t.start").AddRoom("t.hall"));
        p.NewArea = "t"; p.NewLocalKey = "start";
        Assert.Equal(RoomEditOutcome.Problem, await p.MoveAsync());
        Assert.Equal(Messages.RoomKeyExists, p.Error);
        Assert.True(core.Rooms.ContainsKey("t.hall"));
    }

    [Fact]
    public async Task Move_Refused_ShowsCoresSentence()
    {
        var (p, _) = Make("t.start", new FakeRoomClient { RoomEditResult = AdminResult.Refused, RoomEditMessage = "The default room can never be moved." }.AddRoom("t.start"));
        await p.MoveAsync();
        Assert.Equal("The default room can never be moved.", p.Error);
    }

    [Fact]
    public async Task Move_NotFound_IsMissing()
    {
        var (p, _) = Make("t.gone", new FakeRoomClient { RoomEditResult = AdminResult.NotFound });
        await p.MoveAsync();
        Assert.Equal(RoomEditMissing.NotFound, p.Missing);
    }

    [Fact]
    public async Task Move_CoreUnavailable_IsUnavailable()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { Unavailable = true });
        await p.MoveAsync();
        Assert.Equal(RoomEditMissing.Unavailable, p.Missing);
    }

    [Fact]
    public async Task Delete_NotFound_IsMissing()
    {
        var (p, _) = Make("t.gone", new FakeRoomClient { RoomEditResult = AdminResult.NotFound });
        await p.DeleteAsync();
        Assert.Equal(RoomEditMissing.NotFound, p.Missing);
    }

    [Fact]
    public async Task Delete_WhenCoreRefusesTheRole_IsForbidden_AndTheRoomStays()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient { RefuseRoomCalls = true }.AddRoom("t.hall"));
        await p.DeleteAsync();
        Assert.Equal(RoomEditMissing.Forbidden, p.Missing);
        Assert.True(core.Rooms.ContainsKey("t.hall"));
    }

    [Fact]
    public async Task Delete_WhenCoreIsUnavailable_IsUnavailable()
    {
        var (p, _) = Make("t.hall", new FakeRoomClient { Unavailable = true });
        await p.DeleteAsync();
        Assert.Equal(RoomEditMissing.Unavailable, p.Missing);
    }

    private static FakeRoomClient WithFeatures()
    {
        var core = new FakeRoomClient().AddRoom("t.start").AddRoom("t.hall", "t", 1, 1, 0, ("north", "t.start"));
        var a = new RoomFeature { Short = "fountain", Long = "A <b>stone</b> fountain.", RoomLine = "A fountain gurgles." };
        a.Handles.AddRange(new[] { "fountain", "basin" });
        a.Adjectives.Add("stone");
        a.Plurals.Add("fountains");
        var b = new RoomFeature { Short = "bench", Long = "A bench." };
        core.Rooms["t.hall"].Features.AddRange(new[] { a, b });
        return core;
    }

    [Fact]
    public async Task Load_LoadsFeatures_WithWordListsJoined_AndTheTextUnencoded()
    {
        var (p, _) = Make("t.hall", WithFeatures());
        await p.LoadAsync();
        Assert.Equal(new[] { "fountain", "bench" }, p.Features.Select(f => f.Short).ToArray());
        Assert.Equal("fountain, basin", p.Features[0].Handles);
        Assert.Equal("stone", p.Features[0].Adjectives);
        Assert.Equal("fountains", p.Features[0].Plurals);
        Assert.Equal("A fountain gurgles.", p.Features[0].RoomLine);
        Assert.Equal("", p.Features[1].Handles);
        Assert.Equal("A <b>stone</b> fountain.", p.Features[0].Long); // Blazor encodes on render; the value stays raw text
    }

    [Fact]
    public async Task AddFeature_RemoveFeature_ChangeTheFormOnly_NoWrite()
    {
        var (p, core) = Make("t.hall", WithFeatures());
        await p.LoadAsync();
        p.AddFeature();
        Assert.Equal(3, p.Features.Count);
        p.RemoveFeature(0);
        Assert.Equal(new[] { "bench", null }, p.Features.Select(f => f.Short).ToArray());
        p.RemoveFeature(9); // out of range: ignored
        Assert.Equal(2, p.Features.Count);
        Assert.Empty(core.RoomUpdates);
    }

    [Fact]
    public void AddFeature_StopsAtTheLimit()
    {
        var (p, _) = Make("t.hall");
        for (var i = 0; i < RoomEditPresenter.MaxFormFeatures + 3; i++) { p.AddFeature(); }
        Assert.Equal(RoomEditPresenter.MaxFormFeatures, p.Features.Count);
    }

    [Fact]
    public async Task MoveFeature_UpAndDown_SwapNeighbours_AndIgnoreTheEnds()
    {
        var (p, core) = Make("t.hall", WithFeatures());
        await p.LoadAsync();
        p.MoveFeatureDown(0);
        Assert.Equal(new[] { "bench", "fountain" }, p.Features.Select(f => f.Short).ToArray());
        p.MoveFeatureDown(1); // last row: nothing
        p.MoveFeatureUp(0);   // first row: nothing
        Assert.Equal(new[] { "bench", "fountain" }, p.Features.Select(f => f.Short).ToArray());
        p.MoveFeatureUp(1);
        Assert.Equal(new[] { "fountain", "bench" }, p.Features.Select(f => f.Short).ToArray());
        Assert.Empty(core.RoomUpdates);
    }

    [Fact]
    public async Task Save_SendsTheFeatureList_InOrder_WithFeaturesPresent_InOneUpdate()
    {
        var (p, core) = Make("t.hall", WithFeatures());
        p.Short = "x"; p.Long = "y"; p.Area = "t";
        p.Features = new List<FeatureInput>
        {
            new() { Short = " bench ", Long = " A bench. ", Handles = "bench,  seat\tpew", Adjectives = "", Plurals = " , " },
            new() { Short = "fountain", Long = "Wet.", RoomLine = "", Handles = "fountain" },
        };
        await p.SaveAsync();
        var sent = Assert.Single(core.RoomUpdates);
        Assert.True(sent.FeaturesPresent);
        Assert.Equal(new[] { "bench", "fountain" }, sent.Features.Select(f => f.Short).ToArray());
        Assert.Equal("A bench.", sent.Features[0].Long);
        Assert.Equal(new[] { "bench", "seat", "pew" }, sent.Features[0].Handles.ToArray());
        Assert.Empty(sent.Features[0].Plurals);
        Assert.Equal("x", sent.ShortDescription); // other room fields travel in the same call
    }

    [Fact]
    public async Task Save_WithNoFeatureRows_SendsAnEmptyList_ThatRemovesThem()
    {
        var (p, core) = Make("t.hall", WithFeatures());
        await p.LoadAsync();
        p.Features = new List<FeatureInput>();
        await p.SaveAsync();
        Assert.True(Assert.Single(core.RoomUpdates).FeaturesPresent);
        Assert.Empty(core.Rooms["t.hall"].Features);
    }

    [Fact]
    public async Task Save_MoreFeatureRowsThanTheLimit_AreCut()
    {
        var (p, core) = Make("t.hall", new FakeRoomClient().AddRoom("t.hall"));
        p.Features = Enumerable.Range(0, RoomEditPresenter.MaxFormFeatures + 5).Select(i => new FeatureInput { Short = "f" + i, Long = "l" }).ToList();
        await p.SaveAsync();
        Assert.Equal(RoomEditPresenter.MaxFormFeatures, Assert.Single(core.RoomUpdates).Features.Count);
    }

    [Fact]
    public async Task Save_RoundTrip_ReloadShowsTheEditedFeatures()
    {
        var (p, core) = Make("t.hall", WithFeatures());
        await p.LoadAsync();
        p.Features[1].Long = "A long oak bench.";
        p.AddFeature();
        p.Features[2].Short = "statue"; p.Features[2].Long = "Grey."; p.Features[2].Handles = "statue idol";
        p.MoveFeatureUp(2);
        await p.SaveAsync();
        Assert.Equal("Saved. The running game has the change now.", p.Notice);
        Assert.Equal(new[] { "fountain", "statue", "bench" }, core.Rooms["t.hall"].Features.Select(f => f.Short).ToArray());

        var (again, _) = Make("t.hall", core);
        await again.LoadAsync();
        Assert.Equal(new[] { "fountain", "statue", "bench" }, again.Features.Select(f => f.Short).ToArray());
        Assert.Equal("statue, idol", again.Features[1].Handles);
        Assert.Equal("A long oak bench.", again.Features[2].Long);
    }

    [Fact]
    public async Task Save_InvalidFeatures_ShowEachCoreErrorWithTheFeatureNumber_AndKeepTheInput()
    {
        var core = WithFeatures();
        core.RoomEditResult = AdminResult.Invalid;
        core.RoomEditErrors.Add(new FieldError { Field = "Features[1].Long", Message = "Long description is required." });
        core.RoomEditErrors.Add(new FieldError { Field = "Features", Message = "Two features use the same short description." });
        core.RoomEditErrors.Add(new FieldError { Field = "Features[0].Handles", Message = "Handle may not contain control characters." });
        var (p, _) = Make("t.hall", core);
        p.Short = "x"; p.Long = "y";
        p.Features = new List<FeatureInput> { new() { Short = "a", Long = "l", Handles = "bad" }, new() { Short = "a" } };
        Assert.Equal(RoomEditOutcome.Problem, await p.SaveAsync());
        Assert.Equal(new[]
        {
            "Feature 2: Long description is required.",
            "Two features use the same short description.",
            "Feature 1: Handle may not contain control characters.",
        }, p.Problems.ToArray());
        Assert.Equal(2, p.Features.Count); // the user's rows stay in the form
        Assert.Equal("a", p.Features[1].Short);
    }

    [Fact]
    public void RoomUrl_EscapesTheKey_SoItCannotBreakOutOfTheLink()
    {
        Assert.Equal("/creator/rooms/t.hall", WebRoutes.RoomEdit("t.hall"));
        Assert.DoesNotContain("\"", WebRoutes.RoomEdit("a\"b<c>"));
        Assert.DoesNotContain("<", WebRoutes.RoomEdit("a\"b<c>"));
    }
}
