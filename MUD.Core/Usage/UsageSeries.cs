using System.Collections.Generic;

namespace MUD.Core.Usage
{
    /// <summary>One point of a series: when (epoch seconds) and the percent as the log gave it.</summary>
    public readonly struct UsagePoint
    {
        public UsagePoint(double ts, double percent) { Ts = ts; Percent = percent; }

        public double Ts { get; }

        public double Percent { get; }
    }

    /// <summary>
    /// The history of one limit kind over the asked range: the down-sampled points plus the figures over every sample of the range
    /// (not only the kept points). Values are as logged: nothing is clamped here, so a value over 100 shows as it is.
    /// </summary>
    public sealed class UsageSeries
    {
        public UsageSeries(string kind, IReadOnlyList<UsagePoint> points, double min, double max, double current)
        {
            Kind = kind;
            Points = points;
            Min = min;
            Max = max;
            Current = current;
        }

        public string Kind { get; }

        public IReadOnlyList<UsagePoint> Points { get; }

        public double Min { get; }

        public double Max { get; }

        /// <summary>The newest value of this kind in the range.</summary>
        public double Current { get; }
    }
}
