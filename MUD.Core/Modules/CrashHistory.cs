using System;
using System.Collections.Generic;
using System.Linq;

namespace MUD.Core.Modules
{
    /// <summary>The times one module ended without an admin asking, kept for the crash-loop window.</summary>
    internal sealed class CrashHistory
    {
        private readonly List<DateTime> _times = new List<DateTime>();

        public int Count { get { return _times.Count; } }

        /// <summary>Notes a crash and forgets the ones older than the window.</summary>
        public void Add(DateTime now, TimeSpan window)
        {
            _times.Add(now);
            _times.RemoveAll(t => now - t > window);
        }

        public int CountWithin(DateTime now, TimeSpan window)
        {
            return _times.Count(t => now - t <= window);
        }

        public void Clear()
        {
            _times.Clear();
        }
    }
}
