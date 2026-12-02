using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using MUD.Contracts;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// The Claude usage page (specs/WEB.md "Usage page"): presenter, chart geometry, rendered markup, route, policy and menu. Over a fake client; no browser, no file.
public class UsageTestData
{
    public const double Base = 1_800_000_000;

    public static ClaudeUsageReply Reply(double session = 3, double week = 67, double ageSeconds = 120, int points = 5, UsageRange range = UsageRange.Last24Hours)
    {
        var reply = new ClaudeUsageReply { Result = AdminResult.Ok, Configured = true, LatestTs = Base, LatestAgeSeconds = ageSeconds, SampleCount = points, FirstTs = Base - 3600, LastTs = Base };
        reply.Latest.Add(new ClaudeUsageLimit { Kind = "weekly_all", Percent = week });
        reply.Latest.Add(new ClaudeUsageLimit { Kind = "session", Percent = session });
        reply.Series.Add(Series("weekly_all", points, week - 4, week));
        reply.Series.Add(Series("session", points, 1, session));
        return reply;
    }

    public static ClaudeUsageSeries Series(string kind, int points, double min, double max)
    {
        var s = new ClaudeUsageSeries { Kind = kind, Min = min, Max = max, Current = max };
        for (var i = 0; i < points; i++)
        {
            s.Points.Add(new ClaudeUsagePoint { Ts = Base - 3600 + i * (3600.0 / Math.Max(1, points - 1)), Percent = i == points - 1 ? max : min + (max - min) * i / Math.Max(1, points) });
        }
        return s;
    }
}

public class UsagePresenterTests
{
    private const string Token = "tok";

    private static UsagePresenter Presenter(FakeUsageClient client) => new(client, Token);

    [Fact]
    public async Task Load_AsksCoreWithTheToken_AndTheChosenRange()
    {
        var client = new FakeUsageClient { Reply = UsageTestData.Reply() };
        var p = Presenter(client);
        await p.LoadAsync();
        Assert.Equal((Token, UsageRange.Last24Hours), client.Calls.Single());
        await p.SetRangeAsync(UsageRange.Last30Days);
        Assert.Equal(UsageRange.Last30Days, client.Calls.Last().Range);
        Assert.Equal(UsageRange.Last30Days, p.Range);
        Assert.Equal(new[] { "24 hours", "7 days", "30 days" }, UsagePresenter.Ranges.Select(UsagePresenter.RangeLabel).ToArray());
    }

    [Fact]
    public async Task Rows_AreLabelled_SessionThenWeekThenOthersByKey_WithTheRawKeyForUnknownKinds()
    {
        var reply = UsageTestData.Reply();
        reply.Latest.Add(new ClaudeUsageLimit { Kind = "weekly_opus", Percent = 12.5 });
        reply.Latest.Add(new ClaudeUsageLimit { Kind = "aaa_other", Percent = 1 });
        var client = new FakeUsageClient { Reply = reply };
        var p = Presenter(client);
        await p.LoadAsync();
        Assert.Equal(new[] { "Session (5 hours)", "Week (all models)", "aaa_other", "weekly_opus" }, p.Rows.Select(r => r.Label).ToArray());
        Assert.Equal("3%", p.Rows[0].Number);
        Assert.Equal("12.5%", p.Rows[3].Number);
    }

    [Theory]
    [InlineData(0, UsageLevel.Ok)]
    [InlineData(69.9, UsageLevel.Ok)]
    [InlineData(70, UsageLevel.Warn)]
    [InlineData(84.9, UsageLevel.Warn)]
    [InlineData(85, UsageLevel.High)]
    [InlineData(100, UsageLevel.High)]
    [InlineData(120, UsageLevel.High)]
    public void TheBarColour_ChangesAt70And85(double percent, UsageLevel level) => Assert.Equal(level, UsagePresenter.LevelOf(percent));

    [Fact]
    public async Task AValueOver100_ShowsAsItIs_AndTheBarIsFullNotLonger()
    {
        var client = new FakeUsageClient { Reply = UsageTestData.Reply(session: 103.5) };
        var p = Presenter(client);
        await p.LoadAsync();
        var row = p.Rows.Single(r => r.Kind == "session");
        Assert.Equal("103.5%", row.Number);
        Assert.Equal(100, row.BarPercent);
        Assert.Equal(UsageLevel.High, row.Level);
    }

    [Theory]
    [InlineData(10, "updated just now")]
    [InlineData(120, "updated 2 min ago")]
    [InlineData(3 * 3600, "updated 3 h ago")]
    [InlineData(3 * 86400, "updated 3 days ago")]
    public void TheAge_IsInWords(double seconds, string text) => Assert.Equal(text, UsagePresenter.AgeText(seconds));

