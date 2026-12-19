using System.Collections.Generic;
using System.Linq;
using MUD.Core.Formatting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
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
        public List<Blow> ResolveRound(Living attacker, IDice dice)
        {
            HeldFightingStyle held = new HeldFightingStyle(attacker);
            // No weapon held: one attack for each innate weapon (a held weapon replaces them, the hands are full). A living whose innate list is
            // empty makes the one weaponless attack, as before innate weapons existed.
            if (held.MainHand == null && attacker.InnateWeapons.Count > 0) { return attacker.InnateWeapons.Select(w => Resolve(attacker, dice, w)).ToList(); }
            if (held.Style != Skill.DualWielding) { return new List<Blow> { Resolve(attacker, dice) }; }
            // Main hand is the first held weapon, offhand the second, in the order of the living's held items.
            return new List<Blow> { Resolve(attacker, dice, held.MainHand, true), Resolve(attacker, dice, held.OffHand, true) };
        }

        public Blow Resolve(Living attacker, IDice dice)
        {
            // The first weapon the attacker holds: the first held item that is a Weapon.
            return Resolve(attacker, dice, attacker.HeldItems.Where(h => h != null && h.Item != null).Select(h => h.Item).FirstOrDefault(i => i.Kind == Weapon.KindName), false);
        }

        /// <summary>One attack with the given weapon (null = none). When named, each text says which weapon struck (a dual wielder attacks with two).</summary>
        public Blow Resolve(Living attacker, IDice dice, InventoryItem weapon, bool named)
        {
            return Resolve(attacker, dice, named && weapon != null ? " with " + weapon.ShortDescription : string.Empty, weapon == null ? null : weapon.WoundBands);
        }

        /// <summary>One attack with an innate weapon of the attacker. The texts always name it: " with a fist", " with a bite".</summary>
        public Blow Resolve(Living attacker, IDice dice, InnateWeapon weapon)
        {
            return Resolve(attacker, dice, " with " + weapon.Name.GetArticle() + " " + weapon.Name, weapon.WoundBands);
        }

        // The attack itself: the weapon is only its text (" with ..." or empty) and its wound bands (null = none). Public so a spell (specs/SPELLS.md) can attack with its own bands.
        public Blow Resolve(Living attacker, IDice dice, string with, List<WoundBand> bands)
        {
            Living defender = OtherSide(attacker);
            string you = attacker.SentenceDisplayName, target = defender.DisplayName;

            int roll = dice.Next(100);
            if (roll < MissBelow)
            {
                return new Blow(attacker, defender, null, "You miss " + target + with + ".", you + " misses you" + with + ".", you + " misses " + target + with + ".");
            }

            BodyPart part = BodyPart.Pick(dice);
            var covering = defender.WornItems.Where(i => i.Kind == Armor.KindName && i.Covers.Contains(part.Name)).ToList();
            int adjusted = roll - covering.Sum(i => i.Armor);
            if (adjusted < MissBelow)
            {
                string armor = covering.OrderByDescending(i => i.Armor).First().ShortDescription;
                return new Blow(attacker, defender, null,
                    "Your blow at " + target + "'s " + part.Name + " is deflected by " + armor + with + ".",
                    you + "'s blow at your " + part.Name + " is deflected by " + armor + with + ".",
                    you + "'s blow at " + target + "'s " + part.Name + " is deflected by " + armor + with + ".");
            }

            WoundBand band = bands == null ? null : bands.FirstOrDefault(b => b.Matches(part, adjusted));
            WoundType wound = band == null || attacker.World.WoundTypes == null ? null : attacker.World.WoundTypes.Get(band.Wound);
            if (wound == null)
            {
                return new Blow(attacker, defender, null,
                    "You hit " + target + "'s " + part.Name + with + ", but wound nothing.",
                    you + " hits your " + part.Name + with + ", but wounds nothing.",
                    you + " hits " + target + "'s " + part.Name + with + ", but wounds nothing.");
            }
            return new Blow(attacker, defender, wound,
                "You inflict a " + wound.Name + " on " + target + "'s " + part.Name + with + ".",
                you + " inflicts a " + wound.Name + " on your " + part.Name + with + ".",
                you + " inflicts a " + wound.Name + " on " + target + "'s " + part.Name + with + ".");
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
