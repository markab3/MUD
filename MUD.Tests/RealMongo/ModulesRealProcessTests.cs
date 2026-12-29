using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// Integration tests of the modules feature with REAL module processes (docs/integration-tests/modules.md; ids MOD-nn). The real core process
    /// (RealMongoCore, throwaway mongod) is started with the module host switched on: its modules directory is a copy of the build output of the
    /// thievesguild, temple and desert projects laid out as modules/&lt;name&gt;/&lt;name&gt; (D67), and its grants file is a temporary file (the live
    /// ~/.config/mud/module-grants.yaml is never read: ModuleHost:GrantsFile is always set). Characters log in through the Session service and type
    /// lines, the website's calls (ListModules, StopModule, StartModule, GetModuleLog) go through the Admin service. Run with
    /// MUD_REALMONGO=1 dotnet test MUD.Tests --filter ModulesRealProcessTests ; without MUD_REALMONGO=1 every test here is skipped.
    /// </summary>
    [Collection("RealMongo")]
    [Trait("Category", "RealMongo")]
    public class ModulesRealProcessTests
    {
        private const string Password = "pw-modules-1";
        private const string AllGrants = @"modules:
  thievesguild:
    - emit:living.conceal
  temple:
    - emit:entity.move
    - emit:component.set
    - emit:message.send
    - state
    - timer.schedule
    - read
  desert:
    - emit:component.set
    - emit:component.remove
    - emit:message.send
    - emit:feature.add
    - emit:feature.remove
    - state
    - timer.schedule
    - read
";
        private const string Trap = "behavior here add living.enter temple DesertTempleTrap {\"pit_room\":\"temple.pit\",\"group\":\"main\",\"rearm_after_s\":3600}";
        private const string Lever = "behavior here add command.entered temple TempleLeverRoom {\"verb\":\"pull\",\"noun\":\"lever\",\"group\":\"main\",\"traps\":[\"temple.corridor_2\",\"temple.corridor_3\"],\"rearm_after_s\":3600}";

        private readonly RealMongoCore _core;
        private readonly ITestOutputHelper _output;
        private GrpcCoreApi _frontEnd;   // one front end connection per core start, shared by every character of a test

        public ModulesRealProcessTests(RealMongoCore core, ITestOutputHelper output) { _core = core; _output = output; }

        private string ModulesDirectory => Path.Combine(_core.Work, "modules");
        private string GrantsFile => Path.Combine(_core.Work, "module-grants.yaml");

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "MUD.sln"))) { directory = directory.Parent; }
            return directory?.FullName ?? throw new InvalidOperationException("MUD.sln not found above " + AppContext.BaseDirectory);
        }

        // modules/<name>/<name>: the build output folder of the module project (the program file named after the module, with its own dependencies).
        private void LayOutModules(params string[] names)
        {
            var projects = new Dictionary<string, string> { { "thievesguild", "MUD.Modules.ThievesGuild" }, { "temple", "MUD.Modules.Temple" }, { "desert", "MUD.Modules.Desert" } };
            foreach (string name in names)
            {
                string target = Path.Combine(ModulesDirectory, name);
                if (Directory.Exists(target)) { continue; }
                string bin = Path.Combine(RepositoryRoot(), projects[name], "bin");
                string source = Directory.GetDirectories(bin).Select(configuration => Path.Combine(configuration, "net8.0")).Where(directory => File.Exists(Path.Combine(directory, name))).OrderByDescending(directory => File.GetLastWriteTimeUtc(Path.Combine(directory, name + ".dll"))).FirstOrDefault();
                Assert.True(source != null, "no build output of " + projects[name] + " under " + bin);
                Directory.CreateDirectory(target);
                foreach (string file in Directory.GetFiles(source)) { File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true); }
                File.SetUnixFileMode(Path.Combine(target, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        private void StartCoreWithModules(string grants, params string[] enabled)
        {
            LayOutModules(enabled);
            File.WriteAllText(GrantsFile, grants);
            File.SetUnixFileMode(GrantsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            _core.RestartCore(importOnStartup: true, environment: new Dictionary<string, string>
            {
                { "MUD_ModuleHost__EnabledModules", string.Join(",", enabled) },
                { "MUD_ModuleHost__ModulesDirectory", ModulesDirectory },
                { "MUD_ModuleHost__GrantsFile", GrantsFile },
                { "MUD_ModuleHost__RestartBackoffSeconds", "1" },
                // The program files of the modules are apphosts: they find the runtime through DOTNET_ROOT, which the supervisor forwards (MODULES.md section 6).
                { "DOTNET_ROOT", Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? Path.GetDirectoryName(typeof(object).Assembly.Location).Split(new[] { "/shared/" }, StringSplitOptions.None)[0] },
            });
            _frontEnd = _core.ConnectFrontEnd();
        }

        private static string Login(Admin.AdminClient admin, string name)
        {
            var reply = admin.WebAuthenticate(new WebAuthRequest { Name = name, Password = Password, RemoteKey = "mod-" + name });
            Assert.Equal(AuthResult.AuthOk, reply.Result);
            return reply.Token;
        }

        private static ModuleInfo Info(Admin.AdminClient admin, string token, string name) => admin.ListModules(new TokenRequest { Token = token }).Modules.FirstOrDefault(module => module.Name == name);

        private static void WaitForState(Admin.AdminClient admin, string token, string name, ModuleRunState state, int seconds = 45)
        {
            for (int waited = 0; waited < seconds * 10; waited++)
            {
                var info = Info(admin, token, name);
                if (info != null && info.State == state) { return; }
                System.Threading.Thread.Sleep(100);
            }
            var last = Info(admin, token, name);
            Assert.True(false, name + " did not reach " + state + " in " + seconds + " s; it is " + (last == null ? "not listed" : last.State + " (" + last.LastFailure + ")"));
        }

        private void WaitForCommand(PlayerSession session, string line, string expected, int seconds = 20)
        {
            string answer = null;
            for (int tries = 0; tries < seconds; tries++)
            {
                answer = session.Type(line);
                if (answer.Contains(expected)) { return; }
                System.Threading.Thread.Sleep(1000);
            }
            Assert.True(false, "'" + line + "' never answered '" + expected + "'; last answer: " + answer);
        }

        // Characters stand in the temple antechamber (the shipped temple.yaml, imported at startup).
        // Each test starts from an empty database (the core is stopped first) so the behaviors, the players and the module state of an earlier test cannot leak in.
        private void Seed(params string[] players)
        {
            _core.StopCore();
            _core.Db.Client.DropDatabase(_core.DatabaseName);
            foreach (string name in players) { _core.SeedPlayer(name, Password, "temple.antechamber", creator: name == "Mcre" || name == "Madm"); }
        }

        // ---- MOD-01 to MOD-04: the supervisor starts the processes, hide through a real thievesguild process ----

        [RealMongoFact]
        public void MOD01_to_MOD04_CoreStartsTheModulesAndHideRunsThroughTheRealThievesGuildProcess()
        {
            Seed("Madm", "Mcre", "Mthief", "Mbob");
            StartCoreWithModules(AllGrants, "thievesguild", "temple", "desert");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");

            // MOD-01 the supervisor discovered and started the three processes, each reached Ready; the module log says which process
            foreach (string name in new[] { "thievesguild", "temple", "desert" }) { WaitForState(admin, token, name, ModuleRunState.Ready); }
            var listed = admin.ListModules(new TokenRequest { Token = token }).Modules;
            _output.WriteLine("modules: " + string.Join(", ", listed.Select(module => module.Name + "=" + module.State + " v" + module.Version)));
            Assert.Equal(new[] { "desert", "temple", "thievesguild" }, listed.Select(module => module.Name).OrderBy(name => name).ToArray());
            Assert.All(listed, module => { Assert.True(module.Running); Assert.Equal(string.Empty, module.LastFailure); });
            var log = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
            Assert.Equal(AdminResult.Ok, log.Result);
            _output.WriteLine(string.Join("\n", log.Lines.Select(line => line.Source + ": " + line.Text)));
            Assert.Contains(log.Lines, line => line.Source == "core" && line.Text.Contains("process started: pid"));

            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var thief = new PlayerSession(_frontEnd, "Mthief", Password))
            using (var bob = new PlayerSession(_frontEnd, "Mbob", Password))
            {
                // MOD-02 a living that was never taught the command has no record of it
                string untaught = thief.Type("hide");
                Assert.Contains("Command not recognized.", untaught);
                Assert.DoesNotContain("You slip into the shadows.", untaught);
                Assert.DoesNotMatch(@"(?m)^\s*hide\b", thief.Type("commands"));

                // MOD-03 the creator teaches it; hide is taken only as the bare verb, any case; the actor is told and is then hidden from the others
                Assert.Contains("hide", creator.Type("teach mthief hide"));
                WaitForCommand(thief, "hide sword", "Command not recognized.");              // a line that is not exactly the verb is not taken
                Assert.Contains("hide", thief.Type("commands"));
                Assert.Contains("Mthief", bob.Type("look"));
                string slipped = thief.Type("hide");
                Assert.Contains("You slip into the shadows.", slipped);
                string seen = bob.Type("look");
                Assert.DoesNotContain("Mthief", seen);
                Assert.Contains("You slip into the shadows.", thief.Type("HIDE"));          // already hidden: same message, no error
                Assert.Contains("Mcre and Mbob are here.", thief.Type("look"));            // a hidden living still sees the others (and is never listed to itself)

                // MOD-04 core ends hiding: speaking reveals
                Assert.Contains("You are no longer hidden.", thief.Type("say hello"));
                Assert.Contains("Mthief", bob.Type("look"));
            }
        }

        // ---- MOD-05, MOD-06: the module goes down and comes back; the command stays known ----

        [RealMongoFact]
        public void MOD05_MOD06_AStoppedModuleMakesTheCommandUnavailableAndAStartRestoresIt()
        {
            Seed("Madm", "Mcre", "Mthief");
            StartCoreWithModules(AllGrants, "thievesguild");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");
            WaitForState(admin, token, "thievesguild", ModuleRunState.Ready);
            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var thief = new PlayerSession(_frontEnd, "Mthief", Password))
            {
                creator.Type("teach mthief hide");
                WaitForCommand(thief, "hide", "You slip into the shadows.");

                // MOD-05 stop: the word stays known (commands, help) and the line is answered at once
                var stopped = admin.StopModule(new ModuleRequest { Token = token, Name = "thievesguild" });
                Assert.Equal(AdminResult.Ok, stopped.Result);
                WaitForState(admin, token, "thievesguild", ModuleRunState.Stopped);
                Assert.Contains("That command is unavailable right now.", thief.Type("hide"));
                Assert.Contains("hide", thief.Type("commands"));
                Assert.DoesNotContain("Command not recognized.", thief.Type("help hide"));
                Assert.Equal(AdminResult.NoChange, admin.StopModule(new ModuleRequest { Token = token, Name = "thievesguild" }).Result);
                Assert.Equal(AdminResult.NotFound, admin.StopModule(new ModuleRequest { Token = token, Name = "nomodule" }).Result);

                // MOD-06 start: the same word works again with no re-teaching
                Assert.Equal(AdminResult.Ok, admin.StartModule(new ModuleRequest { Token = token, Name = "thievesguild" }).Result);
                WaitForState(admin, token, "thievesguild", ModuleRunState.Ready);
                WaitForCommand(thief, "hide", "You slip into the shadows.");
                var log = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
                Assert.True(log.Lines.Count(line => line.Text.Contains("process started: pid")) >= 2, "the log of the name continues across the restart: " + string.Join(" | ", log.Lines.Select(line => line.Text)));
            }
        }

        // ---- MOD-12: a crashed process is restarted by the supervisor ----

        [RealMongoFact]
        public void MOD12_AKilledModuleProcessIsRestartedAndTheCommandWorksAgain()
        {
            Seed("Madm", "Mcre", "Mthief");
            StartCoreWithModules(AllGrants, "thievesguild");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");
            WaitForState(admin, token, "thievesguild", ModuleRunState.Ready);
            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var thief = new PlayerSession(_frontEnd, "Mthief", Password))
            {
                creator.Type("teach mthief hide");
                WaitForCommand(thief, "hide", "You slip into the shadows.");
                var log = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
                string started = log.Lines.Last(line => line.Text.StartsWith("process started: pid ")).Text;
                int pid = int.Parse(started.Split(' ')[3].TrimEnd(','));
                System.Diagnostics.Process.Start("kill", "-9 " + pid).WaitForExit();

                // restarted after the first backoff step (1 s here); the log of the name continues and shows a second process
                for (int waited = 0; waited < 300; waited++)
                {
                    var now = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
                    if (now.Lines.Count(line => line.Text.StartsWith("process started: pid ")) >= 2) { break; }
                    System.Threading.Thread.Sleep(100);
                }
                WaitForState(admin, token, "thievesguild", ModuleRunState.Ready);
                var after = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
                _output.WriteLine(string.Join("\n", after.Lines.Select(line => line.Source + ": " + line.Text)));
                Assert.Equal(2, after.Lines.Count(line => line.Text.StartsWith("process started: pid ")));
                Assert.NotEqual(started, after.Lines.Last(line => line.Text.StartsWith("process started: pid ")).Text);
                WaitForCommand(thief, "hide", "You slip into the shadows.");                  // still taught: a restart is not a loss of the command
            }
        }

        // ---- MOD-07: no grant, no hide ----

        [RealMongoFact]
        public void MOD07_WithoutTheGrantTheModuleStartsButDoesNotTakeHide()
        {
            Seed("Madm", "Mcre", "Mthief");
            StartCoreWithModules("modules:\n  temple:\n    - state\n", "thievesguild");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");
            WaitForState(admin, token, "thievesguild", ModuleRunState.Ready);
            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var thief = new PlayerSession(_frontEnd, "Mthief", Password))
            {
                creator.Type("teach mthief hide");
                WaitForCommand(thief, "hide", "Command not recognized.");
                Assert.DoesNotContain("You slip into the shadows.", thief.Type("hide"));
                var log = admin.GetModuleLog(new ModuleLogRequest { Token = token, Name = "thievesguild" });
                _output.WriteLine(string.Join("\n", log.Lines.Select(line => line.Source + ": " + line.Text)));
                Assert.Contains(log.Lines, line => line.Text.Contains("needs 'emit:living.conceal' in module-grants.yaml"));
            }
        }

        // ---- MOD-08 to MOD-11: the temple, walked by real players ----

        // The creator authors the entries (the documented way, MODULE_TEMPLE.md): the lever in the antechamber, a trap in each corridor. The creator
        // walks east before the entries exist, so no trap is sprung by the setup, and comes back.
        private static void AuthorTheTemple(PlayerSession creator)
        {
            Assert.Contains("Added", creator.Type(Lever));
            creator.Type("east"); creator.Type("east"); Assert.Contains("Added", creator.Type(Trap));   // the far corridor first: walking back must not spring the near one
            creator.Type("west"); Assert.Contains("Added", creator.Type(Trap));
            creator.Type("west");
        }

        [RealMongoFact]
        public void MOD08_to_MOD10_TheTempleTrapAndLeverThroughARealProcess()
        {
            Seed("Madm", "Mcre", "Mwalk", "Mseer");
            StartCoreWithModules(AllGrants, "temple");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");
            WaitForState(admin, token, "temple", ModuleRunState.Ready);
            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var walker = new PlayerSession(_frontEnd, "Mwalk", Password))
            using (var seer = new PlayerSession(_frontEnd, "Mseer", Password))
            {
                AuthorTheTemple(creator);

                // MOD-08 an armed trap: the walker is told, ends in the pit, and the room it left hears it
                string fell = walker.Type("east", 1500);
                Assert.Contains("The floor gives way!", fell);
                Assert.Contains("dusty pit", walker.Type("look"));
                Assert.Contains("Mwalk vanishes through the floor!", seer.Everything);
                Assert.DoesNotContain("narrow corridor", fell);

                // MOD-09 a spent trap lets the next one in; the second corridor has its own trap
                walker.Type("up");
                Assert.Contains("narrow corridor", walker.Type("east", 1500));
                string second = walker.Type("east", 1500);
                Assert.Contains("The floor gives way!", second);
                Assert.Contains("dusty pit", walker.Type("look"));

                // MOD-10 the lever: handled only as exactly 'pull lever'; the first pull disarms the group; a second pull is refused
                walker.Type("up");
                Assert.Contains("Command not recognized.", walker.Type("pull rope"));
                Assert.Contains("You haul the lever. Somewhere deep in the stone, gears grind.", walker.Type("pull lever", 1500));
                Assert.Contains("The lever will not budge.", walker.Type("PULL LEVER", 1500));
                walker.Type("east");
                Assert.Contains("archway", walker.Type("east", 1500));                         // corridor_3 no longer drops anyone
                Assert.DoesNotContain("dusty pit", walker.Type("look"));
            }
        }

        [RealMongoFact]
        public void MOD11_WhenTheTempleModuleIsDownATrapDoesNotFireAndNobodyIsBlocked()
        {
            Seed("Madm", "Mcre", "Mwalk");
            StartCoreWithModules(AllGrants, "temple");
            var admin = _core.ConnectAdmin();
            string token = Login(admin, "Madm");
            WaitForState(admin, token, "temple", ModuleRunState.Ready);
            using (var creator = new PlayerSession(_frontEnd, "Mcre", Password))
            using (var walker = new PlayerSession(_frontEnd, "Mwalk", Password))
            {
                AuthorTheTemple(creator);
                Assert.Equal(AdminResult.Ok, admin.StopModule(new ModuleRequest { Token = token, Name = "temple" }).Result);
                WaitForState(admin, token, "temple", ModuleRunState.Stopped);
                string moved = walker.Type("east", 1500);
                Assert.DoesNotContain("The floor gives way!", moved);
                Assert.Contains("narrow corridor", moved);
                Assert.Contains("archway", walker.Type("east", 1500));
            }
        }
    }
}
