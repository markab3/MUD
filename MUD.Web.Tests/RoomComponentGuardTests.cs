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

// Component-level guards (source and reflection; there is no bUnit, see the PR notes).
public class RoomComponentGuardTests
{
    private static string Read(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, relative.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static Type Component(string name) =>
        typeof(ISessionClient).Assembly.GetTypes().Single(t => t.FullName == "MUD.Web.Components.Pages." + name);

    [Theory]
    [InlineData("Creator", "/creator")]
    [InlineData("CreatorMap", "/creator/world")]
    [InlineData("RoomEdit", "/creator/rooms/{Key}")]
    public void TheRoomPages_RequireTheCreatorOrAdminPolicy_OnTheirRoutes(string name, string route)
    {
        var type = Component(name);
        Assert.Equal(WebPolicies.CreatorOrAdmin, type.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal(route, type.GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public void TheCreatorPage_IsNamedCreateRoom_AndKeepsItsUrl()
    {
        var src = Read("MUD.Web/Components/Pages/Creator.razor");
        Assert.Contains("<PageTitle>Create room - Planar Realms</PageTitle>", src);
        Assert.Contains("<h1>Create room</h1>", src);
        Assert.DoesNotContain("<h1>Creator</h1>", src);
        Assert.Equal("/creator", WebRoutes.Creator);
    }

    [Fact]
    public void RouteConstants_MatchThePageRoutes()
    {
        Assert.Equal(WebRoutes.Creator, Component("Creator").GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(WebRoutes.World, Component("CreatorMap").GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(WebRoutes.RoomEdit("{Key}").Replace("%7BKey%7D", "{Key}"), Component("RoomEdit").GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public void TheRoomKey_ComesOnlyFromTheRoute()
    {
        var key = Component("RoomEdit").GetProperty("Key")!;
        Assert.NotNull(key.GetCustomAttribute<ParameterAttribute>());
        Assert.Null(key.GetCustomAttribute<SupplyParameterFromQueryAttribute>());
        var src = Read("MUD.Web/Components/Pages/RoomEdit.razor");
        Assert.DoesNotContain("p.Key =", src);
        Assert.DoesNotContain("Rev", src.Replace("Revalid", string.Empty));
        Assert.DoesNotContain("Conflict", src);
    }

    [Fact]
    public void RoomEdit_AsksBeforeRegen_WithTheFixedWarning_AndHasNoScriptOrCdn()
    {
        var src = Read("MUD.Web/Components/Pages/RoomEdit.razor");
        Assert.Contains("Messages.RegenWarning", src);
        Assert.Contains("AskRegen", src);
        Assert.Contains("ConfirmRegenAsync", src);
        Assert.DoesNotContain("<script", src);
        Assert.DoesNotContain("http", src);
        Assert.DoesNotContain("MarkupString", src);
        foreach (var f in new[] { "Creator", "CreatorMap" }) { Assert.DoesNotContain("MarkupString", Read("MUD.Web/Components/Pages/" + f + ".razor")); }
        Assert.DoesNotContain("MarkupString", Read("MUD.Web/Components/Shared/RoomMap.razor"));
        Assert.DoesNotContain("MarkupString", Read("MUD.Web/Components/Shared/ExitRows.razor"));
    }

    [Fact]
    public void RoomEdit_HasTheFormatNote_AndFeaturesComeAfterExits()
    {
        var src = Read("MUD.Web/Components/Pages/RoomEdit.razor");
        Assert.Contains("separate words with commas or spaces", src);
        Assert.True(src.IndexOf(">Exits</h2>", StringComparison.Ordinal) < src.IndexOf(">Features</h2>", StringComparison.Ordinal));
        Assert.Contains("<textarea id=\"re-f@(index)-long\"", src);
        Assert.DoesNotContain("-detail", src);
        Assert.Contains("Look text (shown when a player looks at it)", src);
    }

    [Fact]
    public void AnOldSavedDraftThatStillHasDetail_IsReadAndTheDetailIsIgnored()
    {
        // Drafts are plain JSON in the browser; one saved before detail was merged into long carries a "Detail" property.
        var old = "{\"Short\":\"a hall\",\"Long\":\"A hall.\",\"Features\":[{\"Short\":\"table\",\"Long\":\"Look text.\",\"RoomLine\":\"r\",\"Detail\":\"old detail\",\"Handles\":\"table\"}]}";
        var draft = System.Text.Json.JsonSerializer.Deserialize<RoomEditDraft>(old);
        Assert.NotNull(draft);
        var feature = Assert.Single(draft!.Features);
        Assert.Equal("Look text.", feature.Long);
        Assert.Equal("table", feature.Handles);
        Assert.DoesNotContain("old detail", System.Text.Json.JsonSerializer.Serialize(draft));
    }

    [Fact]
    public void RoomEdit_DeleteMoveAndRegen_AreSeparateFromTheSaveForm()
    {
        var src = Read("MUD.Web/Components/Pages/RoomEdit.razor");
        var formEnd = src.IndexOf("</form>", StringComparison.Ordinal);
        Assert.True(src.IndexOf("DeleteAsync", formEnd, StringComparison.Ordinal) > formEnd);
        Assert.True(src.IndexOf("MoveAsync", formEnd, StringComparison.Ordinal) > formEnd);
        Assert.True(src.IndexOf("AskRegen", formEnd, StringComparison.Ordinal) > formEnd);
    }

    [Fact]
    public void Drafts_AreNeverKeptForPasswords_AndTheStoreKeyIsPerUserAndRoute()
    {
        Assert.Equal("draft:Bob:/creator/rooms/t.hall", DraftStore.KeyFor("Bob", WebRoutes.RoomEdit("t.hall")));
        foreach (var f in new[] { "Creator", "RoomEdit" }) { Assert.DoesNotContain("password", Read("MUD.Web/Components/Pages/" + f + ".razor"), StringComparison.OrdinalIgnoreCase); }
    }

    [Fact]
    public void Notices_AreShownOnce()
    {
        var n = new NoticeService();
        n.Set("Room moved.");
        Assert.Equal("Room moved.", n.Take());
        Assert.Null(n.Take());
    }

    [Fact]
    public void TheMessages_ArePinned()
    {
        Assert.Equal("A room with that key already exists.", Messages.RoomKeyExists);
        Assert.Equal("The room could not be created. Please try again later.", Messages.RoomCreateFailed);
        Assert.Equal("You are not allowed to create rooms.", Messages.RoomCreateForbidden);
        Assert.Equal("The game is not reachable right now. Please try again later.", Messages.Unavailable);
        Assert.Equal("The game is not reachable right now. Please try again later.", Messages.Unavailable);
        Assert.Equal("That room no longer exists.", Messages.RoomNotFound);
        Assert.Equal("The room could not be saved. Please try again later.", Messages.RoomSaveFailed);
        Assert.Equal("The change could not be recorded, so nothing was saved. Please try again later.", Messages.RoomAuditFailed);
        Assert.Equal("A room with that key already exists.", Messages.RoomKeyExists);
        Assert.Equal("You are not allowed to edit rooms.", Messages.RoomForbidden);
        Assert.Equal("The game is not reachable right now. Please try again later.", Messages.Unavailable);
        Assert.Equal("Regen replaces the description of this room, ALL features (including ones you added by hand) and properties with new generator output. Your hand edits to them are lost. Exits and occupants stay. Continue?", Messages.RegenWarning);
        Assert.Equal("This room was not made by a generator, so it cannot be regenerated or updated.", Messages.RoomNotGenerated);
        Assert.Equal("The terrain library is not available right now. Nothing was changed.", Messages.LibraryUnavailable);
        Assert.Equal("The room could not be regenerated. Please try again later.", Messages.RegenFailed);
        Assert.Equal("The room could not be updated. Please try again later.", Messages.UpdateFailed);
        Assert.Equal(32, RoomEditPresenter.MaxFormExits);
        Assert.Equal(64, RoomEditPresenter.MaxFormFeatures);
    }
}
