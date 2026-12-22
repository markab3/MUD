using System.Collections.Generic;
using MongoDB.Bson;
using MUD.Core.GameObjects;
using MUD.Data;

namespace MUD.Core.Repositories.Interfaces
{
    public interface IPlayerRepository : IRepository<Player>
    {
        // Idempotently creates the unique index on Player.NameKey. Throws if the server refuses it.
        void CreateNameKeyIndex();

        // Stored player documents for the admin listing (name key, name, race, class, gender, location, retired, roles), sorted by name key,
        // filtered by a case-insensitive substring of the name (null or empty: all). page is 1-based. The password is never read.
        // Reads stored documents only: it never makes a stored player live.
        List<BsonDocument> ListSummaries(string nameFilter, bool descending, int page, int pageSize, out int total);

        // One stored player document (same fields as the listing), or null.
        BsonDocument FindSummary(string nameKey);

        // Stored documents of every player reduced to _id, guild, KnownCommands and behaviors, for the one-time ThievesGuildHideMigration.
        // Reads stored documents only: it never makes a stored player live.
        List<BsonDocument> ListGuildCommandsAndBehaviors();

        // Stored documents of every player reduced to _id, Inventory, WornItems and HeldItems, for the one-time UsableItemMigration.
        // Reads stored documents only: it never makes a stored player live.
        List<BsonDocument> ListStoredItems();

        // Stored documents of every player reduced to _id and skills, for the one-time FightingStylesMigration.
        // Reads stored documents only: it never makes a stored player live.
        List<BsonDocument> ListStoredSkills();

        // Stored documents of every player reduced to _id, gold and purse, for the one-time GoldToCoinsMigration.
        // Reads stored documents only: it never makes a stored player live.
        List<BsonDocument> ListStoredGold();

        // How many players hold the admin flag in their roles component.
        int CountAdmins();
    }
}
