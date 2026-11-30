using MUD.Core.Generation.Terrains;
using MUD.Data;

namespace MUD.Core.Repositories.Interfaces
{
    // The repository of a library entity scoped to one terrain type (fragments, feature templates, neighbour phrases).
    public interface ITerrainScopedRepository<TModel> : IAuthoredRepository<TModel> where TModel : TerrainScopedEntity
    {
        // Idempotently creates the index on "terrain" (specs/TERRAIN_GENERATORS.md section 6.3). Throws if the server refuses it.
        void CreateTerrainIndex();
    }
}
