using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;

namespace MUD.Data
{
    // An authored record: an organisational or library definition written by creators (areas, item templates, NPC templates, seed maps).
    // Its id is chosen by the author (area prefix, "<area>.<local>" template id, map name) and is never generated, and every write by
    // the repository stamps who wrote it and when ("updatedAt" / "updatedBy" in the stored document).
    public abstract class AuthoredEntity : Entity
    {
        protected AuthoredEntity()
        {
            // Entity gives every new object a generated id; an authored record has no id until its author names it.
            Id = null;
        }

        // Set by AuthoredRepository on every write.
        [BsonElement("updatedAt")]
        public DateTime UpdatedAt { get; set; }

        [BsonElement("updatedBy")]
        public string UpdatedBy { get; set; } = string.Empty;

        // The record as it is stored, without the write stamp: what an audit row of a create or delete shows.
        public BsonDocument ToDefinitionDocument()
        {
            // The concrete type is the nominal type, as in the collection: no "_t" discriminator.
            BsonDocument document = this.ToBsonDocument(GetType());
            document.Remove("updatedAt");
            document.Remove("updatedBy");
            return document;
        }

        // An independent copy (same stored shape), so a write can be stamped without changing the caller's object.
        public TModel CopyOf<TModel>() where TModel : AuthoredEntity
        {
            return BsonSerializer.Deserialize<TModel>(this.ToBsonDocument(typeof(TModel)));
        }
    }
}
