using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The style guide page (specs/WEB.md "Style guide page"): every named element of the artwork is rendered with its name, names are unique, the page is admin only,
// the menu item is for admins only, and the page reads nothing from core.
public class StyleGuidePageTests
{
    // The names of specs/STYLE_GUIDE.md "Names", in page order. The page is the one place a new name is added; this list and that table must agree (see TheStyleGuideDocument...).
    internal static readonly string[] Names =
    {
        "Stone header", "Section bar", "Section arrow", "Section plus", "Quiet entries", "Pinned Save bar",
        "Panel", "Panel border", "Panel corner", "Panel edge", "Panel fill",
        "Long teal button", "Cream button (gold)", "Teal button (gold)", "Cream button (bronze)", "Teal button (silver)", "Danger button",
        "Text input", "Select", "Checkbox",
        "Notice", "Confirm dialog",
        "Badge", "Link", "Progress bar", "Drawer menu",
    };

    private static readonly string[] Groups = { "Header and bars", "Panels", "Buttons", "Form controls", "Messages", "Other" };

    private static async Task<string> Render(AccountRole role = AccountRole.Admin)
    {
        // An empty FakeCore: the page takes no client, and nothing here is registered that it could call.
        await using var page = await Harness.Page<StyleGuide>.OpenAsync(new FakeCore(), role: role);
        return await page.Html();
    }

    [Fact]
    public async Task EveryNamedElement_IsRendered_WithItsNameInBold_AndADescription_AndTheNamesAreUnique()
    {
        var html = await Render();
        var entries = Regex.Matches(html, @"<li class=""mud-sg-entry"" id=""(?<id>[^""]+)"">.*?<strong class=""mud-sg-name"">(?<name>[^<]+)</strong>\s*<p class=""mud-sg-where"">(?<where>[^<]+)</p>", RegexOptions.Singleline)
            .Select(m => (Id: m.Groups["id"].Value, Name: System.Net.WebUtility.HtmlDecode(m.Groups["name"].Value), Where: m.Groups["where"].Value)).ToList();
        Assert.Equal(Names, entries.Select(e => e.Name).ToArray());
        Assert.Equal(entries.Count, entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct().Count());
        Assert.All(entries, e => Assert.True(e.Where.Length > 20, e.Name + " has no description"));
        Assert.Equal(Names.Length, Regex.Matches(html, "<li class=\"mud-sg-entry\"").Count);
    }

    [Fact]
    public async Task TheGroups_AreCollapsibleSections_ArrowAtTheLeft_InTheOrderOfTheCard_AllOpen()
    {
        var html = await Render();
        var titles = Regex.Matches(html, @"<details class=""mud-section mud-collapse""[^>]*id=""sg-group-[a-z]+""[^>]*open[^>]*>\s*<summary><h2>([^<]+)</h2></summary>").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(Groups, titles);
        Assert.Contains("<PageTitle>Style guide - Planar Realms</PageTitle>", File.ReadAllText(Path.Combine(Root(), "MUD.Web", "Components", "Pages", "StyleGuide.razor")));   // the harness has no head outlet
        Assert.Contains("<h1>Style guide</h1>", html);
    }

