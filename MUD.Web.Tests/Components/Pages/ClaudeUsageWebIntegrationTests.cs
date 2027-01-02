using System.Globalization;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.Usage;
using MUD.Web.Components.Pages;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Integration pass "Claude usage", website side (docs/integration-tests/claude-usage.md, cases CU-3x). The chain from the log file to the page with nothing faked
// in between except the gRPC hop: a real usage log file written as the cron job writes it, read by the real FileUsageLog, turned into the reply by core's own
// AdminApi.Map, handed to the real Usage page through the website's client interface. Expected results come from specs/WEB.md "Usage page".
public class ClaudeUsageWebIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "usage-web-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public ClaudeUsageWebIntegrationTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "usage.jsonl");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static double NowTs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Sample(double ts, double session, double week, string? resets = null, int? queue = null) =>
        "{\"ts\": " + N(ts) + ", \"pct\": {\"session\": " + N(session) + ", \"weekly_all\": " + N(week) + "}"
        + (resets != null ? ", \"resets\": " + resets : "") + (queue != null ? ", \"queue\": " + queue : "") + "}\n";

    // What core answers for this file and range, as the admin service would (the same Read and Map the rpc runs).
    private ClaudeUsageReply CoreAnswer(UsageRange range)
    {
        var window = range switch { UsageRange.Last7Days => TimeSpan.FromDays(7), UsageRange.Last30Days => TimeSpan.FromDays(30), _ => TimeSpan.FromHours(24) };
        return AdminApi.Map(new FileUsageLog(_path).Read(window, NowTs()));
    }

    private FakeCore Core(UsageRange range = UsageRange.Last24Hours) => new() { Usage = { Reply = CoreAnswer(range) } };

    [Fact]
    public async Task CU30_ARealLog_ShowsTheNowRows_TheResetLines_TheQueueLine_AndOneChartPerKind()
    {
        var now = NowTs();
        File.WriteAllText(_path,
            Sample(now - 7200, 20, 60) + Sample(now - 3600, 40, 61, "{\"session\": \"" + DateTimeOffset.UtcNow.AddMinutes(95).ToString("o") + "\", \"weekly_all\": \"" + DateTimeOffset.UtcNow.AddDays(3).ToString("o") + "\"}", 4)
            + Sample(now - 120, 72, 67));
        await using var page = await Harness.Page<Usage>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("Session (5 hours)", html);
        Assert.Contains("Week (all models)", html);
        Assert.Contains("72%", html);
        Assert.Contains("67%", html);
        Assert.Contains("updated 2 min ago", html);
        Assert.Contains("width: 72%", html);
        Assert.Matches(@"mud-usage-warn[^>]*role=""progressbar""[^>]*aria-label=""Session \(5 hours\)""", html);   // 72% is over 70
        Assert.Contains("Kanban Queue Items: 4", html);
        Assert.Matches(@"Resets at \w{3} \d{1,2} \w{3} \d\d:\d\d [^ ]+ \(in 1 h (3[0-9]|4[0-9]) min\)", html);
        Assert.Matches(@"Resets at [^(]*\(in (7[0-9]|8[0-9]) h \d+ min\)", html);
        Assert.Equal(2, Regex.Matches(html, @"<svg[^>]*role=""img""").Count);
        Assert.Contains("min 20%, max 72%, now 72%", html);
        Assert.DoesNotContain("us-stale", html);
    }

    [Fact]
    public async Task CU31_ALogWhoseNewestSampleIsOld_ShowsTheStaleNotice_AndStillTheLastNumbers()
    {
        File.WriteAllText(_path, Sample(NowTs() - 40 * 60, 10, 20));
        await using var page = await Harness.Page<Usage>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Matches(@"No fresh sample for (39|40|41) minutes: the usage cron job may have stopped\.", html);
        Assert.Contains("10%", html);
        Assert.Contains("Kanban Queue Items: unknown", html);
    }

    [Fact]
    public async Task CU32_AnEmptyFile_AndAMissingFile_AndNoLogAtAll_ShowTheirOwnTexts()
    {
        var core = Core();   // the file does not exist yet: configured but empty
        await using (var page = await Harness.Page<Usage>.OpenAsync(core, role: AccountRole.Admin))
        {
            Assert.Contains(UsagePresenter.NoSamplesText, await page.Html());
        }
        File.WriteAllText(_path, string.Empty);
        await using (var page = await Harness.Page<Usage>.OpenAsync(Core(), role: AccountRole.Admin))
        {
            Assert.Contains(UsagePresenter.NoSamplesText, await page.Html());
        }
        var none = new FakeCore { Usage = { Reply = AdminApi.Map(UsageReport.NotConfigured()) } };
        await using (var page = await Harness.Page<Usage>.OpenAsync(none, role: AccountRole.Admin))
        {
            var html = await page.Html();
            Assert.Contains(UsagePresenter.NotConfiguredText, html);
            Assert.DoesNotContain(UsagePresenter.NoSamplesText, html);
        }
    }

    [Fact]
    public async Task CU33_ASampleOlderThanTheRange_ShowsInNow_ButTheHistoryHasNoSamples()
    {
        File.WriteAllText(_path, Sample(NowTs() - 5 * 86400, 33, 44));
        await using var page = await Harness.Page<Usage>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("33%", html);
        Assert.Contains("updated 5 days ago", html);
        Assert.Contains(UsagePresenter.NoSamplesInRangeText, html);
        Assert.Empty(Regex.Matches(html, @"<svg[^>]*role=""img"""));
    }

    [Fact]
    public async Task CU34_AValueOver100_ShowsAsLogged_TheBarIsFull_AndTheChartIsDrawnAtTheTop()
    {
        File.WriteAllText(_path, Sample(NowTs() - 600, 90, 10) + Sample(NowTs() - 60, 103.5, 10));
        await using var page = await Harness.Page<Usage>.OpenAsync(Core(), role: AccountRole.Admin);
        var html = await page.Html();
        Assert.Contains("103.5%", html);
        Assert.Contains("width: 100%", html);
        Assert.Matches(@"mud-usage-high[^>]*role=""progressbar""[^>]*aria-label=""Session \(5 hours\)""", html);
        Assert.Contains("max 103.5%", html);
    }

    [Fact]
    public async Task CU35_TheRangeButtons_AskForTheirRange_AndTheHistoryFollowsTheLog()
    {
        var now = NowTs();
        File.WriteAllText(_path, Sample(now - 3 * 86400, 5, 5) + Sample(now - 600, 15, 15));
        var core = Core(UsageRange.Last24Hours);
        await using var page = await Harness.Page<Usage>.OpenAsync(core, role: AccountRole.Admin);
        Assert.Contains("min 15%, max 15%, now 15%", await page.Html());
        core.Usage.Reply = CoreAnswer(UsageRange.Last7Days);
        await page.Invoke("SetRangeAsync", UsageRange.Last7Days);
        var html = await page.Html();
        Assert.Contains(UsageRange.Last7Days, core.Usage.Calls.Select(c => c.Range));
        Assert.Contains("min 5%, max 15%, now 15%", html);
        Assert.Matches(@"id=""us-range-7d""[^>]*aria-pressed=""true""|aria-pressed=""true""[^>]*id=""us-range-7d""", html);
    }
}
