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
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Deployment;
using MUD.Core.Modules;
using MUD.Main;
using Xunit;

namespace MUD.Tests
{
    /// <summary>
    /// The module hand-over of the supervisor (MODULES 5.3b). The modules are small shell scripts in two release folders (r1 runs, r2 is `current`),
    /// so the spawn, the stale-process check, --describe, exits and the stop sequence run for real. The test plays the module's side of the handshake
    /// over a real Unix socket with the token the script wrote out. The game thread is a delegate (inline, or a fake that refuses). No Mongo.
    /// </summary>
    public class ModuleHandOverTests : IDisposable
    {
        private const string R1 = "20261129-100000-aaaaaaaaaa";
        private const string R2 = "20261129-110000-bbbbbbbbbb";

        private readonly string _directory;
        private readonly string _deploy;
        private readonly List<string> _log = new List<string>();
        private readonly List<IDisposable> _cleanup = new List<IDisposable>();
        private int _runs;

        public ModuleHandOverTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "mh" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _deploy = Path.Combine(_directory, "d");
            Directory.CreateDirectory(Path.Combine(_deploy, "releases", R1, "modules"));
            Directory.CreateDirectory(Path.Combine(_deploy, "releases", R2, "modules"));
            SetCurrent(R2);
        }

        public void Dispose()
        {
            foreach (IDisposable item in _cleanup) { try { item.Dispose(); } catch (Exception) { } }
            try { Directory.Delete(_directory, true); } catch (Exception) { }
        }

        private void SetCurrent(string release)
        {
            string link = Path.Combine(_deploy, "current");
            if (Directory.Exists(link) || File.Exists(link)) { File.Delete(link); try { Directory.Delete(link); } catch (Exception) { } }
            Directory.CreateSymbolicLink(link, Path.Combine(_deploy, "releases", release));
        }

        private string ModulesOf(string release) { return Path.Combine(_deploy, "releases", release, "modules"); }

        private static string Describe(string name, string version, uint contract = 1, string display = null)
        {
            return "{\"name\":\"" + (display ?? name) + "\",\"version\":\"" + version + "\",\"contract_version\":" + contract + ",\"required\":false}";
        }

        /// <summary>Writes modules/&lt;name&gt;/&lt;name&gt; in a release. The run body is followed by recording the pid and token and sleeping.</summary>
        private string WriteModule(string release, string name, string describeJson, string beforeSleep = "", bool executable = true)
        {
            string folder = Path.Combine(ModulesOf(release), name);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            string script = "#!/bin/bash\n"
                + "if [ \"$1\" = \"--describe\" ]; then\n  cat <<'JSON'\n" + describeJson + "\nJSON\n  exit 0\nfi\n"
                + beforeSleep
                + "echo $$ >> \"" + Marker(release, name, ".pids") + "\"\n"
                + "echo \"$MUD_MODULE_TOKEN\" >> \"" + Marker(release, name, ".tokens") + "\"\n"
                + "exec sleep 60\n";
            File.WriteAllText(path, script);
            File.SetUnixFileMode(path, executable ? (UnixFileMode)0x1ED : (UnixFileMode)0x1A4);
            return path;
        }

        private string Marker(string release, string name, string extension) { return Path.Combine(_directory, name + "." + release.Substring(9, 6) + extension); }

        private string[] Lines(string release, string name, string extension)
        {
            string path = Marker(release, name, extension);
            try { return File.Exists(path) ? File.ReadAllLines(path) : new string[0]; } catch (IOException) { return new string[0]; }
        }

        private void WriteManifest(string release, string name, string commit, string tree)
        {
            File.WriteAllText(Path.Combine(_deploy, "releases", release, "manifest.json"),
                "{\"schema\":1,\"branch\":\"hermes\",\"builtAt\":\"2026-11-29T10:00:00Z\",\"built\":\"all\",\"components\":{},\"modules\":{\"" + name + "\":{\"commit\":\"" + commit + "\",\"sourceTree\":\"" + tree + "\"}}}");
        }

