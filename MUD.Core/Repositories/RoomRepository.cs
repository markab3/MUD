using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories {
    public class RoomRepository : Repository<Room>, IRoomRepository
    {
        public RoomRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "room") { }

        // Copy authored definition fields onto the live room so players inside it keep their
        // room object; Items and Occupants (state) are left alone. A stored room of another kind than the live one
        // (the importer changed its kind) takes the live room's place: the people and the items move to a room of the new kind.
        protected override void RefreshCached(Room cached, Room fresh)
        {
            if (cached.GetType() != fresh.GetType())
            {
                Room changed = cached.ChangedTo(fresh.Kind);
                cached.PassPeopleTo(changed);
                changed.ApplyDefinition(fresh);
                Recache(changed);
                return;
            }
            cached.ApplyDefinition(fresh);
        }

        public List<BsonDocument> ListDefinitions()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument
            {
                { "_t", 1 }, { "ShortDescription", 1 }, { "LongDescription", 1 }, { "Area", 1 }, { "X", 1 }, { "Y", 1 }, { "Z", 1 }, { "Exits", 1 },
            });
        }

        public List<BsonDocument> ListWithShopField()
        {
            return FindDocuments(new BsonDocument("shop", new BsonDocument("$exists", true)), null);
        }

        public List<string> IdsWithExitTo(string key)
        {
            var filter = new BsonDocument("Exits", new BsonDocument("$elemMatch", new BsonDocument("DestinationId", key)));
            return FindDocuments(filter, new BsonDocument("_id", 1)).Select(d => d["_id"].ToString()).ToList();
        }

        public List<BsonDocument> ListBehaviors()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "_id", 1 }, { "behaviors", 1 } });
        }

        public List<BsonDocument> ListStoredItems()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "_id", 1 }, { "Items", 1 }, { "search", 1 } });
        }

        public List<BsonDocument> WithTemplateReward(string templateId)
        {
            var filter = new BsonDocument("search.entries", new BsonDocument("$elemMatch", new BsonDocument("reward.templateId", templateId)));
            return FindDocuments(filter, new BsonDocument { { "_id", 1 }, { "search", 1 } });
        }
    }
}
