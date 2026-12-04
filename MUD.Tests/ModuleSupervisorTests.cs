using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Modules;
using MUD.Main;
using Xunit;

namespace MUD.Tests
{
    /// <summary>
    /// Card P4-3: the module supervisor (D20, D21, D67, D68, D69, D70). The modules here are small shell scripts in a temporary
    /// modules directory, so spawning, the environment, --describe, exits, stale processes and the required gate run for real.
    /// Mongo is not involved. The Ready step is played by the test over a real Unix socket using the token the script wrote out.
    /// </summary>
    public class ModuleSupervisorTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _modulesDirectory;
        private readonly List<string> _log = new List<string>();
        private readonly List<IDisposable> _cleanup = new List<IDisposable>();

        public ModuleSupervisorTests()
        {
            // Short path: a Unix socket path is limited to 107 bytes.
            _directory = Path.Combine(Path.GetTempPath(), "ms" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _modulesDirectory = Path.Combine(_directory, "modules");
            Directory.CreateDirectory(_modulesDirectory);
        }

        public void Dispose()
        {
            foreach (IDisposable item in _cleanup) { try { item.Dispose(); } catch (Exception) { } }
            try { Directory.Delete(_directory, true); } catch (Exception) { }
        }

        private static string Describe(string name, uint contractVersion = MUD.Contracts.ContractVersion.Current, bool required = false, string extra = "")
        {
            return "{\"name\":\"" + name + "\",\"version\":\"1.0\",\"contract_version\":" + contractVersion + ",\"required\":" + (required ? "true" : "false") + extra + "}";
        }

        /// <summary>Writes an executable shell script as modules/&lt;name&gt;/&lt;name&gt;. The body runs for every start that is not --describe.</summary>
        private string WriteModule(string name, string describeJson, string runBody)
        {
            string folder = Path.Combine(_modulesDirectory, name);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            string script = "#!/bin/bash\n"
                + "if [ \"$1\" = \"--describe\" ]; then\n"
                + "  echo x >> \"" + Path.Combine(_directory, name + ".describe-count") + "\"\n"
                + "  cat <<'JSON'\n" + describeJson + "\nJSON\n  exit 0\nfi\n"
                + runBody + "\n";
            File.WriteAllText(path, script);
            File.SetUnixFileMode(path, (UnixFileMode)0x1ED); // 0755
            return path;
        }

        private int DescribeRuns(string name)
        {
            string path = Path.Combine(_directory, name + ".describe-count");
            return File.Exists(path) ? File.ReadAllLines(path).Length : 0;
        }

        private ModuleSupervisorOptions FastOptions()
        {
            return new ModuleSupervisorOptions
            {
                ModulesDirectory = _modulesDirectory,
                StartupTimeout = TimeSpan.FromSeconds(30),
                DescribeTimeout = TimeSpan.FromSeconds(10),
                TerminateGrace = TimeSpan.FromSeconds(2),
                RestartBackoff = new[] { TimeSpan.FromMilliseconds(50) },
                CrashLoopMaxCrashes = 3,
                CrashLoopWindow = TimeSpan.FromMinutes(5),
                PingTimeout = TimeSpan.FromSeconds(30),
                TickInterval = TimeSpan.FromMilliseconds(20)
            };
        }

        private ModuleSupervisor NewSupervisor(ModuleSupervisorOptions options, out ModuleRegistry registry, string grantsYaml = "modules: {}\n")
        {
            string grantsPath = Path.Combine(_directory, "grants.yaml");
            File.WriteAllText(grantsPath, grantsYaml);
            File.SetUnixFileMode(grantsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var grants = new ModuleGrants(grantsPath, _log.Add);
            grants.Reload();
            registry = new ModuleRegistry(new ModuleTokenRegistry(), grants, ContractVersion.Current, new ModuleHostOptions(), _log.Add);
            var supervisor = new ModuleSupervisor(registry, options, Path.Combine(_directory, "modules.sock"), _log.Add);
            _cleanup.Add(supervisor);
            return supervisor;
        }

        private static bool WaitFor(Func<bool> condition, int seconds = 15)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) { return false; }
                Thread.Sleep(20);
            }
            return true;
        }

        private static ModuleStatus StatusOf(ModuleSupervisor supervisor, string name)
        {
            return supervisor.GetStatuses().FirstOrDefault(s => s.Name == name);
        }

        private string LogText() { lock (_log) { return string.Join("\n", _log.ToArray()); } }

        // ---- --describe parsing (D67) ----

        [Fact]
        public void DescribeOutputIsParsedAndRequiredDefaultsToFalse()
        {
            string problem;
            ModuleDescription full = ModuleDescription.Parse("{\"name\":\"desert\",\"version\":\"2.1\",\"contract_version\":1,\"arguments\":[\"--quiet\"],\"behavior_types\":[\"DesertStorm\"],\"required\":true}", out problem);
            Assert.Null(problem);
            Assert.Equal("desert", full.Name);
            Assert.Equal("2.1", full.Version);
            Assert.Equal(1u, full.ContractVersion);
            Assert.Equal(new[] { "--quiet" }, full.Arguments);
            Assert.Equal(new[] { "DesertStorm" }, full.BehaviorTypes);
            Assert.True(full.Required);

            ModuleDescription minimal = ModuleDescription.Parse(Describe("temple"), out problem);
            Assert.False(minimal.Required);
            Assert.Empty(minimal.Arguments);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData("{\"version\":\"1\",\"contract_version\":1}")]
        [InlineData("{\"name\":\"a\"}")]
        [InlineData("{\"name\":\"a\",\"contract_version\":\"1\"}")]
        [InlineData("{\"name\":\"a\",\"contract_version\":1,\"required\":\"yes\"}")]
        [InlineData("{\"name\":\"a\",\"contract_version\":1,\"arguments\":\"x\"}")]
        public void BadDescribeOutputIsRefusedWithAReason(string json)
        {
            string problem;
            Assert.Null(ModuleDescription.Parse(json, out problem));
            Assert.False(string.IsNullOrEmpty(problem));
        }

        // ---- stale processes (D68) ----

        [Fact]
        public void StaleMatchingUsesTheFullPathAndIgnoresADeletedSuffix()
        {
            string module = "/srv/mud/modules/desert/desert";
            Assert.True(StaleModuleProcesses.Matches(module, new[] { module }, module));
            Assert.True(StaleModuleProcesses.Matches(module + " (deleted)", new[] { module }, module));
            Assert.False(StaleModuleProcesses.Matches("/other/desert", new[] { "/other/desert" }, module)); // bare name is not enough
            Assert.False(StaleModuleProcesses.Matches("/srv/mud/modules/desert/desert2", new string[0], module));
        }

        [Fact]
        public void StaleMatchingFindsADotnetHostedModuleByTheFullPathOnTheCommandLine()
        {
            string module = "/srv/mud/modules/desert/desert";
            string dotnet = "/usr/share/dotnet/dotnet";
            Assert.True(StaleModuleProcesses.Matches(dotnet, new[] { "dotnet", module + ".dll" }, module));
            Assert.False(StaleModuleProcesses.Matches(dotnet, new[] { "dotnet", "exec", module + ".dll" }, module)); // "exec" is not a path: not matched
            Assert.False(StaleModuleProcesses.Matches(dotnet, new[] { "dotnet", "desert.dll" }, module)); // relative path never matches
            Assert.False(StaleModuleProcesses.Matches(dotnet, new[] { "dotnet", "/elsewhere/desert.dll" }, module));
            // Only the dotnet host gets the command-line test: an editor with the file open is not a module.
            Assert.False(StaleModuleProcesses.Matches("/usr/bin/vim", new[] { "vim", module + ".dll" }, module));
        }

        [Fact]
        public void AStaleProcessRunningTheSameExecutableIsEndedAndOthersAreLeftAlone()
        {
            string stalePath = Path.Combine(_directory, "stalesleep");
            string otherPath = Path.Combine(_directory, "othersleep");
            File.Copy("/usr/bin/sleep", stalePath);
            File.Copy("/usr/bin/sleep", otherPath);
            File.SetUnixFileMode(stalePath, (UnixFileMode)0x1ED);
            File.SetUnixFileMode(otherPath, (UnixFileMode)0x1ED);
            Process stale = Process.Start(stalePath, "60");
            Process other = Process.Start(otherPath, "60");
            try
            {
                Assert.Contains(stale.Id, StaleModuleProcesses.Find(stalePath, Environment.ProcessId));
                int count = StaleModuleProcesses.Terminate(stalePath, TimeSpan.FromSeconds(3), _log.Add);
                Assert.Equal(1, count);
                Assert.True(stale.WaitForExit(5000));
                Assert.False(other.HasExited);
            }
            finally
            {
                try { stale.Kill(); } catch (Exception) { }
                try { other.Kill(); } catch (Exception) { }
                stale.Dispose();
                other.Dispose();
            }
        }

        [Fact]
        public void AStaleProcessThatIgnoresTheTerminateSignalIsKilledAfterTheGracePeriod()
        {
            // An ignored signal stays ignored across exec, so this copy of sleep never obeys the terminate signal.
            string path = Path.Combine(_directory, "stubbornsleep");
            File.Copy("/usr/bin/sleep", path);
            File.SetUnixFileMode(path, (UnixFileMode)0x1ED);
            var launch = new ProcessStartInfo("/bin/bash") { UseShellExecute = false };
            launch.ArgumentList.Add("-c");
            launch.ArgumentList.Add("trap '' TERM; exec \"$0\" 60");
            launch.ArgumentList.Add(path);
            Process stale = Process.Start(launch);
            try
            {
                Assert.True(WaitFor(() => StaleModuleProcesses.Find(path, Environment.ProcessId).Contains(stale.Id)));
                Assert.Equal(1, StaleModuleProcesses.Terminate(path, TimeSpan.FromMilliseconds(400), _log.Add));
                Assert.True(stale.WaitForExit(5000));
                Assert.Contains("killing it", LogText());
            }
            finally { try { stale.Kill(true); } catch (Exception) { } stale.Dispose(); }
        }

        // ---- scanning and the cache (D67) ----

        [Fact]
        public void AScanRunsDescribeOnlyOnNewOrChangedExecutables()
        {
            string path = WriteModule("quiet", Describe("quiet"), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);

            supervisor.RequestRescan();
            supervisor.Start();
            Assert.True(WaitFor(() => DescribeRuns("quiet") == 1 && StatusOf(supervisor, "quiet") != null && StatusOf(supervisor, "quiet").Version == "1.0"));

            supervisor.RequestRescan();
            Thread.Sleep(500);
            Assert.Equal(1, DescribeRuns("quiet")); // cached: untouched

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5)); // modified time differs
            supervisor.RequestRescan();
            Assert.True(WaitFor(() => DescribeRuns("quiet") == 2));
        }

        // ---- the behavior catalogue (specs/BEHAVIOR_CATALOGUE.md) ----

        [Fact]
        public void TheDescribedBehaviorMetadataIsKeptAndSurvivesAFailedLaterDescribe()
        {
            string extra = ",\"behavior_types\":[\"A\",\"B\"],\"behaviors\":[{\"type\":\"A\",\"title\":\"Aye\",\"summary\":\"does a\"}]";
            string path = WriteModule("meta", Describe("meta", extra: extra), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "meta") != null && StatusOf(supervisor, "meta").Catalogue != null));
            ModuleStatus status = StatusOf(supervisor, "meta");
            Assert.Equal(new[] { "A", "B" }, status.Catalogue.Select(e => e.Type).ToArray());
            Assert.Equal("Aye", status.Catalogue[0].Title);
            Assert.False(status.Catalogue[1].HasMetadata);   // B named, no metadata: "no description provided"

            // The executable changes and now prints garbage: the module has a problem, but the last good description is still shown.
            File.WriteAllText(path, "#!/bin/bash\nif [ \"$1\" = \"--describe\" ]; then echo garbage; fi\nsleep 60\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
            supervisor.RequestRescan();
            Assert.True(WaitFor(() => StatusOf(supervisor, "meta").Problem != null));
            Assert.Equal(new[] { "A", "B" }, StatusOf(supervisor, "meta").Catalogue.Select(e => e.Type).ToArray());
        }

        [Fact]
        public void AModuleNeverDescribedHasNoCatalogue()
        {
            WriteModule("broken", "garbage", "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "broken") != null && StatusOf(supervisor, "broken").Problem != null));
            Assert.Null(StatusOf(supervisor, "broken").Catalogue);
        }

        [Fact]
        public void BadBehaviorMetadataDoesNotStopAModuleFromLoading()
        {
            WriteModule("oddmeta", Describe("oddmeta", extra: ",\"behavior_types\":[\"A\"],\"behaviors\":\"nonsense\""), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "oddmeta") != null && StatusOf(supervisor, "oddmeta").Version == "1.0"));
            Assert.Null(StatusOf(supervisor, "oddmeta").Problem);
            Assert.Equal("A", Assert.Single(StatusOf(supervisor, "oddmeta").Catalogue).Type);
            Assert.Contains("\"behaviors\" must be a list", LogText());
        }

        [Fact]
        public void AContractMismatchIsRefusedAtScanTimeAndTheModuleIsNotStarted()
        {
            WriteModule("old", Describe("old", contractVersion: 7), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "old") != null && StatusOf(supervisor, "old").Problem != null));
            ModuleStatus status = StatusOf(supervisor, "old");
            Assert.Contains("reports version 7", status.Problem);
            Assert.Contains("core speaks version " + MUD.Contracts.ContractVersion.Current, status.Problem);
            Assert.Equal(ModuleState.Stopped, status.State);
            Assert.Equal(0, status.ProcessId);
        }

        [Fact]
        public void ANameThatDiffersFromTheFolderAndABrokenDescribeAreReported()
        {
            WriteModule("alpha", Describe("beta"), "sleep 60");
            WriteModule("broken", "garbage", "sleep 60");
            string folder = Path.Combine(_modulesDirectory, "empty");
            Directory.CreateDirectory(folder);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => supervisor.GetStatuses().Count == 3 && supervisor.GetStatuses().All(s => s.Problem != null)));
            Assert.Contains("names 'beta'", StatusOf(supervisor, "alpha").Problem);
            Assert.Contains("not valid JSON", StatusOf(supervisor, "broken").Problem);
            Assert.Contains("no executable", StatusOf(supervisor, "empty").Problem);
        }

        [Fact]
        public void ADescribeThatNeverEndsOrPrintsTooMuchIsStopped()
        {
            WriteModule("slow", Describe("slow"), "sleep 60");
            // Replace the script so --describe hangs.
            string slow = Path.Combine(_modulesDirectory, "slow", "slow");
            File.WriteAllText(slow, "#!/bin/bash\nif [ \"$1\" = \"--describe\" ]; then sleep 30; fi\nsleep 60\n");
            WriteModule("chatty", Describe("chatty"), "sleep 60");
            string chatty = Path.Combine(_modulesDirectory, "chatty", "chatty");
            File.WriteAllText(chatty, "#!/bin/bash\nif [ \"$1\" = \"--describe\" ]; then yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa; fi\nsleep 60\n");

            ModuleSupervisorOptions options = FastOptions();
            options.DescribeTimeout = TimeSpan.FromMilliseconds(700);
            options.DescribeMaxOutputCharacters = 1000;
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => supervisor.GetStatuses().Count == 2 && supervisor.GetStatuses().All(s => s.Problem != null)));
            Assert.Contains("did not finish within", StatusOf(supervisor, "slow").Problem);
            Assert.Contains("printed more than 1000", StatusOf(supervisor, "chatty").Problem);
        }

        [Fact]
        public void AFolderThatDisappearsIsReportedAndItsRunningModuleIsNotStopped()
        {
            WriteModule("steady", Describe("steady"), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "steady") != null && StatusOf(supervisor, "steady").ProcessId > 0));
            int processId = StatusOf(supervisor, "steady").ProcessId;

            Directory.Move(Path.Combine(_modulesDirectory, "steady"), Path.Combine(_directory, "moved-away"));
            supervisor.RequestRescan();
            Assert.True(WaitFor(() => StatusOf(supervisor, "steady").FolderMissing));
            Assert.Equal(processId, StatusOf(supervisor, "steady").ProcessId);
            Assert.False(Process.GetProcessById(processId).HasExited);
        }

        // ---- spawning (D17, D69) ----

        [Fact]
        public void AModuleIsSpawnedWithItsTokenInTheEnvironmentAndWithoutTheDatabaseConnectionString()
        {
            string environmentFile = Path.Combine(_directory, "env.txt");
            WriteModule("envcheck", Describe("envcheck", extra: ",\"arguments\":[\"one\",\"two words\"]"),
                "{ echo \"NAME=$MUD_MODULE_NAME\"; echo \"TOKEN=$MUD_MODULE_TOKEN\"; echo \"SOCKET=$MUD_CORE_SOCKET\"; echo \"MONGO=$MUD_MONGO_URI\"; echo \"ARGS=$1|$2\"; } > \"" + environmentFile + "\"\nsleep 60");

            string previous = Environment.GetEnvironmentVariable("MUD_MONGO_URI");
            Environment.SetEnvironmentVariable("MUD_MONGO_URI", "mongodb://secret.example/never-pass-this-on");
            try
            {
                ModuleRegistry registry;
                ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
                supervisor.Start();
                Assert.True(WaitFor(() => File.Exists(environmentFile) && File.ReadAllLines(environmentFile).Length == 5));
                string[] lines = File.ReadAllLines(environmentFile);
                Assert.Equal("NAME=envcheck", lines[0]);
                Assert.True(lines[1].Length > "TOKEN=".Length + 20);
                Assert.Equal("SOCKET=" + Path.Combine(_directory, "modules.sock"), lines[2]);
                Assert.Equal("MONGO=", lines[3]);
                Assert.Equal("ARGS=one|two words", lines[4]);
                Assert.DoesNotContain("secret.example", LogText());
            }
            finally { Environment.SetEnvironmentVariable("MUD_MONGO_URI", previous); }
        }

        [Fact]
        public void EachStartGetsANewToken()
        {
            string tokenFile = Path.Combine(_directory, "tokens.txt");
            WriteModule("tokens", Describe("tokens"), "echo \"$MUD_MODULE_TOKEN\" >> \"" + tokenFile + "\"\nsleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => File.Exists(tokenFile) && File.ReadAllLines(tokenFile).Length == 1));
            supervisor.RequestRestart("tokens");
            Assert.True(WaitFor(() => File.ReadAllLines(tokenFile).Length == 2));
            string[] tokens = File.ReadAllLines(tokenFile);
            Assert.NotEqual(tokens[0], tokens[1]);
        }

        // ---- crash handling ----

        [Fact]
        public void ACrashingModuleIsRestartedWithBackoffThenMarkedFailedAndAnAdminStartClearsIt()
        {
            string runs = Path.Combine(_directory, "runs.txt");
            WriteModule("crashy", Describe("crashy"), "echo x >> \"" + runs + "\"\nexit 3");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();

            Assert.True(WaitFor(() => StatusOf(supervisor, "crashy") != null && StatusOf(supervisor, "crashy").State == ModuleState.Failed));
            Assert.Equal(3, File.ReadAllLines(runs).Length); // CrashLoopMaxCrashes = 3
            Assert.Contains("exit code 3", LogText());
            Assert.Contains("marked failed", LogText());
            Thread.Sleep(400);
            Assert.Equal(3, File.ReadAllLines(runs).Length); // Failed: no more restarts

            supervisor.RequestStart("crashy");
            Assert.True(WaitFor(() => File.ReadAllLines(runs).Length > 3)); // admin start clears Failed
        }

        [Fact]
        public void TheBackoffGrowsAsConfiguredAndTheLastValueRepeats()
        {
            WriteModule("slowcrash", Describe("slowcrash"), "exit 1");
            ModuleSupervisorOptions options = FastOptions();
            options.RestartBackoff = new[] { TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(700) };
            options.CrashLoopMaxCrashes = 10;
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "slowcrash") != null && StatusOf(supervisor, "slowcrash").State == ModuleState.Backoff));
            Assert.True(WaitFor(() => LogText().Contains("in 0.1 s") && LogText().Contains("in 0.7 s")));
        }

        [Fact]
        public void AnAdminStopEndsTheProcessAndIsNotACrash()
        {
            WriteModule("calm", Describe("calm"), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "calm") != null && StatusOf(supervisor, "calm").ProcessId > 0));
            int processId = StatusOf(supervisor, "calm").ProcessId;

            supervisor.RequestStop("calm");
            Assert.True(WaitFor(() => StatusOf(supervisor, "calm").State == ModuleState.Stopped));
            Assert.True(WaitFor(() => { try { return Process.GetProcessById(processId).HasExited; } catch (ArgumentException) { return true; } }));
            Assert.Equal(0, StatusOf(supervisor, "calm").CrashesInWindow);
            Thread.Sleep(300);
            Assert.Equal(ModuleState.Stopped, StatusOf(supervisor, "calm").State); // not restarted
        }

        [Fact]
        public void StoppingTheSupervisorEndsEveryModuleProcess()
        {
            WriteModule("one", Describe("one"), "sleep 60");
            WriteModule("two", Describe("two"), "trap '' TERM\nwhile true; do sleep 0.1; done"); // ignores terminate: killed after the grace period
            ModuleSupervisorOptions options = FastOptions();
            options.TerminateGrace = TimeSpan.FromMilliseconds(500);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => supervisor.GetStatuses().Count == 2 && supervisor.GetStatuses().All(s => s.ProcessId > 0)));
            Thread.Sleep(300);
            int[] processIds = supervisor.GetStatuses().Select(s => s.ProcessId).ToArray();

            supervisor.Stop();
            foreach (int processId in processIds)
            {
                Assert.True(WaitFor(() => { try { return Process.GetProcessById(processId).HasExited; } catch (ArgumentException) { return true; } }, 5));
            }
        }

        [Fact]
        public void ARestartOfARunningModuleReplacesTheProcess()
        {
            WriteModule("again", Describe("again"), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "again") != null && StatusOf(supervisor, "again").ProcessId > 0));
            int first = StatusOf(supervisor, "again").ProcessId;
            supervisor.RequestRestart("again");
            Assert.True(WaitFor(() => { int now = StatusOf(supervisor, "again").ProcessId; return now > 0 && now != first; }));
        }

        [Fact]
        public void AdminRequestsForAnUnknownModuleAreAnsweredWithAClearMessage()
        {
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            Assert.Contains("No module named 'nope'", supervisor.RequestStart("nope"));
            Assert.Contains("No module named 'nope'", supervisor.RequestStop("nope"));
            Assert.Contains("No module named 'nope'", supervisor.RequestRestart("nope"));
        }

        // ---- the required gate (D21, D70) ----

        [Fact]
        public void WithNoModulesTheGateOpensAtOnce()
        {
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.Null(supervisor.WaitForRequiredModules());
        }

        [Fact]
        public void OnlyModulesInTheEnabledListAreStartedButAllAreDescribedAndAnAdminCanStartTheOthers()
        {
            string ranOn = Path.Combine(_directory, "ran-on");
            WriteModule("on", Describe("on"), "echo on >> \"" + ranOn + "\"\nsleep 60");
            WriteModule("off", Describe("off"), "echo off >> \"" + ranOn + "\"\nsleep 60");
            ModuleSupervisorOptions options = FastOptions();
            options.EnabledModules = new[] { "on" };
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => File.Exists(ranOn)));
            Assert.True(WaitFor(() => StatusOf(supervisor, "off") != null && StatusOf(supervisor, "off").Version != null));
            Thread.Sleep(500);
            Assert.Equal(new[] { "on" }, File.ReadAllLines(ranOn));
            Assert.Equal(ModuleState.Stopped, StatusOf(supervisor, "off").State);
            Assert.NotNull(StatusOf(supervisor, "off").Version);   // described: its behaviors are in the catalogue
            Assert.Contains("not in ModuleHost:EnabledModules", LogText());

            supervisor.RequestStart("off");
            Assert.True(WaitFor(() => File.ReadAllLines(ranOn).Length == 2));
        }

        [Fact]
        public void ANonRequiredModuleThatFailsToStartDoesNotStopTheGateOpening()
        {
            WriteModule("broken", Describe("broken", required: false), "exit 3");
            ModuleSupervisorOptions options = FastOptions();
            options.StartupTimeout = TimeSpan.FromMilliseconds(300);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.Null(supervisor.WaitForRequiredModules());
        }

        [Fact]
        public void TheEnabledModulesSettingIsReadAsAList()
        {
            string settingsPath = Path.Combine(_directory, "enabled.json");
            File.WriteAllText(settingsPath, "{ \"ModuleHost\": { \"EnabledModules\": \"desert, temple\" } }");
            var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddJsonFile(settingsPath).Build();
            Assert.Equal(new[] { "desert", "temple" }, ModuleSupervisorSettings.Read(config, "/base", _log.Add).EnabledModules.ToArray());
            File.WriteAllText(settingsPath, "{ \"ModuleHost\": { } }");
            config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddJsonFile(settingsPath).Build();
            Assert.Null(ModuleSupervisorSettings.Read(config, "/base", _log.Add).EnabledModules);
        }

        [Fact]
        public void ANonRequiredModuleThatNeverConnectsDoesNotHoldTheGate()
        {
            WriteModule("optional", Describe("optional", required: false), "sleep 60");
            ModuleSupervisorOptions options = FastOptions();
            options.StartupTimeout = TimeSpan.FromMilliseconds(300);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.Null(supervisor.WaitForRequiredModules());
        }

        [Fact]
        public void ARequiredModuleThatIsNotReadyInTimeFailsTheGateWithAClearError()
        {
            WriteModule("needed", Describe("needed", required: true), "sleep 60");
            ModuleSupervisorOptions options = FastOptions();
            options.StartupTimeout = TimeSpan.FromMilliseconds(600);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            var watch = Stopwatch.StartNew();
            string error = supervisor.WaitForRequiredModules();
            Assert.NotNull(error);
            Assert.Contains("Required module 'needed' is not ready", error);
            Assert.Contains("start-up timeout of 0.6 s", error);
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(500));
            supervisor.Stop();
        }

        [Fact]
        public void ARequiredModuleWithAContractMismatchFailsTheGateAtOnce()
        {
            WriteModule("stale", Describe("stale", contractVersion: 9, required: true), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            string error = supervisor.WaitForRequiredModules();
            Assert.Contains("Required module 'stale' is not ready", error);
            Assert.Contains("contract version mismatch", error);
        }

        [Fact]
        public async Task ARequiredModuleThatReportsReadyOpensTheGate()
        {
            string tokenFile = Path.Combine(_directory, "token.txt");
            WriteModule("core_needed", Describe("core_needed", required: true), "echo \"$MUD_MODULE_TOKEN\" > \"" + tokenFile + "\"\nsleep 60");
            var runDirectory = RunDirectory.Acquire(Path.Combine(_directory, "run"), _log.Add);
            _cleanup.Add(runDirectory);
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            var supervisorOnRunDirectory = new ModuleSupervisor(registry, FastOptions(), runDirectory.ModulesSocketPath, _log.Add);
            _cleanup.Add(supervisorOnRunDirectory);
            var runner = new ModuleHostRunner(runDirectory, registry, action => { Task.Run(action); return true; }, _log.Add);
            _cleanup.Add(runner);
            runner.Start();
            supervisorOnRunDirectory.Start();

            Assert.True(WaitFor(() => File.Exists(tokenFile) && File.ReadAllText(tokenFile).Trim().Length > 20));
            string token = File.ReadAllText(tokenFile).Trim();

            Assert.False(supervisorOnRunDirectory.IsRequiredGateOpen()); // not Ready yet: the gate is closed
            using (GrpcChannel channel = ChannelFor(runDirectory.ModulesSocketPath))
            {
                var client = new ModuleHost.ModuleHostClient(channel);
                var hello = new HelloRequest { Module = "core_needed", Token = token, ContractVersion = ContractVersion.Current, ModuleVersion = "1.0", Manifest = new Manifest { Name = "core_needed" } };
                HelloReply reply = await client.HelloAsync(hello);
                Assert.True(reply.Ok, reply.Refusal);
                using (AsyncServerStreamingCall<CoreEvent> stream = client.Subscribe(new SubscribeRequest { ConnectionId = reply.ConnectionId }))
                {
                    Assert.True(WaitFor(() => registry.Find(reply.ConnectionId).IsSubscribed));
                    Assert.True(WaitFor(() => StatusOf(supervisorOnRunDirectory, "core_needed").State == ModuleState.Connected));
                    Assert.False(supervisorOnRunDirectory.IsRequiredGateOpen()); // connected is not Ready (D21)
                    Assert.True((await client.ReadyAsync(new ReadyRequest { ConnectionId = reply.ConnectionId })).Ok);
                    Assert.Null(supervisorOnRunDirectory.WaitForRequiredModules());
                    Assert.Equal(ModuleState.Ready, StatusOf(supervisorOnRunDirectory, "core_needed").State);
                }
            }
        }

        [Fact]
        public async Task AConnectionLostFromAReadyModuleStopsItAndSendsItToBackoff()
        {
            string tokenFile = Path.Combine(_directory, "token.txt");
            WriteModule("dropper", Describe("dropper"), "echo \"$MUD_MODULE_TOKEN\" > \"" + tokenFile + "\"\nsleep 60");
            var runDirectory = RunDirectory.Acquire(Path.Combine(_directory, "run"), _log.Add);
            _cleanup.Add(runDirectory);
            ModuleRegistry registry;
            ModuleSupervisor unused = NewSupervisor(FastOptions(), out registry);
            var supervisor = new ModuleSupervisor(registry, FastOptions(), runDirectory.ModulesSocketPath, _log.Add);
            _cleanup.Add(supervisor);
            var runner = new ModuleHostRunner(runDirectory, registry, action => { Task.Run(action); return true; }, _log.Add);
            _cleanup.Add(runner);
            runner.Start();
            supervisor.Start();
            Assert.True(WaitFor(() => File.Exists(tokenFile) && File.ReadAllText(tokenFile).Trim().Length > 20));
            string token = File.ReadAllText(tokenFile).Trim();
            int firstProcess = 0;

            using (GrpcChannel channel = ChannelFor(runDirectory.ModulesSocketPath))
            {
                var client = new ModuleHost.ModuleHostClient(channel);
                HelloReply reply = await client.HelloAsync(new HelloRequest { Module = "dropper", Token = token, ContractVersion = ContractVersion.Current, ModuleVersion = "1.0", Manifest = new Manifest { Name = "dropper" } });
                Assert.True(reply.Ok);
                using (AsyncServerStreamingCall<CoreEvent> stream = client.Subscribe(new SubscribeRequest { ConnectionId = reply.ConnectionId }))
                {
                    Assert.True(WaitFor(() => registry.Find(reply.ConnectionId).IsSubscribed));
                    await client.ReadyAsync(new ReadyRequest { ConnectionId = reply.ConnectionId });
                    Assert.True(WaitFor(() => StatusOf(supervisor, "dropper").State == ModuleState.Ready));
                    firstProcess = StatusOf(supervisor, "dropper").ProcessId;
                }
                // The stream is disposed: the module "lost" its connection. The supervisor treats it as a crash and starts a new instance.
                Assert.True(WaitFor(() => LogText().Contains("the connection to core was lost")));
                Assert.True(WaitFor(() => { ModuleStatus s = StatusOf(supervisor, "dropper"); return s.ProcessId > 0 && s.ProcessId != firstProcess; }));
            }
        }

        [Fact]
        public async Task ARefusedRequiredCapabilityMarksTheModuleRefusedAndItIsNotRestarted()
        {
            string tokenFile = Path.Combine(_directory, "token.txt");
            WriteModule("greedy", Describe("greedy", required: true), "echo \"$MUD_MODULE_TOKEN\" >> \"" + tokenFile + "\"\nsleep 60");
            var runDirectory = RunDirectory.Acquire(Path.Combine(_directory, "run"), _log.Add);
            _cleanup.Add(runDirectory);
            ModuleRegistry registry;
            ModuleSupervisor unused = NewSupervisor(FastOptions(), out registry);
            var supervisor = new ModuleSupervisor(registry, FastOptions(), runDirectory.ModulesSocketPath, _log.Add);
            _cleanup.Add(supervisor);
            var runner = new ModuleHostRunner(runDirectory, registry, action => { Task.Run(action); return true; }, _log.Add);
            _cleanup.Add(runner);
            runner.Start();
            supervisor.Start();
            Assert.True(WaitFor(() => File.Exists(tokenFile) && File.ReadAllText(tokenFile).Trim().Length > 20));
            string token = File.ReadAllText(tokenFile).Trim();

            using (GrpcChannel channel = ChannelFor(runDirectory.ModulesSocketPath))
            {
                var client = new ModuleHost.ModuleHostClient(channel);
                var manifest = new Manifest { Name = "greedy" };
                manifest.RequiredCapabilities.Add("state");
                HelloReply reply = await client.HelloAsync(new HelloRequest { Module = "greedy", Token = token, ContractVersion = ContractVersion.Current, ModuleVersion = "1.0", Manifest = manifest });
                Assert.False(reply.Ok);
            }
            Assert.True(WaitFor(() => StatusOf(supervisor, "greedy").State == ModuleState.Refused));
            string error = supervisor.WaitForRequiredModules();
            Assert.Contains("core refused it", error);
            Assert.Contains("requires capabilities that the grants file does not allow: state", error);
            Thread.Sleep(300);
            Assert.Equal(1, File.ReadAllLines(tokenFile).Length); // not started again
        }

        // ---- overlapping restart (MODULES 5.3a) ----

        private sealed class Instance
        {
            public ModuleHost.ModuleHostClient Client;
            public HelloReply Reply;
            public AsyncServerStreamingCall<CoreEvent> Stream;
            public string ConnectionId { get { return Reply.ConnectionId; } }
        }

        /// <summary>A supervisor on a real run directory and socket; the test plays the module's side of the handshake.</summary>
        private ModuleSupervisor NewHostedSupervisor(ModuleSupervisorOptions options, out ModuleRegistry registry, out RunDirectory runDirectory)
        {
            runDirectory = RunDirectory.Acquire(Path.Combine(_directory, "run"), _log.Add);
            _cleanup.Add(runDirectory);
            ModuleSupervisor unused = NewSupervisor(options, out registry);
            var supervisor = new ModuleSupervisor(registry, options, runDirectory.ModulesSocketPath, _log.Add);
            _cleanup.Add(supervisor);
            var runner = new ModuleHostRunner(runDirectory, registry, action => { Task.Run(action); return true; }, _log.Add);
            _cleanup.Add(runner);
            runner.Start();
            return supervisor;
        }

        /// <summary>A module script that records its process id and token (one line per start) and then sleeps as the same process.</summary>
        private string WriteRecordingModule(string name, string beforeSleep = "")
        {
            return WriteModule(name, Describe(name),
                beforeSleep + "echo $$ >> \"" + Path.Combine(_directory, name + ".pids") + "\"\necho \"$MUD_MODULE_TOKEN\" >> \"" + Path.Combine(_directory, name + ".tokens") + "\"\nexec sleep 60");
        }

        private string[] Lines(string name, string extension)
        {
            string path = Path.Combine(_directory, name + extension);
            try { return File.Exists(path) ? File.ReadAllLines(path) : new string[0]; } catch (IOException) { return new string[0]; }
        }

        private static bool IsRunning(int processId)
        {
            try { using (Process process = Process.GetProcessById(processId)) { return !process.HasExited; } }
            catch (ArgumentException) { return false; }
        }

        private static async Task<Instance> HelloAsync(string socketPath, string name, string token, uint contractVersion = 0)
        {
            var client = new ModuleHost.ModuleHostClient(ChannelFor(socketPath));
            HelloReply reply = await client.HelloAsync(new HelloRequest { Module = name, Token = token, ContractVersion = contractVersion == 0 ? ContractVersion.Current : contractVersion, ModuleVersion = "1.0", Manifest = new Manifest { Name = name } });
            return new Instance { Client = client, Reply = reply };
        }

        private async Task SubscribeAsync(ModuleRegistry registry, Instance instance)
        {
            instance.Stream = instance.Client.Subscribe(new SubscribeRequest { ConnectionId = instance.ConnectionId });
            _cleanup.Add(instance.Stream);
            Assert.True(WaitFor(() => registry.Find(instance.ConnectionId).IsSubscribed));
            await Task.CompletedTask;
        }

        private async Task<Instance> ConnectReadyAsync(ModuleRegistry registry, ModuleSupervisor supervisor, RunDirectory runDirectory, string name, int startNumber)
        {
            Assert.True(WaitFor(() => Lines(name, ".tokens").Length >= startNumber));
            Instance instance = await HelloAsync(runDirectory.ModulesSocketPath, name, Lines(name, ".tokens")[startNumber - 1]);
            Assert.True(instance.Reply.Ok, instance.Reply.Refusal);
            await SubscribeAsync(registry, instance);
            Assert.True((await instance.Client.ReadyAsync(new ReadyRequest { ConnectionId = instance.ConnectionId })).Ok);
            return instance;
        }

        [Fact]
        public async Task ARestartOfAReadyModuleStartsTheNewInstanceFirstAndRoutesToItOnlyOnceItIsReady()
        {
            WriteRecordingModule("swap");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            Instance first = await ConnectReadyAsync(registry, supervisor, runDirectory, "swap", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swap").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swap", ".pids")[0]);
            ModuleConnection oldConnection = registry.Find(first.ConnectionId);

            supervisor.RequestRestart("swap");
            Assert.True(WaitFor(() => Lines("swap", ".tokens").Length == 2));
            string[] tokens = Lines("swap", ".tokens");
            Assert.NotEqual(tokens[0], tokens[1]);                       // a new token for the new instance
            int newProcess = int.Parse(Lines("swap", ".pids")[1]);
            Assert.NotEqual(oldProcess, newProcess);
            Assert.True(IsRunning(oldProcess));                          // D68 did not end the instance being replaced
            Assert.Equal(ModuleState.Ready, StatusOf(supervisor, "swap").State);

            // The new instance says Hello: it is pending, the old connection is still the routing entry and still open.
            Instance second = await HelloAsync(runDirectory.ModulesSocketPath, "swap", tokens[1]);
            Assert.True(second.Reply.Ok, second.Reply.Refusal);
            Assert.True(registry.Find(second.ConnectionId).IsPending);
            Assert.Same(oldConnection, registry.FindByModule("swap"));
            Assert.False(oldConnection.IsClosed);
            await SubscribeAsync(registry, second);
            Assert.Same(oldConnection, registry.FindByModule("swap"));   // subscribed but not Ready: still no switch
            Thread.Sleep(150);
            Assert.True(IsRunning(oldProcess));
            Assert.Equal(oldProcess, StatusOf(supervisor, "swap").ProcessId);

            // Ready: from now on routing finds the new connection. Sample FindByModule the whole time: there is never a moment with none.
            bool gap = false;
            using (var stop = new CancellationTokenSource())
            {
                Task sampler = Task.Run(() => { while (!stop.IsCancellationRequested) { if (registry.FindByModule("swap") == null) { gap = true; } } });
                Assert.True((await second.Client.ReadyAsync(new ReadyRequest { ConnectionId = second.ConnectionId })).Ok);
                Assert.True(WaitFor(() => StatusOf(supervisor, "swap").ProcessId == newProcess));
                Assert.True(WaitFor(() => !IsRunning(oldProcess)));
                stop.Cancel();
                await sampler;
            }
            Assert.False(gap);
            Assert.Equal(second.ConnectionId, registry.FindByModule("swap").ConnectionId);
            Assert.False(registry.FindByModule("swap").IsPending);
            Assert.True(WaitFor(() => oldConnection.IsClosed));           // the old instance was ended, then its connection closed
            Assert.True(IsRunning(newProcess));
            ModuleStatus status = StatusOf(supervisor, "swap");
            Assert.Equal(ModuleState.Ready, status.State);
            Assert.Equal(0, status.CrashesInWindow);                      // a restart is not a crash
            Assert.Equal(1, Lines("swap", ".pids").Length - 1);           // exactly one start for the restart
            Thread.Sleep(300);
            Assert.Equal(2, Lines("swap", ".pids").Length);               // and no restart loop afterwards
        }

        [Fact]
        public async Task IfTheNewInstanceExitsTheOldOneKeepsRunningAndTheFailureIsReported()
        {
            string counter = Path.Combine(_directory, "swapfail.count");
            WriteRecordingModule("swapfail", "echo x >> \"" + counter + "\"\nif [ $(wc -l < \"" + counter + "\") -ge 2 ]; then echo $$ >> \"" + Path.Combine(_directory, "swapfail.pids") + "\"; exit 4; fi\n");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            Instance first = await ConnectReadyAsync(registry, supervisor, runDirectory, "swapfail", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapfail").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapfail", ".pids")[0]);
            ModuleConnection oldConnection = registry.Find(first.ConnectionId);

            supervisor.RequestRestart("swapfail");
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapfail").Detail.StartsWith("restart failed")));
            ModuleStatus status = StatusOf(supervisor, "swapfail");
            Assert.Contains("exit code 4", status.Detail);
            Assert.Equal(ModuleState.Ready, status.State);
            Assert.Equal(oldProcess, status.ProcessId);
            Assert.Equal(0, status.CrashesInWindow);
            Assert.True(IsRunning(oldProcess));
            Assert.False(oldConnection.IsClosed);
            Assert.Same(oldConnection, registry.FindByModule("swapfail"));
            Assert.True(WaitFor(() => LogText().Contains("restart failed")));
            Thread.Sleep(300);
            Assert.Equal(2, Lines("swapfail", ".pids").Length);           // not retried
            Assert.Equal(ModuleState.Ready, StatusOf(supervisor, "swapfail").State);
        }

        [Fact]
        public async Task IfTheNewInstanceIsRefusedTheOldOneKeepsRunningAndTheNewProcessIsEnded()
        {
            WriteRecordingModule("swapref");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            Instance first = await ConnectReadyAsync(registry, supervisor, runDirectory, "swapref", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapref").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapref", ".pids")[0]);

            supervisor.RequestRestart("swapref");
            Assert.True(WaitFor(() => Lines("swapref", ".tokens").Length == 2));
            int newProcess = int.Parse(Lines("swapref", ".pids")[1]);
            Instance second = await HelloAsync(runDirectory.ModulesSocketPath, "swapref", Lines("swapref", ".tokens")[1], contractVersion: 99);
            Assert.False(second.Reply.Ok);

            Assert.True(WaitFor(() => StatusOf(supervisor, "swapref").Detail.StartsWith("restart failed")));
            Assert.Contains("core refused the new instance", StatusOf(supervisor, "swapref").Detail);
            Assert.True(WaitFor(() => !IsRunning(newProcess)));          // no leaked process
            Assert.True(IsRunning(oldProcess));
            Assert.Equal(first.ConnectionId, registry.FindByModule("swapref").ConnectionId);
            Assert.Equal(ModuleState.Ready, StatusOf(supervisor, "swapref").State);
        }

        [Fact]
        public async Task IfTheNewInstanceIsNotReadyInTimeTheOldOneKeepsRunningAndTheNewProcessIsEnded()
        {
            WriteRecordingModule("swapslow");
            ModuleSupervisorOptions options = FastOptions();
            options.StartupTimeout = TimeSpan.FromSeconds(2);
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(options, out registry, out runDirectory);
            supervisor.Start();
            Instance first = await ConnectReadyAsync(registry, supervisor, runDirectory, "swapslow", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapslow").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapslow", ".pids")[0]);

            supervisor.RequestRestart("swapslow");
            Assert.True(WaitFor(() => Lines("swapslow", ".pids").Length == 2));
            int newProcess = int.Parse(Lines("swapslow", ".pids")[1]);
            // The new instance connects but never calls Ready.
            Instance second = await HelloAsync(runDirectory.ModulesSocketPath, "swapslow", Lines("swapslow", ".tokens")[1]);
            Assert.True(second.Reply.Ok);
            await SubscribeAsync(registry, second);

            Assert.True(WaitFor(() => StatusOf(supervisor, "swapslow").Detail.StartsWith("restart failed")));
            Assert.Contains("start-up timeout", StatusOf(supervisor, "swapslow").Detail);
            Assert.True(WaitFor(() => !IsRunning(newProcess)));
            Assert.True(WaitFor(() => registry.Find(second.ConnectionId) == null));   // its connection is dropped too
            Assert.True(IsRunning(oldProcess));
            Assert.Equal(first.ConnectionId, registry.FindByModule("swapslow").ConnectionId);
            Assert.Equal(ModuleState.Ready, StatusOf(supervisor, "swapslow").State);
            Assert.Equal(0, StatusOf(supervisor, "swapslow").CrashesInWindow);
        }

        [Fact]
        public async Task IfTheRunningInstanceEndsDuringTheOverlapTheOverlapIsDroppedAndCrashHandlingTakesOver()
        {
            WriteRecordingModule("swapdie");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            await ConnectReadyAsync(registry, supervisor, runDirectory, "swapdie", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapdie").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapdie", ".pids")[0]);

            supervisor.RequestRestart("swapdie");
            Assert.True(WaitFor(() => Lines("swapdie", ".pids").Length == 2));
            int newProcess = int.Parse(Lines("swapdie", ".pids")[1]);
            ModuleProcessSupport_Kill(oldProcess);

            Assert.True(WaitFor(() => !IsRunning(newProcess)));          // the abandoned overlap ended the new process
            Assert.True(WaitFor(() => LogText().Contains("the running instance ended during the restart")));
            Assert.True(WaitFor(() => Lines("swapdie", ".pids").Length >= 3));   // backoff restart of the module, as for any crash
        }

        private static void ModuleProcessSupport_Kill(int processId)
        {
            using (Process process = Process.GetProcessById(processId)) { process.Kill(); process.WaitForExit(5000); }
        }

        [Fact]
        public async Task AnAdminStopDuringTheOverlapCancelsItAndStopsTheModule()
        {
            WriteRecordingModule("swapstop");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            await ConnectReadyAsync(registry, supervisor, runDirectory, "swapstop", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapstop").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapstop", ".pids")[0]);

            supervisor.RequestRestart("swapstop");
            Assert.True(WaitFor(() => Lines("swapstop", ".pids").Length == 2));
            int newProcess = int.Parse(Lines("swapstop", ".pids")[1]);
            supervisor.RequestStop("swapstop");

            Assert.True(WaitFor(() => StatusOf(supervisor, "swapstop").State == ModuleState.Stopped));
            Assert.True(WaitFor(() => !IsRunning(oldProcess) && !IsRunning(newProcess)));
            Thread.Sleep(300);
            Assert.Equal(2, Lines("swapstop", ".pids").Length);           // not restarted
            Assert.Equal(ModuleState.Stopped, StatusOf(supervisor, "swapstop").State);
        }

        [Fact]
        public async Task StoppingTheSupervisorDuringTheOverlapEndsBothProcesses()
        {
            WriteRecordingModule("swapcore");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            await ConnectReadyAsync(registry, supervisor, runDirectory, "swapcore", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapcore").State == ModuleState.Ready));
            int oldProcess = int.Parse(Lines("swapcore", ".pids")[0]);
            supervisor.RequestRestart("swapcore");
            Assert.True(WaitFor(() => Lines("swapcore", ".pids").Length == 2));
            int newProcess = int.Parse(Lines("swapcore", ".pids")[1]);

            supervisor.Stop();
            Assert.True(WaitFor(() => !IsRunning(oldProcess) && !IsRunning(newProcess), 5));
        }

        [Fact]
        public async Task ASecondRestartDuringTheOverlapIsIgnored()
        {
            WriteRecordingModule("swaptwice");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(FastOptions(), out registry, out runDirectory);
            supervisor.Start();
            await ConnectReadyAsync(registry, supervisor, runDirectory, "swaptwice", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "swaptwice").State == ModuleState.Ready));
            supervisor.RequestRestart("swaptwice");
            supervisor.RequestRestart("swaptwice");
            Assert.True(WaitFor(() => LogText().Contains("is already being restarted")));
            Thread.Sleep(200);
            Assert.Equal(2, Lines("swaptwice", ".pids").Length);
        }

        [Fact]
        public void ARestartOfAStoppedModuleIsAPlainStart()
        {
            WriteRecordingModule("swapoff");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => Lines("swapoff", ".pids").Length == 1));
            supervisor.RequestStop("swapoff");
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapoff").State == ModuleState.Stopped));
            int stopped = int.Parse(Lines("swapoff", ".pids")[0]);
            Assert.True(WaitFor(() => !IsRunning(stopped)));

            supervisor.RequestRestart("swapoff");
            Assert.True(WaitFor(() => Lines("swapoff", ".pids").Length == 2));
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapoff").ProcessId == int.Parse(Lines("swapoff", ".pids")[1])));
            Assert.DoesNotContain("restart: new instance", LogText());   // no overlap was started
        }

        [Fact]
        public void ARestartOfAModuleThatIsNotYetReadyReplacesItWithoutAnOverlap()
        {
            WriteRecordingModule("swapearly");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => Lines("swapearly", ".pids").Length == 1));
            int first = int.Parse(Lines("swapearly", ".pids")[0]);       // Starting: it never connected
            supervisor.RequestRestart("swapearly");
            Assert.True(WaitFor(() => Lines("swapearly", ".pids").Length == 2));
            Assert.True(WaitFor(() => !IsRunning(first)));
            Assert.DoesNotContain("restart: new instance", LogText());
        }

        [Fact]
        public void ARestartOfAModuleWithACrashBackoffPendingStartsItAtOnceAndClearsTheCrashHistory()
        {
            string runs = Path.Combine(_directory, "swapbackoff.runs");
            WriteModule("swapbackoff", Describe("swapbackoff"), "echo x >> \"" + runs + "\"\nexit 3");
            ModuleSupervisorOptions options = FastOptions();
            options.RestartBackoff = new[] { TimeSpan.FromSeconds(30) };  // the module would wait 30 s
            options.CrashLoopMaxCrashes = 5;
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "swapbackoff") != null && StatusOf(supervisor, "swapbackoff").State == ModuleState.Backoff));
            Assert.Equal(1, File.ReadAllLines(runs).Length);
            Assert.Equal(1, StatusOf(supervisor, "swapbackoff").CrashesInWindow);

            supervisor.RequestRestart("swapbackoff");
            Assert.True(WaitFor(() => File.ReadAllLines(runs).Length == 2, 5));   // started now, not in 30 s
            // It crashes again at once, so it is back in Backoff with exactly one crash: the history was cleared by the restart.
            Assert.True(WaitFor(() => { ModuleStatus s = StatusOf(supervisor, "swapbackoff"); return s.State == ModuleState.Backoff && s.CrashesInWindow == 1; }));
            Assert.Equal(2, File.ReadAllLines(runs).Length);
        }

        // ---- settings ----

        [Fact]
        public void TheSettingsReaderKeepsTheDefaultsAndFlagsBadValues()
        {
            string settingsPath = Path.Combine(_directory, "settings.json");
            File.WriteAllText(settingsPath, "{ \"ModuleHost\": { \"StartupTimeoutSeconds\": 12, \"RestartBackoffSeconds\": \"1, 3,9\", \"CrashLoopMaxCrashes\": 4, \"PingTimeoutSeconds\": \"abc\", \"ModulesDirectory\": \"mods\" } }");
            var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddJsonFile(settingsPath).Build();
            ModuleSupervisorOptions options = ModuleSupervisorSettings.Read(config, "/base", _log.Add);
            Assert.Equal(TimeSpan.FromSeconds(12), options.StartupTimeout);
            Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(9) }, options.RestartBackoff.ToArray());
            Assert.Equal(4, options.CrashLoopMaxCrashes);
            Assert.Equal(new ModuleSupervisorOptions().PingTimeout, options.PingTimeout);
            Assert.Contains("PingTimeoutSeconds", LogText());
            Assert.Equal("/base/mods", options.ModulesDirectory);
            Assert.Equal(TimeSpan.FromSeconds(30), new ModuleSupervisorOptions().StartupTimeout); // D70
        }

        // ---- the modules command ----

        private ModulesCommand CommandWithSupervisor(ModuleSupervisor supervisor, out RecordingLiving admin, out RecordingLiving plain)
        {
            World world = TestWorld.Create();
            world.ModuleSupervisor = supervisor;
            admin = new RecordingLiving(world);
            admin.Roles.Admin = true;
            plain = new RecordingLiving(world);
            return new ModulesCommand(world);
        }

        [Fact]
        public void TheModulesCommandListsStartsStopsAndRefusesNonAdmins()
        {
            WriteModule("listed", Describe("listed", required: false), "sleep 60");
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "listed") != null && StatusOf(supervisor, "listed").State == ModuleState.Starting && StatusOf(supervisor, "listed").ProcessId > 0));

            RecordingLiving admin, plain;
            ModulesCommand command = CommandWithSupervisor(supervisor, out admin, out plain);

            command.DoCommand(plain, new object[] { "list" });
            Assert.Equal("This is an admin only command.", Assert.Single(plain.Messages));

            command.DoCommand(admin, new object[] { "list" });
            Assert.Contains("listed: Starting version 1.0 process", Assert.Single(admin.Messages));
            admin.Messages.Clear();

            command.DoCommand(admin, new object[] { "stop listed" });
            Assert.Equal("Stop of 'listed' requested.", Assert.Single(admin.Messages));
            Assert.True(WaitFor(() => StatusOf(supervisor, "listed").State == ModuleState.Stopped));
            admin.Messages.Clear();

            command.DoCommand(admin, new object[] { "start listed" });
            Assert.True(WaitFor(() => StatusOf(supervisor, "listed").State == ModuleState.Starting && StatusOf(supervisor, "listed").ProcessId > 0));
            admin.Messages.Clear();

            command.DoCommand(admin, new object[] { "start nothere" });
            Assert.Contains("No module named 'nothere'", Assert.Single(admin.Messages));
            admin.Messages.Clear();

            command.DoCommand(admin, new object[] { "token listed" }); // D69: there is no token command
            command.DoCommand(admin, new object[] { "reload listed" }); // D67: replaced by restart
            command.DoCommand(admin, new object[] { "" });
            Assert.All(admin.Messages, m => Assert.StartsWith("Syntax: modules list", m));
            Assert.DoesNotContain("token", ModulesCommand.Syntax);
            Assert.DoesNotContain("reload <", ModulesCommand.Syntax);
        }

        [Fact]
        public void TheModulesCommandReloadsTheGrantsFile()
        {
            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            RecordingLiving admin, plain;
            ModulesCommand command = CommandWithSupervisor(supervisor, out admin, out plain);

            Assert.False(registry.Grants.IsGranted("late", "state"));
            File.WriteAllText(registry.Grants.FilePath, "modules:\n  late:\n    - state\n");
            command.DoCommand(admin, new object[] { "grants reload" });
            Assert.Contains("Grants reloaded", admin.Messages[0]);
            Assert.Contains("late: +state, not running, left alone", admin.Messages[1]);
            Assert.True(registry.Grants.IsGranted("late", "state"));
        }

        [Fact]
        public void TheModulesCommandSaysSoWhenThereIsNoSupervisorOrNoModule()
        {
            World world = TestWorld.Create();
            var admin = new RecordingLiving(world);
            admin.Roles.Admin = true;
            new ModulesCommand(world).DoCommand(admin, new object[] { "list" });
            Assert.Equal("The module supervisor is not running.", Assert.Single(admin.Messages));

            ModuleRegistry registry;
            ModuleSupervisor supervisor = NewSupervisor(FastOptions(), out registry);
            Assert.Contains("No modules found", ModulesCommand.Describe(supervisor)[0]);
        }

        // ---- `modules grants reload` restarts the running modules whose grants changed ----

        /// <summary>A hosted supervisor with a baseline grants file already loaded and one ready module per name (each recording its starts).</summary>
        private async Task<(ModuleSupervisor Supervisor, ModuleRegistry Registry, RecordingLiving Admin, ModulesCommand Command)> ReadyModulesWithGrantsAsync(string baseline, params string[] names)
        {
            foreach (string name in names) { WriteRecordingModule(name); }
            ModuleSupervisorOptions options = FastOptions();
            options.DeployRoot = Path.Combine(_directory, "deploy");
            ModuleRegistry registry; RunDirectory runDirectory;
            ModuleSupervisor supervisor = NewHostedSupervisor(options, out registry, out runDirectory);
            File.WriteAllText(registry.Grants.FilePath, baseline);
            Assert.True(registry.Grants.Reload().Succeeded);
            supervisor.Start();
            foreach (string name in names) { await ConnectReadyAsync(registry, supervisor, runDirectory, name, 1); }
            foreach (string name in names) { Assert.True(WaitFor(() => StatusOf(supervisor, name).State == ModuleState.Ready)); }
            RecordingLiving admin, plain;
            ModulesCommand command = CommandWithSupervisor(supervisor, out admin, out plain);
            return (supervisor, registry, admin, command);
        }

        private static void ReloadGrants(ModuleRegistry registry, ModulesCommand command, RecordingLiving admin, string newGrants)
        {
            if (newGrants == null) { File.Delete(registry.Grants.FilePath); } else { File.WriteAllText(registry.Grants.FilePath, newGrants); }
            admin.Messages.Clear();
            command.DoCommand(admin, new object[] { "grants reload" });
        }

        [Fact]
        public async Task AGrantAddedToARunningModuleRestartsIt()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n", "desert");
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - read\n    - state\n    - timer.schedule\n");
            Assert.Contains("desert: +state +timer.schedule, restarting", t.Admin.Messages);
            Assert.True(WaitFor(() => Lines("desert", ".tokens").Length == 2));
        }

        [Fact]
        public async Task AGrantRemovedFromARunningModuleRestartsIt()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n    - state\n", "desert");
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - read\n");
            Assert.Contains("desert: -state, restarting", t.Admin.Messages);
            Assert.True(WaitFor(() => Lines("desert", ".tokens").Length == 2));
        }

        [Fact]
        public async Task UnchangedGrantsRestartNothingAndSaySo()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n    - state\n", "desert");
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - state\n    - read\n");   // same set, other order
            Assert.Contains("No module grants changed.", Assert.Single(t.Admin.Messages));
            Thread.Sleep(300);
            Assert.Single(Lines("desert", ".tokens"));
        }

        [Fact]
        public async Task OnlyTheModuleWhoseGrantsChangedRestarts()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n  temple:\n    - read\n", "desert", "temple");
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - read\n    - state\n  temple:\n    - read\n");
            Assert.Contains("desert: +state, restarting", t.Admin.Messages);
            Assert.DoesNotContain(t.Admin.Messages, m => m.StartsWith("temple"));
            Assert.True(WaitFor(() => Lines("desert", ".tokens").Length == 2));
            Thread.Sleep(300);
            Assert.Single(Lines("temple", ".tokens"));
        }

        [Fact]
        public async Task AStoppedModuleIsLeftAloneAndToldSo()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n", "desert");
            t.Supervisor.RequestStop("desert");
            Assert.True(WaitFor(() => StatusOf(t.Supervisor, "desert").State == ModuleState.Stopped));
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - read\n    - state\n");
            Assert.Contains("desert: +state, not running, left alone; its next start uses the new grants", t.Admin.Messages);
            Thread.Sleep(300);
            Assert.Single(Lines("desert", ".tokens"));
            Assert.Equal(ModuleState.Stopped, StatusOf(t.Supervisor, "desert").State);
        }

        [Fact]
        public async Task AModuleMidUpdateIsSkippedAndTheReplySaysWhatToDo()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n", "desert");
            string operation = MUD.Core.Deployment.OperationsWriter.Begin(Path.Combine(_directory, "deploy"), "module:desert", "handover", "start-new", "a", "b", "running");
            Assert.NotEqual(string.Empty, operation);
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules:\n  desert:\n    - read\n    - state\n");
            string line = Assert.Single(t.Admin.Messages, m => m.StartsWith("desert: +state, not restarted"));
            Assert.Contains("in progress", line);
            Assert.Contains("modules restart desert", line);
            Thread.Sleep(300);
            Assert.Single(Lines("desert", ".tokens"));
        }

        [Fact]
        public async Task ABrokenGrantsFileKeepsTheEarlierGrantsAndRestartsNothing()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n", "desert");
            ReloadGrants(t.Registry, t.Command, t.Admin, "modules: [this is: not valid");
            Assert.Contains("earlier grants stay in force and no module was restarted", Assert.Single(t.Admin.Messages));
            Assert.True(t.Registry.Grants.IsGranted("desert", "read"));
            Thread.Sleep(300);
            Assert.Single(Lines("desert", ".tokens"));
        }

        [Fact]
        public async Task AMissingGrantsFileRemovesEveryGrantAndRestartsEveryRunningModuleThatHadAny()
        {
            var t = await ReadyModulesWithGrantsAsync("modules:\n  desert:\n    - read\n  temple:\n    - state\n  hello: []\n", "desert", "temple", "hello");
            ReloadGrants(t.Registry, t.Command, t.Admin, null);
            Assert.Contains("No grants file at", t.Admin.Messages[0]);
            Assert.Contains("no module has any grant now", t.Admin.Messages[0]);
            Assert.Contains("desert: -read, restarting", t.Admin.Messages);
            Assert.Contains("temple: -state, restarting", t.Admin.Messages);
            Assert.DoesNotContain(t.Admin.Messages, m => m.StartsWith("hello"));   // it had no grants to lose
            Assert.True(WaitFor(() => Lines("desert", ".tokens").Length == 2 && Lines("temple", ".tokens").Length == 2));
            Assert.Single(Lines("hello", ".tokens"));
        }

        [Fact]
        public void AModuleLeavingOrEnteringTheFileCountsAsChanged()
        {
            string path = Path.Combine(_directory, "g.yaml");
            File.WriteAllText(path, "modules:\n  gone:\n    - state\n");
            var grants = new ModuleGrants(path, _log.Add);
            Assert.Equal("gone", Assert.Single(grants.Reload().Changes).Module);
            File.WriteAllText(path, "modules:\n  fresh:\n    - read\n    - state\n");
            GrantsReload reload = grants.Reload();
            Assert.Equal(new[] { "fresh", "gone" }, reload.Changes.Select(c => c.Module).ToArray());
            Assert.Equal(new[] { "read", "state" }, reload.Changes[0].Added);
            Assert.Equal(new[] { "state" }, reload.Changes[1].Removed);
            Assert.Equal("+read +state", reload.Changes[0].Describe());
            Assert.Empty(grants.Reload().Changes);
        }

        private static GrpcChannel ChannelFor(string socketPath)
        {
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (context, cancellation) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
            };
            return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        }
    }
}
