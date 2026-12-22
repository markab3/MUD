using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Sessions;

namespace MUD.Core.Startup
{
    /// <summary>
    /// The world's start-up steps, each with a name, in the order they run today: the host (MUD.Main) runs PrepareDefaultArea, ImportContent and
    /// PreparePlayerAccounts right after building the World (each through the World method of the same name), then World.Start runs
    /// IndexStoredHeartbeatEntries on the game thread. Steps lists them in that order. The step bodies are the ones that were in World.
    /// The steps the admin host runs (default area record, backfill, seeders) are not part of this list.
    /// </summary>
    public sealed class WorldStartup
    {
        private readonly World _world;
        // Read at call time: World's provider is replaced after construction by tests.
        private readonly Func<IServiceProvider> _serviceProvider;
        private readonly WorldSettings _settings;
        private readonly Func<PlayerSessions> _playerSessions;

        public WorldStartup(World world, Func<IServiceProvider> serviceProvider, WorldSettings settings, Func<PlayerSessions> playerSessions)
        {
            _world = world;
            _serviceProvider = serviceProvider;
            _settings = settings;
            _playerSessions = playerSessions;

            PrepareDefaultArea = new StartupStep("PrepareDefaultArea", doPrepareDefaultArea);
            ImportContent = new StartupStep("ImportContent", doImportContent);
            PreparePlayerAccounts = new StartupStep("PreparePlayerAccounts", doPreparePlayerAccounts);
            IndexStoredHeartbeatEntries = new StartupStep("IndexStoredHeartbeatEntries", doIndexStoredHeartbeatEntries);
            Steps = new StartupStep[] { PrepareDefaultArea, ImportContent, PreparePlayerAccounts, IndexStoredHeartbeatEntries };
        }

        /// <summary>The steps in the order they run today.</summary>
        public IReadOnlyList<StartupStep> Steps { get; }

        /// <summary>
        /// Ensures the `default` area record (specs/ROOM_FILES.md "The default area"), seeds the weapon item templates and reports a start room that
        /// is not in the database. Run by the host right after the world is built, before the content import. Never throws: a failure is logged.
        /// </summary>
        public StartupStep PrepareDefaultArea { get; }

        /// <summary>Imports every area file in the configured content directory (no-op when none is configured).</summary>
        public StartupStep ImportContent { get; }

        /// <summary>Creates the unique NameKey index. Never throws: a problem is logged and startup continues (without the index if it cannot be created).</summary>
        public StartupStep PreparePlayerAccounts { get; }

        /// <summary>
        /// Puts the stored rooms that carry a heartbeat entry in the heartbeat index (D56), so they tick from the start rather than from the first
        /// time somebody enters them. Rooms are never evicted, so loading them all is no extra residency. Needs the database, which is not available
        /// to the tests: a failure is logged and the rooms are indexed when first entered instead. Run on the game thread by World.Start.
        /// </summary>
        public StartupStep IndexStoredHeartbeatEntries { get; }

        private void doPrepareDefaultArea()
        {
            try
            {
                
                MUD.Core.Areas.DefaultArea.Ensure(_serviceProvider().GetService<IAreaRepository>(), Console.WriteLine);
                MUD.Core.ItemTemplates.WeaponTemplateSeeder.Run(_serviceProvider().GetService<IItemTemplateRepository>(), _serviceProvider().GetService<ILibraryMetaRepository>(), MUD.Core.ItemTemplates.WeaponTemplateSeeder.ReadEmbedded(), Console.WriteLine);
                MUD.Core.ItemTemplates.ArmorTemplateSeeder.Run(_serviceProvider().GetService<IItemTemplateRepository>(), _serviceProvider().GetService<ILibraryMetaRepository>(), MUD.Core.ItemTemplates.ArmorTemplateSeeder.ReadEmbedded(), Console.WriteLine);
                MUD.Core.ItemTemplates.WeaponTemplateSeeder.Run(_serviceProvider().GetService<IItemTemplateRepository>(), _serviceProvider().GetService<ILibraryMetaRepository>(), MUD.Core.ItemTemplates.WeaponTemplateSeeder.ReadEmbedded("general-templates.json"), Console.WriteLine, "general_templates", "startup");
                MUD.Core.ItemTemplates.CoinTemplateSeeder.Run(_serviceProvider().GetService<IItemTemplateRepository>(), _serviceProvider().GetService<ILibraryMetaRepository>(), MUD.Core.ItemTemplates.CoinTemplateSeeder.ReadEmbedded(), Console.WriteLine);
                if (!string.IsNullOrWhiteSpace(_settings.StartRoomKey))
                {
                    var rooms = _serviceProvider().GetService<IRoomRepository>();
                    if (rooms.GetRawDocument(_settings.StartRoomKey) == null)
                    {
                        Console.WriteLine("ERROR: the start room '" + _settings.StartRoomKey + "' (WorldSettings:StartRoomKey) does not exist in the database.");
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.WriteLine("The default area check failed (" + ex.GetType().Name + ": " + ex.Message + ").");
            }
        }

        private void doImportContent()
        {
            if (string.IsNullOrWhiteSpace(_settings.ContentDirectory) || !_settings.ImportOnStartup) { return; }

            var store = new MUD.Core.Import.RoomRepositoryImportStore(_serviceProvider().GetService<IRoomRepository>());
            var service = new MUD.Core.Import.AreaFileService(new MUD.Core.Import.AreaImporter(store, _serviceProvider().GetService<IAreaRepository>(), _serviceProvider().GetService<IItemTemplateRepository>(), _serviceProvider().GetService<INpcTemplateRepository>()), _settings.ContentDirectory);
            foreach (var line in service.ImportAll())
            {
                Console.WriteLine(line);
            }
        }

        private void doPreparePlayerAccounts()
        {
            _playerSessions().PreparePlayerAccounts();
        }

        private void doIndexStoredHeartbeatEntries()
        {
            try
            {
                var rooms = _serviceProvider().GetService<IRoomRepository>();
                if (rooms == null) { return; }
                foreach (Room room in rooms.GetAll()) { _world.Events.Heartbeats.Track(room); }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Could not index the stored rooms with heartbeat entries: " + ex.Message);
            }
        }
    }
}
