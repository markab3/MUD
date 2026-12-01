using MUD.Core.GameObjects;

namespace MUD.Core.Fighting
{
    /// <summary>
    /// One fight between two livings (specs/COMBAT.md). A fight is mutual: each side fights the other. It exists only at runtime.
    /// </summary>
    public class Fight
    {
        public Living Attacker { get; }

        public Living Defender { get; }

        /// <summary>Heartbeats the two have spent in the same room since the last round of messages.</summary>
        public int BeatsTogether { get; set; }

        public Fight(Living attacker, Living defender)
        {
            Attacker = attacker;
            Defender = defender;
        }

        public bool Involves(Living living)
        {
            return ReferenceEquals(Attacker, living) || ReferenceEquals(Defender, living);
        }

        /// <summary>The living on the other side of this fight from the given one.</summary>
        public Living OtherSide(Living living)
        {
            return ReferenceEquals(Attacker, living) ? Defender : Attacker;
        }

        public bool IsBetween(Living one, Living other)
        {
            return Involves(one) && Involves(other) && !ReferenceEquals(one, other);
        }

        /// <summary>The room both are in, or null when they are apart (or either is nowhere).</summary>
        public Room SharedRoom
        {
            get
            {
                Room room = Attacker.CurrentLocation;
                return room != null && ReferenceEquals(room, Defender.CurrentLocation) ? room : null;
            }
        }
    }
}
