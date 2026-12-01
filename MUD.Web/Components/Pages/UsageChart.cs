using System.Globalization;
using MUD.Contracts;

namespace MUD.Web.Components.Pages;

// The geometry and texts of one limit kind's history chart: what the page's inline SVG draws. No rendering here, so the numbers are tested as numbers.
// The drawing is a 360 x 200 viewBox (the page scales it to the container, so it never scrolls sideways at 360px). Time runs along x between the first
// and the last kept point, percent up the y axis from 0 to 100 (a value over 100 is drawn at the top; its number is in the summary).
public sealed class UsageChart
{
    public const int Width = 360;
    public const int Height = 200;
    public const int Left = 34;
    public const int Right = 8;
    public const int Top = 8;
    public const int Bottom = 24;
    public const int TickCount = 4;
    public const int MaxTableRows = 24;
    public static readonly IReadOnlyList<int> Gridlines = new[] { 25, 50, 75 };

    private readonly ClaudeUsageSeries _series;
    private readonly UsageRange _range;

    public UsageChart(ClaudeUsageSeries series, string label, UsageRange range)
    {
        _series = series;
        _range = range;
        Kind = series.Kind;
        Label = label;
    }

    public string Kind { get; }
    public string Label { get; }
    public int PointCount => _series.Points.Count;

    // "min 3%, max 82%, now 67%" over every sample of the range.
    public string Summary =>
        "min " + UsagePresenter.PercentText(_series.Min) + ", max " + UsagePresenter.PercentText(_series.Max) + ", now " + UsagePresenter.PercentText(_series.Current);

    public string AriaLabel => Label + " over the last " + UsagePresenter.RangeLabel(_range) + ": " + Summary;

    public static double YOf(double percent) => Top + (Height - Top - Bottom) * (1 - Math.Clamp(percent, 0, 100) / 100);

    private double FirstTs => _series.Points.Count == 0 ? 0 : _series.Points[0].Ts;
    private double LastTs => _series.Points.Count == 0 ? 0 : _series.Points[_series.Points.Count - 1].Ts;

    private double XOf(double ts)
    {
        var span = LastTs - FirstTs;
        var fraction = span <= 0 ? 1 : (ts - FirstTs) / span;
        return Left + (Width - Left - Right) * fraction;
    }

    private static string N(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    // The polyline's points attribute: "x,y x,y ...".
    public string Points => string.Join(" ", _series.Points.Select(p => N(XOf(p.Ts)) + "," + N(YOf(p.Percent))));

    // The marker on the newest point (the only thing visible when there is a single point).
    public (string X, string Y)? LastPoint => _series.Points.Count == 0 ? null : (N(XOf(LastTs)), N(YOf(_series.Points[_series.Points.Count - 1].Percent)));

    public string GridY(int percent) => N(YOf(percent));

    public static string AxisRight => N(Width - Right);

    public static string AxisLeft => N(Left);

    public static string AxisLabelX => N(Left - 4);

    public static string TickY => N(Height - 6);

    // Time labels along the bottom, evenly spaced from the first to the last point (UTC: a day's hour for 24 hours, the date for longer ranges).
    public IReadOnlyList<(string X, string Text, string Anchor)> XTicks
    {
        get
        {
            if (_series.Points.Count == 0) { return Array.Empty<(string, string, string)>(); }
            var ticks = new List<(string, string, string)>();
            for (var i = 0; i < TickCount; i++)
            {
                var ts = FirstTs + (LastTs - FirstTs) * i / (TickCount - 1);
                ticks.Add((N(XOf(ts)), TickText(ts), i == 0 ? "start" : i == TickCount - 1 ? "end" : "middle"));
            }
            return ticks;
        }
    }

    private string TickText(double ts)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds((long)ts).UtcDateTime;
        return _range == UsageRange.Last24Hours
            ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
            : time.ToString("d MMM", CultureInfo.InvariantCulture);
    }

    public static string TimeText(double ts) =>
        DateTimeOffset.FromUnixTimeSeconds((long)ts).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";

    // The rows of the visually hidden table: at most 24, evenly picked over the kept points, the newest always included.
    public IReadOnlyList<(string Time, string Percent)> TableRows
    {
        get
        {
            var points = _series.Points;
            if (points.Count == 0) { return Array.Empty<(string, string)>(); }
            var picked = points.Count <= MaxTableRows
                ? Enumerable.Range(0, points.Count)
                : Enumerable.Range(0, MaxTableRows).Select(i => (int)Math.Round((points.Count - 1) * (double)i / (MaxTableRows - 1))).Distinct();
            return picked.Select(i => (TimeText(points[i].Ts), UsagePresenter.PercentText(points[i].Percent))).ToList();
        }
    }
}
