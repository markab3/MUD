using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

public class PlayerRulesTests
{
    [Theory]
    [InlineData(AccountRole.Player, AccountRole.Player, false)]
    [InlineData(AccountRole.Player, AccountRole.Creator, false)]
    [InlineData(AccountRole.Creator, AccountRole.Player, false)]
    [InlineData(AccountRole.Creator, AccountRole.Creator, false)]
    [InlineData(AccountRole.Creator, AccountRole.Admin, false)]
    [InlineData(AccountRole.Admin, AccountRole.Player, true)]
    [InlineData(AccountRole.Admin, AccountRole.Creator, true)]
    [InlineData(AccountRole.Admin, AccountRole.Admin, true)]
    public void CanEdit_OnlyAnAdminEdits_AnyPlayerIncludingAdmins(AccountRole editor, AccountRole target, bool expected) =>
        Assert.Equal(expected, PlayerRules.CanEdit(editor, target));

    [Theory]
    [InlineData(AccountRole.Creator, AccountRole.Player, AccountRole.Creator, false)]   // only Admin grants
    [InlineData(AccountRole.Admin, AccountRole.Player, AccountRole.Creator, true)]
    [InlineData(AccountRole.Admin, AccountRole.Creator, AccountRole.Player, true)]
    [InlineData(AccountRole.Admin, AccountRole.Player, AccountRole.Admin, true)]         // not above own role
    [InlineData(AccountRole.Admin, AccountRole.Admin, AccountRole.Player, true)]         // an Admin edits an Admin (last-Admin guard is core's)
    public void CanSetRole(AccountRole editor, AccountRole target, AccountRole to, bool expected) =>
        Assert.Equal(expected, PlayerRules.CanSetRole(editor, target, to));

    [Fact]
    public void CannotGrantARoleAboveYourOwn()
    {
        Assert.False(PlayerRules.CanSetRole(AccountRole.Creator, AccountRole.Player, AccountRole.Admin));
    }

    [Theory]
    [InlineData(AccountRole.Creator, AccountRole.Player, false)]
    [InlineData(AccountRole.Admin, AccountRole.Player, true)]
    [InlineData(AccountRole.Admin, AccountRole.Creator, true)]
    [InlineData(AccountRole.Admin, AccountRole.Admin, true)]
    public void OnlyAnAdminRetires_AnyPlayer(AccountRole editor, AccountRole target, bool expected) =>
        Assert.Equal(expected, PlayerRules.CanSetRetired(editor, target));
}
