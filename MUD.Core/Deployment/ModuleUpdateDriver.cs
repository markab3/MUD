using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MUD.Core.Administration;
using MUD.Core.Modules;

namespace MUD.Core.Deployment
{
    /// <summary>
    /// The core half of a module update. scripts/update-run.sh builds the modules and puts the new release in place (it cannot hand a module over: it holds no
    /// credentials and does not talk to core). When it reaches the phase <c>handover</c> it waits; this driver, ticked once a second like the countdown announcer,
    /// sees that phase in update-status.json and hands the running enabled modules over with card C's machinery (<see cref="IModuleControl"/>: check and reserve,
    /// start the new build on standby, verify Ready, point the game at it, end the old process), ONE module at a time in alphabetical order, each fully finished
    /// before the next. A module that is not enabled, or enabled but not running, is only placed ("Deployed; not enabled, not started"). A failure leaves that module on
    /// its old build and the others go on. It writes <c>module-handover.json</c> (mode 600, naming the unit) after every step and <c>done: true</c> at the end; the wrapper
    /// waits for that.
    ///
    /// The operation was audited when it was started (one row naming the modules), and each hand-over writes its own entries in operations.json. Names come from the
    /// status file the wrapper writes from an argument core itself built; they are checked against ^[a-z0-9_]{1,60}$ again here. Nothing starts without a status file that
    /// names a unit of ours, in phase handover, in state running.
    /// </summary>
    public sealed class ModuleUpdateDriver
    {
        public const string NotEnabledMessage = "Deployed; not enabled, not started.";
        public const string NotRunningMessage = "Deployed; not running. It starts from the new release when it is started.";
        public const string SameBuildMessage = "Already running this build.";
        public const string UnavailableMessage = "Core could not hand this module over now.";
        public const string TimedOutMessage = "The hand-over did not finish in time. The old build keeps serving unless the switch had happened.";
        public const string NoRecordMessage = "Core has no record of this module.";
        public const string HandOverFailedMessage = "The hand-over failed.";

        private static readonly Regex Component = new Regex(@"^(module:[a-z0-9_]{1,60}|modules:[a-z0-9_]{1,60}(,[a-z0-9_]{1,60}){1,19})$", RegexOptions.CultureInvariant);

        private readonly Func<UpdateStatusFile> _status;
        private readonly IModuleControl _modules;
        private readonly string _deployRoot;
        private readonly Action<string> _log;
        private readonly Func<DateTime> _now;
        private readonly Action<TimeSpan> _sleep;
        private readonly object _gate = new object();
        private string _handled = string.Empty;       // unit of the operation this driver has taken (or finished)
        private Task _running;

        public ModuleUpdateDriver(Func<UpdateStatusFile> status, IModuleControl modules, string deployRoot, Action<string> log = null, Func<DateTime> utcNow = null, Action<TimeSpan> sleep = null)
        {
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _modules = modules ?? throw new ArgumentNullException(nameof(modules));
            _deployRoot = deployRoot;
            _log = log ?? (_ => { });
            _now = utcNow ?? (() => DateTime.UtcNow);
            _sleep = sleep ?? (t => Thread.Sleep(t));
        }

