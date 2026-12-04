using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MUD.Contracts;
using MUD.Core.Modules;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The module log (specs/MODULES.md "Module log"): the ring buffer, what feeds it, and that the journal output stays as it was.</summary>
    public class ModuleLogTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void TheLogKeepsOnlyTheNewestLinesUpToItsCapacity_AndIdsKeepRising()
        {
            var log = new ModuleLog(3, () => Now);
            for (int i = 1; i <= 5; i++) { log.Append(ModuleLogSource.Out, "line " + i); }
            IReadOnlyList<ModuleLogEntry> lines = log.Tail(10);
            Assert.Equal(new[] { "line 3", "line 4", "line 5" }, lines.Select(l => l.Text));
            Assert.Equal(new long[] { 3, 4, 5 }, lines.Select(l => l.Id));
            Assert.Equal(3, log.FirstId);
        }

        [Fact]
        public void ALongLineIsCutTo2000CharactersEndingInDots()
        {
            var log = new ModuleLog(10);
            log.Append(ModuleLogSource.Err, new string('x', 5000));
            log.Append(ModuleLogSource.Err, new string('y', 2000));
            IReadOnlyList<ModuleLogEntry> lines = log.Tail(10);
            Assert.Equal(2000, lines[0].Text.Length);
            Assert.EndsWith("...", lines[0].Text);
            Assert.Equal(new string('x', 1997), lines[0].Text.Substring(0, 1997));
            Assert.Equal(new string('y', 2000), lines[1].Text);   // exactly at the limit: untouched
        }

        [Fact]
        public void EachLineHasATimeInUtcASourceAndText()
        {
            var log = new ModuleLog(10, () => Now);
            log.Append(ModuleLogSource.Core, "hello");
            ModuleLogEntry line = log.Tail(1).Single();
            Assert.Equal(Now, line.TimeUtc);
            Assert.Equal(ModuleLogSource.Core, line.Source);
            Assert.Equal("hello", line.Text);
        }

        [Fact]
        public void SinceAnswersTheLinesAfterAnId_AndTheNewestOnesWhenThereAreMoreThanAsked()
        {
            var log = new ModuleLog(100);
            for (int i = 1; i <= 10; i++) { log.Append(ModuleLogSource.Out, "n" + i); }
            Assert.Equal(new[] { "n8", "n9", "n10" }, log.Since(7, 100).Select(l => l.Text));
            Assert.Empty(log.Since(10, 100));
            Assert.Equal(new[] { "n9", "n10" }, log.Since(3, 2).Select(l => l.Text));
            Assert.Equal(10, log.Since(0, 100).Count);
        }

        [Fact]
        public void TheMarkerLineNamesThePidAndTheBuildCommit()
        {
            var log = new ModuleLog(10);
            string commit = new string('c', 40);
            log.ProcessStarted(4242, new BuildStamp("hermes", commit));
            log.ProcessStarted(4243, BuildStamp.Unstamped);
            Assert.Equal("process started: pid 4242, build " + commit, log.Tail(10)[0].Text);
            Assert.Equal("process started: pid 4243, build unstamped", log.Tail(10)[1].Text);
            Assert.Equal(ModuleLogSource.Core, log.Tail(10)[0].Source);
        }

        [Fact]
        public void TheLogsOfADifferentModuleAreSeparate_AndTheSameNameIsTheSameLogOverTime()
        {
            var journal = new List<string>();
            var logs = new ModuleLogs(journal.Add, 10);
            logs.Report("desert", "Module 'desert' started as process 1.");
            logs.Report("temple", "Module 'temple' started as process 2.");
            logs.Report("desert", "Module 'desert' ended (the process exited).");
            Assert.Equal(2, logs.For("desert").Tail(10).Count);
            Assert.Single(logs.For("temple").Tail(10));
            Assert.Same(logs.For("desert"), logs.For("desert"));
        }

        [Fact]
        public void ReportWritesTheJournalExactlyAsGivenAndTagsTheLogLineCore()
        {
            var journal = new List<string>();
            var logs = new ModuleLogs(journal.Add, 10);
            logs.Report("desert", "Module 'desert' is ready.");
            Assert.Equal(new[] { "Module 'desert' is ready." }, journal);
            ModuleLogEntry line = logs.For("desert").Tail(1).Single();
            Assert.Equal(ModuleLogSource.Core, line.Source);
            Assert.Equal("Module 'desert' is ready.", line.Text);
        }

        [Fact]
        public void TheRegistryOwnsTheLogsAndSizesThemFromTheHostOptions()
        {
            var options = new ModuleHostOptions { LogLinesPerModule = 2 };
            Assert.Equal(1000, new ModuleHostOptions().LogLinesPerModule);
            var registry = new ModuleRegistry(new ModuleTokenRegistry(), new ModuleGrants(Path.Combine(Path.GetTempPath(), "no-such-grants-" + Guid.NewGuid().ToString("N"))), 1, options, _ => { });
            for (int i = 0; i < 5; i++) { registry.Logs.For("m").Append(ModuleLogSource.Out, "x" + i); }
            Assert.Equal(2, registry.Logs.For("m").Tail(10).Count);
        }
    }

    /// <summary>Real module processes (shell scripts, as the supervisor tests use) feeding the log, and core-side lines landing in it.</summary>
    public class ModuleLogFeedTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _modulesDirectory;
        private readonly List<string> _journal = new List<string>();
        private readonly List<IDisposable> _cleanup = new List<IDisposable>();

        public ModuleLogFeedTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "ml" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _modulesDirectory = Path.Combine(_directory, "modules");
            Directory.CreateDirectory(_modulesDirectory);
        }

        public void Dispose()
        {
            foreach (IDisposable item in _cleanup) { try { item.Dispose(); } catch (Exception) { } }
            try { Directory.Delete(_directory, true); } catch (Exception) { }
        }

        private void WriteModule(string name, string runBody)
        {
            string folder = Path.Combine(_modulesDirectory, name);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            string describe = "{\"name\":\"" + name + "\",\"version\":\"1.0\",\"contract_version\":" + MUD.Contracts.ContractVersion.Current + "}";
            File.WriteAllText(path, "#!/bin/bash\nif [ \"$1\" = \"--describe\" ]; then\ncat <<'JSON'\n" + describe + "\nJSON\nexit 0\nfi\n" + runBody + "\n");
            File.SetUnixFileMode(path, (UnixFileMode)0x1ED);
        }

        private ModuleSupervisor NewSupervisor(out ModuleRegistry registry)
        {
            string grantsPath = Path.Combine(_directory, "grants.yaml");
            File.WriteAllText(grantsPath, "modules: {}\n");
            File.SetUnixFileMode(grantsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var grants = new ModuleGrants(grantsPath, _journal.Add);
            grants.Reload();
            registry = new ModuleRegistry(new ModuleTokenRegistry(), grants, ContractVersion.Current, new ModuleHostOptions(), _journal.Add);
            var options = new ModuleSupervisorOptions
            {
                ModulesDirectory = _modulesDirectory,
                StartupTimeout = TimeSpan.FromSeconds(30),
                DescribeTimeout = TimeSpan.FromSeconds(10),
                TerminateGrace = TimeSpan.FromSeconds(2),
                RestartBackoff = new[] { TimeSpan.FromMilliseconds(50) },
                CrashLoopMaxCrashes = 5,
                CrashLoopWindow = TimeSpan.FromMinutes(5),
                PingTimeout = TimeSpan.FromSeconds(30),
                TickInterval = TimeSpan.FromMilliseconds(20)
            };
            var supervisor = new ModuleSupervisor(registry, options, Path.Combine(_directory, "modules.sock"), _journal.Add);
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

        private string Journal() { lock (_journal) { return string.Join("\n", _journal.ToArray()); } }

        [Fact]
        public void AProcessOutputAndErrorAndTheMarkerLandInTheLog_AndTheJournalKeepsItsPrefixedLines()
        {
            WriteModule("talker", "echo hello out\necho oops err >&2\nsleep 60");
            ModuleSupervisor supervisor = NewSupervisor(out ModuleRegistry registry);
            supervisor.Start();
            ModuleLog log = null;
            Assert.True(WaitFor(() => { log = supervisor.GetLog("talker"); return log != null && log.Tail(50).Count(l => l.Text == "hello out" || l.Text == "oops err") == 2; }));

            IReadOnlyList<ModuleLogEntry> lines = log.Tail(50);
            Assert.Equal(ModuleLogSource.Out, lines.Single(l => l.Text == "hello out").Source);
            Assert.Equal(ModuleLogSource.Err, lines.Single(l => l.Text == "oops err").Source);
            Assert.StartsWith("process started: pid ", lines.First(l => l.Text.StartsWith("process started")).Text);
            Assert.Contains(", build ", lines.First(l => l.Text.StartsWith("process started")).Text);
            Assert.Contains("[module:talker] hello out", Journal());
            Assert.Contains("[module:talker] oops err", Journal());
        }

        [Fact]
        public void TheLogSurvivesARestartWithOneMarkerPerProcess_AndCoreSideLinesAreInIt()
        {
            WriteModule("again", "echo run $$\nsleep 60");
            ModuleSupervisor supervisor = NewSupervisor(out ModuleRegistry registry);
            supervisor.Start();
            Assert.True(WaitFor(() => supervisor.GetLog("again") != null && supervisor.GetLog("again").Tail(50).Any(l => l.Text.StartsWith("run "))));
            long firstId = supervisor.GetLog("again").Tail(50).First().Id;

            supervisor.RequestRestart("again");
            Assert.True(WaitFor(() => supervisor.GetLog("again").Tail(100).Count(l => l.Text.StartsWith("process started")) >= 2, 30));

            IReadOnlyList<ModuleLogEntry> lines = supervisor.GetLog("again").Tail(100);
            Assert.Equal(firstId, lines.First().Id);   // the same log, continuous
            Assert.Equal(lines.Count, lines.Select(l => l.Id).Distinct().Count());
            Assert.Contains(lines, l => l.Source == ModuleLogSource.Core && l.Text.Contains("started as process"));
        }

        [Fact]
        public void AnUnknownModuleHasNoLog()
        {
            ModuleSupervisor supervisor = NewSupervisor(out ModuleRegistry registry);
            supervisor.Start();
            Assert.Null(supervisor.GetLog("nobody"));
        }

        [Fact]
        public void TheLifecycleLinesAboutAModuleAreInItsLogAndInTheJournal()
        {
            WriteModule("shortlived", "exit 3");
            ModuleSupervisor supervisor = NewSupervisor(out ModuleRegistry registry);
            supervisor.Start();
            Assert.True(WaitFor(() => supervisor.GetLog("shortlived") != null && supervisor.GetLog("shortlived").Tail(100).Any(l => l.Text.Contains("ended"))));
            string ended = supervisor.GetLog("shortlived").Tail(100).First(l => l.Text.Contains("ended")).Text;
            Assert.Contains("Module 'shortlived' ended", ended);
            Assert.Contains(ended, Journal());
        }

        [Fact]
        public void HandshakeRefusalsAndGrantLinesAreCapturedForTheModuleTheyAreAbout()
        {
            var tokens = new ModuleTokenRegistry();
            string grantsPath = Path.Combine(_directory, "g.yaml");
            File.WriteAllText(grantsPath, "modules:\n  desert:\n    - state\n");
            File.SetUnixFileMode(grantsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var grants = new ModuleGrants(grantsPath, _journal.Add);
            grants.Reload();
            var registry = new ModuleRegistry(tokens, grants, 1, new ModuleHostOptions(), _journal.Add);

            registry.Hello(new HelloRequest { Module = "desert", Token = "wrong", ContractVersion = 1, ModuleVersion = "1.0", Manifest = new Manifest { Name = "desert" } });
            string token = tokens.Issue("desert");
            var request = new HelloRequest { Module = "desert", Token = token, ContractVersion = 1, ModuleVersion = "1.0", Manifest = new Manifest { Name = "desert" } };
            request.Manifest.Capabilities.AddRange(new[] { "state", "timer.schedule" });
            Assert.True(registry.Hello(request).Ok);

            IReadOnlyList<ModuleLogEntry> lines = registry.Logs.For("desert").Tail(20);
            Assert.Contains(lines, l => l.Source == ModuleLogSource.Core && l.Text.Contains("handshake refused"));
            Assert.Contains(lines, l => l.Text.Contains("partial grant") && l.Text.Contains("timer.schedule"));
            Assert.Contains(lines, l => l.Text.Contains("connected as") && l.Text.Contains("granted: state"));
            Assert.Contains("partial grant", Journal());
        }
    }
}
