using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.Wounds
{
    // A wound type of the wound library (specs/WOUNDS.md 7.1). Collection "wound_type"; the id is chosen by the author and never changes.
    // The effects are added to the maximum of the vital (a negative number lowers it); every wound of a type has the same size whoever
    // carries it. Duration is in heartbeats. PerHeartbeat, when set, is the id of a wound type added to the living on each heartbeat while
    // this wound lasts (the bleed).
    public sealed class WoundType : AuthoredEntity
    {
        private string _name = string.Empty;
        private string _damageType = string.Empty;
        private WoundMessages _messages = new WoundMessages();

        [BsonElement("name", Order = 1)]
        public string Name { get { return _name; } set { _name = value ?? string.Empty; } }

        [BsonElement("health", Order = 2)]
        public short Health { get; set; }

        [BsonElement("fatigue", Order = 3)]
        public short Fatigue { get; set; }

        [BsonElement("alacrity", Order = 4)]
        public short Alacrity { get; set; }

        [BsonElement("duration", Order = 5)]
        public int Duration { get; set; } = 1;

        [BsonElement("perHeartbeat", Order = 6)]
        [BsonIgnoreIfNull]
        public string PerHeartbeat { get; set; }

        [BsonElement("messages", Order = 7)]
        public WoundMessages Messages { get { return _messages; } set { _messages = value ?? new WoundMessages(); } }

        [BsonElement("version", Order = 8)]
        public int Version { get; set; } = 1;

        // The kind of damage that causes this wound: a plain lower case string (letters, digits and underscores, at most 30), no fixed list in code
        // (piercing, slashing, cleaving and blunt for the weapon wounds, bleeding for the bleed). A record stored before the field existed reads as "".
        [BsonElement("damageType", Order = 9)]
        public string DamageType { get { return _damageType; } set { _damageType = value ?? string.Empty; } }
    }

    // The texts of a wound type. {actor} and {target} stand for the names of the two livings. An empty text is not sent.
    public sealed class WoundMessages
    {
        private string _inflictedActor = string.Empty, _inflictedTarget = string.Empty, _inflictedRoom = string.Empty, _healed = string.Empty;

        // To the one who inflicted the wound.
        [BsonElement("inflictedActor", Order = 1)]
        public string InflictedActor { get { return _inflictedActor; } set { _inflictedActor = value ?? string.Empty; } }

        // To the one wounded.
        [BsonElement("inflictedTarget", Order = 2)]
        public string InflictedTarget { get { return _inflictedTarget; } set { _inflictedTarget = value ?? string.Empty; } }

        // To the rest of the room.
        [BsonElement("inflictedRoom", Order = 3)]
        public string InflictedRoom { get { return _inflictedRoom; } set { _inflictedRoom = value ?? string.Empty; } }

        // To the one wounded when the wound heals.
        [BsonElement("healed", Order = 4)]
        public string Healed { get { return _healed; } set { _healed = value ?? string.Empty; } }

        public static string Fill(string text, string actor, string target)
        {
            return text.Replace("{actor}", actor ?? string.Empty).Replace("{target}", target ?? string.Empty);
        }
    }
}
