using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MUD.Contracts;
using MUD.Core.Deployment;

namespace MUD.Core.Modules
{
    /// <summary>What <see cref="ModuleSupervisor.PrepareHandOver"/> found.</summary>
    public enum HandOverPlanResult
    {
        /// <summary>The new build is valid and a hand-over is reserved for this module; BeginHandOver starts it, CancelHandOver gives it up.</summary>
        Ready,
        /// <summary>The running build is the new build: nothing to do.</summary>
        NoChange,
        NotFound,
        Refused,
        Unavailable
    }

    /// <summary>The answer of the hand-over pre-check: the reservation, or a fixed message saying why there is none.</summary>
    public sealed class HandOverPlanInfo
    {
        public HandOverPlanResult Result;
        public string Message = string.Empty;
        public string OldVersion = string.Empty;
        public string NewVersion = string.Empty;
    }

    public sealed partial class ModuleSupervisor
    {
        public const string HandOverNotConfiguredMessage = "Module hand-over is not configured on this host.";
        public const string HandOverNoGameThreadMessage = "Module hand-over needs the running game; it is not available now.";
        public const string HandOverBusyMessage = "A module hand-over is already in progress. Wait for it to finish.";
        public const string HandOverNoCurrentMessage = "There is no current release to hand the module over to.";
        public const string HandOverNoFolderMessage = "The current release has no build of this module (build only: nothing is running from it).";
        public const string HandOverNotExecutableMessage = "The new build of this module has no executable file.";
        public const string HandOverDescribeFailedMessage = "The new build of this module could not be described.";
        public const string HandOverNameMismatchMessage = "The new build of this module reports a different name.";
        public const string HandOverContractMessage = "The new build of this module speaks a different contract version.";
        public const string HandOverSameVersionMessage = "That is already the running version; nothing to hand over.";
        public const string HandOverNotRunningMessage = "The module is not running, so there is nothing to hand over. It starts from the current release at the next core start (if it is enabled) or when an admin starts it.";
        public const string HandOverBuildOnlyMessage = "The module is not enabled and not running: build only. Nothing runs, so there is nothing to hand over.";
        public const string HandOverNotReadyMessage = "The module is not Ready yet; wait until it is, then try again.";

        // How long a reservation made by PrepareHandOver waits for BeginHandOver (the audit row is written in between) before it is dropped.
        private static readonly TimeSpan HandOverReservationLife = TimeSpan.FromSeconds(60);
        private static readonly Regex HandOverName = new Regex("^[a-z0-9_]{1,60}$", RegexOptions.CultureInvariant);

        private sealed class HandOverPlan
        {
            public string NewDirectory;
            public string NewExecutable;
            public string NewRelease;
            public ModuleDescription NewDescription;
            public string OldVersion;
            public string NewVersion;
            public string OldCommit;
            public string NewCommit;
            public int OldProcessId;
            public DateTime ReservedUtc;
            public bool Begun;
        }

        /// <summary>The last lines a hand-over candidate printed, kept for the failure report.</summary>
        private sealed class OutputTail
        {
            private readonly object _gate = new object();
            private readonly Queue<string> _lines = new Queue<string>();
            private const int MaxLines = 12;
            private const int MaxLineLength = 160;

            public void Add(string line)
            {
                if (line == null) { return; }
                string clean = ReleaseManifest.Clean(line, MaxLineLength);
                lock (_gate)
                {
                    _lines.Enqueue(clean);
                    while (_lines.Count > MaxLines) { _lines.Dequeue(); }
                }
            }

            public string Text()
            {
                lock (_gate) { return string.Join(" | ", _lines.Where(l => l.Length > 0)); }
            }
        }

        private string _handOverActive;   // the module of the hand-over in progress (one at a time); guarded by _lock

        /// <summary>
        /// Runs the checks of the hand-over's rule (a), on the supervisor thread (it runs the new build's `--describe`), and reserves the one hand-over slot.
        /// Blocks the calling thread (the admin handler thread, never the game thread) until the supervisor has answered. Null when the supervisor is not running.
        /// </summary>
        public HandOverPlanInfo PrepareHandOver(string name)
        {
            if (_thread == null) { return null; }
            var done = new TaskCompletionSource<HandOverPlanInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            Enqueue(() => { try { done.TrySetResult(PrepareOnSupervisor(name)); } catch (Exception ex) { _log("Hand-over check of '" + name + "' failed: " + ex.GetType().Name); done.TrySetResult(Plan(HandOverPlanResult.Refused, HandOverDescribeFailedMessage)); } });
            if (!done.Task.Wait(_options.DescribeTimeout + TimeSpan.FromSeconds(20))) { return Plan(HandOverPlanResult.Unavailable, HandOverBusyMessage); }
            return done.Task.Result;
        }

