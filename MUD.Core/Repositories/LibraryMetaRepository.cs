using MongoDB.Driver;
using MUD.Core.Generation.Terrains;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    // Not cached: the version is the one value another writer (the importer path, a second core start) may change under us.
    public class LibraryMetaRepository : Repository<LibraryMeta>, ILibraryMetaRepository
    {
        public LibraryMetaRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "terrain_meta") { }

        protected override bool UsesCache { get { return false; } }

        public int? GetVersion()
        {
            LibraryMeta meta = Get(LibraryMeta.LibraryId);
            return meta == null ? (int?)null : meta.Version;
        }

        public void InitMeta(int version)
        {
            try { Insert(new LibraryMeta { Version = version, SeededAt = System.DateTime.UtcNow }); }
            catch (DuplicateKeyException) { }
        }

        public int BumpVersion()
        {
            return IncrementField(LibraryMeta.LibraryId, "version");
        }
    }
}
