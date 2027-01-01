using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Grpc.Core;
using MongoDB.Bson;
using MongoDB.Driver;
using MUD.Contracts;
using MUD.CoreApi;
using MUD.CoreApi.Client;
using Xunit;
using Xunit.Abstractions;

namespace MUD.Tests.RealMongo
{
    /// <summary>
    /// Integration tests of core start-up and configuration (docs/integration-tests/core-startup-and-configuration.md; ids CF-nn; specs/CONFIGURATION.md).
    /// The REAL core process (MUD.Main.dll from the test output directory) is started with different environments against the throwaway mongod of
    /// <see cref="RealMongoCore"/>: what it prints, whether it starts or exits, what it wrote to the database, and what the Admin service says about
    /// the settings it read. Every process gets its own run directory, token file and DEPLOY ROOT under the throwaway work directory and every MUD_*
    /// variable of the test process is removed, so nothing of the live installation is read or written. Run with
    /// MUD_REALMONGO=1 dotnet test MUD.Tests --filter CoreStartupConfigurationTests ; without MUD_REALMONGO=1 every test here is skipped.
    /// </summary>
    [Collection("RealMongo")]
    [Trait("Category", "RealMongo")]
    public class CoreStartupConfigurationTests
    {
        private const string Password = "pw-config-1";
        private readonly RealMongoCore _fx;
        private readonly ITestOutputHelper _output;

        public CoreStartupConfigurationTests(RealMongoCore fx, ITestOutputHelper output) { _fx = fx; _output = output; }

        /// <summary>One core process. A null value in <c>environment</c> means the variable is not set at all.</summary>
        private sealed class CoreProcess : IDisposable
        {
            public readonly string Dir;
            public string RunDirectory => Path.Combine(Dir, "run");
            public string DeployRoot => Path.Combine(Dir, "deploy");
            public string SocketPath => Path.Combine(RunDirectory, "frontends.sock");
            private readonly Process _process;
            private readonly StringBuilder _out = new StringBuilder();
            private readonly object _lock = new object();

