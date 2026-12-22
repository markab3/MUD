using System;
using System.Net;
using Microsoft.Extensions.Configuration;
using MUD.Telnet;
using MUD.CoreApi;
using MUD.Core.Sessions;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Core;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using MUD.Core.Formatting;
using MongoDB.Bson.Serialization;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson.Serialization.IdGenerators;
using MUD.Core.Commands;
using MUD.Core.Modules;
using MUD.Contracts;

namespace MUD.Main
{
    class Program
    {
        private static World _gameWorld;
        private static TelnetLimits _telnetLimits = TelnetLimits.FromEnvironment();
        private static LoginThrottle _loginThrottle = new LoginThrottle(_telnetLimits.LoginMaxFailures, _telnetLimits.LoginThrottleDuration);
        private static string alternateMessage =
@"


          ______      _ _         ___        ______          _         
          | ___ \    | | |       / _ \       | ___ \        | |        
          | |_/ /   _| | |______/ /_\ \______| |_/ /_ _ _ __| |_ _   _ 
          |  __/ | | | | |______|  _  |______|  __/ _` | '__| __| | | |
          | |  | |_| | | |      | | | |      | | | (_| | |  | |_| |_| |
          \_|   \__,_|_|_|      \_| |_/      \_|  \__,_|_|   \__|\__, |
                                                                  __/ |
                                                                 |___/ 

--------------------------------------------------------------------------------
    Use 'connect' to log in to an existing player. You will be prompted for a
    name and password; the password is not echoed.
    Use 'create' to create a new player (name, password and confirmation).
    Scripted clients may use 'connect <username> <password>' and
    'create <username> <password>', but then the password is visible.
    Use 'who' to see who is currently online.
    Use 'quit' to disconnect.
--------------------------------------------------------------------------------";
        private static ShutdownCoordinator _shutdown;

        private static RunDirectory _runDirectory;

        private static ModuleHostRunner _moduleHost;

        private static ModuleSupervisor _moduleSupervisor;

        private static readonly ManualResetEventSlim _shutdownRequested = new ManualResetEventSlim(false);

        // Runs the shutdown sequence off the signal thread, then exits the process. Used by the signal handlers.
        private static void shutdownAndExit(string reason)
        {
            Console.WriteLine("SHUTDOWN requested: " + reason);
            _shutdownRequested.Set();
            System.Threading.Tasks.Task.Run(() =>
            {
                if (_shutdown != null) { _shutdown.Run(); }
                Environment.Exit(0);
            });
        }

        static void Main()
        {
            var config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                // Host-specific settings that must survive a deploy (the release's appsettings.json is replaced by every deploy): environment variables
                // with the MUD_ prefix, e.g. MUD_WorldSettings__Update__Enabled=true (specs/CONFIGURATION.md section 7).
                .AddEnvironmentVariables("MUD_")
                .Build();

            // The connection string is a secret: it is only ever read from the environment.
            var mongoUri = Environment.GetEnvironmentVariable("MUD_MONGO_URI");
            if (string.IsNullOrWhiteSpace(mongoUri))
            {
                Console.Error.WriteLine("MUD_MONGO_URI is not set. Set it to the MongoDB connection string (for the systemd service it comes from ~/.config/mud/mongo.env).");
                Environment.Exit(1);
                return;
            }
            var databaseName = config["WorldSettings:DatabaseName"];
            if (string.IsNullOrWhiteSpace(databaseName)) { databaseName = "testmud"; }

            var startRoomKey = config["WorldSettings:StartRoomKey"];
            if (string.IsNullOrWhiteSpace(startRoomKey))
            {
                Console.WriteLine("WorldSettings:StartRoomKey is not configured in appsettings.json!");
                return;
            }

            // The run directory lock comes first (CORE_API 3 and 7.3): a second core fails fast, before it touches the database.
            try
            {
                _runDirectory = RunDirectory.Acquire(RunDirectory.ResolvePath());
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Could not take the run directory: " + ex.Message);
                Environment.Exit(1);
                return;
            }

            Console.Write("Checking databases...");
            MongoClient dbClient = null;

            try
            {
                dbClient = new MongoClient(mongoUri);
                // //setup our DI
                // IServiceProvider _serviceProvider = new ServiceCollection()
                //     // Load all commands 
                //     .Scan(scan => scan
                //         //.FromCallingAssembly()
                //         //                    .FromAssemblies(new System.Reflection.Assembly[] {})
                //         .FromApplicationDependencies()
                //         .AddClasses(classes => classes.AssignableTo<ICommand>().Where(t => t.Name != "AnonymousCommand"))
                //         .AsImplementedInterfaces()
                //         .WithSingletonLifetime()
                //     )
                //     // Load all terminals
                //     .Scan(scan => scan
                //         .FromApplicationDependencies()
                //         .AddClasses(classes => classes.AssignableTo<ITerminalHandler>())
                //         .AsImplementedInterfaces()
                //         .WithSingletonLifetime()
                //     )
                //     // Load up the mongo client
                //     .AddSingleton<IMongoClient>(dbClient)                
                //     .AddSingleton<IMongoDatabase>(dbClient.GetDatabase("testmud"))
                //     // Load utility stuff?
                //     .AddSingleton<CommandQueue>()
                //     .AddTransient<InventoryItem>()
                //     .AddTransient<Player>()
                //     .AddTransient<World>()
                //     .BuildServiceProvider();

                // Apparently SetIsRootClass can't be set after the ClassMap has been Frozen.
                // BsonClassMap.RegisterClassMap<Item>(cm =>
                // {
                //     cm.AutoMap();
                //     cm.SetIsRootClass(true);
                //     cm.MapIdProperty("Id").SetIdGenerator(StringObjectIdGenerator.Instance);
                //     cm.SetCreator(() => { return _serviceProvider.GetService<Item>(); });
                // });

                var database = dbClient.GetDatabase(databaseName); // This creates the database if it doesn't otherwise exist?
                if (database == null) { Console.WriteLine("Database not found!"); }
                var collection = database.GetCollection<BsonDocument>("player"); // Check that the collection is there. If it is not, then the collection exists in memory and is created on the actual DB when needed.
                var testFind = collection.AsQueryable().FirstOrDefault();
                // collection = database.GetCollection<BsonDocument>("rooms"); // Check that the collection is there.
                // collection.InsertOne(BsonDocument.Parse(jsonContent)); // The BSON object will have _id and it will be set by the insert call.

                // var helper = new Data.MongoDBClassMapManager(_serviceProvider);
                // helper.ClearClassMaps();
                // helper.RegisterRootClassMap(typeof(Data.Entity));
                // helper.RegisterClassMap(typeof(GameObject));
                // helper.RegisterClassMap(typeof(InventoryItem));
                // helper.RegisterClassMap(typeof(Player));

                // var itemCollection = database.GetCollection<InventoryItem>("item");

                // itemCollection.DeleteMany((m => true));

                // InventoryItem newItem = new InventoryItem(database)
                // {
                //     ShortDescription = "soft cloth",
                //     LongDescription = "This is a small, soft cloth. It is suitable for polishing things or blowing one's nose, but not much else."
                // };
                // newItem.Update();

                // var item = itemCollection.Find<InventoryItem>((m => m.Id == newItem.Id)).FirstOrDefault();

                // var playerCollection = database.GetCollection<Player>("players");

                // var newPlayer = _serviceProvider.GetService<Player>();
                // newPlayer.PlayerName = "testplayer";
                // newPlayer.Race = "womble";
                // newPlayer.Class = "fighter";
                // newPlayer.Gender = "neuter";
                // newPlayer.Password = "password";

                // var foundPlayer = playerCollection.Find<Player>((m => m.PlayerName == "Holen")).FirstOrDefault();
                // foundPlayer.Update();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Could not connect to suitable database!");
                Console.WriteLine(ex);
                return;
            }
            Console.WriteLine("done.");


            Console.Write("Starting world...");
            var contentDirectory = config["WorldSettings:ContentDirectory"];
            if (!string.IsNullOrWhiteSpace(contentDirectory) && !System.IO.Path.IsPathRooted(contentDirectory))
            {
                contentDirectory = System.IO.Path.Combine(AppContext.BaseDirectory, contentDirectory);
            }
            bool importOnStartup;
            if (!bool.TryParse(config["WorldSettings:ImportOnStartup"], out importOnStartup)) { importOnStartup = false; }
            _gameWorld = new World(dbClient, new WorldSettings { StartRoomKey = startRoomKey, DatabaseName = databaseName, ContentDirectory = contentDirectory, ImportOnStartup = importOnStartup });
            // Ensures the `default` area record exists before anything imports rooms (never throws).
            _gameWorld.PrepareDefaultArea();
            try
            {
                // One-time step (ShopRoomMigration): delete it, and this call, once it has run on the live database. It runs before the import so a stored shop keeps its stock.
                new MUD.Core.Repositories.ShopRoomMigration(_gameWorld.GetRoomRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ShopRoomMigration failed: " + ex.Message);
            }
            try
            {
                _gameWorld.ImportContent();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Content import failed: " + ex.Message);
            }
            try
            {
                _gameWorld.PreparePlayerAccounts();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Player account preparation failed: " + ex.Message);
            }
            try
            {
                // One-time step (ThievesGuildHideMigration): delete it, and this call, once it has run on the live database.
                new MUD.Core.Repositories.ThievesGuildHideMigration(_gameWorld.GetPlayerRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ThievesGuildHideMigration failed: " + ex.Message);
            }
            try
            {
                // One-time step (UsableItemMigration): delete it, and this call, once it has run on the live database.
                new MUD.Core.Repositories.UsableItemMigration(_gameWorld.GetPlayerRepository(), _gameWorld.GetRoomRepository(), _gameWorld.GetItemTemplateRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("UsableItemMigration failed: " + ex.Message);
            }
            try
            {
                // One-time step (FightingStylesMigration): delete it, and this call, once it has run on the live database.
                new MUD.Core.Repositories.FightingStylesMigration(_gameWorld.GetPlayerRepository(), _gameWorld.GetRoomRepository(), _gameWorld.GetItemTemplateRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("FightingStylesMigration failed: " + ex.Message);
            }
            try
            {
                // One-time step (DefaultItemValueMigration): delete it, and this call, once it has run on the live database.
                new MUD.Core.Repositories.DefaultItemValueMigration(_gameWorld.GetItemTemplateRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("DefaultItemValueMigration failed: " + ex.Message);
            }
            try
            {
                // One-time step (GoldToCoinsMigration): delete it, and this call, once it has run on the live database.
                new MUD.Core.Repositories.GoldToCoinsMigration(_gameWorld.GetPlayerRepository(), Console.WriteLine).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("GoldToCoinsMigration failed: " + ex.Message);
            }
            _gameWorld.LoginThrottle = _loginThrottle;
            Thread gameWorldThread = new Thread(_gameWorld.Start);
            gameWorldThread.Start();
            Console.WriteLine("done.");

            // Module host: Kestrel on modules.sock and frontends.sock. With no module started it is an idle listener
            // and the game behaves as before. Module calls reach the game thread through its separate bounded queue.
            Console.Write("Starting module host...");
            var moduleHostOptions = new ModuleHostOptions();
            int configuredValue;
            if (int.TryParse(config["ModuleHost:InboundQueueCapacity"], out configuredValue) && configuredValue > 0) { moduleHostOptions.InboundQueueCapacity = configuredValue; }
            if (int.TryParse(config["ModuleHost:InboundPerPassShare"], out configuredValue) && configuredValue > 0) { moduleHostOptions.InboundPerPassShare = configuredValue; }
            if (int.TryParse(config["ModuleHost:OutboundQueueCapacity"], out configuredValue) && configuredValue > 0) { moduleHostOptions.OutboundQueueCapacity = configuredValue; }
            if (int.TryParse(config["ModuleHost:StateMaxDocumentBytes"], out configuredValue) && configuredValue > 0) { moduleHostOptions.StateMaxDocumentBytes = configuredValue; }
            if (int.TryParse(config["ModuleHost:TimersPerModule"], out configuredValue) && configuredValue > 0) { moduleHostOptions.TimersPerModule = configuredValue; }
            if (int.TryParse(config["ModuleHost:LogLinesPerModule"], out configuredValue) && configuredValue > 0) { moduleHostOptions.LogLinesPerModule = configuredValue; }
            double configuredNumber;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (double.TryParse(config["ModuleHost:StateWritesPerSecond"], System.Globalization.NumberStyles.Float, invariant, out configuredNumber) && configuredNumber > 0) { moduleHostOptions.StateWritesPerSecond = configuredNumber; }
            if (double.TryParse(config["ModuleHost:StateWriteBurst"], System.Globalization.NumberStyles.Float, invariant, out configuredNumber) && configuredNumber >= 1) { moduleHostOptions.StateWriteBurst = configuredNumber; }
            if (double.TryParse(config["ModuleHost:EmitPerSecond"], System.Globalization.NumberStyles.Float, invariant, out configuredNumber) && configuredNumber > 0) { moduleHostOptions.EmitPerSecond = configuredNumber; }
            if (double.TryParse(config["ModuleHost:EmitBurst"], System.Globalization.NumberStyles.Float, invariant, out configuredNumber) && configuredNumber >= 1) { moduleHostOptions.EmitBurst = configuredNumber; }
            if (int.TryParse(config["ModuleHost:TimerMinimumDelayMilliseconds"], out configuredValue) && configuredValue >= 0) { moduleHostOptions.TimerMinimumDelay = TimeSpan.FromMilliseconds(configuredValue); }
            _gameWorld.ConfigureModuleCalls(moduleHostOptions.InboundQueueCapacity, moduleHostOptions.InboundPerPassShare);
            string grantsFile = config["ModuleHost:GrantsFile"];
            var moduleGrants = new ModuleGrants(string.IsNullOrWhiteSpace(grantsFile) ? ModuleGrants.DefaultPath : grantsFile);
            moduleGrants.Reload();
            var moduleRegistry = new ModuleRegistry(new ModuleTokenRegistry(), moduleGrants, ContractVersion.Current, moduleHostOptions);
            ModuleDispatcher moduleDispatcher = _gameWorld.AttachModules(moduleRegistry, moduleHostOptions);
            // The Admin service (card P6-1) is served on frontends.sock for the web front end. Core is the only process that reads and writes the database for it.
            var adminApi = _gameWorld.CreateAdminApi();
            // The website's Update page (specs/DEPLOYMENT.md "Updating from the website"): disabled unless WorldSettings:Update:Enabled is true.
            bool updateEnabled;
            if (!bool.TryParse(config["WorldSettings:Update:Enabled"], out updateEnabled)) { updateEnabled = false; }
            int countdownSeconds;
            if (!int.TryParse(config["WorldSettings:Update:CountdownSeconds"], out countdownSeconds)) { countdownSeconds = 0; }
            string updateDeployRoot = string.IsNullOrWhiteSpace(config["WorldSettings:Update:DeployRoot"]) ? MUD.Contracts.RunningRecord.DefaultDeployRoot() : config["WorldSettings:Update:DeployRoot"].Trim();
            // The branch every comparison and update uses: update-settings.json in the deploy root (set on the website) wins; WorldSettings:Update:Branch (else Ref, else hermes) is the default.
            string defaultBranch = !string.IsNullOrWhiteSpace(config["WorldSettings:Update:Branch"]) ? config["WorldSettings:Update:Branch"].Trim() : (!string.IsNullOrWhiteSpace(config["WorldSettings:Update:Ref"]) ? config["WorldSettings:Update:Ref"].Trim() : "hermes");
            var branchStore = new MUD.Core.Deployment.UpdateBranchStore(updateDeployRoot, defaultBranch);
            var updateManager = new MUD.Core.Deployment.UpdateManager(
                new MUD.Core.Deployment.UpdateSettings { Enabled = updateEnabled, RepoPath = config["WorldSettings:Update:RepoPath"], Ref = config["WorldSettings:Update:Ref"], Branch = config["WorldSettings:Update:Branch"], DeployRoot = config["WorldSettings:Update:DeployRoot"], CountdownSeconds = countdownSeconds },
                new MUD.Core.Deployment.SystemUpdateRunner(), null, Console.WriteLine, null, branchStore);
            adminApi.WithUpdates(updateManager, () => _gameWorld.Players.Count);
            // The restart countdown is announced to every player about once a second while the wrapper says one is running (nothing starts or stops here).
            var countdownAnnouncer = new MUD.Core.Deployment.CountdownAnnouncer(() => updateManager.ReadCountdown(), text => _gameWorld.BroadcastToPlayers(text));
            var countdownTimer = new System.Threading.Timer(_ => { if (updateEnabled) { countdownAnnouncer.Tick(); } }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            GC.KeepAlive(countdownTimer);
            // Deployment status (specs/DEPLOYMENT.md "Deploy records"): the repository inspector keeps a bare cache under the deploy root and is only asked
            // when an admin opens the status. WorldSettings:Update:Repo (default: the checkout's origin) and :Branch (default hermes); nothing here comes from a request.
            string deployRoot = string.IsNullOrWhiteSpace(config["WorldSettings:Update:DeployRoot"]) ? MUD.Contracts.RunningRecord.DefaultDeployRoot() : config["WorldSettings:Update:DeployRoot"].Trim();
            string checkoutPath = string.IsNullOrWhiteSpace(config["WorldSettings:Update:RepoPath"]) ? (Environment.GetEnvironmentVariable("HOME") ?? string.Empty) + "/Repos/MUD" : config["WorldSettings:Update:RepoPath"].Trim();
            string inspectedBranch = branchStore.Effective().Branch;
            var repoInspector = new MUD.Core.Deployment.RepoInspector(new MUD.Core.Deployment.SystemGitRunner(), deployRoot, config["WorldSettings:Update:Repo"], checkoutPath, inspectedBranch);
            // The Modules page's list: the branch's modules merged with what the supervisor knows (it is attached below, so it is looked up on each call).
            var moduleControl = new MUD.Core.Administration.SupervisorModuleControl(() => _moduleSupervisor);
            adminApi.WithDeploymentStatus(new MUD.Core.Deployment.DeploymentStatusService(repoInspector, deployRoot).WithBranchSource(() => branchStore.Effective().Source)
                .WithModules(() => moduleControl.GetStatuses(), name => moduleControl.IsEnabled(name)));
            // A module update's hand-over phase: the wrapper builds and places the release, then waits; this hands the running modules over (card C), one at a time.
            var moduleUpdateDriver = new MUD.Core.Deployment.ModuleUpdateDriver(() => updateManager.ReadStatus(), moduleControl, deployRoot, Console.WriteLine);
            var moduleUpdateTimer = new System.Threading.Timer(_ => { if (updateEnabled) { moduleUpdateDriver.Tick(); } }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            GC.KeepAlive(moduleUpdateTimer);
            adminApi.WithBranchInspector(repoInspector);
            // Claude usage page: only the path of the log the usage cron job writes (empty = not configured). Core reads the file and does nothing else with it.
            adminApi.WithUsageLog(new MUD.Core.Usage.FileUsageLog(config["WorldSettings:Usage:LogPath"]));
            // The Session service (card P7-1) is served on frontends.sock for a telnet front end in its own process (D66). The token file is
            // created with mode 600 on first start; the front end reads it at its own start. The in-process telnet server below keeps working.
            var frontEndTokenFile = FrontEndTokenFile.LoadOrCreate(FrontEndTokenFile.ResolvePath(config["FrontEnds:TokenFile"]));
            int frontEndQueueCapacity;
            if (!int.TryParse(config["FrontEnds:OutboundQueueCapacity"], out frontEndQueueCapacity) || frontEndQueueCapacity <= 0) { frontEndQueueCapacity = FrontEndRegistry.DefaultOutboundQueueCapacity; }
            var frontEnds = new FrontEndRegistry(_gameWorld, frontEndTokenFile, ContractVersion.Current, frontEndQueueCapacity);

            // Held shut until every required module is Ready (D21); opened below. A front end that is refused retries by itself.
            frontEnds.AcceptingConnections = false;
            _moduleHost = new ModuleHostRunner(_runDirectory, moduleRegistry, action => _gameWorld.PostModuleCall(action), null, moduleDispatcher, adminApi, frontEnds);
            try
            {
                _moduleHost.Start();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("The module host could not start: " + ex);
                _gameWorld.Stop();
                Environment.Exit(1);
                return;
            }
            Console.WriteLine("done.");

            // Module supervisor (D20, D67): scans the modules directory and starts every module. The telnet front end below is held
            // until every module that is marked required is Ready (D21). A required module that is not Ready within the start-up
            // timeout (D70, default 30 s) makes core stop what it started and exit with a clear error. With an empty or missing
            // modules directory nothing is required and the game starts as before.
            Console.Write("Starting modules...");
            var supervisorOptions = ModuleSupervisorSettings.Read(config, AppContext.BaseDirectory, Console.WriteLine);
            _moduleSupervisor = new ModuleSupervisor(moduleRegistry, supervisorOptions, _runDirectory.ModulesSocketPath);
            supervisorOptions.DeployRoot = deployRoot;
            _moduleSupervisor.GameThreadRunner = work => { bool ok; return _gameWorld.TryRunOnGameThread(work, out ok) && ok; };
            _gameWorld.ModuleSupervisor = _moduleSupervisor;
            // Each module that reaches Ready is recorded in running/modules/<name>.json (release folder it was started from, its commit).
            _moduleSupervisor.ModuleBecameReady = (moduleName, executable, build) =>
            {
                int pid = _moduleSupervisor.GetStatuses().Where(s => s.Name == moduleName).Select(s => s.ProcessId).FirstOrDefault();
                MUD.Core.Deployment.RunningRecords.RecordModule(deployRoot, moduleName, executable, build, pid);
            };
            _moduleSupervisor.Start();
            string gateError = _moduleSupervisor.WaitForRequiredModules();
            if (gateError != null)
            {
                Console.WriteLine();
                Console.Error.WriteLine("STARTUP FAILED: " + gateError);
                _moduleSupervisor.Stop();
                _moduleHost.Stop();
                _gameWorld.Stop();
                _runDirectory.Dispose();
                Environment.Exit(1);
                return;
            }
            Console.WriteLine("done.");

            frontEnds.AcceptingConnections = true;
            // What this core is, for the deployment status: its own compiled-in build stamp and the release folder it runs from (never inferred from the symlink).
            MUD.Contracts.RunningRecord.WriteSelf("core", deployRoot);
            // Telnet is served by MUD.Telnet.Host in its own process (phase 7); core has no telnet listener. Players reach the game
            // through the Session service on frontends.sock, which is already serving.
            Console.WriteLine("SERVER STARTED: " + DateTime.Now);

            // Graceful shutdown: stop accepting, tell clients, save every online player through the persistence
            // worker and drain it, then close connections. Bounded: after 10 s it exits anyway and logs what
            // was not saved. The World's own drain deadline is shorter so it can spool before this one fires.
            _shutdown = new ShutdownCoordinator(
                null,
                null,
                () => _gameWorld.Stop(),
                () =>
                {
                    // Modules are ended first (terminate signal, grace period, kill), then the module host closes.
                    if (_moduleSupervisor != null) { _moduleSupervisor.Stop(); }
                    if (_moduleHost != null) { _moduleHost.Stop(); }
                    if (_runDirectory != null) { _runDirectory.Dispose(); }
                },
                () => _gameWorld.DescribeUnsaved(),
                Console.WriteLine);
            _gameWorld.ShutdownTimeout = _shutdown.Timeout - TimeSpan.FromSeconds(2);

            // SIGTERM (systemd stop), Ctrl+C / SIGINT, and process exit.
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; shutdownAndExit("SIGTERM"); });
            PosixSignalRegistration.Create(PosixSignal.SIGINT, context => { context.Cancel = true; shutdownAndExit("SIGINT"); });
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; shutdownAndExit("Ctrl+C"); };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => _shutdown.Run();

            char read2 = ' ';
            bool isInteractive = !Console.IsInputRedirected;
            if (!isInteractive)
            {
                // Under systemd stdin is not a terminal: block until a shutdown is requested instead of spinning.
                _shutdownRequested.Wait();
                _shutdown.Run();
                return;
            }

            while (read2 != 'q')
            {
                if (isInteractive)
                {
                    try
                    {
                        read2 = Console.ReadKey(true).KeyChar;
                    }
                    catch (InvalidOperationException)
                    {
                        // Can't accept console input: wait for a shutdown signal instead.
                        _shutdownRequested.Wait();
                        break;
                    }
                }
            }

            _shutdown.Run();
        }
    }
}