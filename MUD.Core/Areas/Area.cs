using MongoDB.Bson.Serialization.Attributes;
using MUD.Data;

namespace MUD.Core.Areas
{
    // An area record (collection "area"): the organisational entity behind a room's key prefix. The id is the prefix and never changes.
    // Field rules are AreaRules (MUD.Data). Name and description are never null: assigning null stores empty.
    public sealed class Area : AuthoredEntity
    {
        private string _name = string.Empty;
        private string _description = string.Empty;

        [BsonElement("name", Order = 1)]
        public string Name { get { return _name; } set { _name = value ?? string.Empty; } }

        [BsonElement("description", Order = 2)]
        public string Description { get { return _description; } set { _description = value ?? string.Empty; } }
    }
}
