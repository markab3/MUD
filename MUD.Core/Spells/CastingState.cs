using System;
using MUD.Core.GameObjects;

namespace MUD.Core.Spells
{
    // What a living has of casting (specs/SPELLS.md section 3): the cast in progress and the alacrity spent on casting. A living holds one of these
    // (Living.CastState). The cast is runtime only; the spent alacrity is stored with the living as "alacritySpent" (Living.AlacritySpent). Game thread only.
    public sealed class CastingState
    {
        // What casting has spent and not yet got back: taken off the derived Alacrity, and it comes back by AlacrityRecoveredPerHeartbeat each
        // heartbeat (chosen).
        public const int AlacrityRecoveredPerHeartbeat = 10;

        private readonly Living _owner;
        private int _alacritySpent;

        public CastingState(Living owner)
        {
            _owner = owner;
        }

        // The cast in progress, or null. One at a time.
        public SpellCast Current { get; private set; }

        public int AlacritySpent { get { return _alacritySpent; } set { _alacritySpent = value < 0 ? 0 : value; } }

        public void SpendAlacrity(int amount)
        {
            AlacritySpent += amount;
            _owner.TrackNpcClock();
        }

        /// <summary>One heartbeat of spent alacrity: AlacrityRecoveredPerHeartbeat comes back, down to 0.</summary>
        public void AgeAlacrity()
        {
            if (AlacritySpent > 0) { AlacritySpent = Math.Max(0, AlacritySpent - AlacrityRecoveredPerHeartbeat); }
        }

        /// <summary>Starts casting the spell at the target (null when the spell has no target). The cast command has checked and charged the caster.</summary>
        public void BeginCasting(Spell spell, GameObject target)
        {
            Current = new SpellCast(_owner, this, spell, target);
            _owner.TrackNpcClock();
            Current.Begin();
        }

        /// <summary>One heartbeat of the cast in progress, if any.</summary>
        public void AgeCasting()
        {
            if (Current != null) { Current.Beat(); }
        }

        /// <summary>Ends the cast in progress and tells the caster why ("you moved"). Nothing is refunded: the alacrity is gone and no component was taken yet. With no cast in progress nothing happens.</summary>
        public void InterruptCasting(string reason)
        {
            if (Current == null) { return; }
            Spell spell = Current.Spell;
            Current = null;
            _owner.ReceiveMessage(string.Format("Your {0} spell is interrupted because {1}.", spell.DisplayName, reason));
        }

        // The cast has run its effect: no cast is in progress any more.
        internal void EndCast()
        {
            Current = null;
        }
    }
}
