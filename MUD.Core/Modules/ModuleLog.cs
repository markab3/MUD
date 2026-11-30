using System;
using System.Collections.Generic;

namespace MUD.Core.Modules
{
    /// <summary>Where a module log line came from: the module's standard output or error, or core itself (supervisor, registry, handshake, grants).</summary>
    public enum ModuleLogSource { Out, Err, Core }

    /// <summary>One line of a module's log. Ids rise by one per line for the life of the log, so a reader can ask for what came after the last id it saw.</summary>
    public sealed class ModuleLogEntry
    {
        public ModuleLogEntry(long id, DateTime timeUtc, ModuleLogSource source, string text)
        {
            Id = id; TimeUtc = timeUtc; Source = source; Text = text;
        }

        public long Id { get; }
        public DateTime TimeUtc { get; }
        public ModuleLogSource Source { get; }
        public string Text { get; }
    }

    /// <summary>
    /// The in-memory log of one module NAME: a ring buffer of its most recent lines. It outlives the module's processes (a restart or a hand-over
    /// keeps appending to the same log) and is lost when core restarts. A long line is cut to <see cref="MaxLineLength"/> characters ending in "...".
    /// Written by core's supervisor and registry through <see cref="ModuleLogs"/>; read by the admin API.
    /// </summary>
    public sealed class ModuleLog
    {
        public const int MaxLineLength = 2000;
        private const string Cut = "...";

        private readonly object _gate = new object();
        private readonly LinkedList<ModuleLogEntry> _lines = new LinkedList<ModuleLogEntry>();
        private readonly int _capacity;
        private readonly Func<DateTime> _utcNow;
        private long _lastId;

        public ModuleLog(int capacity, Func<DateTime> utcNow = null)
        {
            if (capacity < 1) { throw new ArgumentOutOfRangeException(nameof(capacity)); }
            _capacity = capacity;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public void Append(ModuleLogSource source, string text)
        {
            text = text ?? string.Empty;
            if (text.Length > MaxLineLength) { text = text.Substring(0, MaxLineLength - Cut.Length) + Cut; }
            lock (_gate)
            {
                _lastId++;
                _lines.AddLast(new ModuleLogEntry(_lastId, _utcNow(), source, text));
                while (_lines.Count > _capacity) { _lines.RemoveFirst(); }
            }
        }

        /// <summary>The marker line a new process of the module starts its part of the log with.</summary>
        public void ProcessStarted(int processId, MUD.Contracts.BuildStamp build)
        {
            Append(ModuleLogSource.Core, "process started: pid " + processId + ", build " + (build != null && build.IsStamped ? build.Commit : "unstamped"));
        }

        /// <summary>The newest <paramref name="max"/> lines, oldest first.</summary>
        public IReadOnlyList<ModuleLogEntry> Tail(int max)
        {
            return Since(0, max);
        }

        /// <summary>The lines after <paramref name="afterId"/> (0 for all), at most the newest <paramref name="max"/> of them, oldest first.</summary>
        public IReadOnlyList<ModuleLogEntry> Since(long afterId, int max)
        {
            var found = new List<ModuleLogEntry>();
            lock (_gate)
            {
                for (LinkedListNode<ModuleLogEntry> node = _lines.Last; node != null && node.Value.Id > afterId && found.Count < max; node = node.Previous)
                {
                    found.Add(node.Value);
                }
            }
            found.Reverse();
            return found;
        }

        /// <summary>The id of the oldest line still held (0 when the log is empty). A reader whose first line has a larger id knows older lines exist.</summary>
        public long FirstId
        {
            get { lock (_gate) { return _lines.First == null ? 0 : _lines.First.Value.Id; } }
        }
    }
}
