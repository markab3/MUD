using System;
using System.Diagnostics;

namespace MUD.Core.Modules
{
    /// <summary>
    /// One operating-system process core started for a module. It remembers the process id from the moment it was started
    /// (a disposed <see cref="Process"/> can no longer say it) and answers whether the process is over.
    /// </summary>
    internal sealed class ModuleProcess
    {
        private readonly Process _process;

        public ModuleProcess(Process process)
        {
            _process = process;
            Id = process.Id;
        }

        public int Id { get; }

        /// <summary>True when the process ended (also when it can no longer be asked).</summary>
        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; } catch (Exception) { return true; }
            }
        }

        public string ExitDescription()
        {
            try { return "exit code " + _process.ExitCode; } catch (Exception) { return "exit code unknown"; }
        }

        /// <summary>Kills the process and its children at once. Errors are ignored: it may already be gone.</summary>
        public void Kill()
        {
            try { _process.Kill(true); } catch (Exception) { }
        }

        /// <summary>After the process was ended: lets its output readers finish and frees the handle.</summary>
        public void Release()
        {
            try { _process.WaitForExit(2000); } catch (Exception) { }
            try { _process.Dispose(); } catch (Exception) { }
        }
    }
}
