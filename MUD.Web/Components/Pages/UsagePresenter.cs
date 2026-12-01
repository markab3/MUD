using System.Globalization;
using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

public enum UsageLevel { Ok, Warn, High }

// One row of the Now section: a limit kind with its label, the bar, the number and the age of the sample.
public sealed record UsageRow(string Kind, string Label, double Percent, string Number, int BarPercent, UsageLevel Level, string Age);

// The Claude usage page logic (admin only; specs/ADMIN_API.md "Claude usage", specs/WEB.md "Usage page"). Plain logic over IUsageClient so it can be tested with a
// fake client. Core reads the log the usage cron job writes; this only asks for it and turns the answer into rows and charts. It never sees a file or a login.
// An unreachable or refusing core keeps the last good answer and sets an error: the page keeps working.
public sealed class UsagePresenter
{
    public const string NotConfiguredText = "Claude usage is not configured on this host.";
    public const string NoSamplesText = "No usage samples yet.";
    public const string NoSamplesInRangeText = "No samples in this range.";
    public const string UnavailableError = Messages.Unavailable;
    public const string ForbiddenError = Messages.ModuleForbidden;
    public const string FailedError = "The usage log could not be read.";
    public const string HoldHint = "New work is held at 85%.";

    // The usage gate holds new work at this percent; the bar changes colour at WarnPercent and HoldPercent.
    public const double WarnPercent = 70;
    public const double HoldPercent = 85;
    // A latest sample older than this means the cron job has probably stopped (it samples every 3 minutes).
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);

    public static readonly IReadOnlyList<UsageRange> Ranges = new[] { UsageRange.Last24Hours, UsageRange.Last7Days, UsageRange.Last30Days };

    private readonly IUsageClient _client;
    private readonly string _token;

    public UsagePresenter(IUsageClient client, string token)
    {
        _client = client;
        _token = token;
    }

    public UsageRange Range { get; private set; } = UsageRange.Last24Hours;
    public ClaudeUsageReply? Reply { get; private set; }
    public string? Error { get; private set; }
    public bool Busy { get; private set; }

    public bool Loaded => Reply != null;
    public bool NotConfigured => Reply is { Configured: false };
    public bool HasSamples => Reply is { Configured: true } && Reply.Latest.Count > 0;

    public static string RangeLabel(UsageRange range) => range switch
    {
        UsageRange.Last7Days => "7 days",
        UsageRange.Last30Days => "30 days",
        _ => "24 hours",
    };

    public static string RangeId(UsageRange range) => range switch
    {
        UsageRange.Last7Days => "7d",
        UsageRange.Last30Days => "30d",
        _ => "24h",
    };

    public async Task LoadAsync(CancellationToken cancellation = default)
    {
        Busy = true;
        try
        {
            var reply = await _client.GetClaudeUsageAsync(_token, Range, cancellation);
            if (reply.Result != AdminResult.Ok) { Error = FailedError; return; }
            Reply = reply;
            Error = null;
        }
        catch (CoreUnavailableException) { Error = UnavailableError; }
        catch (CoreRefusedException) { Error = ForbiddenError; }
        finally { Busy = false; }
    }

    public async Task SetRangeAsync(UsageRange range, CancellationToken cancellation = default)
    {
        Range = range;
        await LoadAsync(cancellation);
    }

    // The newest sample, whatever its age, one row per limit kind: session, then the week, then any other kind by name.
    public IReadOnlyList<UsageRow> Rows
    {
        get
        {
            if (!HasSamples) { return Array.Empty<UsageRow>(); }
            var age = AgeText(Reply!.LatestAgeSeconds);
            return Reply.Latest
                .OrderBy(l => l.Kind == "session" ? 0 : l.Kind == "weekly_all" ? 1 : 2).ThenBy(l => l.Kind, StringComparer.Ordinal)
                .Select(l => new UsageRow(l.Kind, LabelFor(l.Kind), l.Percent, PercentText(l.Percent), (int)Math.Round(Math.Clamp(l.Percent, 0, 100)), LevelOf(l.Percent), age))
                .ToList();
        }
    }

    // Shown when the newest sample is older than 15 minutes; null otherwise (and when there is no sample at all).
    public string? StaleNotice =>
        HasSamples && Reply!.LatestAgeSeconds > StaleAfter.TotalSeconds
            ? "No fresh sample for " + ((long)(Reply.LatestAgeSeconds / 60)).ToString(CultureInfo.InvariantCulture) + " minutes: the usage cron job may have stopped."
            : null;

    // One chart per limit kind that has samples in the range, in the same order as the rows.
    public IReadOnlyList<UsageChart> Charts =>
        Reply is { Configured: true }
            ? Reply.Series
                .OrderBy(s => s.Kind == "session" ? 0 : s.Kind == "weekly_all" ? 1 : 2).ThenBy(s => s.Kind, StringComparer.Ordinal)
                .Select(s => new UsageChart(s, LabelFor(s.Kind), Range))
                .ToList()
            : Array.Empty<UsageChart>();

    public static string LabelFor(string kind) => kind switch
    {
        "session" => "Session (5 hours)",
        "weekly_all" => "Week (all models)",
        _ => kind,
    };

    public static UsageLevel LevelOf(double percent) => percent >= HoldPercent ? UsageLevel.High : percent >= WarnPercent ? UsageLevel.Warn : UsageLevel.Ok;

    // The number as logged: whole numbers without a decimal, otherwise one decimal. Not clamped: 103.5 shows as 103.5%.
    public static string PercentText(double percent) => percent.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    public static string AgeText(double seconds)
    {
        if (seconds < 60) { return "updated just now"; }
        if (seconds < 3600) { return "updated " + (int)(seconds / 60) + " min ago"; }
        if (seconds < 2 * 86400) { return "updated " + (int)(seconds / 3600) + " h ago"; }
        return "updated " + (int)(seconds / 86400) + " days ago";
    }
}
