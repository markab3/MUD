using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core.Administration;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    // The audit trail (collection "audit"). Append-only: it is reached through IAuditRepository, which offers only Insert, SetOutcome and Query.
    // Nothing is cached (rows are never read back as live objects). Update and Delete of the base class exist on this concrete class only
    // and no code calls them.
    public class AuditRepository : Repository<AuditRecord>, IAuditRepository
    {
        public AuditRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "audit") { }

        protected override bool UsesCache { get { return false; } }

        public void Insert(IReadOnlyList<AuditRecord> rows)
        {
            if (rows == null || rows.Count == 0) { return; }
            InsertMany(rows);
        }

        public void SetOutcome(IReadOnlyList<string> ids, bool applied)
        {
            if (ids == null || ids.Count == 0) { return; }
            var objectIds = new BsonArray(ids.Select(i => (BsonValue)ObjectId.Parse(i)));
            var update = applied
                ? new BsonDocument("$set", new BsonDocument("Applied", true))
                : new BsonDocument("$set", new BsonDocument { { "Applied", false }, { "Rejected", true } });
            UpdateMany(new BsonDocument("_id", new BsonDocument("$in", objectIds)), update);
        }

        public AuditPage Query(string entity, string entityId, int page, int pageSize)
        {
            var filter = new BsonDocument();
            if (!string.IsNullOrEmpty(entity)) { filter["Entity"] = entity; }
            if (!string.IsNullOrEmpty(entityId)) { filter["EntityId"] = entityId; }
            int total;
            List<AuditRecord> rows = FindPage(new BsonDocumentFilterDefinition<AuditRecord>(filter),
                Builders<AuditRecord>.Sort.Descending("At").Descending("_id"), (page - 1) * pageSize, pageSize, out total);
            return new AuditPage { Items = rows, Total = total };
        }
    }
}
