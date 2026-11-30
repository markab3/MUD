using MUD.Core.Generation.Terrains;
using MUD.Data;

namespace MUD.Core.Repositories.Interfaces
{
    // The library's version counter (collection terrain_meta, document "library").
    public interface ILibraryMetaRepository : IRepository<LibraryMeta>
    {
        // The library version; null when the meta document does not exist (fresh install).
        int? GetVersion();

        // Creates the meta document with this version. No-op when it exists.
        void InitMeta(int version);

        // Increments the counter and returns the new value. Throws when there is no meta document.
        int BumpVersion();
    }
}