        /// <summary>Queues the hand-over the pre-check reserved (the caller has written the audit row first). Null when there is no reservation or the supervisor is not running.</summary>
        public string BeginHandOver(string name)
        {
            lock (_lock)
            {
                Record record;
                if (_thread == null || string.IsNullOrEmpty(name) || !_records.TryGetValue(name, out record) || record.Plan == null || record.Plan.Begun) { return null; }
                record.Plan.Begun = true;
            }
            Enqueue(() => { StartHandOver(name); });
            return "Hand-over of '" + name + "' requested.";
        }

        /// <summary>Gives up a reservation that was not begun (the audit row could not be written).</summary>
        public void CancelHandOver(string name)
        {
            lock (_lock)
            {
                Record record;
                if (string.IsNullOrEmpty(name) || !_records.TryGetValue(name, out record) || record.Plan == null || record.Plan.Begun) { return; }
                ReleaseHandOver(record);
            }
        }

        private static HandOverPlanInfo Plan(HandOverPlanResult result, string message) { return new HandOverPlanInfo { Result = result, Message = message }; }

        private void ReleaseHandOver(Record record)
        {
            lock (_lock)
            {
                record.Plan = null;
                if (string.Equals(_handOverActive, record.Name, StringComparison.Ordinal)) { _handOverActive = null; }
            }
        }

        /// <summary>Rule (a): validate the new folder, refuse what cannot be handed over, and reserve the slot. Supervisor thread.</summary>
        private HandOverPlanInfo PrepareOnSupervisor(string name)
        {
            if (string.IsNullOrEmpty(_options.DeployRoot)) { return Plan(HandOverPlanResult.Refused, HandOverNotConfiguredMessage); }
            if (GameThreadRunner == null) { return Plan(HandOverPlanResult.Refused, HandOverNoGameThreadMessage); }
            if (string.IsNullOrEmpty(name) || !HandOverName.IsMatch(name)) { return Plan(HandOverPlanResult.NotFound, "No module with that name is known to core."); }

            Record record;
            ModuleState state;
            string oldExecutable;
            ModuleDescription oldDescription;
            int oldProcessId;
            bool enabled;
            lock (_lock)
            {
                if (!_records.TryGetValue(name, out record)) { return Plan(HandOverPlanResult.NotFound, "No module with that name is known to core."); }
                if (_handOverActive != null || record.Plan != null || record.Handover != null) { return Plan(HandOverPlanResult.Refused, HandOverBusyMessage); }
                state = record.State;
                oldExecutable = record.ExecutablePath;
                oldDescription = record.Description;
                oldProcessId = record.ProcessId;
                enabled = _options.EnabledModules == null || _options.EnabledModules.Contains(name, StringComparer.Ordinal);
            }

            // Only a running module is handed over. Anything else is "build only": the build exists in the release, nothing runs from it yet.
            if (state == ModuleState.Starting || state == ModuleState.Connected) { return Plan(HandOverPlanResult.Refused, HandOverNotReadyMessage); }
            if (state == ModuleState.Stopping) { return Plan(HandOverPlanResult.Refused, "The module is stopping; try again when it has stopped."); }
            if (state != ModuleState.Ready || record.Process == null || oldDescription == null)
            {
                return Plan(HandOverPlanResult.Refused, enabled ? HandOverNotRunningMessage : HandOverBuildOnlyMessage);
            }

            string release = ReleaseManifest.CurrentReleaseFolder(_options.DeployRoot);
            if (release == null) { return Plan(HandOverPlanResult.Refused, HandOverNoCurrentMessage); }
            string newDirectory = Path.Combine(release, "modules", name);
            string newExecutable = Path.Combine(newDirectory, name);
            if (!Directory.Exists(newDirectory)) { return Plan(HandOverPlanResult.Refused, HandOverNoFolderMessage); }
            if (!IsExecutableFile(newExecutable)) { return Plan(HandOverPlanResult.Refused, HandOverNotExecutableMessage); }

            var probe = new Record { Name = name, Directory = newDirectory, ExecutablePath = newExecutable };
            string output, failure;
            if (!RunDescribe(probe, out output, out failure))
            {
                _log("Hand-over of module '" + name + "': the new build could not be described: " + failure + ".");
                return Plan(HandOverPlanResult.Refused, HandOverDescribeFailedMessage);
            }
            string parseProblem;
            ModuleDescription description = ModuleDescription.Parse(output, out parseProblem);
            if (description == null)
            {
                _log("Hand-over of module '" + name + "': the new build's --describe was not understood: " + parseProblem + ".");
                return Plan(HandOverPlanResult.Refused, HandOverDescribeFailedMessage);
            }
            if (!string.Equals(description.Name, name, StringComparison.Ordinal)) { return Plan(HandOverPlanResult.Refused, HandOverNameMismatchMessage); }
            if (description.ContractVersion != ContractVersion.Current) { return Plan(HandOverPlanResult.Refused, HandOverContractMessage); }

            string newRelease = Path.GetFileName(release.TrimEnd('/', '\\'));
            string oldRelease = RunningRecord.ReleaseOf(oldExecutable);
            string oldCommit, newCommit;
            if (IsSameBuild(oldRelease, newRelease, name, oldDescription.Build, description.Build, out oldCommit, out newCommit))
            {
                return Plan(HandOverPlanResult.NoChange, HandOverSameVersionMessage);
            }

            lock (_lock)
            {
                // The world may have moved while the describe ran.
                if (_handOverActive != null || record.Plan != null || record.Handover != null) { return Plan(HandOverPlanResult.Refused, HandOverBusyMessage); }
                if (record.State != ModuleState.Ready || record.ProcessId != oldProcessId) { return Plan(HandOverPlanResult.Refused, HandOverNotReadyMessage); }
                record.Plan = new HandOverPlan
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
                _handOverActive = name;
                return new HandOverPlanInfo { Result = HandOverPlanResult.Ready, OldVersion = record.Plan.OldVersion, NewVersion = record.Plan.NewVersion };
            }
        }

