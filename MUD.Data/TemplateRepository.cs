using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Driver;

namespace MUD.Data
{
    public abstract class TemplateRepository<TModel> : AuthoredRepository<TModel>, ITemplateRepository<TModel> where TModel : TemplateEntity
    {
        protected TemplateRepository(IMongoClient dbClient, string databaseName, string collectionName) : base(dbClient, databaseName, collectionName) { }

        public IReadOnlyList<TModel> List(string area)
        {
            if (string.IsNullOrEmpty(area)) { return List(); }
            return Search(t => t.Area == area).OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        }

        public int CountInArea(string area)
        {
            return Search(t => t.Area == area).Count();
        }
    }
}
