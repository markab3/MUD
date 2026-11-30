using System;
using System.Collections.Generic;

namespace MUD.Core.Modules
{
    /// <summary>
    /// What happens to a module that ended without an admin asking (MODULES section 3): it is restarted after a growing wait
    /// (<see cref="ModuleSupervisorOptions.RestartBackoff"/>), or marked Failed once it has crashed
    /// <see cref="ModuleSupervisorOptions.CrashLoopMaxCrashes"/> times inside <see cref="ModuleSupervisorOptions.CrashLoopWindow"/>.
    /// This is the start limit; the policy decides, the lifecycle acts and logs.
    /// </summary>
    internal sealed class RestartPolicy
    {
        /// <summary>The answer: Failed, or a restart after <see cref="Delay"/>. <see cref="Crashes"/> is the crash count inside the window.</summary>
        public sealed class Decision
        {
            public bool Failed;
            public int Crashes;
            public TimeSpan Delay;
        }

        private readonly ModuleSupervisorOptions _options;

        public RestartPolicy(ModuleSupervisorOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>Notes the crash in the history and decides what follows.</summary>
        public Decision OnCrash(CrashHistory history, DateTime now)
        {
            history.Add(now, _options.CrashLoopWindow);
            if (history.Count >= _options.CrashLoopMaxCrashes) { return new Decision { Failed = true, Crashes = history.Count }; }
            IReadOnlyList<TimeSpan> steps = _options.RestartBackoff;
            TimeSpan delay = steps.Count == 0 ? TimeSpan.Zero : steps[Math.Min(history.Count - 1, steps.Count - 1)];
            return new Decision { Crashes = history.Count, Delay = delay };
        }
    }
}
