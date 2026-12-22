using System.Collections.Generic;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories {
    public class PlayerRepository : Repository<Player>, IPlayerRepository
    {
        // Inclusion projection that does not name the password, so a listing never loads it.
        private static readonly BsonDocument SummaryProjection = new BsonDocument
        {
            { "PlayerName", 1 }, { "NameKey", 1 }, { "ShortDescription", 1 }, { "LongDescription", 1 }, { "Race", 1 }, { "Gender", 1 }, { "Class", 1 },
            { "CurrentLocationId", 1 }, { "Retired", 1 }, { PlayerFields.Roles, 1 },
        };

        public PlayerRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "player") { }

        public void CreateNameKeyIndex()
        {
            CreateUniqueStringIndex("NameKey", "NameKey_unique");
        }

        public List<BsonDocument> ListSummaries(string nameFilter, bool descending, int page, int pageSize, out int total)
        {
            return FindDocumentsPage(NameFilter(nameFilter), SummaryProjection, new BsonDocument("NameKey", descending ? -1 : 1), (page - 1) * pageSize, pageSize, out total);
        }

        // Case-insensitive substring on PlayerName. The text is escaped, so it can never act as a pattern.
        private static BsonDocument NameFilter(string nameFilter)
        {
            string text = (nameFilter ?? string.Empty).Trim();
            if (text.Length == 0) { return new BsonDocument(); }
            return new BsonDocument("PlayerName", new BsonRegularExpression(Regex.Escape(text), "i"));
        }

        public BsonDocument FindSummary(string nameKey)
        {
            if (string.IsNullOrEmpty(nameKey)) { return null; }
            List<BsonDocument> found = FindDocuments(new BsonDocument("NameKey", nameKey), SummaryProjection);
            return found.Count == 0 ? null : found[0];
        }

        public List<BsonDocument> ListGuildCommandsAndBehaviors()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "guild", 1 }, { "KnownCommands", 1 }, { "behaviors", 1 } });
        }

        public List<BsonDocument> ListStoredItems()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "Inventory", 1 }, { "WornItems", 1 }, { "HeldItems", 1 } });
        }

        public List<BsonDocument> ListStoredSkills()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "skills", 1 } });
        }

        public List<BsonDocument> ListStoredGold()
        {
            return FindDocuments(new BsonDocument(), new BsonDocument { { "gold", 1 }, { "purse", 1 } });
        }

        public int CountAdmins()
        {
            return CountDocuments(new BsonDocument(PlayerFields.RolesAdmin, true));
        }
    }
}