        /// <summary>True when the module is in ModuleHost:EnabledModules; with no list every module found is enabled.</summary>
        public bool IsEnabled(string name)
        {
            return _options.EnabledModules == null || _options.EnabledModules.Contains(name, StringComparer.Ordinal);
        }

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

        /// <summary>Phase 1, start-new (rule b): start the candidate from the new folder in standby. Supervisor thread.</summary>
        private void StartHandOver(string name)
        {
            Record record;
            HandOverPlan plan;
            lock (_lock)
            {
                if (!_records.TryGetValue(name, out record)) { return; }
                plan = record.Plan;
            }
            if (plan == null) { return; }

            string operation = OperationsWriter.Begin(_options.DeployRoot, "module:" + name, "handover", "start-new", plan.OldCommit, plan.NewCommit,
                "starting the new build next to the running one (" + plan.OldVersion + " -> " + plan.NewVersion + ")", _utcNow);
            string refusal = null;
            lock (_lock)
            {
                if (record.State != ModuleState.Ready || record.Process == null || record.ProcessId != plan.OldProcessId || record.Handover != null) { refusal = "the running instance changed before the hand-over could start"; }
                else
                {
                    record.Handover = new Handover
                    {
                        StartedUtc = _utcNow(),
                        IsHandOver = true,
                        Directory = plan.NewDirectory,
                        ExecutablePath = plan.NewExecutable,
                        Description = plan.NewDescription,
                        OperationId = operation,
                        Tail = new OutputTail()
                    };
                    record.Detail = "hand-over in progress";
                    _registry.ExpectHandover(name, true);
                }
            }
            if (refusal != null)
            {
                ReleaseHandOver(record);
                OperationsWriter.Update(_options.DeployRoot, operation, null, "failed", refusal, null, _utcNow);
                _log("Module '" + name + "' hand-over not started: " + refusal + ".");
                return;
            }
            _log("Module '" + name + "' hand-over: starting " + plan.NewVersion + " from " + plan.NewDirectory + " (running: " + plan.OldVersion + ").");
            SpawnHandover(record);
        }

