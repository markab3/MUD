using System;
using System.Collections.Generic;

namespace MUD.Core.Events
{
    // The Before chains a living is waiting on (CORE_API 2.3; owner decisions D15, D62). While a chain waits, the living is
    // parked: CommandQueue holds its further commands ("Command queued."), but it still receives output and can still be
    // targeted, killed, moved or made to quit. "stop" ends the wait unless the commit has begun (the commit is one
    // synchronous step on the game thread, so a stop can only arrive before it). A living holds one of these
    // (Living.Parking). Runtime only. Game thread only.
    public sealed class Parking
    {
        private readonly List<BeforeChain> _waiting = new List<BeforeChain>();

        public bool IsParked { get { return _waiting.Count > 0; } }

        public void Register(BeforeChain chain)
        {
            _waiting.Add(chain);
        }

        public void Unregister(BeforeChain chain)
        {
            _waiting.Remove(chain);
        }

        // Ends every Before chain waited on; each chain's completion step then runs with a Cancelled result. Returns how
        // many were cancelled.
        public int Cancel()
        {
            if (_waiting.Count == 0) { return 0; }
            BeforeChain[] waiting = _waiting.ToArray();
            foreach (BeforeChain chain in waiting) { chain.Cancel(); }
            return waiting.Length;
        }

        // Starts a Before chain with begin (which passes its completion step to the dispatcher) and parks while it waits.
        // afterwards runs exactly once: inline when the answer is immediate, otherwise later on the game thread (parking
        // has ended by then).
        public void Run(Func<Action<BeforeOutcome>, BeforeChain> begin, Action<BeforeOutcome> afterwards)
        {
            BeforeChain chain = null;
            chain = begin(outcome =>
            {
                if (chain != null) { _waiting.Remove(chain); }
                afterwards(outcome);
            });
            if (chain != null && !chain.IsComplete) { _waiting.Add(chain); }
        }
    }
}
