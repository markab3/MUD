using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.Wounds
{
    // An active wound on a living (specs/WOUNDS.md 7.2): the wound type id and the heartbeats left. No effect numbers are stored; they are
    // read from the wound library.
    public sealed class Wound
    {
        [BsonElement("type")]
        public string Type { get; set; }

        [BsonElement("remaining")]
        public int Remaining { get; set; }
    }
}
