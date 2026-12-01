using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MUD.Core.Usage
{
    /// <summary>
    /// One line of the usage log: the time (epoch seconds) and the percent of each plan limit the cron job read then.
    /// The limit kinds (keys) are data, not a fixed list. The line format is {"ts": 1796087716.5, "pct": {"session": 3.0, "weekly_all": 67.0}}.
    /// </summary>
    public sealed class UsageSample
    {
        public UsageSample(double ts, IReadOnlyDictionary<string, double> percents)
        {
            Ts = ts;
            Percents = percents;
        }

        public double Ts { get; }

        public IReadOnlyDictionary<string, double> Percents { get; }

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
                    sample = new UsageSample(when, values);
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }
    }
}