    [Fact]
    public async Task EachGroupHoldsTheEntriesOfTheCard()
    {
        var html = await Render();
        var expected = new Dictionary<string, string[]>
        {
            ["Header and bars"] = new[] { "Stone header", "Section bar", "Section arrow", "Section plus", "Quiet entries", "Pinned Save bar" },
            ["Panels"] = new[] { "Panel", "Panel border", "Panel corner", "Panel edge", "Panel fill" },
            ["Buttons"] = new[] { "Long teal button", "Cream button (gold)", "Teal button (gold)", "Cream button (bronze)", "Teal button (silver)", "Danger button" },
            ["Form controls"] = new[] { "Text input", "Select", "Checkbox" },
            ["Messages"] = new[] { "Notice", "Confirm dialog" },
            ["Other"] = new[] { "Badge", "Link", "Progress bar", "Drawer menu" },
        };
        foreach (var (group, names) in expected)
        {
            var section = Regex.Match(html, @"<details[^>]*id=""sg-group-[a-z]+""[^>]*>\s*<summary><h2>" + Regex.Escape(group) + @"</h2></summary>.*?</ul>\s*</div>\s*</details>", RegexOptions.Singleline).Value;
            var found = Regex.Matches(section, @"<strong class=""mud-sg-name"">([^<]+)</strong>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
            Assert.Equal(names, found);
        }
    }

    [Fact]
    public async Task TheElementsShowTheirStates_AndTheArtworkIsRenderedByTheSitesOwnClasses()
    {
        var html = await Render();
        // Buttons: normal, hover, pressed, disabled for each of the six kinds.
        Assert.Equal(6, Regex.Matches(html, @"<figcaption>normal</figcaption>").Count);
        Assert.Equal(6, Regex.Matches(html, @"<figcaption>hover</figcaption>").Count);
        Assert.Equal(6, Regex.Matches(html, @"<figcaption>pressed</figcaption>").Count);
        Assert.Equal(6, Regex.Matches(html, @"<figcaption>disabled</figcaption>").Count);
        foreach (var css in new[] { "mud-btn mud-btn-primary mud-btn-block", "mud-btn mud-btn-bronze", "mud-btn mud-btn-silver", "mud-btn mud-btn-danger", "mud-btn mud-btn-primary" })
        {
            Assert.Matches(@"<button type=""button"" class=""" + css + @"""[^>]*>", html);
        }
        // The live controls do nothing: no form, no submit button, no link that leaves the page.
        Assert.DoesNotContain("<form", html);
        Assert.DoesNotContain("type=\"submit\"", html);
        Assert.DoesNotMatch(@"<a [^>]*href=""(?!#"")", html.Replace(WebRoutes.StyleGuide, string.Empty).Replace("href=\"#\"", string.Empty).Replace("href=\"/\"", string.Empty));
        // Section bar open and closed, the arrow down and rotated right, the panel short and tall, the notices in all three kinds, the three bar levels.
        Assert.Matches(@"<details class=""mud-collapse mud-sg-bar""><summary>", html);
        Assert.Matches(@"<details class=""mud-collapse mud-sg-bar"" open><summary>", html);
        Assert.Contains("mud-sg-arrow mud-sg-arrow-right", html);
        Assert.Contains("mud-panel mud-sg-panel-short", html);
        Assert.Contains("mud-panel mud-sg-panel-tall", html);
        Assert.Contains("class=\"mud-ok\"", html); Assert.Contains("class=\"mud-link-warn\"", html); Assert.Contains("class=\"mud-error\"", html);
        Assert.Contains("mud-usage-ok", html); Assert.Contains("mud-usage-warn", html); Assert.Contains("mud-usage-high", html);
        Assert.Contains("class=\"mud-sg-corner mud-sg-corner-tl\"", html); Assert.Contains("mud-sg-corner-br", html);
        Assert.Contains("mud-sg-edge-top", html); Assert.Contains("mud-sg-edge-right", html);
        Assert.Contains("role=\"alertdialog\"", html);
        Assert.Contains("mud-badge-ok", html); Assert.Contains("mud-badge-warn", html); Assert.Contains("mud-badge-bad", html);
        Assert.Contains("<input type=\"checkbox\" disabled", html);
        // The drawer sample lists the real admin menu, the style guide link marked as the current page.
        Assert.Matches(@"class=""active""[^>]*>Style guide</a>", html);
    }

    [Fact]
    public async Task ThePage_ReadsNothingFromCore_AndHasNoScript()
    {
        // An empty provider: the page, the entries and the dialog sample resolve with no core client registered, so none can be called.
        var html = await Render();
        Assert.DoesNotContain("<script", html);
        var src = File.ReadAllText(Path.Combine(Root(), "MUD.Web", "Components", "Pages", "StyleGuide.razor"));
        Assert.DoesNotMatch(@"@inject\s+I\w*Client", src);
        Assert.Equal(1, Regex.Matches(src, "@inject").Count);   // AssetVersions, for the logo in the Stone header sample
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MUD.sln"))) { dir = dir.Parent; }
        return dir!.FullName;
    }

    [Fact]
    public void TheStyleGuideDocument_ListsExactlyTheNamesOfThePage()
    {
        var doc = File.ReadAllText(Path.Combine(Root(), "specs", "STYLE_GUIDE.md"));
        var start = doc.IndexOf("## Names (", StringComparison.Ordinal);
        Assert.True(start >= 0, "STYLE_GUIDE.md has no Names section");
        var table = doc.Substring(start);
        var next = table.IndexOf("\n## ", 5, StringComparison.Ordinal);
        if (next > 0) { table = table.Substring(0, next); }
        var documented = Regex.Matches(table, @"^\| \*\*([^*]+)\*\* \|", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(Names.OrderBy(n => n, StringComparer.Ordinal), documented.OrderBy(n => n, StringComparer.Ordinal));
    }

    // ---- route, policy, menu

    private static async Task<PolicyAuthorizationResult> Evaluate(AccountRole role)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(WebPolicies.Configure);
        var sp = services.BuildServiceProvider();
        var policy = await sp.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(typeof(StyleGuide).GetCustomAttribute<AuthorizeAttribute>()!.Policy!);
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Someone"), new Claim(ClaimTypes.Role, role.ToString()) }, "test"));
        var ctx = new DefaultHttpContext { User = user };
        return await new PolicyEvaluator(sp.GetRequiredService<IAuthorizationService>()).AuthorizeAsync(policy!, AuthenticateResult.Success(new AuthenticationTicket(user, "test")), ctx, null);
    }

    [Fact]
    public async Task ThePage_IsAdminOnly_AtTheStyleGuideRoute_CreatorAndPlayerAreRefused()
    {
        Assert.Equal(WebPolicies.AdminOnly, typeof(StyleGuide).GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("/admin/style-guide", typeof(StyleGuide).GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("/admin/style-guide", WebRoutes.StyleGuide);
        Assert.True((await Evaluate(AccountRole.Admin)).Succeeded);
        var creator = await Evaluate(AccountRole.Creator);
        Assert.False(creator.Succeeded); Assert.True(creator.Forbidden);
        var player = await Evaluate(AccountRole.Player);
        Assert.False(player.Succeeded); Assert.True(player.Forbidden);
    }

    [Fact]
    public void TheMenuItem_IsInTheAdminSection_AlphabeticalWithPlayersUpdateAndUsage_ForAdminsOnly()
    {
        var admin = NavMenu.SectionsFor(true, true).Single(s => s.Id == "admin");
        Assert.Equal(new[] { "Players", "Style guide", "Update", "Usage" }, admin.Items.Select(i => i.Label).ToArray());
        Assert.Equal(WebRoutes.StyleGuide, admin.Items.Single(i => i.Label == "Style guide").Href);
        Assert.DoesNotContain(NavMenu.SectionsFor(true, false).SelectMany(s => s.Items), i => i.Label == "Style guide");   // a creator
        Assert.DoesNotContain(NavMenu.SectionsFor(false, false).SelectMany(s => s.Items), i => i.Label == "Style guide");  // a player
    }
}