    [Theory]
    [InlineData(900, false)]
    [InlineData(901, true)]
    [InlineData(3600, true)]
    public async Task TheStaleNotice_AppearsOnlyWhenTheNewestSampleIsOlderThan15Minutes(double age, bool stale)
    {
        var client = new FakeUsageClient { Reply = UsageTestData.Reply(ageSeconds: age) };
        var p = Presenter(client);
        await p.LoadAsync();
        if (stale) { Assert.Equal("No fresh sample for " + (int)(age / 60) + " minutes: the usage cron job may have stopped.", p.StaleNotice); }
        else { Assert.Null(p.StaleNotice); }
    }

    [Fact]
    public async Task NotConfigured_AndNoSamples_AreOwnStates()
    {
        var client = new FakeUsageClient { Reply = new ClaudeUsageReply { Result = AdminResult.Ok, Configured = false } };
        var p = Presenter(client);
        await p.LoadAsync();
        Assert.True(p.NotConfigured);
        Assert.Empty(p.Rows);
        Assert.Empty(p.Charts);
        client.Reply = new ClaudeUsageReply { Result = AdminResult.Ok, Configured = true };
        await p.LoadAsync();
        Assert.False(p.NotConfigured);
        Assert.False(p.HasSamples);
        Assert.Null(p.StaleNotice);
    }

    [Fact]
    public async Task CoreUnavailableRefusedOrFailed_SetsAnError_AndKeepsTheLastGoodAnswer()
    {
        var client = new FakeUsageClient { Reply = UsageTestData.Reply() };
        var p = Presenter(client);
        await p.LoadAsync();
        Assert.Null(p.Error);
        client.Unavailable = true;
        await p.LoadAsync();
        Assert.Equal(UsagePresenter.UnavailableError, p.Error);
        Assert.Equal(2, p.Rows.Count);
        client.Unavailable = false; client.RefuseCalls = true;
        await p.LoadAsync();
        Assert.Equal(UsagePresenter.ForbiddenError, p.Error);
        client.RefuseCalls = false; client.Reply = new ClaudeUsageReply { Result = AdminResult.Failed, Message = "x" };
        await p.LoadAsync();
        Assert.Equal(UsagePresenter.FailedError, p.Error);
        Assert.Equal(2, p.Rows.Count);
        client.Reply = UsageTestData.Reply();
        await p.LoadAsync();
        Assert.Null(p.Error);
    }

    [Fact]
    public async Task Unavailable_BeforeTheFirstAnswer_LeavesTheStateEmpty_NotThrowing()
    {
        var p = Presenter(new FakeUsageClient { Unavailable = true });
        await p.LoadAsync();
        Assert.False(p.Loaded);
        Assert.Equal(UsagePresenter.UnavailableError, p.Error);
    }
}

public class UsageChartTests
{
    private static UsageChart Chart(int points = 5, double min = 3, double max = 82, UsageRange range = UsageRange.Last24Hours) =>
        new(UsageTestData.Series("session", points, min, max), "Session (5 hours)", range);

    [Fact]
    public void ThePolyline_HasOnePairPerPoint_InsideTheViewBox()
    {
        var pairs = Chart(7).Points.Split(' ').Select(p => p.Split(',').Select(double.Parse).ToArray()).ToArray();
        Assert.Equal(7, pairs.Length);
        Assert.All(pairs, p => { Assert.InRange(p[0], UsageChart.Left, UsageChart.Width - UsageChart.Right); Assert.InRange(p[1], UsageChart.Top, UsageChart.Height - UsageChart.Bottom); });
        Assert.True(pairs[0][0] < pairs[6][0]);
    }

    [Fact]
    public void Y_RunsFrom0AtTheBottomTo100AtTheTop_AndAValueOver100IsDrawnAtTheTop()
    {
        Assert.Equal(UsageChart.Height - UsageChart.Bottom, UsageChart.YOf(0));
        Assert.Equal(UsageChart.Top, UsageChart.YOf(100));
        Assert.Equal(UsageChart.Top, UsageChart.YOf(130));
        Assert.True(UsageChart.YOf(85) < UsageChart.YOf(75));
    }

    [Fact]
    public void TheSummary_AndTheAriaLabel_CarryTheNumbers()
    {
        var chart = Chart();
        Assert.Equal("min 3%, max 82%, now 82%", chart.Summary);
        Assert.Contains("min 3%, max 82%", chart.AriaLabel);
        Assert.StartsWith("Session (5 hours) over the last 24 hours", chart.AriaLabel);
    }

    [Fact]
    public void TheXAxis_HasFourTicks_FirstStartLastEnd_AndTheTextFitsTheRange()
    {
        var day = Chart().XTicks;
        Assert.Equal(4, day.Count);
        Assert.Equal("start", day[0].Anchor); Assert.Equal("end", day[3].Anchor);
        Assert.Matches(@"^\d\d:\d\d$", day[1].Text);
        Assert.Matches(@"^\d{1,2} [A-Z][a-z]{2}$", Chart(range: UsageRange.Last7Days).XTicks[1].Text);
        Assert.Empty(new UsageChart(new ClaudeUsageSeries { Kind = "session" }, "x", UsageRange.Last24Hours).XTicks);
    }

