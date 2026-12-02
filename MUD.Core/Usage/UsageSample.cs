using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace MUD.Core.Usage
{
    /// <summary>
    /// One line of the usage log: the time (epoch seconds) and the percent of each plan limit the cron job read then.
    /// The limit kinds (keys) are data, not a fixed list. The line format is {"ts": 1796087716.5, "pct": {"session": 3.0, "weekly_all": 67.0}, "resets": {"session": "2026-12-02T16:40:00+00:00"}, "queue": 2};
    /// resets (kind -> ISO 8601 UTC time) and queue (integer) are optional: absent or malformed means not known, never a skipped line.
    /// </summary>
    public sealed class UsageSample
    {
        public UsageSample(double ts, IReadOnlyDictionary<string, double> percents, IReadOnlyDictionary<string, double> resets = null, int? queue = null)
        {
            Ts = ts;
            Percents = percents;
            Resets = resets ?? new Dictionary<string, double>(StringComparer.Ordinal);
            Queue = queue;
        }

        public double Ts { get; }

        public IReadOnlyDictionary<string, double> Percents { get; }

        /// <summary>Per limit kind, when it resets (epoch seconds). Only the kinds with a valid reset time; empty when the line has none (older lines).</summary>
        public IReadOnlyDictionary<string, double> Resets { get; }

        /// <summary>Kanban cards in flight or waiting for the usage gate; null when the line has no usable count (older lines).</summary>
        public int? Queue { get; }

        /// <summary>
        /// Reads one line. False for anything that is not a complete line: not JSON (a half-written last line included), no numeric ts,
        /// no pct object, or no numeric value in it. A non-numeric value under pct is dropped and the numeric ones are kept.
        /// </summary>
        public static bool TryParse(string line, out UsageSample sample)
        {
            sample = null;
            if (string.IsNullOrWhiteSpace(line)) { return false; }
            try
            {
                using (JsonDocument document = JsonDocument.Parse(line))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) { return false; }
                    if (!root.TryGetProperty("ts", out JsonElement ts) || ts.ValueKind != JsonValueKind.Number || !ts.TryGetDouble(out double when)) { return false; }
                    if (!root.TryGetProperty("pct", out JsonElement pct) || pct.ValueKind != JsonValueKind.Object) { return false; }
                    var values = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach (JsonProperty property in pct.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out double value) && !double.IsNaN(value) && !double.IsInfinity(value))
                        {
                            values[property.Name] = value;
                        }
                    }
                    if (values.Count == 0 || double.IsNaN(when) || double.IsInfinity(when)) { return false; }
                    sample = new UsageSample(when, values, ReadResets(root), ReadQueue(root));
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }

        // A reset time is an ISO 8601 string; one without an offset counts as UTC. Anything else (not a string, not a date) is left out.
        private static Dictionary<string, double> ReadResets(JsonElement root)
        {
            var resets = new Dictionary<string, double>(StringComparer.Ordinal);
            if (!root.TryGetProperty("resets", out JsonElement element) || element.ValueKind != JsonValueKind.Object) { return resets; }
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String) { continue; }
                if (DateTimeOffset.TryParse(property.Value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset when))
                {
                    resets[property.Name] = when.ToUnixTimeMilliseconds() / 1000.0;
                }
            }
            return resets;
        }

        // The queue count is a whole number, 0 or more; anything else is not known.
        private static int? ReadQueue(JsonElement root)
        {
            if (root.TryGetProperty("queue", out JsonElement queue) && queue.ValueKind == JsonValueKind.Number && queue.TryGetInt32(out int count) && count >= 0) { return count; }
            return null;
        }
    }
}
