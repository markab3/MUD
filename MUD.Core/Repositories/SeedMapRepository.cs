using MongoDB.Driver;
using MUD.Core.Generation;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class SeedMapRepository : AuthoredRepository<SeedMap>, ISeedMapRepository
    {
        public SeedMapRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "seed_map") { }
    }
}
