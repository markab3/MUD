using System.Globalization;
using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Components.Pages;

public enum UsageLevel { Ok, Warn, High }

// One row of the Now section: a limit kind with its label, the bar, the number and the age of the sample. Reset is the line under the bar
// ("Resets at ... (in 2 h 5 min)"); null when no reset time is known for the kind (nothing is shown).
public sealed record UsageRow(string Kind, string Label, double Percent, string Number, int BarPercent, UsageLevel Level, string Age, string? Reset = null);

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
    public const string ResetPassedText = "Window reset; waiting for the next sample";
    public const string QueueUnknownText = "Kanban Queue Items: unknown";

    // The usage gate holds new work at this percent; the bar changes colour at WarnPercent and HoldPercent.
    public const double WarnPercent = 70;
    public const double HoldPercent = 85;
    // A latest sample older than this means the cron job has probably stopped (it samples every 3 minutes).
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);

    public static readonly IReadOnlyList<UsageRange> Ranges = new[] { UsageRange.Last24Hours, UsageRange.Last7Days, UsageRange.Last30Days };

    private readonly IUsageClient _client;
    private readonly string _token;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;

    // The reset times are shown in the server's local time zone (TimeZoneInfo.Local) against the system clock; tests pass their own.
    public UsagePresenter(IUsageClient client, string token, TimeProvider? time = null, TimeZoneInfo? zone = null)
    {
        _client = client;
        _token = token;
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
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
                .Select(l => new UsageRow(l.Kind, LabelFor(l.Kind), l.Percent, PercentText(l.Percent), (int)Math.Round(Math.Clamp(l.Percent, 0, 100)), LevelOf(l.Percent), age, ResetText(l.ResetTs)))
                .ToList();
        }
    }

    // "Kanban Queue Items: 3", or "Kanban Queue Items: unknown" when no sample carries the count. Null before the first answer or when there is no sample.
    public string? QueueText => HasSamples ? (Reply!.QueueKnown ? "Kanban Queue Items: " + Reply.QueueItems.ToString(CultureInfo.InvariantCulture) : QueueUnknownText) : null;

    // The reset line of one limit, worked out at the moment of the call (the page's 60 second refresh draws it again): null when no reset time is known (0),
    // "Window reset; waiting for the next sample" when the time has passed, otherwise "Resets at Wed 2 Dec 16:40 EST (in 2 h 5 min)". The hours are not folded into days
    // (the week shows "in 120 h 3 min") and the minutes are cut, not rounded, so the text never says more time than is left.
    public string? ResetText(double resetTs)
    {
        if (resetTs <= 0) { return null; }
        var reset = DateTimeOffset.FromUnixTimeMilliseconds((long)(resetTs * 1000));
        var left = reset - _time.GetUtcNow();
        if (left <= TimeSpan.Zero) { return ResetPassedText; }
        var minutes = (long)left.TotalMinutes;
        var local = TimeZoneInfo.ConvertTime(reset, _zone);
        return "Resets at " + local.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture) + " " + ZoneAbbreviation(_zone, local)
            + " (in " + (minutes / 60).ToString(CultureInfo.InvariantCulture) + " h " + (minutes % 60).ToString(CultureInfo.InvariantCulture) + " min)";
    }

    // .NET has no short zone name, so it is built from the zone's English name: the initials of the region words, then S (Standard) only for a one word region,
    // D (Daylight) or S (Summer), then T: Eastern Standard Time -> EST, Eastern Daylight Time -> EDT, Central European Standard Time -> CET, Central European
    // Summer Time -> CEST. UTC is "UTC". A zone with no usable English name (fewer than 2 or more than 5 letters) is shown as its offset ("UTC+05:30").
    public static string ZoneAbbreviation(TimeZoneInfo zone, DateTimeOffset local)
    {
        if (zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime) { return "UTC"; }
        var name = zone.IsDaylightSavingTime(local) ? zone.DaylightName : zone.StandardName;
        var words = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var region = words.Where(w => !w.Equals("Standard", StringComparison.Ordinal) && !w.Equals("Daylight", StringComparison.Ordinal)
            && !w.Equals("Summer", StringComparison.Ordinal) && !w.Equals("Time", StringComparison.Ordinal) && char.IsUpper(w[0])).Select(w => w[0]).ToList();
        var kind = words.Contains("Daylight") ? "D" : words.Contains("Summer") ? "S" : words.Contains("Standard") && region.Count == 1 ? "S" : string.Empty;
        var letters = string.Concat(region) + kind + (words.Contains("Time") ? "T" : string.Empty);
        if (letters.Length >= 2 && letters.Length <= 5 && words.Contains("Time")) { return letters; }
        var offset = local.Offset;
        return "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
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
