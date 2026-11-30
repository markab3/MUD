using MongoDB.Driver;
using MUD.Core.Generation.Terrains;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class TerrainTypeRepository : AuthoredRepository<TerrainType>, ITerrainTypeRepository
    {
        public TerrainTypeRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "terrain_type") { }
    }
}
