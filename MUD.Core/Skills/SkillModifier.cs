using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.Skills
{
    // A timed change to one skill level on a living (specs/SKILLS.md 3.8): who gave it, which skill (its key), a signed whole amount and the
    // heartbeats left. It is also the stored form, like Wound.
    public sealed class SkillModifier
    {
        [BsonElement("source")]
        public string Source { get; set; }

        [BsonElement("skill")]
        public string Skill { get; set; }

        [BsonElement("amount")]
        public int Amount { get; set; }

        [BsonElement("remaining")]
        public int Remaining { get; set; }
    }
}
