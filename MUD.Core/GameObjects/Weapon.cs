using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Skills;

namespace MUD.Core.GameObjects
{
    // A weapon (specs/ITEM_KINDS.md): held in one or two hands, with the wound bands of what it inflicts (specs/WOUNDS.md 7.3), its damage skill
    // (a stored skill key of specs/SKILLS.md 3.1) and whether it is a polearm. Not wearable. The fighting style is not the weapon's: it comes from
    // what the living holds (MUD.Core.Fighting.HeldFightingStyle). Nothing reads damage in combat yet.
    public class Weapon : InventoryItem, IHoldable
    {
        public const string KindName = "weapon";

        // The valid words of the damage skill, in the order of the skill list.
        public static readonly IReadOnlyList<string> Damages = new[] { Skill.Piercing.Key, Skill.Slashing.Key, Skill.Cleaving.Key, Skill.Blunt.Key };

        public override string Kind { get { return KindName; } }

        [BsonElement("hands")]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)Properties.Hands; } set { Properties.Hands = value; } }

        public override bool OwnsWoundBands { get { return true; } }

        // True for a polearm, which needs two hands (Hands 2); a two-handed weapon that is not a polearm has this false. Not stored when false.
        [BsonElement("polearm")]
        [BsonDefaultValue(false)]
        [BsonIgnoreIfDefault]
        public bool Polearm { get; set; }

        // piercing, slashing, cleaving or blunt; null or empty = not set.
        [BsonElement("damage")]
        public string Damage { get; set; }

        public bool ShouldSerializeDamage() { return !string.IsNullOrEmpty(Damage); }

        // Null when the weapon fields may be stored, otherwise the first rule broken (a fixed sentence, nothing echoed).
        public static string Check(int hands, bool polearm, string damage)
        {
            if (hands != 1 && hands != 2) { return "a weapon is held: hands must be 1 (one-handed) or 2 (two-handed)."; }
            if (polearm && hands != 2) { return "a polearm needs two hands: hands must be 2."; }
            if (!string.IsNullOrEmpty(damage) && !Damages.Contains(damage)) { return "damage must be empty or one of: " + string.Join(", ", Damages) + "."; }
            return null;
        }
    }
}
