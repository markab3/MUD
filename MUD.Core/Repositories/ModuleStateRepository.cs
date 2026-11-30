using MongoDB.Driver;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class ModuleStateRepository : Repository<ModuleStateDocument>, IModuleStateRepository
    {
        public ModuleStateRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, ModuleStateDocument.CollectionName) { }

        // ModuleStateStore keeps its own in-memory copy and writes through the persistence worker, which never touches a model cache here:
        // a cache in this repository could only go stale.
        protected override bool UsesCache { get { return false; } }
    }
}
