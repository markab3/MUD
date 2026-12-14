using System.Linq;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;

namespace MUD.Core.Fighting
{
    /// <summary>
    /// One fight between two livings (specs/COMBAT.md). A fight is mutual: each side fights the other. It exists only at runtime.
    /// </summary>
    public class Fight
    {
        /// <summary>A roll below this is a miss, and an adjusted roll below it is deflected.</summary>
        public const int MissBelow = 30;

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

        /// <summary>
        /// One attack of one side against the other (specs/WOUNDS.md section 6). Works out what happens and changes nothing: the caller
        /// applies the returned blow once both sides have resolved.
        /// </summary>
        public Blow Resolve(Living attacker, IDice dice)
        {
            Living defender = OtherSide(attacker);
            string you = attacker.SentenceDisplayName, target = defender.DisplayName;

            int roll = dice.Next(100);
            if (roll < MissBelow)
            {
                return new Blow(attacker, defender, null, "You miss " + target + ".", you + " misses you.", you + " misses " + target + ".");
            }

            BodyPart part = BodyPart.Pick(dice);
            var covering = defender.WornItems.Where(i => i.Kind == Armor.KindName && i.Covers.Contains(part.Name)).ToList();
            int adjusted = roll - covering.Sum(i => i.Armor);
            if (adjusted < MissBelow)
            {
                string armor = covering.OrderByDescending(i => i.Armor).First().ShortDescription;
                return new Blow(attacker, defender, null,
                    "Your blow at " + target + "'s " + part.Name + " is deflected by " + armor + ".",
                    you + "'s blow at your " + part.Name + " is deflected by " + armor + ".",
                    you + "'s blow at " + target + "'s " + part.Name + " is deflected by " + armor + ".");
            }

            // The first weapon the attacker holds: the first held item that is a Weapon.
            InventoryItem weapon = attacker.HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item).FirstOrDefault(i => i.Kind == Weapon.KindName);
            WoundBand band = weapon == null ? null : weapon.WoundBands.FirstOrDefault(b => b.Matches(part, adjusted));
            WoundType wound = band == null || attacker.World.WoundTypes == null ? null : attacker.World.WoundTypes.Get(band.Wound);
            if (wound == null)
            {
                return new Blow(attacker, defender, null,
                    "You hit " + target + "'s " + part.Name + ", but wound nothing.",
                    you + " hits your " + part.Name + ", but wounds nothing.",
                    you + " hits " + target + "'s " + part.Name + ", but wounds nothing.");
            }
            return new Blow(attacker, defender, wound,
                "You inflict a " + wound.Name + " on " + target + "'s " + part.Name + ".",
                you + " inflicts a " + wound.Name + " on your " + part.Name + ".",
                you + " inflicts a " + wound.Name + " on " + target + "'s " + part.Name + ".");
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
