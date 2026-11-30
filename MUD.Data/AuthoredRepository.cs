using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Driver;

namespace MUD.Data
{
    // Repository of authored records. Plain data, not live game objects, so nothing is cached (Repository.UsesCache is false): every read goes to
    // the collection and returns a fresh instance. Core is the only process that writes these collections, but the importer, the commands and
    // the startup seeding all write besides the admin API, and without a cache none of them can leave another's view stale.
    public abstract class AuthoredRepository<TModel> : Repository<TModel>, IAuthoredRepository<TModel> where TModel : AuthoredEntity
    {
        protected AuthoredRepository(IMongoClient dbClient, string databaseName, string collectionName) : base(dbClient, databaseName, collectionName) { }

        protected override bool UsesCache { get { return false; } }

        public IReadOnlyList<TModel> List()
        {
            return GetAll().OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
        }

        public bool Insert(TModel model, string updatedBy)
        {
            try { Insert(Stamped(model, updatedBy)); return true; }
            catch (DuplicateKeyException) { return false; }
        }

        public bool Replace(TModel model, string updatedBy)
        {
            return ReplaceExisting(Stamped(model, updatedBy));
        }

        public bool Delete(string id)
        {
            return DeleteById(id);
        }

        private static TModel Stamped(TModel model, string updatedBy)
        {
            TModel copy = model.CopyOf<TModel>();
            copy.UpdatedAt = DateTime.UtcNow;
            copy.UpdatedBy = updatedBy ?? string.Empty;
            return copy;
        }
    }
}
