using System.Collections.Generic;
using System.Linq;
using MUD.Core.Deployment;

namespace MUD.Core.Modules
{
    /// <summary>The last lines a hand-over candidate printed, kept for the failure report.</summary>
    internal sealed class OutputTail
    {
        private readonly object _gate = new object();
        private readonly Queue<string> _lines = new Queue<string>();
        private const int MaxLines = 12;
        private const int MaxLineLength = 160;

        public void Add(string line)
        {
            if (line == null) { return; }
            string clean = ReleaseManifest.Clean(line, MaxLineLength);
            lock (_gate)
            {
                _lines.Enqueue(clean);
                while (_lines.Count > MaxLines) { _lines.Dequeue(); }
            }
        }

        public string Text()
        {
            lock (_gate) { return string.Join(" | ", _lines.Where(l => l.Length > 0)); }
        }
    }
}
