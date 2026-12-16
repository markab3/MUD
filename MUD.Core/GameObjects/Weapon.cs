using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Skills;

namespace MUD.Core.GameObjects
{
    // A weapon (specs/ITEM_KINDS.md): held in one or two hands, with the wound bands of what it inflicts (specs/WOUNDS.md 7.3) and the two skills
    // it is used with, stored as the skill keys of specs/SKILLS.md 3.1. Not wearable. Nothing reads handling and damage in combat yet.
    public class Weapon : InventoryItem, IHoldable
    {
        public const string KindName = "weapon";

        // The valid words of the two skills, in the order of the skill list.
        public static readonly IReadOnlyList<string> Handlings = new[] { Skill.Small.Key, Skill.OneHanded.Key, Skill.TwoHanded.Key, Skill.Polearm.Key };
        public static readonly IReadOnlyList<string> Damages = new[] { Skill.Piercing.Key, Skill.Slashing.Key, Skill.Cleaving.Key, Skill.Blunt.Key };

        public override string Kind { get { return KindName; } }

        [BsonElement("hands")]
        [BsonDefaultValue((byte)0)]
        [BsonIgnoreIfDefault]
        public byte Hands { get { return (byte)Properties.Hands; } set { Properties.Hands = value; } }

        public override bool OwnsWoundBands { get { return true; } }

        // small, one-handed, two-handed or polearm; null or empty = not set.
        [BsonElement("handling")]
        public string Handling { get; set; }

        public bool ShouldSerializeHandling() { return !string.IsNullOrEmpty(Handling); }

        // piercing, slashing, cleaving or blunt; null or empty = not set.
        [BsonElement("damage")]
        public string Damage { get; set; }

        public bool ShouldSerializeDamage() { return !string.IsNullOrEmpty(Damage); }

        // Null when the weapon fields may be stored, otherwise the first rule broken (a fixed sentence, nothing echoed).
        public static string Check(int hands, string handling, string damage)
        {
            if (hands != 1 && hands != 2) { return "a weapon is held: hands must be 1 (one-handed) or 2 (two-handed)."; }
            if (!string.IsNullOrEmpty(handling) && !Handlings.Contains(handling)) { return "handling must be empty or one of: " + string.Join(", ", Handlings) + "."; }
            if (!string.IsNullOrEmpty(damage) && !Damages.Contains(damage)) { return "damage must be empty or one of: " + string.Join(", ", Damages) + "."; }
            return null;
        }
    }
}
