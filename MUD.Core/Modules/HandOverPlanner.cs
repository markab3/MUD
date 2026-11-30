using System;
using System.IO;
using System.Text.RegularExpressions;
using MUD.Contracts;
using MUD.Core.Deployment;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The pre-check of a hand-over (MODULES 5.3b rule a): validates the current release's build of a module, refuses what cannot be handed
    /// over with a fixed message, and reserves the one slot (<see cref="HandOverReservations"/>). It runs the new build's `--describe`, so it
    /// runs on the supervisor thread. Owned by <see cref="ModuleSupervisor"/>.
    /// </summary>
    internal sealed class HandOverPlanner
    {
        public const string NotConfiguredMessage = "Module hand-over is not configured on this host.";
        public const string NoGameThreadMessage = "Module hand-over needs the running game; it is not available now.";
        public const string BusyMessage = "A module hand-over is already in progress. Wait for it to finish.";
        public const string NoCurrentMessage = "There is no current release to hand the module over to.";
        public const string NoFolderMessage = "The current release has no build of this module (build only: nothing is running from it).";
        public const string NotExecutableMessage = "The new build of this module has no executable file.";
        public const string DescribeFailedMessage = "The new build of this module could not be described.";
        public const string NameMismatchMessage = "The new build of this module reports a different name.";
        public const string ContractMessage = "The new build of this module speaks a different contract version.";
        public const string SameVersionMessage = "That is already the running version; nothing to hand over.";
        public const string NotRunningMessage = "The module is not running, so there is nothing to hand over. It starts from the current release at the next core start (if it is enabled) or when an admin starts it.";
        public const string BuildOnlyMessage = "The module is not enabled and not running: build only. Nothing runs, so there is nothing to hand over.";
        public const string NotReadyMessage = "The module is not Ready yet; wait until it is, then try again.";

        private static readonly Regex ModuleName = new Regex("^[a-z0-9_]{1,60}$", RegexOptions.CultureInvariant);

        private readonly ModuleTable _table;
        private readonly ModuleSupervisorOptions _options;
        private readonly ModuleDescriber _describer;
        private readonly HandOverReservations _reservations;
        private readonly GameThreadBridge _gameThread;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<string> _log;
        private readonly ModuleLogs _logs;

        public HandOverPlanner(ModuleTable table, ModuleSupervisorOptions options, ModuleDescriber describer, HandOverReservations reservations,
            GameThreadBridge gameThread, Func<DateTime> utcNow, ModuleLogs logs, Action<string> log)
        {
            _table = table;
            _options = options;
            _describer = describer;
            _reservations = reservations;
            _gameThread = gameThread;
            _utcNow = utcNow;
            _log = log;
            _logs = logs;
        }

        /// <summary>Rule (a): validate the new folder, refuse what cannot be handed over, and reserve the slot. Supervisor thread.</summary>
        public HandOverPlanInfo Prepare(string name)
        {
            if (string.IsNullOrEmpty(_options.DeployRoot)) { return Info(HandOverPlanResult.Refused, NotConfiguredMessage); }
            if (_gameThread.Runner == null) { return Info(HandOverPlanResult.Refused, NoGameThreadMessage); }
            if (string.IsNullOrEmpty(name) || !ModuleName.IsMatch(name)) { return Info(HandOverPlanResult.NotFound, "No module with that name is known to core."); }

            ModuleRecord record;
            ModuleState state;
            string oldExecutable;
            ModuleDescription oldDescription;
            int oldProcessId;
            bool enabled;
            lock (_table.Lock)
            {
                if (!_table.TryGet(name, out record)) { return Info(HandOverPlanResult.NotFound, "No module with that name is known to core."); }
                if (_reservations.IsBusy(record)) { return Info(HandOverPlanResult.Refused, BusyMessage); }
                state = record.State;
                oldExecutable = record.ExecutablePath;
                oldDescription = record.Description;
                oldProcessId = record.ProcessId;
                enabled = _options.IsEnabled(name);
            }

            // Only a running module is handed over. Anything else is "build only": the build exists in the release, nothing runs from it yet.
            if (state == ModuleState.Starting || state == ModuleState.Connected) { return Info(HandOverPlanResult.Refused, NotReadyMessage); }
            if (state == ModuleState.Stopping) { return Info(HandOverPlanResult.Refused, "The module is stopping; try again when it has stopped."); }
            if (state != ModuleState.Ready || record.Process == null || oldDescription == null)
            {
                return Info(HandOverPlanResult.Refused, enabled ? NotRunningMessage : BuildOnlyMessage);
            }

            string release = ReleaseManifest.CurrentReleaseFolder(_options.DeployRoot);
            if (release == null) { return Info(HandOverPlanResult.Refused, NoCurrentMessage); }
            string newDirectory = Path.Combine(release, "modules", name);
            string newExecutable = Path.Combine(newDirectory, name);
            if (!Directory.Exists(newDirectory)) { return Info(HandOverPlanResult.Refused, NoFolderMessage); }
            if (!IsExecutableFile(newExecutable)) { return Info(HandOverPlanResult.Refused, NotExecutableMessage); }

            string output, failure;
            if (!_describer.Run(name, newExecutable, newDirectory, out output, out failure))
            {
                _logs.Report(name, "Hand-over of module '" + name + "': the new build could not be described: " + failure + ".");
                return Info(HandOverPlanResult.Refused, DescribeFailedMessage);
            }
            string parseProblem;
            ModuleDescription description = ModuleDescription.Parse(output, out parseProblem);
            if (description == null)
            {
                _logs.Report(name, "Hand-over of module '" + name + "': the new build's --describe was not understood: " + parseProblem + ".");
                return Info(HandOverPlanResult.Refused, DescribeFailedMessage);
            }
            if (!string.Equals(description.Name, name, StringComparison.Ordinal)) { return Info(HandOverPlanResult.Refused, NameMismatchMessage); }
            if (description.ContractVersion != ContractVersion.Current) { return Info(HandOverPlanResult.Refused, ContractMessage); }

            string newRelease = Path.GetFileName(release.TrimEnd('/', '\\'));
            string oldRelease = RunningRecord.ReleaseOf(oldExecutable);
            string oldCommit, newCommit;
            if (IsSameBuild(oldRelease, newRelease, name, oldDescription.Build, description.Build, out oldCommit, out newCommit))
            {
                return Info(HandOverPlanResult.NoChange, SameVersionMessage);
            }

            lock (_table.Lock)
            {
                // The world may have moved while the describe ran.
                if (_reservations.IsBusy(record)) { return Info(HandOverPlanResult.Refused, BusyMessage); }
                if (record.State != ModuleState.Ready || record.ProcessId != oldProcessId) { return Info(HandOverPlanResult.Refused, NotReadyMessage); }
                var plan = new HandOverPlan
                {
                    NewDirectory = newDirectory,
                    NewExecutable = newExecutable,
                    NewRelease = newRelease,
                    NewDescription = description,
                    OldVersion = oldDescription.Version ?? string.Empty,
                    NewVersion = description.Version ?? string.Empty,
                    OldCommit = oldCommit,
                    NewCommit = newCommit,
                    OldProcessId = oldProcessId,
                    ReservedUtc = _utcNow()
                };
                _reservations.Reserve(record, plan);
                return new HandOverPlanInfo { Result = HandOverPlanResult.Ready, OldVersion = plan.OldVersion, NewVersion = plan.NewVersion };
            }
        }

        private static HandOverPlanInfo Info(HandOverPlanResult result, string message) { return new HandOverPlanInfo(result, message); }

        private static bool IsExecutableFile(string path)
        {
            try
            {
                if (!File.Exists(path)) { return false; }
                if (OperatingSystem.IsWindows()) { return true; }
                return (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException) { return false; }
        }

        /// <summary>
        /// The commit of the running build and of the new build (for the operations record) and whether they are the same build: the same release
        /// folder, an equal source tree in the two manifests, or an equal commit in the two modules' own build stamps / manifests.
        /// </summary>
        private bool IsSameBuild(string oldRelease, string newRelease, string name, BuildStamp oldStamp, BuildStamp newStamp, out string oldCommit, out string newCommit)
        {
            ManifestEntry oldEntry = ManifestEntryOf(oldRelease, name);
            ManifestEntry newEntry = ManifestEntryOf(newRelease, name);
            oldCommit = oldStamp != null && oldStamp.IsStamped ? oldStamp.Commit : (oldEntry == null ? string.Empty : oldEntry.Commit);
            newCommit = newStamp != null && newStamp.IsStamped ? newStamp.Commit : (newEntry == null ? string.Empty : newEntry.Commit);
            if (oldRelease.Length > 0 && string.Equals(oldRelease, newRelease, StringComparison.Ordinal)) { return true; }
            if (oldEntry != null && newEntry != null && oldEntry.SourceTree.Length > 0 && string.Equals(oldEntry.SourceTree, newEntry.SourceTree, StringComparison.Ordinal)) { return true; }
            if (oldStamp != null && newStamp != null && oldStamp.IsStamped && newStamp.IsStamped && string.Equals(oldStamp.Commit, newStamp.Commit, StringComparison.Ordinal)) { return true; }
            if (oldEntry != null && newEntry != null && !oldEntry.Legacy && !newEntry.Legacy && oldEntry.Commit.Length > 0 && string.Equals(oldEntry.Commit, newEntry.Commit, StringComparison.Ordinal)) { return true; }
            return false;
        }

        private ManifestEntry ManifestEntryOf(string release, string name)
        {
            if (string.IsNullOrEmpty(release)) { return null; }
            ReleaseManifest manifest = ReleaseManifest.ReadRelease(_options.DeployRoot, release);
            ManifestEntry entry;
            return manifest != null && manifest.Modules.TryGetValue(name, out entry) ? entry : null;
        }
    }
}
