using System;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The way back to the game thread, set by the host (World.TryRunOnGameThread). It runs work on the game thread and waits;
    /// true only when it ran and returned true. Without it there is no hand-over.
    /// </summary>
    internal sealed class GameThreadBridge
    {
        public Func<Func<bool>, bool> Runner { get; set; }
    }
}