            public CoreProcess(RealMongoCore fx, IDictionary<string, string> environment, string[] arguments = null, string runDirectory = null, bool withMongoUri = true, string databaseName = null)
            {
                Dir = Path.Combine(Path.GetTempPath(), "mud-cfg-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(Dir);
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add("MUD.Main.dll");
                if (arguments != null) { foreach (string argument in arguments) { start.ArgumentList.Add(argument); } }
                foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("MUD_", StringComparison.OrdinalIgnoreCase)).ToList()) { start.Environment.Remove(key); }
                if (withMongoUri) { start.Environment["MUD_MONGO_URI"] = fx.MongoUri; }
                start.Environment["MUD_RUN_DIRECTORY"] = runDirectory ?? RunDirectory;
                start.Environment["MUD_FRONTEND_TOKEN_FILE"] = Path.Combine(runDirectory ?? RunDirectory, "token");
                start.Environment["MUD_DEPLOY_ROOT"] = DeployRoot;                       // never ~/.local/share/mud (finding CF-F1)
                start.Environment["MUD_ModuleHost__EnabledModules"] = string.Empty;    // no module processes
                start.Environment["MUD_WorldSettings__Update__DeployRoot"] = DeployRoot;
                start.Environment["MUD_WorldSettings__DatabaseName"] = databaseName ?? ("rm_cfg_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                start.Environment["MUD_WorldSettings__ContentDirectory"] = fx.ContentDirectory;
                start.Environment["MUD_WorldSettings__ImportOnStartup"] = "false";
                if (environment != null)
                {
                    foreach (var pair in environment)
                    {
                        if (pair.Value == null) { start.Environment.Remove(pair.Key); } else { start.Environment[pair.Key] = pair.Value; }
                    }
                }
                _process = Process.Start(start);
                _process.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (_lock) { _out.AppendLine(e.Data); } } };
                _process.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (_lock) { _out.AppendLine("[stderr] " + e.Data); } } };
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }

            public string Output { get { lock (_lock) { return _out.ToString(); } } }
            public bool HasExited => _process.HasExited;
            public int ExitCode => _process.ExitCode;

            /// <summary>Waits until the core says SERVER STARTED (true) or the process ends or the time runs out (false).</summary>
            public bool WaitUntilStarted(int seconds = 60)
            {
                for (int i = 0; i < seconds * 4; i++)
                {
                    if (Output.Contains("SERVER STARTED") && File.Exists(SocketPath)) { return true; }
                    if (_process.HasExited) { return false; }
                    Thread.Sleep(250);
                }
                return false;
            }

            public bool WaitForExit(int seconds = 60) { return _process.WaitForExit(seconds * 1000); }

            public void Stop()
            {
                if (_process.HasExited) { return; }
                Process.Start("kill", "-TERM " + _process.Id)?.WaitForExit();
                if (!_process.WaitForExit(20000)) { try { _process.Kill(true); } catch (Exception) { } }
            }

            public void Dispose()
            {
                try { Stop(); } catch (Exception) { }
                try { Directory.Delete(Dir, true); } catch (Exception) { }
            }
        }

        private static Admin.AdminClient ConnectAdmin(CoreProcess core) { return new Admin.AdminClient(GrpcCoreApi.OpenChannel(core.SocketPath)); }

        private static string Login(Admin.AdminClient admin, string name)
        {
            var reply = admin.WebAuthenticate(new WebAuthRequest { Name = name, Password = Password, RemoteKey = "cfg-" + name });
            Assert.Equal(AuthResult.AuthOk, reply.Result);
            return reply.Token;
        }

        private IMongoDatabase Database(string name) { return new MongoClient(_fx.MongoUri).GetDatabase(name); }

        private string NewDatabaseName() { return "rm_cfg_" + Guid.NewGuid().ToString("N").Substring(0, 8); }

        private long RoomCount(string databaseName) { return Database(databaseName).GetCollection<BsonDocument>("room").CountDocuments(new BsonDocument()); }

        private void Show(string title, CoreProcess core) { _output.WriteLine("---- " + title + " ----\n" + core.Output); }

        private void SeedPlayerIn(string databaseName, string name, string startRoom, bool creator = true, bool admin = true)
        {
            var start = new ProcessStartInfo("bash", "\"" + Path.Combine(FindRepositoryRoot(), "scripts", "seed-admin.sh") + "\"") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["MUD_MONGO_URI"] = _fx.MongoUri;
            start.Environment["MUD_SEED_NAME"] = name;
            start.Environment["MUD_SEED_PASSWORD"] = Password;
            start.Environment["MUD_SEED_DATABASE"] = databaseName;
            start.Environment["MUD_SEED_START_ROOM"] = startRoom;
            using (var seed = Process.Start(start))
            {
                string text = seed.StandardOutput.ReadToEnd() + seed.StandardError.ReadToEnd();
                seed.WaitForExit();
                Assert.True(seed.ExitCode == 0, "seed-admin failed: " + text);
            }
            if (!admin)
            {
                Database(databaseName).GetCollection<BsonDocument>("player").UpdateOne(new BsonDocument("NameKey", name.ToLowerInvariant()), new BsonDocument("$set", new BsonDocument("roles.admin", false)));
            }
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "scripts", "seed-admin.sh"))) { directory = directory.Parent; }
            return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
        }

        // ---- CF-01 to CF-03: what stops the core before it starts ----

        /// <summary>CF-01: no Mongo connection string (unset, blank, spaces) is a clear error and exit code 1 (CONFIGURATION 1).</summary>
        [RealMongoFact]
        public void CF01_NoMongoConnectionString_PrintsTheErrorAndExitsWithOne()
        {
            foreach (string value in new string[] { null, "", "   " })
            {
                var environment = new Dictionary<string, string>();
                if (value != null) { environment["MUD_MONGO_URI"] = value; }
                using (var core = new CoreProcess(_fx, environment, withMongoUri: false))
                {
                    Assert.True(core.WaitForExit(40), "the core did not exit without a connection string. Output: " + core.Output);
                    Show("CF-01 value " + (value == null ? "<unset>" : "'" + value + "'"), core);
                    Assert.Equal(1, core.ExitCode);
                    Assert.Contains("MUD_MONGO_URI is not set", core.Output);
                    Assert.DoesNotContain("Checking databases", core.Output);   // it stopped before it touched any database
                    Assert.DoesNotContain("SERVER STARTED", core.Output);
                }
            }
        }

        /// <summary>CF-02: the connection string is never accepted on the command line (CONFIGURATION 1: the old --db option is gone).</summary>
        [RealMongoFact]
        public void CF02_ConnectionStringOnTheCommandLine_IsIgnored()
        {
            using (var core = new CoreProcess(_fx, null, new string[] { "--db", _fx.MongoUri }, withMongoUri: false))
            {
                Assert.True(core.WaitForExit(40), "the core did not exit. Output: " + core.Output);
                Show("CF-02 (exit code " + core.ExitCode + ")", core);
                // Observed: the host's argument parser refuses the unknown option and prints its usage before Main runs, so the connection string is never read
                // (and never reaches `ps` output as a setting). Any non-zero exit is right; the message differs from CF-01.
                Assert.NotEqual(0, core.ExitCode);
                Assert.DoesNotContain("Checking databases", core.Output);
                Assert.DoesNotContain("SERVER STARTED", core.Output);
                Assert.DoesNotContain("testmud", new MongoClient(_fx.MongoUri).ListDatabaseNames().ToList());
            }
        }

        /// <summary>CF-03: a start room that is not configured (CONFIGURATION 1: required). Observed: the core prints the message and leaves.</summary>
        [RealMongoFact]
        public void CF03_BlankStartRoomKey_PrintsTheMessageAndDoesNotStart()
        {
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__StartRoomKey"] = "" }))
            {
                Assert.True(core.WaitForExit(40), "the core kept running with no start room. Output: " + core.Output);
                Show("CF-03 (exit code " + core.ExitCode + ")", core);
                Assert.Contains("WorldSettings:StartRoomKey is not configured", core.Output);
                Assert.DoesNotContain("SERVER STARTED", core.Output);
                Assert.DoesNotContain("Checking databases", core.Output);
                // Observation CF-O1 (recorded in the feature file, not asserted as a requirement): the process leaves with exit code 0 here, with 1 for the missing connection string.
                _output.WriteLine("CF-O1: exit code for a missing start room = " + core.ExitCode);
            }
        }

        // ---- CF-04: the core cannot reach its database ----

        /// <summary>CF-04: a Mongo that is not there. The core says so and does not start.</summary>
        [RealMongoFact]
        public void CF04_UnreachableMongo_SaysSoAndDoesNotStart()
        {
            int port;
            var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();   // free, so nothing listens
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_MONGO_URI"] = "mongodb://127.0.0.1:" + port + "/?serverSelectionTimeoutMS=1500&connectTimeoutMS=1500" }))
            {
                Assert.True(core.WaitForExit(60), "the core did not give up on an unreachable Mongo. Output: " + core.Output);
                Show("CF-04 (exit code " + core.ExitCode + ")", core);
                Assert.Contains("Could not connect to suitable database!", core.Output);
                Assert.DoesNotContain("SERVER STARTED", core.Output);
                _output.WriteLine("CF-O1: exit code for an unreachable Mongo = " + core.ExitCode);
            }
        }

        // ---- CF-05: a second core ----

        /// <summary>CF-05: a second core on the same run directory fails fast (exit 1, before the database) and the first one is not disturbed (CORE_API 3 and 7.3).</summary>
        [RealMongoFact]
        public void CF05_SecondCoreOnTheSameRunDirectory_FailsFastAndLeavesTheFirstAlone()
        {
            string database = NewDatabaseName();
            SeedPlayerIn(database, "Cfgone", "default.hall");
            var env = new Dictionary<string, string> { ["MUD_WorldSettings__DatabaseName"] = database };
            using (var first = new CoreProcess(_fx, env, databaseName: database))
            {
                Assert.True(first.WaitUntilStarted(), "the first core did not start. Output: " + first.Output);
                using (var second = new CoreProcess(_fx, env, runDirectory: first.RunDirectory, databaseName: database))
                {
                    Assert.True(second.WaitForExit(40), "the second core did not exit. Output: " + second.Output);
                    Show("CF-05 second core", second);
                    Assert.Equal(1, second.ExitCode);
                    Assert.Contains("Could not take the run directory", second.Output);
                    Assert.DoesNotContain("Checking databases", second.Output);
                    Assert.DoesNotContain("SERVER STARTED", second.Output);
                }
                // the first core still answers on the wire
                Assert.False(first.HasExited, "the first core died. Output: " + first.Output);
                var admin = ConnectAdmin(first);
                Assert.False(string.IsNullOrEmpty(Login(admin, "Cfgone")));
            }
        }

        // ---- CF-06: the database name ----

        /// <summary>CF-06: a blank database name falls back to `testmud` (CONFIGURATION 1); a named one is used and `testmud` is left alone.</summary>
        [RealMongoFact]
        public void CF06_DatabaseName_BlankFallsBackToTestmud_NamedIsUsed()
        {
            var client = new MongoClient(_fx.MongoUri);
            client.DropDatabase("testmud");   // the throwaway mongod only
            string named = NewDatabaseName();
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__DatabaseName"] = named }))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start. Output: " + core.Output);
                Assert.NotEmpty(Database(named).ListCollectionNames().ToList());
                Assert.DoesNotContain("testmud", client.ListDatabaseNames().ToList());   // the default was not touched
            }
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__DatabaseName"] = "" }))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start. Output: " + core.Output);
                var collections = Database("testmud").ListCollectionNames().ToList();
                _output.WriteLine("collections in testmud: " + string.Join(", ", collections));
                Assert.NotEmpty(collections);
                Assert.Contains("testmud", client.ListDatabaseNames().ToList());
            }
            client.DropDatabase("testmud");
        }

        // ---- CF-07 to CF-09: the content import ----

        /// <summary>CF-07: ImportOnStartup is off unless it is exactly a true boolean: unset, false and a value that is not a boolean import nothing; true imports the content directory (CONFIGURATION 1 and "Importing area files").</summary>
        [RealMongoFact]
        public void CF07_ImportOnStartup_OnlyATrueBooleanImports()
        {
            foreach (string value in new string[] { null, "false", "maybe", "" })
            {
                string database = NewDatabaseName();
                using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__ImportOnStartup"] = value }, databaseName: database))
                {
                    Assert.True(core.WaitUntilStarted(), "core did not start with ImportOnStartup=" + (value ?? "<unset>") + ". Output: " + core.Output);
                    Assert.Equal(0, RoomCount(database));
                    // the start room is missing, and the core says so (CF-08) but keeps running
                    Assert.Contains("ERROR: the start room 'default.hall'", core.Output);
                }
            }
            string importing = NewDatabaseName();
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__ImportOnStartup"] = "true" }, databaseName: importing))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start with ImportOnStartup=true. Output: " + core.Output);
                var rooms = Database(importing).GetCollection<BsonDocument>("room");
                Assert.True(rooms.CountDocuments(new BsonDocument()) > 3, "the content was not imported");
                Assert.True(rooms.CountDocuments(new BsonDocument("_id", "default.hall")) == 1, "default.hall is missing");
                // Observation CF-O2 (feature file): on a fresh database the core first prints "ERROR: the start room 'default.hall' ... does not exist" (the check
                // runs before the import) and then imports that very room. Not asserted either way.
                _output.WriteLine("CF-O2: error line printed although the import then created the room = " + core.Output.Contains("ERROR: the start room"));
            }
        }

        /// <summary>CF-08: the start room that does not exist is reported on the console and the core still starts (ROOM_FILES, start room). The environment beats appsettings.json (CONFIGURATION 7).</summary>
        [RealMongoFact]
        public void CF08_StartRoomThatDoesNotExist_IsReportedAndTheEnvironmentBeatsTheFile()
        {
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__StartRoomKey"] = "zz.nowhere", ["MUD_WorldSettings__ImportOnStartup"] = "true" }))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start. Output: " + core.Output);
                Show("CF-08", core);
                Assert.Contains("ERROR: the start room 'zz.nowhere' (WorldSettings:StartRoomKey) does not exist in the database.", core.Output);
                Assert.DoesNotContain("'default.hall'", core.Output);   // appsettings.json says default.hall; the environment won
            }
        }

        /// <summary>CF-09: the content directory: a relative one is taken from the executable's directory (CONFIGURATION 1); a directory that is not there does not stop the core.</summary>
        [RealMongoFact]
        public void CF09_ContentDirectory_RelativeIsFromTheExecutable_MissingDoesNotStopTheCore()
        {
            string relative = NewDatabaseName();
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__ContentDirectory"] = "Content", ["MUD_WorldSettings__ImportOnStartup"] = "true" }, databaseName: relative))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start. Output: " + core.Output);
                Assert.Equal(1, Database(relative).GetCollection<BsonDocument>("room").CountDocuments(new BsonDocument("_id", "default.hall")));
            }
            string missing = NewDatabaseName();
            using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__ContentDirectory"] = "/nonexistent/mud-content", ["MUD_WorldSettings__ImportOnStartup"] = "true" }, databaseName: missing))
            {
                Assert.True(core.WaitUntilStarted(), "core did not start with a content directory that is not there. Output: " + core.Output);
                Show("CF-09 missing content directory", core);
                Assert.Equal(0, RoomCount(missing));
            }
        }

        // ---- CF-10: the usage log setting over the admin wire ----

        /// <summary>CF-10: WorldSettings:Usage:LogPath (CONFIGURATION 8, ADMIN_API "Claude usage"): unset = not configured; a file that is not there = configured and empty; a real file is read tolerantly; admin only.</summary>
        [RealMongoFact]
        public void CF10_UsageLogPath_ReachesTheAdminWire()
        {
            string database = NewDatabaseName();
            SeedPlayerIn(database, "Cfgadm", "default.hall");
            SeedPlayerIn(database, "Cfgcre", "default.hall", admin: false);
            double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            string file = Path.Combine(Path.GetTempPath(), "mud-cfg-usage-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".jsonl");
            try
            {
                File.WriteAllText(file,
                    "{\"ts\": " + (now - 3600).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ", \"pct\": {\"session\": 10.0, \"weekly_all\": 60.0}}\n" +
                    "this line is not json\n" +
                    "{\"ts\": " + (now - 60).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ", \"pct\": {\"session\": 40.0, \"weekly_all\": 70.0}, \"resets\": {\"session\": \"2030-01-01T00:00:00+00:00\"}, \"queue\": 3}\n" +
                    "{\"ts\": 1, \"pc");   // a half written last line

                // unset: not configured
                using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__Usage__LogPath"] = null }, databaseName: database))
                {
                    Assert.True(core.WaitUntilStarted(), core.Output);
                    var admin = ConnectAdmin(core);
                    var reply = admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login(admin, "Cfgadm") });
                    Assert.Equal(AdminResult.Ok, reply.Result);
                    Assert.False(reply.Configured);
                    Assert.Empty(reply.Latest);
                    Assert.Equal(0, reply.SampleCount);
                }

                // a path whose file is not there yet: configured, no samples
                using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__Usage__LogPath"] = file + ".missing" }, databaseName: database))
                {
                    Assert.True(core.WaitUntilStarted(), core.Output);
                    var admin = ConnectAdmin(core);
                    var reply = admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = Login(admin, "Cfgadm") });
                    Assert.Equal(AdminResult.Ok, reply.Result);
                    Assert.True(reply.Configured);
                    Assert.Equal(0, reply.SampleCount);
                    Assert.Equal(0, reply.LatestTs);
                    Assert.False(reply.QueueKnown);
                }

                // the real file: two good lines are counted, the bad and the half line are skipped
                using (var core = new CoreProcess(_fx, new Dictionary<string, string> { ["MUD_WorldSettings__Usage__LogPath"] = file }, databaseName: database))
                {
                    Assert.True(core.WaitUntilStarted(), core.Output);
                    var admin = ConnectAdmin(core);
                    string adminToken = Login(admin, "Cfgadm");
                    var reply = admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = adminToken });
                    Assert.Equal(AdminResult.Ok, reply.Result);
                    Assert.True(reply.Configured);
                    Assert.Equal(2, reply.SampleCount);
                    Assert.Equal(now - 60, reply.LatestTs, 1);
                    Assert.Equal(40.0, reply.Latest.Single(l => l.Kind == "session").Percent);
                    Assert.Equal(70.0, reply.Latest.Single(l => l.Kind == "weekly_all").Percent);
                    Assert.Equal(1893456000.0, reply.Latest.Single(l => l.Kind == "session").ResetTs);   // 2030-01-01T00:00:00Z
                    Assert.True(reply.QueueKnown);
                    Assert.Equal(3, reply.QueueItems);
                    Assert.Equal(10.0, reply.Series.Single(s => s.Kind == "session").Min);
                    Assert.Equal(40.0, reply.Series.Single(s => s.Kind == "session").Max);

                    // the role table: a creator who is not an admin is refused, no token and an invented token are unauthenticated
                    string creatorToken = Login(admin, "Cfgcre");
                    Assert.Equal(StatusCode.PermissionDenied, Assert.Throws<RpcException>(() => admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = creatorToken })).StatusCode);
                    Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = "" })).StatusCode);
                    Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = "not-a-token" })).StatusCode);

                    // the file is read on every call: a line appended now shows without a restart
                    File.AppendAllText(file, "\n{\"ts\": " + now.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ", \"pct\": {\"session\": 55.0}}\n");
                    var again = admin.GetClaudeUsage(new GetClaudeUsageRequest { Token = adminToken });
                    Assert.Equal(55.0, again.Latest.Single(l => l.Kind == "session").Percent);
                }
            }
            finally { try { File.Delete(file); } catch (Exception) { } }
        }

        // ---- CF-11: the update setting ----

        /// <summary>CF-11: the website's Update is off by default and stays off when the settings do not name a usable checkout (CONFIGURATION 7). Nothing is started, only the status is read.</summary>
        [RealMongoFact]
        public void CF11_UpdateFromTheWebsite_IsNotConfiguredByDefaultOrWithAnUnusablePath()
        {
            string database = NewDatabaseName();
            SeedPlayerIn(database, "Cfgadm", "default.hall");
            SeedPlayerIn(database, "Cfgcre", "default.hall", admin: false);
            foreach (var environment in new Dictionary<string, string>[]
            {
                new Dictionary<string, string>(),   // default: Enabled false
                new Dictionary<string, string> { ["MUD_WorldSettings__Update__Enabled"] = "true", ["MUD_WorldSettings__Update__RepoPath"] = "/nonexistent/mud-repo" },
                new Dictionary<string, string> { ["MUD_WorldSettings__Update__Enabled"] = "maybe" },
            })
            {
                using (var core = new CoreProcess(_fx, environment, databaseName: database))
                {
                    Assert.True(core.WaitUntilStarted(), core.Output);
                    var admin = ConnectAdmin(core);
                    var reply = admin.GetUpdateStatus(new TokenRequest { Token = Login(admin, "Cfgadm") });
                    Assert.Equal(AdminResult.Refused, reply.Result);
                    Assert.Equal("Updating from the website is not configured on this host.", reply.Message);
                    Assert.False(reply.Enabled);
                    Assert.Equal(StatusCode.PermissionDenied, Assert.Throws<RpcException>(() => admin.GetUpdateStatus(new TokenRequest { Token = Login(admin, "Cfgcre") })).StatusCode);
                    Assert.Equal(StatusCode.Unauthenticated, Assert.Throws<RpcException>(() => admin.GetUpdateStatus(new TokenRequest { Token = "" })).StatusCode);
                }
            }
        }

        // ---- CF-12: what a started core writes about itself ----

        /// <summary>CF-13: the shared RealMongo fixture keeps the core's running record inside its work directory (so none of the RealMongo tests touches ~/.local/share/mud).</summary>
        [RealMongoFact]
        public void CF13_SharedFixtureCore_WritesItsRunningRecordInsideTheWorkDirectory()
        {
            _fx.RestartCore(importOnStartup: false);
            try
            {
                string record = Path.Combine(_fx.Work, "deploy", "running", "core.json");
                Assert.True(File.Exists(record), "no running record at " + record);
                Assert.Contains("\"component\":\"core\"", File.ReadAllText(record));
            }
            finally { _fx.StopCore(); }
        }

        /// <summary>CF-12: a started core writes its running record under the deploy root it was given (`running/core.json` with its own pid) and not anywhere else (finding CF-F1: the harness used to leave the variable unset, so the live record was overwritten).</summary>
        [RealMongoFact]
        public void CF12_RunningRecord_GoesToTheDeployRootOfTheProcess()
        {
            using (var core = new CoreProcess(_fx, null))
            {
                Assert.True(core.WaitUntilStarted(), core.Output);
                string record = Path.Combine(core.DeployRoot, "running", "core.json");
                Assert.True(File.Exists(record), "no running record at " + record);
                string json = File.ReadAllText(record);
                _output.WriteLine(json);
                Assert.Contains("\"component\":\"core\"", json);
                Assert.Contains("\"pid\":", json);
            }
        }
    }
}