    [Fact]
    public void TheHiddenTable_HasAtMost24Rows_TheNewestIncluded()
    {
        Assert.Equal(5, Chart(5).TableRows.Count);
        var big = Chart(200);
        Assert.Equal(24, big.TableRows.Count);
        Assert.Equal("82%", big.TableRows[^1].Percent);
    }

    [Fact]
    public void ASinglePoint_DrawsADotAndNoDivisionByZero()
    {
        var chart = Chart(1);
        Assert.Single(chart.Points.Split(' '));
        Assert.NotNull(chart.LastPoint);
        Assert.Equal(4, chart.XTicks.Count);
    }
}

public class UsagePageMarkupTests
{
    private static Type Page() => typeof(ISessionClient).Assembly.GetTypes().Single(t => t.FullName == "MUD.Web.Components.Pages.Usage");

    private static FakeCore Core(ClaudeUsageReply? reply = null) => new() { Usage = { Reply = reply ?? UsageTestData.Reply() } };

    [Fact]
    public void ThePage_IsAdminOnly_AtTheUsageRoute_AndTheMenuLinksIt()
    {
        Assert.Equal(WebPolicies.AdminOnly, Page().GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal("/admin/usage", Page().GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(WebRoutes.Usage, "/admin/usage");
        var admin = NavMenu.SectionsFor(true, true).Single(s => s.Id == "admin");
        Assert.Equal(new[] { "Players", "Style guide", "Update", "Usage" }, admin.Items.Select(i => i.Label).ToArray());
        Assert.Equal(WebRoutes.Usage, admin.Items.Single(i => i.Label == "Usage").Href);
        Assert.DoesNotContain(NavMenu.SectionsFor(true, false).SelectMany(s => s.Items), i => i.Label == "Usage");
        Assert.DoesNotContain(NavMenu.SectionsFor(false, false).SelectMany(s => s.Items), i => i.Label == "Usage");
    }

    [Fact]
    public async Task TheAdminPage_ShowsNowRowsWithBars_TheHint_AndTheSections()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("<h1>Claude usage</h1>", html);
        Assert.Matches(@"<details[^>]*id=""us-sec-now""[^>]*\bopen\b", html);
        Assert.Matches(@"<details[^>]*id=""us-sec-history""[^>]*\bopen\b", html);
        Assert.DoesNotMatch(@"<details[^>]*id=""us-sec-about""[^>]*\bopen\b", html);
        Assert.Contains("Session (5 hours)", html);
        Assert.Contains("Week (all models)", html);
        Assert.Contains("updated 2 min ago", html);
        Assert.Contains("New work is held at 85%.", html);
        Assert.Contains("width: 67%", html);
        Assert.DoesNotContain("us-stale", html);
        Assert.Equal(3, Regex.Matches(html, @"<summary><h2>").Count);   // arrow is the shared .mud-collapse rule: at the left, on the label line
    }

    [Fact]
    public async Task TheBarsCarryTheirLevel_AndAStaleSampleShowsTheNotice()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(UsageTestData.Reply(session: 90, week: 75, ageSeconds: 1800)), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Matches(@"mud-usage-high[^>]*role=""progressbar""[^>]*aria-label=""Session \(5 hours\)""", html);
        Assert.Matches(@"mud-usage-warn[^>]*role=""progressbar""[^>]*aria-label=""Week \(all models\)""", html);
        Assert.Contains("No fresh sample for 30 minutes: the usage cron job may have stopped.", html);
    }

