using MongoDB.Driver;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Wounds;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class WoundTypeRepository : AuthoredRepository<WoundType>, IWoundTypeRepository
    {
        public WoundTypeRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "wound_type") { }
    }
}
