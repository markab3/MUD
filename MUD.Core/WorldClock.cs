using System;
using MUD.Data;

namespace MUD.Core
{
    /// <summary>A time of day in the world: hour 0 to 23 and minute 0 to 59.</summary>
    public readonly struct GameTime
    {
        public GameTime(int hour, int minute)
        {
            Hour = hour;
            Minute = minute;
        }

        public int Hour { get; }

        public int Minute { get; }
    }

    /// <summary>Which edge of the day the sun just crossed.</summary>
    public enum SunCrossing
    {
        Sunrise,
        Sunset
    }

    /// <summary>
    /// The world's clock (specs/WORLD_CLOCK.md). One real minute is one game hour, so a game minute is one real second and a
    /// day is 24 real minutes. The game time is computed from the real time since a fixed epoch, so nothing is stored and it
    /// carries on across a restart. The real time comes from the IClock the world was given, so tests control it.
    /// </summary>
    public sealed class WorldClock
    {
        /// <summary>The fixed moment game hour 0 minute 0 falls on: 1970-01-01 00:00 UTC, the Unix epoch (no zone or daylight saving shift can move the game time).</summary>
        public static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public const int MinutesPerHour = 60;

        public const int HoursPerDay = 24;

        public const int MinutesPerDay = MinutesPerHour * HoursPerDay;

        /// <summary>Game hour the sun rises. Chosen by the card; the owner gave no hour.</summary>
        public const int SunriseHour = 6;

        /// <summary>Game hour the sun sets. Chosen by the card; the owner gave no hour.</summary>
        public const int SunsetHour = 18;

        /// <summary>
        /// The most real time between two heartbeats for a crossing to still be announced. Over it (the game was paused or
        /// stalled) nothing is announced for the crossings missed. One game hour, chosen by the card.
        /// </summary>
        public static readonly TimeSpan MaxAnnounceGap = TimeSpan.FromMinutes(1);

        private readonly IClock _clock;
        private long? _lastPolledMinute;

        public WorldClock(IClock clock)
        {
            _clock = clock ?? SystemClock.Instance;
        }

        /// <summary>The game minutes since the epoch. The real clock's local time is turned into UTC first; an unspecified kind counts as local.</summary>
        private long TotalMinutes
        {
            get { return (long)Math.Floor((_clock.Now.ToUniversalTime() - Epoch).TotalSeconds); }
        }

        public GameTime Now
        {
            get
            {
                int minuteOfDay = (int)(((TotalMinutes % MinutesPerDay) + MinutesPerDay) % MinutesPerDay);
                return new GameTime(minuteOfDay / MinutesPerHour, minuteOfDay % MinutesPerHour);
            }
        }

        /// <summary>Night runs from sunset to sunrise: hour 18 up to but not including hour 6.</summary>
        public bool IsNight
        {
            get { return Now.Hour >= SunsetHour || Now.Hour < SunriseHour; }
        }

        /// <summary>The night text when it is night and there is one, otherwise the day text.</summary>
        public string ForTimeOfDay(string dayText, string nightText)
        {
            return IsNight && !string.IsNullOrEmpty(nightText) ? nightText : dayText;
        }

        /// <summary>
        /// Called on each heartbeat. Returns the crossing that happened since the previous call, or null. A crossing is
        /// returned once. The first call, a call after a gap longer than MaxAnnounceGap, and a call after the clock went
        /// back, only remember the time and return null: missed crossings are never caught up.
        /// </summary>
        public SunCrossing? Poll()
        {
            long now = TotalMinutes;
            long? last = _lastPolledMinute;
            _lastPolledMinute = now;
            if (last == null || now < last.Value || now - last.Value > (long)MaxAnnounceGap.TotalSeconds) { return null; }
            if (Crossed(last.Value, now, SunriseHour)) { return SunCrossing.Sunrise; }
            if (Crossed(last.Value, now, SunsetHour)) { return SunCrossing.Sunset; }
            return null;
        }

        // True when a game day's hour boundary lies after from and at or before to.
        private static bool Crossed(long from, long to, int hour)
        {
            long boundary = hour * MinutesPerHour;
            return Math.Floor((double)(to - boundary) / MinutesPerDay) > Math.Floor((double)(from - boundary) / MinutesPerDay);
        }
    }
}
