using System.Collections.Generic;
using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Fighting
{
    /// <summary>
    /// The owner of every active fight in a world (specs/COMBAT.md). Runtime only: nothing here is stored.
    /// </summary>
    public class Combat
    {
        /// <summary>A round (each fighter attacks once) happens on every this-many heartbeats the two spend in the same room.</summary>
        public const int HeartbeatsPerRound = 3;

        /// <summary>The chance of the attack rolls and the body parts. Tests set a fake with fixed values.</summary>
        public IDice Dice { get; set; } = new RandomDice();

        private readonly List<Fight> _fights = new List<Fight>();

        public IReadOnlyList<Fight> Fights { get { return _fights.ToList(); } }

        public bool IsFighting(Living one, Living other)
        {
            return _fights.Any(f => f.IsBetween(one, other));
        }

        public IReadOnlyList<Fight> FightsOf(Living living)
        {
            return _fights.Where(f => f.Involves(living)).ToList();
        }

        /// <summary>Starts a mutual fight. Returns null (and changes nothing) when the two are already fighting each other.</summary>
        public Fight Begin(Living attacker, Living defender)
        {
            if (IsFighting(attacker, defender)) { return null; }
            var fight = new Fight(attacker, defender);
            _fights.Add(fight);
            return fight;
        }

        /// <summary>Ends one fight: the single place a fight is dropped, so nothing keeps a reference to it.</summary>
        public void End(Fight fight)
        {
            _fights.Remove(fight);
        }

        /// <summary>Ends every fight the living is in. Called when a living leaves the world.</summary>
        public void EndFightsOf(Living living)
        {
            foreach (Fight fight in FightsOf(living)) { End(fight); }
        }

        /// <summary>Called from the world's heartbeat. For each fight whose two are together, counts a beat and runs a round every HeartbeatsPerRound.</summary>
        public void Heartbeat()
        {
            foreach (Fight fight in _fights.ToList())
            {
                Room room = fight.SharedRoom;
                if (room == null) { continue; }

                fight.BeatsTogether++;
                if (fight.BeatsTogether < HeartbeatsPerRound) { continue; }
                fight.BeatsTogether = 0;

                // Both sides attack in the same round: both are worked out first, then both are applied.
                // A dual wielder attacks with each held weapon (main hand first, then offhand); anyone else attacks once.
                List<Blow> blows = fight.ResolveRound(fight.Attacker, Dice);
                blows.AddRange(fight.ResolveRound(fight.Defender, Dice));
                foreach (Blow blow in blows) { blow.Apply(); }
                foreach (Blow blow in blows) { blow.Defender.CheckDeath(); }
            }
        }
    }
}
