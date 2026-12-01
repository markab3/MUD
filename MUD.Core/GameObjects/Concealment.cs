using System;

namespace MUD.Core.GameObjects
{
    /// <summary>
    /// The hidden state of one living and the one rule about who can see a hidden living (specs/STEALTH.md). Runtime only: it is
    /// never stored, so a restart, a quit or a disconnect leaves everyone visible. Living owns one of these; everything else asks
    /// Living (IsHidden, IsVisibleTo, Hide, Reveal) rather than holding a flag of its own.
    /// </summary>
    public sealed class Concealment
    {
        private readonly Living _owner;

        public Concealment(Living owner)
        {
            if (owner == null) { throw new ArgumentNullException(nameof(owner)); }
            _owner = owner;
        }

        public bool IsHidden { get; private set; }

        /// <summary>Goes into hiding. False (and no change) when already hidden.</summary>
        public bool Conceal()
        {
            if (IsHidden) { return false; }
            IsHidden = true;
            return true;
        }

        /// <summary>Comes out of hiding. False (and no change) when not hidden.</summary>
        public bool Reveal()
        {
            if (!IsHidden) { return false; }
            IsHidden = false;
            return true;
        }

        /// <summary>The visibility rule: a hidden living is invisible to everyone but itself.</summary>
        public bool IsVisibleTo(Living viewer)
        {
            return !IsHidden || ReferenceEquals(viewer, _owner);
        }
    }
}