    [Fact]
    public async Task EachChart_IsAnInlineSvg_WithViewBoxRoleImgAriaLabel_Gridlines_TheDashed85Line_Ticks_AndOnePolylinePoint_PerPoint()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(UsageTestData.Reply(session: 82, week: 67, points: 6)), role: AccountRole.Admin);
        var html = await page.Html();
        var chart = Regex.Match(html, @"<section class=""mud-usage-chart"" id=""us-chart-session"".*?</section>", RegexOptions.Singleline).Value;
        Assert.Contains("viewBox=\"0 0 360 200\"", chart);
        Assert.Contains("role=\"img\"", chart);
        Assert.Matches(@"aria-label=""Session \(5 hours\) over the last 24 hours: min 1%, max 82%, now 82%""", chart);
        Assert.Equal(6, Regex.Match(chart, @"<polyline[^>]* points=""([^""]*)""").Groups[1].Value.Split(' ').Length);
        Assert.Equal(1, Regex.Matches(chart, @"<polyline").Count);
        Assert.Contains(">25%<", chart); Assert.Contains(">50%<", chart); Assert.Contains(">75%<", chart);
        Assert.Matches(@"class=""mud-usage-hold""[^>]*stroke-dasharray=""4 3""", chart);
        var tickTexts = Regex.Matches(chart, @"text-anchor=""(start|middle|end)"">(\d\d:\d\d)</text>");
        Assert.Equal(4, tickTexts.Count);
        Assert.Contains("min 1%, max 82%, now 82%", Regex.Match(chart, @"id=""us-summary-session"">[^<]*").Value);
        Assert.Equal(6, Regex.Matches(Regex.Match(chart, @"<tbody>.*</tbody>", RegexOptions.Singleline).Value, "<tr>").Count);
        Assert.Contains("class=\"mud-sr\"", chart);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public async Task TheHiddenTable_HasAtMost24Rows_ForAFullSeries()
    {
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(UsageTestData.Reply(points: 200)), role: AccountRole.Admin);
        var html = await page.Html();
        var table = Regex.Match(html, @"id=""us-table-session"".*?</table>", RegexOptions.Singleline).Value;
        Assert.Equal(24, Regex.Matches(table, "<tr><td>").Count);
    }

    [Fact]
    public async Task TheRangeButtons_AreThree_PressedStateShowsTheRange_AndAClickAsksCoreForIt()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains(">24 hours</button>", html); Assert.Contains(">7 days</button>", html); Assert.Contains(">30 days</button>", html);
        Assert.Matches(@"id=""us-range-24h""[^>]*aria-pressed=""true""", html);
        Assert.Matches(@"id=""us-range-7d""[^>]*aria-pressed=""false""", html);
        await page.Invoke("SetRangeAsync", UsageRange.Last7Days);
        Assert.Equal(UsageRange.Last7Days, core.Usage.Calls.Last().Range);
        Assert.Matches(@"id=""us-range-7d""[^>]*aria-pressed=""true""", await page.Html());
        Assert.Contains("over the last 7 days", await page.Html());
    }

    [Fact]
    public async Task Refresh_IsAFullWidthButton_AndAsksCoreAgain()
    {
        var core = Core();
        await using var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(core, role: AccountRole.Admin);
        var html = await page.Html();
        var tag = Regex.Matches(html, @"<button\b[^>]*>").Select(m => m.Value).Single(t => t.Contains("id=\"us-refresh\""));
        Assert.Contains("mud-btn-block", tag);
        Assert.Contains(">Refresh</button>", html);
        var before = core.Usage.Calls.Count;
        await page.Invoke("RefreshAsync");
        Assert.Equal(before + 1, core.Usage.Calls.Count);
    }

    [Fact]
    public async Task NotConfigured_AndNoSamples_ShowTheirSentences()
    {
        await using (var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(new ClaudeUsageReply { Result = AdminResult.Ok, Configured = false }), role: AccountRole.Admin))
        {
            var html = await page.Html();
            Assert.Contains("Claude usage is not configured on this host.", html);
            Assert.DoesNotContain("us-sec-now", html);
        }
        await using (var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(Core(new ClaudeUsageReply { Result = AdminResult.Ok, Configured = true }), role: AccountRole.Admin))
        {
            var html = await page.Html();
            Assert.Contains("No usage samples yet.", html);
            Assert.Contains("No samples in this range.", html);
        }
    }

    [Fact]
    public async Task CoreDownOrRefusing_ShowsANotice_AndThePageStillRenders()
    {
        var down = new FakeCore { Unavailable = true };
        await using (var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(down, role: AccountRole.Admin))
        {
            var html = await page.Html();
            Assert.Contains("id=\"us-error\"", html);
            Assert.Contains(UsagePresenter.UnavailableError, html);
            Assert.Contains("id=\"us-refresh\"", html);
        }
        var refused = new FakeCore(); refused.Usage.RefuseCalls = true;
        await using (var page = await Harness.Page<MUD.Web.Components.Pages.Usage>.OpenAsync(refused, role: AccountRole.Admin))
        {
            Assert.Contains(UsagePresenter.ForbiddenError, await page.Html());
        }
    }

    [Fact]
    public void TheMarkupAndStyle_FollowTheOwnerRules()
    {
        var page = Harness.Read("MUD.Web/Components/Pages/Usage.razor");
        Assert.DoesNotContain("<script", page);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b", page);
        var css = Harness.Read("MUD.Web/wwwroot/css/mobile.css");
        var rules = string.Join("\n", css.Split('\n').Where(l => l.StartsWith(".mud-usage")));
        Assert.NotEmpty(rules);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b|\brgb\(", rules);
        Assert.Contains("var(--mud-red)", rules);
        Assert.Contains("max-width: 100%", rules);
    }
}
