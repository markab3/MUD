using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Administration
{
    /// <summary>
    /// What the Admin service needs from the running game. World provides it (WorldAdminHost); tests provide a fake that runs work on the
    /// calling thread. Everything that touches live game objects runs through TryRunOnGameThread (owner rule: all world change goes
    /// through the single game thread).
    /// </summary>
    public interface IAdminHost
    {
        /// <summary>
        /// Runs the work on the game thread and waits for it, for a bounded time. Returns false when the work did not run (the game is
        /// stopping, the queue is full or the wait ran out before it started). A work item that throws also returns false.
        /// </summary>
        bool TryRunOnGameThread<T>(Func<T> work, out T result);

        /// <summary>The default room key, or null when none is configured. That room can never be deleted.</summary>
        string StartRoomKey { get; }

        /// <summary>The login throttle shared with telnet (D43). The key is the address the front end passes in.</summary>
        bool IsThrottled(string remoteKey);

        void RecordLoginOutcome(string remoteKey, bool success);

        /// <summary>True while the player is in the world (game thread only).</summary>
        bool IsOnline(Player player);
    }

    /// <summary>The Admin service's view of a running World.</summary>
    public sealed class WorldAdminHost : IAdminHost
    {
        private readonly World _world;
        private readonly IServiceProvider _services;
        private readonly WorldSettings _settings;
        private readonly string _startRoomKey;

        public WorldAdminHost(World world, IServiceProvider services, WorldSettings settings)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _services = services;
            _settings = settings;
            _startRoomKey = string.IsNullOrWhiteSpace(settings.StartRoomKey) ? null : settings.StartRoomKey;
        }

        public string StartRoomKey { get { return _startRoomKey; } }

        public bool TryRunOnGameThread<T>(Func<T> work, out T result)
        {
            return _world.TryRunOnGameThread(work, out result);
        }

        public bool IsThrottled(string remoteKey)
        {
            return _world.IsThrottled(remoteKey);
        }

        public void RecordLoginOutcome(string remoteKey, bool success)
        {
            _world.RecordLoginOutcome(remoteKey, success);
        }

        public bool IsOnline(Player player)
        {
            return _world.Players.Contains(player);
        }

        /// <summary>
        /// Builds the Admin service logic (phase 6, card P6-1) on this world: web session tokens, room and player edits and the audit trail.
        /// Core is the only process that talks to the database, so the Admin service reads and writes it from here.
        /// </summary>
        public AdminApi CreateAdminApi()
        {
            // Area records (specs/ADMIN_API.md "Areas"): every distinct Room.Area gets a record when it has none. Idempotent; never overwrites.
            // The importer ran before this (ImportContent), so an area file's own name and description win over the readable-name fallback.
            MUD.Core.Repositories.Interfaces.IAreaRepository areaStore = null;
            try
            {
                areaStore = _services.GetService<IAreaRepository>();
                var roomAreas = _world.GetRoomRepository().ListDefinitions().Select(d => d.TryGetValue("Area", out var v) && v.IsString ? v.AsString : null).ToList();
                MUD.Core.Areas.DefaultArea.Ensure(areaStore, Console.WriteLine);   // the default area always exists; never overwritten
                var backfilled = MUD.Core.Areas.AreaBackfill.Run(areaStore, roomAreas);
                if (backfilled.Created > 0 || backfilled.Invalid > 0) { Console.WriteLine(string.Format("Area records: {0} created, {1} room area(s) skipped as not a valid prefix.", backfilled.Created, backfilled.Invalid)); }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.WriteLine("The area records are not available (" + ex.GetType().Name + ").");
                areaStore = null;
            }
            // Seed maps (specs/TERRAIN_GENERATORS.md): the generator's map files live in the seed_map collection so website edits survive a deploy.
            // Every <content>/maps/*.map.yaml without a record is inserted (its area is created when missing); an existing record is NEVER overwritten.
            MUD.Core.Repositories.Interfaces.ISeedMapRepository seedMapStore = null;
            MUD.Core.Generation.IMapSource mapSource = new MUD.Core.Generation.FileMapSource(_settings.ContentDirectory);
            try
            {
                seedMapStore = _services.GetService<ISeedMapRepository>();
                if (areaStore != null) { MUD.Core.Generation.SeedMapSeeder.Run(seedMapStore, areaStore, mapSource, Console.WriteLine); }
                mapSource = new MUD.Core.Generation.StoreMapSource(seedMapStore, mapSource);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.WriteLine("The seed maps are not available (" + ex.GetType().Name + ").");
                seedMapStore = null;
                mapSource = new MUD.Core.Generation.FileMapSource(_settings.ContentDirectory);
            }
            // Wound types (specs/WOUNDS.md): the four starting types of the embedded wound-types.json are inserted when they have no record;
            // an existing record is NEVER overwritten (website edits win). If the database fails, wounds simply have no effect.
            try
            {
                MUD.Core.Wounds.WoundTypeSeeder.Run(_services.GetService<IWoundTypeRepository>(), MUD.Core.Wounds.WoundTypeSeeder.ReadEmbedded(), Console.WriteLine);
                MUD.Core.Wounds.WoundDamageTypeBackfill.Run(_services.GetService<IWoundTypeRepository>(), MUD.Core.Wounds.WoundTypeSeeder.ReadEmbedded(), Console.WriteLine);
                _world.WoundTypes.Refresh();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.WriteLine("The wound types are not available (" + ex.GetType().Name + ").");
            }
            // The terrain library (specs/TERRAIN_GENERATORS.md section 6): seeded from the embedded YAML on a fresh install only.
            // If the database or the seed fails, the Admin service still starts without a library (library calls answer REFUSED).
            MUD.Core.Generation.Terrains.TerrainLibraryRepositories libraryStore = null;
            MUD.Core.Generation.Terrains.StoreLibrary libraryCache = null;
            try
            {
                libraryStore = _services.GetService<MUD.Core.Generation.Terrains.TerrainLibraryRepositories>();
                libraryStore.CreateIndexes();
                var seeded = MUD.Core.Generation.Terrains.LibrarySeed.SeedIfFresh(libraryStore, areaStore, MUD.Core.Generation.Terrains.LibrarySeed.ReadEmbedded());
                foreach (string error in seeded.Errors) { Console.WriteLine("Terrain library seed: " + error); }
                if (seeded.Seeded) { Console.WriteLine(string.Format("Terrain library seeded: {0} terrain types, {1} fragments, {2} features, {3} neighbour phrases.", seeded.TerrainTypes, seeded.Fragments, seeded.Features, seeded.Phrases)); }
                libraryCache = new MUD.Core.Generation.Terrains.StoreLibrary(libraryStore);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.WriteLine("The terrain library is not available (" + ex.GetType().Name + ").");
                libraryStore = null;
                libraryCache = null;
            }
            var itemTemplateStore = _services.GetService<IItemTemplateRepository>();
            var npcTemplateStore = _services.GetService<INpcTemplateRepository>();
            return new MUD.Core.Administration.AdminApi(
                this,
                _world.GetPlayerRepository(),
                _world.GetRoomRepository(),
                _services.GetService<IAuditRepository>(),
                new MUD.Core.Administration.AdminSessions(),
                _world.Clock,
                Console.WriteLine,
                null,
                new MUD.Core.Administration.SupervisorModuleControl(() => _world.ModuleSupervisor),
                libraryStore,
                libraryCache,
                _settings.ContentDirectory,
                areaStore,
                itemTemplateStore,
                npcTemplateStore,
                seedMapStore,
                () => _world.AllCommands.LearnedKeywords(),
                () => _world.AllCommands.Commands.Values.ToList(),
                _services.GetService<IWoundTypeRepository>(),
                _world.WoundTypes);
        }
    }
}
