using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Grpc.Net.Client;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Contracts;
using MUD.CoreApi;
using MUD.CoreApi.Client;
using Xunit;

namespace MUD.Tests.RealMongo
{
    /// <summary>
    /// A fact that runs only when MUD_REALMONGO=1 is set. The RealMongo tests start a throwaway mongod and a real core process, so a plain
    /// `dotnet test` (and the CI run, which has no Mongo) skips them. Run them with: MUD_REALMONGO=1 dotnet test MUD.Tests --filter Category=RealMongo.
    /// </summary>
    public sealed class RealMongoFactAttribute : FactAttribute
    {
        public RealMongoFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MUD_REALMONGO") != "1") { Skip = "RealMongo: set MUD_REALMONGO=1 to run (starts a throwaway mongod and core)."; }
        }
    }

    [CollectionDefinition("RealMongo")]
    public class RealMongoCollection : ICollectionFixture<RealMongoCore> { }

    /// <summary>
    /// The throwaway infrastructure of the RealMongo tests: its own mongod (spare port, temp dbpath, 127.0.0.1 only), its own database, and the
    /// real MUD.Main core process from the test output directory with its own run directory, token file and content directory. It never reads the
    /// live MUD_MONGO_URI, never uses 27017, 5080 or 7680, and starts no website or telnet host. The same flags and steps as scripts/e2e/run.sh.
    /// </summary>
    public sealed class RealMongoCore : IDisposable
    {
        public string Work { get; }
        public string ContentDirectory { get; }
        public string DatabaseName { get; }
        public string MongoUri { get; }
        public int MongoPort { get; }
        public string SocketPath => Path.Combine(Work, "run", "frontends.sock");
        public string CoreLog => Path.Combine(Work, "core.log");
        public IMongoDatabase Db { get; }

        private readonly string _repoRoot;
        private readonly Process _mongod;
        private int _corePid;

        public RealMongoCore()
        {
            if (Environment.GetEnvironmentVariable("MUD_REALMONGO") != "1") { return; }   // the facts are skipped; start nothing
            _repoRoot = FindRepositoryRoot();
            Work = Path.Combine(Path.GetTempPath(), "mud-realmongo-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(Work, "db"));
            Directory.CreateDirectory(Path.Combine(Work, "run"));
            ContentDirectory = Path.Combine(Work, "Content");
            CopyDirectory(Path.Combine(AppContext.BaseDirectory, "Content"), ContentDirectory);
            DatabaseName = "rm_" + Guid.NewGuid().ToString("N").Substring(0, 8);

            MongoPort = FreePort();
            MongoUri = "mongodb://127.0.0.1:" + MongoPort;
            _mongod = Process.Start(new ProcessStartInfo("mongod", $"--dbpath \"{Path.Combine(Work, "db")}\" --port {MongoPort} --bind_ip 127.0.0.1 --logpath \"{Path.Combine(Work, "mongod.log")}\"")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            var client = new MongoClient(MongoUri);
            for (int i = 0; i < 80; i++)
            {
                try { client.GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("ping", 1)); break; }
                catch (Exception) { Thread.Sleep(250); }
            }
            Db = client.GetDatabase(DatabaseName);
            Db.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
        }

        /// <summary>Writes an area file into the content directory (it is read by `import` and by the startup import).</summary>
        public void WriteAreaFile(string area, string yaml) { File.WriteAllText(Path.Combine(ContentDirectory, area + ".yaml"), yaml); }

        /// <summary>Starts the core against the throwaway database, optionally with the startup import. Returns when it reports started.</summary>
        public void StartCore(bool importOnStartup, IDictionary<string, string> environment = null)
        {
            if (_corePid != 0) { throw new InvalidOperationException("core already running"); }
            try { File.Delete(SocketPath); } catch (IOException) { }
            File.WriteAllText(CoreLog, string.Empty);
            var start = new ProcessStartInfo("bash") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"exec dotnet MUD.Main.dll >> \"{CoreLog}\" 2>&1 < /dev/null");
            start.Environment["MUD_MONGO_URI"] = MongoUri;                                   // never the live one
            start.Environment["MUD_RUN_DIRECTORY"] = Path.Combine(Work, "run");
            start.Environment["MUD_FRONTEND_TOKEN_FILE"] = Path.Combine(Work, "run", "token");
            start.Environment["MUD_DEPLOY_ROOT"] = Path.Combine(Work, "deploy");               // the running record (running/core.json) goes here, never to ~/.local/share/mud (finding CF-F1)
            start.Environment["MUD_WorldSettings__DatabaseName"] = DatabaseName;
            start.Environment["MUD_WorldSettings__ContentDirectory"] = ContentDirectory;
            start.Environment["MUD_WorldSettings__ImportOnStartup"] = importOnStartup ? "true" : "false";
            start.Environment["MUD_ModuleHost__EnabledModules"] = string.Empty;              // no module processes, unless the caller names some
            if (environment != null) { foreach (var pair in environment) { start.Environment[pair.Key] = pair.Value; } }
            var process = Process.Start(start);
            _corePid = process.Id;
            for (int i = 0; i < 240; i++)
            {
                if (File.Exists(CoreLog) && ReadLog().Contains("SERVER STARTED") && File.Exists(SocketPath)) { return; }
                if (process.HasExited) { throw new InvalidOperationException("core exited early: " + ReadLog()); }
                Thread.Sleep(250);
            }
            throw new InvalidOperationException("core did not report started: " + ReadLog());
        }

        public void StopCore()
        {
            if (_corePid == 0) { return; }
            int pid = _corePid;
            _corePid = 0;
            Process.Start("kill", "-TERM " + pid)?.WaitForExit();
            for (int i = 0; i < 80 && Directory.Exists("/proc/" + pid); i++) { Thread.Sleep(250); }
            if (Directory.Exists("/proc/" + pid)) { Process.Start("kill", "-9 " + pid)?.WaitForExit(); }
        }

        public void RestartCore(bool importOnStartup, IDictionary<string, string> environment = null) { StopCore(); StartCore(importOnStartup, environment); }

        public string ReadLog()
        {
            using (var stream = new FileStream(CoreLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var reader = new StreamReader(stream)) { return reader.ReadToEnd(); }
        }

        /// <summary>Seeds a character with a known password and the creator and admin roles (scripts/seed-admin.sh), standing in the given room.</summary>
        public void SeedPlayer(string name, string password, string startRoom, bool creator = true)
        {
            var start = new ProcessStartInfo("bash", $"\"{Path.Combine(_repoRoot, "scripts", "seed-admin.sh")}\"") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["MUD_MONGO_URI"] = MongoUri;
            start.Environment["MUD_SEED_NAME"] = name;
            start.Environment["MUD_SEED_PASSWORD"] = password;
            start.Environment["MUD_SEED_DATABASE"] = DatabaseName;
            start.Environment["MUD_SEED_START_ROOM"] = startRoom;
            using (var seed = Process.Start(start))
            {
                string output = seed.StandardOutput.ReadToEnd() + seed.StandardError.ReadToEnd();
                seed.WaitForExit();
                if (seed.ExitCode != 0) { throw new InvalidOperationException("seed-admin failed: " + output); }
            }
            if (!creator)
            {
                Db.GetCollection<BsonDocument>("player").UpdateOne(new BsonDocument("NameKey", name.ToLowerInvariant()), new BsonDocument("$set", new BsonDocument { { "roles.creator", false }, { "roles.admin", false } }));
            }
        }

        public BsonDocument Player(string name) { return Db.GetCollection<BsonDocument>("player").Find(new BsonDocument("NameKey", name.ToLowerInvariant())).FirstOrDefault(); }

        public BsonDocument Room(string key) { return Db.GetCollection<BsonDocument>("room").Find(new BsonDocument("_id", key)).FirstOrDefault() ?? Db.GetCollection<BsonDocument>("room").Find(new BsonDocument("Key", key)).FirstOrDefault(); }

        /// <summary>Opens the Session service of the running core as a front end does (the telnet host's technique).</summary>
        public GrpcCoreApi ConnectFrontEnd()
        {
            string token = File.ReadAllText(Path.Combine(Work, "run", "token")).Trim();
            var api = new GrpcCoreApi(GrpcCoreApi.OpenChannel(SocketPath), "telnet", token);
            string refusal = api.Connect();
            if (refusal != null) { throw new InvalidOperationException("front end refused: " + refusal); }
            return api;
        }

        /// <summary>The Admin service of the running core over frontends.sock, the website's technique.</summary>
        public Admin.AdminClient ConnectAdmin() { return new Admin.AdminClient(GrpcCoreApi.OpenChannel(SocketPath)); }

        public void Dispose()
        {
            if (Work == null) { return; }
            StopCore();
            try { _mongod?.Kill(); _mongod?.WaitForExit(5000); } catch (Exception) { }
            try { Directory.Delete(Work, true); } catch (Exception) { }
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (port == 27017 || port == 5080 || port == 7680) { throw new InvalidOperationException("refusing a live port"); }
            return port;
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "scripts", "seed-admin.sh"))) { directory = directory.Parent; }
            return directory?.FullName ?? throw new InvalidOperationException("repository root (scripts/seed-admin.sh) not found above " + AppContext.BaseDirectory);
        }

        private static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) { File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true); }
            foreach (var directory in Directory.GetDirectories(from)) { CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory))); }
        }
    }

    /// <summary>One logged-in character on the real Session service: what the player types goes to core, what core shows comes back.</summary>
    public sealed class PlayerSession : IFrontEndSink, IDisposable
    {
        private readonly GrpcCoreApi _api;
        private readonly object _lock = new object();
        private readonly StringBuilder _all = new StringBuilder();
        private long _lastEvent = Stopwatch.GetTimestamp();
        public SessionId Id { get; }
        public List<bool> EchoHidden { get; } = new List<bool>();
        public LoginResult Result { get; }

        private readonly bool _ownsApi;

        public PlayerSession(RealMongoCore core, string name, string password) : this(core.ConnectFrontEnd(), name, password, true) { }

        /// <summary>Several characters at once: they share ONE front end connection, because a newer connection with the same front end name replaces the older one and ends its sessions (SESSION_API).</summary>
        public PlayerSession(GrpcCoreApi sharedFrontEnd, string name, string password) : this(sharedFrontEnd, name, password, false) { }

        private PlayerSession(GrpcCoreApi api, string name, string password, bool ownsApi)
        {
            _api = api;
            _ownsApi = ownsApi;
            Id = _api.OpenSession("telnet", "realmongo-" + name, this);
            Result = _api.Authenticate(Id, name, password);
            Settle(1500);
        }

        public string Everything { get { lock (_lock) { return _all.ToString(); } } }

        /// <summary>Types one line and returns what core showed in answer (waits until nothing has arrived for a moment).</summary>
        public string Type(string line, int quietMilliseconds = 600)
        {
            int before; lock (_lock) { before = _all.Length; }
            _api.SubmitLine(Id, line);
            Settle(quietMilliseconds);
            lock (_lock) { return _all.ToString(before, _all.Length - before); }
        }

        private void Settle(int quietMilliseconds)
        {
            Thread.Sleep(quietMilliseconds);
            var limit = Stopwatch.StartNew();
            while (limit.ElapsedMilliseconds < 10000)
            {
                long last; lock (_lock) { last = _lastEvent; }
                if ((Stopwatch.GetTimestamp() - last) * 1000 / Stopwatch.Frequency >= quietMilliseconds) { return; }
                Thread.Sleep(50);
            }
        }

        private void Add(string text) { lock (_lock) { _all.Append(text).Append("\n"); _lastEvent = Stopwatch.GetTimestamp(); } }
        public void Output(SessionId id, OutputChannel channel, string markupText, bool flush) { Add(markupText); }
        public void SetEchoHidden(SessionId id, bool hidden) { lock (_lock) { EchoHidden.Add(hidden); } Add("[echo " + (hidden ? "off" : "on") + "]"); }
        public void Prompt(SessionId id, string text) { Add(text); }
        public void Close(SessionId id, string farewellMarkup, bool flush) { Add(farewellMarkup); }
        public void SessionEnded(SessionId id, SessionEndReason reason) { Add("[ended " + reason + "]"); }

        public void Dispose() { if (!_ownsApi) { return; } try { _api.Dispose(); } catch (Exception) { } }
    }
}
