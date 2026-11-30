using MongoDB.Driver;
using MUD.Core.Generation.Terrains;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public abstract class TerrainScopedRepository<TModel> : AuthoredRepository<TModel>, ITerrainScopedRepository<TModel> where TModel : TerrainScopedEntity
    {
        protected TerrainScopedRepository(IMongoClient dbClient, string databaseName, string collectionName) : base(dbClient, databaseName, collectionName) { }

        public void CreateTerrainIndex() { CreateAscendingIndex("terrain"); }
    }

    public class DescriptionFragmentRepository : TerrainScopedRepository<DescriptionFragment>, IDescriptionFragmentRepository
    {
        public DescriptionFragmentRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "terrain_fragments") { }
    }

    public class FeatureTemplateRepository : TerrainScopedRepository<FeatureTemplate>, IFeatureTemplateRepository
    {
        public FeatureTemplateRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "terrain_features") { }
    }

    public class NeighborPhraseRepository : TerrainScopedRepository<NeighborPhrase>, INeighborPhraseRepository
    {
        public NeighborPhraseRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "terrain_neighbor_phrases") { }
    }
}
