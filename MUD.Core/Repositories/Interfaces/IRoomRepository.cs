using System.Collections.Generic;
using MongoDB.Bson;
using MUD.Core.GameObjects;
using MUD.Data;

namespace MUD.Core.Repositories.Interfaces
{
    public interface IRoomRepository : IRepository<Room>
    {
        // Every stored room, definition fields only (never Items). Stored documents: it never makes a stored room live.
        List<BsonDocument> ListDefinitions();

        // Every stored room (whole documents) that has the old field "shop", for the one-time ShopRoomMigration. Stored documents: it never makes a stored room live.
        List<BsonDocument> ListWithShopField();

        // Ids of the rooms that have an exit leading to the given room key.
        List<string> IdsWithExitTo(string key);

        // Every stored room as a document with only "_id" and "behaviors" (the behavior catalogue usage scan).
        List<BsonDocument> ListBehaviors();

        // Every stored room as a document with only "_id", "Items" and "search" (the one-time UsableItemMigration). Stored documents: it never makes a stored room live.
        List<BsonDocument> ListStoredItems();

        // The rooms (only "_id" and "search") that have a search reward copied from the item template with this id (specs/ITEM_TEMPLATES.md "Referenced by").
        List<BsonDocument> WithTemplateReward(string templateId);
    }
}
