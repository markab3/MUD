using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Deployment
{
    /// <summary>The restart countdown as the update wrapper recorded it (a slice of the current update run record, update-status.json).</summary>
    public sealed class CountdownView
    {
        public string State = string.Empty;          // running | ok | failed | up_to_date | cancelled
        public string Phase = string.Empty;          // countdown while it counts
        public string StartedAt = string.Empty;      // identifies the operation
        public DateTime? EndsAtUtc;
        public int Seconds;
    }

    /// <summary>
    /// Says the restart countdown to the game. The wrapper (scripts/update-run.sh) owns the clock and writes the countdown into update-status.json
    /// (phase countdown, the end time, the length); this reads it once a second and announces through the game's broadcast: at the start "in N seconds" (N =
    /// Update:CountdownSeconds), then at 20/10/5/4/3/2/1 seconds before the restart (those numbers are for 30 seconds; other lengths scale them), and "cancelled"
    /// when an admin aborted. Nothing here starts or stops anything and nothing comes from a request. The clock and the broadcast are injected so tests use
    /// a fake clock.
    /// </summary>
    public sealed class CountdownAnnouncer
    {
        public static readonly int[] BaseSteps = { 20, 10, 5, 4, 3, 2, 1 };
        public const int BaseLength = 30;

        private readonly Func<CountdownView> _read;
        private readonly Action<string> _broadcast;
        private readonly Func<DateTime> _now;
        private string _operation = string.Empty;
        private bool _announcedStart;
        private int _lastStep = int.MaxValue;
        private bool _sawCountdown;

        public CountdownAnnouncer(Func<CountdownView> read, Action<string> broadcast, Func<DateTime> utcNow = null)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _broadcast = broadcast ?? throw new ArgumentNullException(nameof(broadcast));
            _now = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>The seconds-before-restart at which a countdown of this length is announced after its start, largest first, all below the length.</summary>
        public static IReadOnlyList<int> StepsFor(int seconds)
        {
            var steps = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
            foreach (int b in BaseSteps)
            {
                int scaled = (int)Math.Round(b * (double)seconds / BaseLength, MidpointRounding.AwayFromZero);
                if (scaled >= 1 && scaled < seconds) { steps.Add(scaled); }
            }
            return steps.ToList();
        }

        public static string Message(int seconds)
        {
            return seconds == 1 ? "The game will restart for an update in 1 second." : "The game will restart for an update in " + seconds + " seconds.";
        }

        public const string CancelledMessage = "The restart was cancelled. The game keeps running.";

        /// <summary>One look at the status. Call about once a second. Never throws.</summary>
        public void Tick()
        {
            CountdownView view;
            try { view = _read(); } catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
            if (view == null) { return; }

            if (view.State == "running" && view.Phase == "countdown" && view.EndsAtUtc.HasValue && view.Seconds > 0)
            {
                string key = view.StartedAt + "|" + view.EndsAtUtc.Value.ToString("o");
                if (key != _operation) { _operation = key; _announcedStart = false; _lastStep = int.MaxValue; }
                _sawCountdown = true;
                double remaining = (view.EndsAtUtc.Value - _now()).TotalSeconds;
                if (!_announcedStart)
                {
                    _announcedStart = true;
                    Say(Message(view.Seconds));
                    _lastStep = view.Seconds;
                }
                int left = remaining <= 0 ? 0 : (int)Math.Ceiling(remaining);
                // The newest step that has been reached and not yet said; a step that was skipped (a slow tick) is not said late.
                var reached = StepsFor(view.Seconds).Where(s => left <= s && s < _lastStep).ToList();
                if (reached.Count > 0)
                {
                    int due = reached.Min();     // the closest one: after a slow tick the earlier steps are skipped, never said late
                    _lastStep = due;
                    Say(Message(due));
                }
                return;
            }

            if (_sawCountdown && view.State == "cancelled")
            {
                _sawCountdown = false;
                Say(CancelledMessage);
                return;
            }
            if (view.State != "running" || view.Phase != "countdown") { _sawCountdown = false; }
        }

        private void Say(string text)
        {
            try { _broadcast(text); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
    }
}