        /// <summary>
        /// Phases 2 and 3 (rules c, d): the candidate is Ready. Point the game at it on the game thread, then end the old instance. Supervisor thread.
        /// A failure before the switch leaves the old instance serving.
        /// </summary>
        private void CompleteHandOver(Record record, Handover handover)
        {
            string name = record.Name;
            HandOverPlan plan;
            lock (_lock) { plan = record.Plan; }
            RecordOperation(handover.OperationId, "switch", "running", "the new build is Ready; pointing the game at it");

            ModuleConnection fresh = _registry.Find(handover.ConnectionId);
            ModuleConnection previous = null;
            Func<ModuleConnection, bool> switchRouting = candidate =>
            {
                // On the game thread: no event is being dispatched. One registry step makes the candidate the module's routing entry.
                lock (_lock)
                {
                    if (record.Handover != handover || record.Process == null || HasExited(record.Process)) { return false; }
                }
                ModuleConnection old;
                if (!_registry.SwitchTo(candidate, out old)) { return false; }
                previous = old;
                return true;
            };

            bool switched;
            Func<Func<bool>, bool> run = GameThreadRunner;
            try { switched = run != null && fresh != null && run(() => switchRouting(fresh)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log("Module '" + name + "' hand-over: the switch failed (" + ex.GetType().Name + ")."); switched = false; }
            if (!switched)
            {
                FailHandover(record, "the game could not be pointed at the new instance (the game thread did not run the switch, or the new connection was gone)");
                return;
            }

            // The game now routes to the new instance. Make the supervisor's record say so before anything else can look at it.
            Process oldProcess;
            int oldProcessId;
            lock (_lock)
            {
                oldProcess = record.Process;
                oldProcessId = record.ProcessId;
                record.Process = handover.Process;
                record.ProcessId = handover.ProcessId;
                record.ConnectionId = handover.ConnectionId;
                record.StartedUtc = handover.StartedUtc;
                record.ConnectionLost = false;
                record.Directory = handover.Directory;
                record.ExecutablePath = handover.ExecutablePath;
                record.Description = handover.Description;
                record.LastGoodDescription = handover.Description;
                record.Problem = null;
                record.FolderMissing = false;
                record.PinnedFolder = true;
                try { record.ExecutableModifiedUtc = File.GetLastWriteTimeUtc(handover.ExecutablePath); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                record.Detail = "";
                record.Handover = null;
            }
            _registry.EndHandover(name);
            _log("Module '" + name + "' hand-over: process " + handover.ProcessId + " is Ready and now receives the module's events; the old process " + oldProcessId + " gets " + _options.HandOverDrain.TotalMilliseconds + " ms to answer what it was given, then ends.");
            Action<string, string, MUD.Contracts.BuildStamp> hook = ModuleBecameReady;
            if (hook != null)
            {
                try { hook(name, handover.ExecutablePath, handover.Description.Build); }
                catch (Exception ex) { _log("Could not record the running module '" + name + "': " + ex.GetType().Name); }
            }

            RecordOperation(handover.OperationId, "stop-old", "running", "pointed at the new build; ending the old process " + oldProcessId);
            // In-flight work of the old instance: Before deliveries it was already given are answered through its still-open connection
            // (a verdict is accepted from any open connection; one that arrives after the chain deadline counts as a miss, D16/D60). The drain is
            // longer than that deadline. Deliveries queued to it before the switch are still written to its stream; nothing is queued to it after.
            DateTime drainEnds = _utcNow() + _options.HandOverDrain;
            while (_utcNow() < drainEnds && !_stopRequested) { Thread.Sleep(10); }
            EndDetached(name, oldProcess, oldProcessId);
            if (previous != null) { _registry.Disconnect(previous, "replaced by a hand-over"); }
            lock (_lock) { record.Plan = null; if (string.Equals(_handOverActive, name, StringComparison.Ordinal)) { _handOverActive = null; } }
            RecordOperation(handover.OperationId, "stop-old", "ok", "handed over " + (plan == null ? "" : plan.OldVersion + " -> " + plan.NewVersion), plan == null ? null : plan.NewCommit);
            _log("Module '" + name + "' handed over" + (plan == null ? "" : " (" + plan.OldVersion + " -> " + plan.NewVersion + ")") + ".");
        }

        /// <summary>Set by the host: runs work on the game thread and waits (World.TryRunOnGameThread). True only when it ran and returned true. Without it there is no hand-over.</summary>
        public Func<Func<bool>, bool> GameThreadRunner { get; set; }

        private bool IsHandOverOf(Record record)
        {
            lock (_lock) { return record.Handover != null && record.Handover.IsHandOver; }
        }

        private void RecordOperation(string id, string phase, string state, string message, string toCommit = null)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(_options.DeployRoot)) { return; }
            OperationsWriter.Update(_options.DeployRoot, id, phase, state, message, toCommit, _utcNow);
        }

        private static string TailSuffix(Handover handover)
        {
            if (handover == null || handover.Tail == null) { return string.Empty; }
            string text = handover.Tail.Text();
            return text.Length == 0 ? " (the new process printed nothing)" : " (its last output: " + text + ")";
        }

        /// <summary>Drops a reservation nobody began (the request thread died between the check and the audit row).</summary>
        private void ExpireHandOverReservations()
        {
            lock (_lock)
            {
                DateTime now = _utcNow();
                foreach (Record record in _records.Values)
                {
                    if (record.Plan != null && !record.Plan.Begun && now - record.Plan.ReservedUtc > HandOverReservationLife)
                    {
                        _log("Module '" + record.Name + "' hand-over reservation expired unused.");
                        ReleaseHandOver(record);
                    }
                }
            }
        }
    }
}