        /// <summary>How long one module's hand-over may take before it is reported as timed out (core's own start-up timeout is 30 s; the drain adds a little).</summary>
        public TimeSpan PerModuleTimeout { get; set; } = TimeSpan.FromSeconds(180);

        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>The module names of a module operation's component text; empty when it is not one or does not pass the pattern.</summary>
        public static IReadOnlyList<string> NamesOf(string component)
        {
            if (string.IsNullOrEmpty(component) || !Component.IsMatch(component)) { return new List<string>(); }
            string list = component.Substring(component.IndexOf(':') + 1);
            return list.Split(',').Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        /// <summary>One look at the status file (about once a second). Starts the hand-overs on a background task, once per operation. Returns that task or null. Never throws.</summary>
        public Task Tick()
        {
            try
            {
                if (string.IsNullOrEmpty(_deployRoot)) { return null; }
                UpdateStatusFile s = _status();
                if (s == null || s.State != "running" || s.Phase != "handover" || s.Unit.Length == 0 || !s.Unit.StartsWith(UpdateManager.UnitPrefix, StringComparison.Ordinal)) { return null; }
                IReadOnlyList<string> names = NamesOf(s.Component);
                if (names.Count == 0) { return null; }
                lock (_gate)
                {
                    if (_handled == s.Unit) { return null; }
                    _handled = s.Unit;
                    string unit = s.Unit;
                    _running = Task.Run(() => RunSafely(unit, names));
                    return _running;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Module update: the driver could not look at the status (" + ex.GetType().Name + ").");
                return null;
            }
        }

        private void RunSafely(string unit, IReadOnlyList<string> names)
        {
            try { Run(unit, names); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log("Module update: the hand-over run ended with " + ex.GetType().Name + ".");
                var failed = names.Select(n => new ModuleUpdateEntry { Name = n, State = "failed", Step = "start-new", Message = UnavailableMessage }).ToList();
                ModuleUpdateFiles.WriteHandOver(_deployRoot, unit, true, string.Empty, string.Empty, failed);
            }
        }

        /// <summary>Hands the modules over one after the other and writes the file after every step. Synchronous; the tests call it directly.</summary>
        public List<ModuleUpdateEntry> Run(string unit, IReadOnlyList<string> names)
        {
            var results = names.Select(n => new ModuleUpdateEntry { Name = n, State = "pending" }).ToList();
            ModuleUpdateFiles.WriteHandOver(_deployRoot, unit, false, string.Empty, string.Empty, results);
            foreach (ModuleUpdateEntry entry in results)
            {
                HandOverOne(unit, entry, results);
                ModuleUpdateFiles.WriteHandOver(_deployRoot, unit, false, string.Empty, string.Empty, results);
            }
            ModuleUpdateFiles.WriteHandOver(_deployRoot, unit, true, string.Empty, string.Empty, results);
            return results;
        }

        private void Publish(string unit, ModuleUpdateEntry entry, List<ModuleUpdateEntry> all)
        {
            ModuleUpdateFiles.WriteHandOver(_deployRoot, unit, false, entry.Name, entry.Step, all);
        }

        private void HandOverOne(string unit, ModuleUpdateEntry entry, List<ModuleUpdateEntry> all)
        {
            string name = entry.Name;
            IReadOnlyList<ModuleStatus> known = null;
            try { known = _modules.GetStatuses(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            ModuleStatus st = known == null ? null : known.FirstOrDefault(k => k.Name == name);
            if (known == null) { Fail(entry, "start-new", UnavailableMessage); return; }
            if (st == null) { Fail(entry, "start-new", NoRecordMessage); return; }
            if (!_modules.IsEnabled(name)) { Placed(entry, NotEnabledMessage); return; }
            if (st.State == ModuleState.Stopped || st.State == ModuleState.Failed || st.State == ModuleState.Backoff || st.State == ModuleState.Refused) { Placed(entry, NotRunningMessage); return; }

            entry.State = "running"; entry.Step = "start-new"; entry.Message = string.Empty;
            Publish(unit, entry, all);
            HandOverPlanInfo plan = _modules.PrepareHandOver(name);
            if (plan == null) { Fail(entry, "start-new", UnavailableMessage); return; }
            if (plan.Result == HandOverPlanResult.NoChange) { entry.State = "ok"; entry.Step = "stop-old"; entry.Message = SameBuildMessage; return; }
            if (plan.Result != HandOverPlanResult.Ready) { Fail(entry, "start-new", string.IsNullOrWhiteSpace(plan.Message) ? HandOverFailedMessage : plan.Message); return; }

            var before = new HashSet<string>(OperationsRecord.Read(_deployRoot).Select(o => o.Id), StringComparer.Ordinal);
            string begun;
            try { begun = _modules.BeginHandOver(name); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { begun = null; _modules.CancelHandOver(name); }
            if (begun == null) { Fail(entry, "start-new", UnavailableMessage); return; }

            DateTime give = _now() + PerModuleTimeout;
            DateTime wall = DateTime.UtcNow + PerModuleTimeout;
            while (true)
            {
                OperationEntry op = OperationsRecord.Read(_deployRoot).FirstOrDefault(o => o.Kind == "handover" && o.Component == "module:" + name && !before.Contains(o.Id));
                if (op != null)
                {
                    string step = op.Phase == "start-new" || op.Phase == "switch" || op.Phase == "stop-old" ? op.Phase : entry.Step;
                    if (step != entry.Step) { entry.Step = step; Publish(unit, entry, all); }
                    if (op.State == "ok") { entry.State = "ok"; entry.Step = "stop-old"; entry.Message = Short(op.Message); return; }
                    if (op.State == "failed" || op.State == "cancelled") { Fail(entry, step, string.IsNullOrWhiteSpace(op.Message) ? HandOverFailedMessage : op.Message); return; }
                }
                if (_now() >= give || DateTime.UtcNow >= wall) { Fail(entry, entry.Step, TimedOutMessage); return; }
                _sleep(PollInterval);
            }
        }

        private static string Short(string text) { return string.IsNullOrEmpty(text) ? string.Empty : (text.Length > 200 ? text.Substring(0, 200) : text); }

        private static void Fail(ModuleUpdateEntry entry, string step, string message) { entry.State = "failed"; entry.Step = step; entry.Message = Short(message); }

        private static void Placed(ModuleUpdateEntry entry, string message) { entry.State = "placed"; entry.Step = string.Empty; entry.Message = message; }
    }
}