        private ModuleSupervisorOptions Options(string runningRelease, bool deployRoot = true)
        {
            return new ModuleSupervisorOptions
            {
                ModulesDirectory = ModulesOf(runningRelease),
                DeployRoot = deployRoot ? _deploy : null,
                StartupTimeout = TimeSpan.FromSeconds(30),
                DescribeTimeout = TimeSpan.FromSeconds(10),
                TerminateGrace = TimeSpan.FromSeconds(2),
                RestartBackoff = new[] { TimeSpan.FromMilliseconds(50) },
                CrashLoopMaxCrashes = 3,
                CrashLoopWindow = TimeSpan.FromMinutes(5),
                PingTimeout = TimeSpan.FromSeconds(30),
                TickInterval = TimeSpan.FromMilliseconds(20),
                HandOverDrain = TimeSpan.FromMilliseconds(100)
            };
        }

        private sealed class Instance
        {
            public ModuleHost.ModuleHostClient Client;
            public HelloReply Reply;
            public string ConnectionId { get { return Reply.ConnectionId; } }
        }

        private ModuleSupervisor NewSupervisor(ModuleSupervisorOptions options, out ModuleRegistry registry, out RunDirectory runDirectory, Func<Func<bool>, bool> gameThread = null)
        {
            string grantsPath = Path.Combine(_directory, "grants.yaml");
            File.WriteAllText(grantsPath, "modules: {}\n");
            File.SetUnixFileMode(grantsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var grants = new ModuleGrants(grantsPath, _log.Add);
            grants.Reload();
            registry = new ModuleRegistry(new ModuleTokenRegistry(), grants, ContractVersion.Current, new ModuleHostOptions(), _log.Add);
            runDirectory = RunDirectory.Acquire(Path.Combine(_directory, "run" + (++_runs)), _log.Add);
            _cleanup.Add(runDirectory);
            var supervisor = new ModuleSupervisor(registry, options, runDirectory.ModulesSocketPath, _log.Add);
            supervisor.GameThreadRunner = gameThread ?? (work => work());
            supervisor.ModuleBecameReady = (name, executable, build) =>
            {
                int pid = supervisor.GetStatuses().Where(s => s.Name == name).Select(s => s.ProcessId).FirstOrDefault();
                RunningRecords.RecordModule(_deploy, name, executable, build, pid);
            };
            _cleanup.Add(supervisor);
            var runner = new ModuleHostRunner(runDirectory, registry, action => { Task.Run(action); return true; }, _log.Add);
            _cleanup.Add(runner);
            runner.Start();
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

        private static ModuleStatus StatusOf(ModuleSupervisor supervisor, string name) { return supervisor.GetStatuses().FirstOrDefault(s => s.Name == name); }

        private string LogText() { lock (_log) { return string.Join("\n", _log.ToArray()); } }

        private static bool IsRunning(int processId)
        {
            try { using (Process process = Process.GetProcessById(processId)) { return !process.HasExited; } }
            catch (ArgumentException) { return false; }
        }

        private static GrpcChannel ChannelFor(string socketPath)
        {
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (context, cancellation) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation); return new NetworkStream(socket, ownsSocket: true); }
                    catch { socket.Dispose(); throw; }
                }
            };
            return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        }

        private async Task<Instance> HelloAsync(string socketPath, string name, string token)
        {
            var client = new ModuleHost.ModuleHostClient(ChannelFor(socketPath));
            HelloReply reply = await client.HelloAsync(new HelloRequest { Module = name, Token = token, ContractVersion = ContractVersion.Current, ModuleVersion = "1.0", Manifest = new Manifest { Name = name } });
            return new Instance { Client = client, Reply = reply };
        }

        private void Subscribe(ModuleRegistry registry, Instance instance)
        {
            var stream = instance.Client.Subscribe(new SubscribeRequest { ConnectionId = instance.ConnectionId });
            _cleanup.Add(stream);
            Assert.True(WaitFor(() => registry.Find(instance.ConnectionId).IsSubscribed));
        }

        private async Task<Instance> ConnectReadyAsync(ModuleRegistry registry, RunDirectory runDirectory, string release, string name, int startNumber)
        {
            Assert.True(WaitFor(() => Lines(release, name, ".tokens").Length >= startNumber), "the module script did not start");
            Instance instance = await HelloAsync(runDirectory.ModulesSocketPath, name, Lines(release, name, ".tokens")[startNumber - 1]);
            Assert.True(instance.Reply.Ok, instance.Reply.Refusal);
            Subscribe(registry, instance);
            Assert.True((await instance.Client.ReadyAsync(new ReadyRequest { ConnectionId = instance.ConnectionId })).Ok);
            return instance;
        }

        /// <summary>Old build (r1, version 1.0) running and Ready, new build (r2, version 2.0) in the current release.</summary>
        private async Task<(ModuleSupervisor Supervisor, ModuleRegistry Registry, RunDirectory Run, Instance Old, int OldPid)> RunningOld(string name, string newBeforeSleep = "", Func<Func<bool>, bool> gameThread = null, ModuleSupervisorOptions options = null)
        {
            WriteModule(R1, name, Describe(name, "1.0"));
            WriteModule(R2, name, Describe(name, "2.0"), newBeforeSleep);
            WriteManifest(R1, name, "1111111111111111111111111111111111111111", "tree-old");
            WriteManifest(R2, name, "2222222222222222222222222222222222222222", "tree-new");
            ModuleRegistry registry; RunDirectory run;
            ModuleSupervisor supervisor = NewSupervisor(options ?? Options(R1), out registry, out run, gameThread);
            supervisor.Start();
            Instance old = await ConnectReadyAsync(registry, run, R1, name, 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, name).State == ModuleState.Ready));
            return (supervisor, registry, run, old, int.Parse(Lines(R1, name, ".pids")[0]));
        }

        private static OperationEntry LastHandOver(string deploy) { return OperationsRecord.Read(deploy).FirstOrDefault(o => o.Kind == "handover"); }

        // ---- the three outcomes ----

        [Fact]
        public async Task TheNewBuildStartsInStandbyTheGameIsPointedAtItAndTheOldProcessEnds()
        {
            // The switch runs on the "game thread": what the operations record says at that moment is the phase the website would show.
            string phaseAtSwitch = null;
            string pendingAtSwitch = null;
            var t = await RunningOld("swap", gameThread: work =>
            {
                phaseAtSwitch = LastHandOver(_deploy)?.Phase;
                pendingAtSwitch = LastHandOver(_deploy)?.State;
                return work();
            });
            ModuleConnection oldConnection = t.Registry.Find(t.Old.ConnectionId);

            // The phases are sampled from the operations record while the hand-over runs.
            var phases = new List<string>();
            using (var stop = new CancellationTokenSource())
            {
                Task sampler = Task.Run(() => { while (!stop.IsCancellationRequested) { string p = LastHandOver(_deploy)?.Phase; if (p != null && (phases.Count == 0 || phases[phases.Count - 1] != p)) { lock (phases) { phases.Add(p); } } Thread.Sleep(5); } });

                HandOverPlanInfo plan = t.Supervisor.PrepareHandOver("swap");
                Assert.Equal(HandOverPlanResult.Ready, plan.Result);
                Assert.Equal("1.0", plan.OldVersion);
                Assert.Equal("2.0", plan.NewVersion);
                Assert.NotNull(t.Supervisor.BeginHandOver("swap"));

                // The new process runs from the NEW folder, with a token of its own; D68 did not end the old one.
                Assert.True(WaitFor(() => Lines(R2, "swap", ".tokens").Length == 1));
                Assert.NotEqual(Lines(R1, "swap", ".tokens")[0], Lines(R2, "swap", ".tokens")[0]);
                int newPid = int.Parse(Lines(R2, "swap", ".pids")[0]);
                Assert.True(IsRunning(t.OldPid));
                Assert.Equal(ModuleState.Ready, StatusOf(t.Supervisor, "swap").State);
                Assert.Equal(t.OldPid, StatusOf(t.Supervisor, "swap").ProcessId);

                // It connects: pending AND standby, the old connection still routes and is open.
                Instance second = await HelloAsync(t.Run.ModulesSocketPath, "swap", Lines(R2, "swap", ".tokens")[0]);
                Assert.True(second.Reply.Ok, second.Reply.Refusal);
                ModuleConnection candidate = t.Registry.Find(second.ConnectionId);
                Assert.True(candidate.IsPending);
                Assert.True(candidate.IsStandby);
                Assert.Same(oldConnection, t.Registry.FindByModule("swap"));
                Subscribe(t.Registry, second);
                Assert.Same(oldConnection, t.Registry.FindByModule("swap"));
                Thread.Sleep(150);
                Assert.True(IsRunning(t.OldPid));
                Assert.Equal(0, candidate.PendingDeliveries);

                // Ready: the game is pointed at it. Sample FindByModule the whole time: there is never a moment with none.
                bool gap = false;
                Task gapSampler = Task.Run(() => { while (!stop.IsCancellationRequested) { if (t.Registry.FindByModule("swap") == null) { gap = true; } } });
                Assert.True((await second.Client.ReadyAsync(new ReadyRequest { ConnectionId = second.ConnectionId })).Ok);
                Assert.True(WaitFor(() => StatusOf(t.Supervisor, "swap").ProcessId == newPid));
                Assert.True(WaitFor(() => !IsRunning(t.OldPid)));
                Assert.True(WaitFor(() => LastHandOver(_deploy)?.State == "ok"));
                stop.Cancel();
                await sampler; await gapSampler;
                Assert.False(gap);

                Assert.Same(candidate, t.Registry.FindByModule("swap"));
                Assert.False(candidate.IsPending);
                Assert.False(candidate.IsStandby);
                Assert.True(WaitFor(() => oldConnection.IsClosed));
                Assert.True(IsRunning(newPid));
                ModuleStatus status = StatusOf(t.Supervisor, "swap");
                Assert.Equal(ModuleState.Ready, status.State);
                Assert.Equal("2.0", status.Version);                                  // the reported version
                Assert.Equal(Path.Combine(ModulesOf(R2), "swap", "swap"), status.ExecutablePath);
                Assert.Equal(0, status.CrashesInWindow);                              // a hand-over is not a crash
                Assert.Equal(1, Lines(R2, "swap", ".pids").Length);                   // exactly one start of the new build
                Assert.Equal(1, Lines(R1, "swap", ".pids").Length);                   // the old build was not started again

                // The record of what runs: the new pid, from the new release (card A's running record).
                RunningEntry running = RunningRecords.ReadAll(_deploy)["modules/swap"];
                Assert.Equal(newPid, running.Pid);
                Assert.Equal(R2, running.Release);

                // The operation: all three phases appeared in order and the entry ended ok.
                OperationEntry op = LastHandOver(_deploy);
                Assert.Equal("module:swap", op.Component);
                Assert.Equal("ok", op.State);
                Assert.Equal("stop-old", op.Phase);
                Assert.Equal("1111111111111111111111111111111111111111", op.FromCommit);
                Assert.Equal("2222222222222222222222222222222222222222", op.ToCommit);
                Assert.Equal("switch", phaseAtSwitch);                                // set before the game thread was asked, still running
                Assert.Equal("running", pendingAtSwitch);
                string[] seen; lock (phases) { seen = phases.ToArray(); }
                Assert.Equal("start-new", seen[0]);                                   // the sampled phases only ever move forward
                Assert.Equal("stop-old", seen[seen.Length - 1]);
            }
            Assert.True(new FileInfo(Path.Combine(_deploy, "operations.json")).Length > 0);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_deploy, "operations.json")));
        }

        [Fact]
        public async Task IfTheNewBuildExitsTheOldOneKeepsServingTheTailIsReportedAndNothingElseChanges()
        {
            var t = await RunningOld("swapfail", "echo 'the new build says boom' >&2\necho $$ >> \"" + Marker(R2, "swapfail", ".pids") + "\"\nexit 4\n");
            ModuleConnection oldConnection = t.Registry.Find(t.Old.ConnectionId);
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapfail").Result);
            t.Supervisor.BeginHandOver("swapfail");

            Assert.True(WaitFor(() => StatusOf(t.Supervisor, "swapfail").Detail.StartsWith("hand-over failed")));
            ModuleStatus status = StatusOf(t.Supervisor, "swapfail");
            Assert.Contains("exit code 4", status.Detail);
            Assert.Contains("the new build says boom", status.Detail);               // the captured stderr tail
            Assert.Equal(ModuleState.Ready, status.State);
            Assert.Equal(t.OldPid, status.ProcessId);
            Assert.Equal("1.0", status.Version);
            Assert.Equal(0, status.CrashesInWindow);
            Assert.True(IsRunning(t.OldPid));
            Assert.False(oldConnection.IsClosed);
            Assert.Same(oldConnection, t.Registry.FindByModule("swapfail"));
            Assert.Equal(Path.Combine(ModulesOf(R1), "swapfail", "swapfail"), status.ExecutablePath);
            OperationEntry op = LastHandOver(_deploy);
            Assert.Equal("failed", op.State);
            Assert.Equal("start-new", op.Phase);
            Assert.Contains("boom", op.Message);
            Assert.Equal(t.OldPid, RunningRecords.ReadAll(_deploy)["modules/swapfail"].Pid);          // the record still names the old process
            Thread.Sleep(300);
            Assert.Equal(1, Lines(R2, "swapfail", ".pids").Length);                   // not retried
            // The slot is free again: a second try is not refused as busy.
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapfail").Result);
        }

        [Fact]
        public async Task IfTheNewBuildIsNotReadyInTimeItIsKilledAndTheOldOneKeepsServing()
        {
            ModuleSupervisorOptions options = Options(R1);
            options.StartupTimeout = TimeSpan.FromSeconds(2);
            var t = await RunningOld("swapslow", options: options);
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapslow").Result);
            t.Supervisor.BeginHandOver("swapslow");
            Assert.True(WaitFor(() => Lines(R2, "swapslow", ".pids").Length == 1));
            int newPid = int.Parse(Lines(R2, "swapslow", ".pids")[0]);
            Instance second = await HelloAsync(t.Run.ModulesSocketPath, "swapslow", Lines(R2, "swapslow", ".tokens")[0]);
            Assert.True(second.Reply.Ok);
            Subscribe(t.Registry, second);                                            // connected, never Ready

            Assert.True(WaitFor(() => StatusOf(t.Supervisor, "swapslow").Detail.StartsWith("hand-over failed")));
            Assert.Contains("start-up timeout", StatusOf(t.Supervisor, "swapslow").Detail);
            Assert.True(WaitFor(() => !IsRunning(newPid)));
            Assert.True(WaitFor(() => t.Registry.Find(second.ConnectionId) == null));
            Assert.True(IsRunning(t.OldPid));
            Assert.Equal(t.Old.ConnectionId, t.Registry.FindByModule("swapslow").ConnectionId);
            Assert.Equal("failed", LastHandOver(_deploy).State);
            Assert.Equal(ModuleState.Ready, StatusOf(t.Supervisor, "swapslow").State);
        }

        [Fact]
        public async Task IfTheGameThreadDoesNotRunTheSwitchTheOldOneKeepsServingAndNothingChanges()
        {
            var t = await RunningOld("swapgame", gameThread: work => false);
            // With a runner that never runs the switch the pre-check passes (a runner exists) and the switch itself fails.
            HandOverPlanInfo plan = t.Supervisor.PrepareHandOver("swapgame");
            Assert.Equal(HandOverPlanResult.Ready, plan.Result);
            t.Supervisor.BeginHandOver("swapgame");
            Assert.True(WaitFor(() => Lines(R2, "swapgame", ".tokens").Length == 1));
            int newPid = int.Parse(Lines(R2, "swapgame", ".pids")[0]);
            Instance second = await HelloAsync(t.Run.ModulesSocketPath, "swapgame", Lines(R2, "swapgame", ".tokens")[0]);
            Subscribe(t.Registry, second);
            Assert.True((await second.Client.ReadyAsync(new ReadyRequest { ConnectionId = second.ConnectionId })).Ok);

            Assert.True(WaitFor(() => StatusOf(t.Supervisor, "swapgame").Detail.StartsWith("hand-over failed")));
            Assert.True(WaitFor(() => !IsRunning(newPid)));
            Assert.True(IsRunning(t.OldPid));
            Assert.Equal(t.Old.ConnectionId, t.Registry.FindByModule("swapgame").ConnectionId);
            Assert.Equal(t.OldPid, StatusOf(t.Supervisor, "swapgame").ProcessId);
            Assert.Equal("1.0", StatusOf(t.Supervisor, "swapgame").Version);
            Assert.Equal("failed", LastHandOver(_deploy).State);
        }

        [Fact]
        public async Task IfTheRunningInstanceEndsDuringTheHandOverTheHandOverIsDroppedAndCrashHandlingTakesOver()
        {
            var t = await RunningOld("swapdie");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapdie").Result);
            t.Supervisor.BeginHandOver("swapdie");
            Assert.True(WaitFor(() => Lines(R2, "swapdie", ".pids").Length == 1));
            int newPid = int.Parse(Lines(R2, "swapdie", ".pids")[0]);
            using (Process old = Process.GetProcessById(t.OldPid)) { old.Kill(); }

            Assert.True(WaitFor(() => LastHandOver(_deploy)?.State == "failed"));
            Assert.True(WaitFor(() => !IsRunning(newPid)));                           // the candidate is ended too
            // Normal crash handling restarts the module; the folder it restarts from is still the running one (r1): the hand-over never switched.
            Assert.True(WaitFor(() => Lines(R1, "swapdie", ".pids").Length == 2));
        }

        // ---- after the switch ----

        [Fact]
        public async Task AfterTheSwitchTheNewProcessFallsUnderTheNormalRestartPolicyAndRestartsFromTheNewFolder()
        {
            var t = await RunningOld("swaprest");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swaprest").Result);
            t.Supervisor.BeginHandOver("swaprest");
            Assert.True(WaitFor(() => Lines(R2, "swaprest", ".tokens").Length == 1));
            Instance second = await HelloAsync(t.Run.ModulesSocketPath, "swaprest", Lines(R2, "swaprest", ".tokens")[0]);
            Subscribe(t.Registry, second);
            Assert.True((await second.Client.ReadyAsync(new ReadyRequest { ConnectionId = second.ConnectionId })).Ok);
            Assert.True(WaitFor(() => LastHandOver(_deploy)?.State == "ok"));
            int newPid = int.Parse(Lines(R2, "swaprest", ".pids")[0]);

            // A rescan of the start-up directory (it still holds the old build) does not move the module back.
            t.Supervisor.RequestRescan();
            Thread.Sleep(300);
            Assert.Equal(Path.Combine(ModulesOf(R2), "swaprest", "swaprest"), StatusOf(t.Supervisor, "swaprest").ExecutablePath);
            Assert.Equal("2.0", StatusOf(t.Supervisor, "swaprest").Version);
            Assert.False(StatusOf(t.Supervisor, "swaprest").FolderMissing);

            // The new process crashes: the supervisor restarts it from the NEW folder.
            using (Process crash = Process.GetProcessById(newPid)) { crash.Kill(); }
            Assert.True(WaitFor(() => Lines(R2, "swaprest", ".pids").Length == 2));
            Assert.Equal(1, Lines(R1, "swaprest", ".pids").Length);                   // the old build never starts again
            Assert.True(WaitFor(() => StatusOf(t.Supervisor, "swaprest").State == ModuleState.Starting || StatusOf(t.Supervisor, "swaprest").State == ModuleState.Connected));
        }

        [Fact]
        public async Task AnAdminRestartAfterTheHandOverStartsTheNewFolder()
        {
            var t = await RunningOld("swapadm");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapadm").Result);
            t.Supervisor.BeginHandOver("swapadm");
            Assert.True(WaitFor(() => Lines(R2, "swapadm", ".tokens").Length == 1));
            Instance second = await HelloAsync(t.Run.ModulesSocketPath, "swapadm", Lines(R2, "swapadm", ".tokens")[0]);
            Subscribe(t.Registry, second);
            Assert.True((await second.Client.ReadyAsync(new ReadyRequest { ConnectionId = second.ConnectionId })).Ok);
            Assert.True(WaitFor(() => LastHandOver(_deploy)?.State == "ok"));

            t.Supervisor.RequestRestart("swapadm");
            Assert.True(WaitFor(() => Lines(R2, "swapadm", ".tokens").Length == 2));
            Assert.Equal(1, Lines(R1, "swapadm", ".pids").Length);
        }

        [Fact]
        public async Task StoppingTheSupervisorDuringAHandOverEndsBothProcessesAndMarksTheOperationCancelled()
        {
            var t = await RunningOld("swapcore");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("swapcore").Result);
            t.Supervisor.BeginHandOver("swapcore");
            Assert.True(WaitFor(() => Lines(R2, "swapcore", ".pids").Length == 1));
            int newPid = int.Parse(Lines(R2, "swapcore", ".pids")[0]);

            t.Supervisor.Stop();
            Assert.True(WaitFor(() => !IsRunning(t.OldPid)));
            Assert.True(WaitFor(() => !IsRunning(newPid)));
            Assert.Equal("cancelled", LastHandOver(_deploy).State);
        }

        [Fact]
        public async Task AStartOfTheSupervisorMarksAHandOverThatWasRunningWhenCoreEndedAsFailed()
        {
            string id = OperationsWriter.Begin(_deploy, "module:x", "handover", "switch", "", "", "left behind");
            Assert.NotEmpty(id);
            Assert.Equal("running", LastHandOver(_deploy).State);
            ModuleRegistry registry; RunDirectory run;
            ModuleSupervisor supervisor = NewSupervisor(Options(R1), out registry, out run);
            supervisor.Start();
            Assert.Equal("failed", LastHandOver(_deploy).State);
            await Task.CompletedTask;
        }

        // ---- refusals ----

        [Fact]
        public async Task ARefusalNeverStartsAnything()
        {
            var t = await RunningOld("ref");

            // not configured, no game thread
            Assert.Equal(ModuleSupervisor.HandOverNotConfiguredMessage, Prepare(Options(R1, deployRoot: false), "ref").Message);

            // unknown / malformed names
            Assert.Equal(HandOverPlanResult.NotFound, t.Supervisor.PrepareHandOver("nope").Result);
            Assert.Equal(HandOverPlanResult.NotFound, t.Supervisor.PrepareHandOver("../ref").Result);
            Assert.Equal(HandOverPlanResult.NotFound, t.Supervisor.PrepareHandOver("").Result);

            // the current release holds the same build: already the running version
            SetCurrent(R1);
            HandOverPlanInfo same = t.Supervisor.PrepareHandOver("ref");
            Assert.Equal(HandOverPlanResult.NoChange, same.Result);
            Assert.Equal(ModuleSupervisor.HandOverSameVersionMessage, same.Message);
            SetCurrent(R2);

            // a different release with an equal source tree is the same build too
            WriteManifest(R2, "ref", "3333333333333333333333333333333333333333", "tree-old");
            Assert.Equal(HandOverPlanResult.NoChange, t.Supervisor.PrepareHandOver("ref").Result);
            WriteManifest(R2, "ref", "2222222222222222222222222222222222222222", "tree-new");

            // no executable bit, no build, a wrong name, a wrong contract, a --describe that fails
            string path = Path.Combine(ModulesOf(R2), "ref", "ref");
            File.SetUnixFileMode(path, (UnixFileMode)0x1A4);
            Assert.Equal(ModuleSupervisor.HandOverNotExecutableMessage, t.Supervisor.PrepareHandOver("ref").Message);
            WriteModule(R2, "ref", Describe("ref", "2.0", display: "other"));
            Assert.Equal(ModuleSupervisor.HandOverNameMismatchMessage, t.Supervisor.PrepareHandOver("ref").Message);
            WriteModule(R2, "ref", Describe("ref", "2.0", contract: 99));
            Assert.Equal(ModuleSupervisor.HandOverContractMessage, t.Supervisor.PrepareHandOver("ref").Message);
            WriteModule(R2, "ref", "not json at all");
            Assert.Equal(ModuleSupervisor.HandOverDescribeFailedMessage, t.Supervisor.PrepareHandOver("ref").Message);
            Directory.Delete(Path.Combine(ModulesOf(R2), "ref"), true);
            Assert.Equal(ModuleSupervisor.HandOverNoFolderMessage, t.Supervisor.PrepareHandOver("ref").Message);

            // none of these started a process or touched the running module
            Assert.Empty(OperationsRecord.Read(_deploy).Where(o => o.Kind == "handover"));
            Assert.Equal(t.OldPid, StatusOf(t.Supervisor, "ref").ProcessId);
            Assert.Equal(ModuleState.Ready, StatusOf(t.Supervisor, "ref").State);
            Assert.Equal(0, Lines(R2, "ref", ".pids").Length);
        }

        private HandOverPlanInfo Prepare(ModuleSupervisorOptions options, string name)
        {
            ModuleRegistry registry; RunDirectory run;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry, out run);
            supervisor.Start();
            return supervisor.PrepareHandOver(name);
        }

        [Fact]
        public async Task WithoutAGameThreadRunnerThereIsNoHandOver()
        {
            WriteModule(R1, "nogt", Describe("nogt", "1.0"));
            WriteModule(R2, "nogt", Describe("nogt", "2.0"));
            ModuleRegistry registry; RunDirectory run;
            ModuleSupervisor supervisor = NewSupervisor(Options(R1), out registry, out run);
            supervisor.GameThreadRunner = null;
            supervisor.Start();
            await ConnectReadyAsync(registry, run, R1, "nogt", 1);
            Assert.True(WaitFor(() => StatusOf(supervisor, "nogt").State == ModuleState.Ready));
            Assert.Equal(ModuleSupervisor.HandOverNoGameThreadMessage, supervisor.PrepareHandOver("nogt").Message);
        }

        [Fact]
        public void AModuleThatIsNotRunningIsBuildOnlyAndAnEnabledOneThatIsStoppedSaysSo()
        {
            WriteModule(R1, "idle", Describe("idle", "1.0"));
            WriteModule(R2, "idle", Describe("idle", "2.0"));
            ModuleSupervisorOptions options = Options(R1);
            options.EnabledModules = new[] { "something_else" };                      // 'idle' is not enabled: it is scanned, never started
            ModuleRegistry registry; RunDirectory run;
            ModuleSupervisor supervisor = NewSupervisor(options, out registry, out run);
            supervisor.Start();
            Assert.True(WaitFor(() => StatusOf(supervisor, "idle") != null && StatusOf(supervisor, "idle").Description_IsKnown()));
            HandOverPlanInfo plan = supervisor.PrepareHandOver("idle");
            Assert.Equal(HandOverPlanResult.Refused, plan.Result);
            Assert.Equal(ModuleSupervisor.HandOverBuildOnlyMessage, plan.Message);
            Assert.Equal(0, Lines(R2, "idle", ".pids").Length);
            Assert.Empty(OperationsRecord.Read(_deploy));
        }

        [Fact]
        public async Task ARapidSecondRequestIsRefusedAsBusyAndOnlyOneCandidateStarts()
        {
            var t = await RunningOld("rapid");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("rapid").Result);
            HandOverPlanInfo second = t.Supervisor.PrepareHandOver("rapid");           // reserved but not begun yet
            Assert.Equal(HandOverPlanResult.Refused, second.Result);
            Assert.Equal(ModuleSupervisor.HandOverBusyMessage, second.Message);
            Assert.NotNull(t.Supervisor.BeginHandOver("rapid"));
            Assert.Null(t.Supervisor.BeginHandOver("rapid"));                          // a reservation begins once
            Assert.Equal(ModuleSupervisor.HandOverBusyMessage, t.Supervisor.PrepareHandOver("rapid").Message);   // running now
            t.Supervisor.RequestRestart("rapid");                                       // an overlapping restart is ignored while it runs
            Assert.True(WaitFor(() => Lines(R2, "rapid", ".pids").Length == 1));
            Thread.Sleep(300);
            Assert.Equal(1, Lines(R2, "rapid", ".pids").Length);
            Assert.Equal(1, Lines(R1, "rapid", ".pids").Length);
            Assert.Single(OperationsRecord.Read(_deploy), o => o.Kind == "handover");
        }

        [Fact]
        public async Task ACancelledReservationFreesTheSlot()
        {
            var t = await RunningOld("cancel");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("cancel").Result);
            t.Supervisor.CancelHandOver("cancel");
            Assert.Equal(HandOverPlanResult.Ready, t.Supervisor.PrepareHandOver("cancel").Result);
            Assert.Null(t.Supervisor.BeginHandOver("nope"));
            Assert.Empty(OperationsRecord.Read(_deploy));
        }

        [Fact]
        public void TheOperationsWriterKeepsTwentyEntriesAtModeSixHundredAndSanitisesText()
        {
            for (int i = 0; i < 25; i++) { OperationsWriter.Begin(_deploy, "module:a", "handover", "start-new", "", "", "line\nbreak " + i); }
            List<OperationEntry> ops = OperationsRecord.Read(_deploy);
            Assert.Equal(20, ops.Count);
            Assert.DoesNotContain("\n", ops[0].Message);
            string id = ops[0].Id;
            Assert.True(OperationsWriter.Update(_deploy, id, "switch", "failed", "nope"));
            OperationEntry updated = OperationsRecord.Read(_deploy).Single(o => o.Id == id);
            Assert.Equal("switch", updated.Phase);
            Assert.Equal("failed", updated.State);
            Assert.NotEmpty(updated.FinishedAt);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_deploy, "operations.json")));
            Assert.Equal(string.Empty, OperationsWriter.Begin(string.Empty, "module:a", "handover", "start-new", "", "", ""));
        }
    }

    internal static class HandOverTestExtensions
    {
        /// <summary>True once the scan described the module (its version is known).</summary>
        public static bool Description_IsKnown(this ModuleStatus status) { return !string.IsNullOrEmpty(status.Version); }
    }
}
