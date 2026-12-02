using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Usage
{
    /// <summary>
    /// What the usage log says for one range, as of one moment: the latest sample (whatever its age), the age of it, and per limit kind the
    /// series and figures of the range. Built from the samples by <see cref="Build"/>; it holds no file knowledge.
    /// </summary>
    public sealed class UsageReport
    {
        /// <summary>The most points kept per limit kind. The range is cut into this many equal time buckets and each keeps its highest value.</summary>
        public const int MaxPoints = 200;

        private UsageReport() { }

        /// <summary>False when no log is configured on this host.</summary>
        public bool Configured { get; private set; }

        /// <summary>The newest sample of the whole log (it may be older than the range), or null when there is none.</summary>
        public UsageSample Latest { get; private set; }

        /// <summary>Per limit kind: the reset time (epoch seconds) from the NEWEST sample that has one for that kind (it may be older than <see cref="Latest"/>). A kind with none is absent.</summary>
        public IReadOnlyDictionary<string, double> LatestResets { get; private set; } = new Dictionary<string, double>();

        /// <summary>Kanban queue count from the newest sample of the whole log that has one; null when none has.</summary>
        public int? QueueItems { get; private set; }

        /// <summary>Seconds from the latest sample to the moment asked (0 when the sample is in the future); 0 when there is no sample.</summary>
        public double LatestAgeSeconds { get; private set; }

        /// <summary>How many samples fall in the range.</summary>
        public int SampleCount { get; private set; }

        /// <summary>Times (epoch seconds) of the first and the last sample in the range; 0 when the range holds none.</summary>
        public double FirstTs { get; private set; }

        public double LastTs { get; private set; }

        /// <summary>One series per kind seen in the range, ordered by kind (ordinal).</summary>
        public IReadOnlyList<UsageSeries> Series { get; private set; } = Array.Empty<UsageSeries>();

        public static UsageReport NotConfigured() { return new UsageReport(); }

        public static UsageReport Build(IEnumerable<UsageSample> samples, TimeSpan window, double now)
        {
            List<UsageSample> ordered = samples.OrderBy(s => s.Ts).ToList();
            var report = new UsageReport { Configured = true };
            if (ordered.Count == 0) { return report; }
            report.Latest = ordered[ordered.Count - 1];
            report.LatestAgeSeconds = Math.Max(0, now - report.Latest.Ts);
            var resets = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                foreach (var pair in ordered[i].Resets) { if (!resets.ContainsKey(pair.Key)) { resets[pair.Key] = pair.Value; } }
                if (report.QueueItems == null && ordered[i].Queue != null) { report.QueueItems = ordered[i].Queue; }
            }
            report.LatestResets = resets;

            double start = now - window.TotalSeconds;
            List<UsageSample> inRange = ordered.Where(s => s.Ts >= start).ToList();
            report.SampleCount = inRange.Count;
            if (inRange.Count == 0) { return report; }
            report.FirstTs = inRange[0].Ts;
            report.LastTs = inRange[inRange.Count - 1].Ts;

            double bucketSeconds = window.TotalSeconds / MaxPoints;
            var series = new List<UsageSeries>();
            foreach (string kind in inRange.SelectMany(s => s.Percents.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
            {
                var best = new Dictionary<int, UsagePoint>();
                double min = double.MaxValue, max = double.MinValue, current = 0;
                foreach (UsageSample sample in inRange)
                {
                    if (!sample.Percents.TryGetValue(kind, out double value)) { continue; }
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                    current = value;
                    int bucket = Math.Min(MaxPoints - 1, (int)((sample.Ts - start) / bucketSeconds));
                    if (!best.TryGetValue(bucket, out UsagePoint kept) || value > kept.Percent) { best[bucket] = new UsagePoint(sample.Ts, value); }
                }
                series.Add(new UsageSeries(kind, best.OrderBy(b => b.Key).Select(b => b.Value).ToList(), min, max, current));
            }
            report.Series = series;
            return report;
        }
    }
}
