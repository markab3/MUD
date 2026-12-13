using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Core.Knowledge
{
    // One knowledge item (specs/SKILLS.md 5.1): a guid and one or more tag and amount pairs. This is also the stored form,
    // { guid, tags: { tag: amount } }. The setters are public only for the serializer; items are made valid through KnowledgeList.Add.
    public sealed class KnowledgeItem
    {
        [BsonElement("guid")]
        public string Guid { get; set; }

        [BsonElement("tags")]
        public Dictionary<string, int> Tags { get; set; }
    }
}
