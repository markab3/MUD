using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.NpcTemplates
{
    // An NPC template (specs/NPC_TEMPLATES.md, collection "npc_template"): a reusable NPC definition kept in the library, organised by area. A data
    // library only: nothing in the game reads it yet. The id is "<area>.<local>" like a room key. A stat that is null is "not set": the default
    // applies (NpcTemplateRules.Default*), and nothing is stored for it. Field rules are NpcTemplateRules.
    public sealed class NpcTemplate : TemplateEntity
    {
        [BsonElement("maxHealth", Order = 7)] [BsonIgnoreIfNull] public int? MaxHealth { get; set; }
        [BsonElement("maxStamina", Order = 8)] [BsonIgnoreIfNull] public int? MaxStamina { get; set; }
        [BsonElement("maxAlacrity", Order = 9)] [BsonIgnoreIfNull] public int? MaxAlacrity { get; set; }
        [BsonElement("experience", Order = 10)] [BsonIgnoreIfNull] public long? Experience { get; set; }
        [BsonElement("strength", Order = 11)] [BsonIgnoreIfNull] public int? Strength { get; set; }
        [BsonElement("dexterity", Order = 12)] [BsonIgnoreIfNull] public int? Dexterity { get; set; }
        [BsonElement("intelligence", Order = 13)] [BsonIgnoreIfNull] public int? Intelligence { get; set; }
        [BsonElement("wisdom", Order = 14)] [BsonIgnoreIfNull] public int? Wisdom { get; set; }
        [BsonElement("constitution", Order = 15)] [BsonIgnoreIfNull] public int? Constitution { get; set; }
        [BsonElement("charisma", Order = 16)] [BsonIgnoreIfNull] public int? Charisma { get; set; }
    }
}
