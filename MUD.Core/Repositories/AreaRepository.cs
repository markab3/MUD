using MongoDB.Driver;
using MUD.Core.Areas;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class AreaRepository : AuthoredRepository<Area>, IAreaRepository
    {
        public AreaRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "area") { }
    }
}
