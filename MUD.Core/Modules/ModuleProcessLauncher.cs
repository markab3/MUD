using System;
using System.Diagnostics;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Starting and ending module processes, and the stale-process check before every start (D68). It knows how a module process is built
    /// (clean environment, per-spawn token D17, name and socket in the environment, output re-logged with a [module:name] prefix) and how it
    /// is ended (terminate signal, grace period, kill). It decides nothing about when: the lifecycle and the overlap call it. Owned by
    /// <see cref="ModuleSupervisor"/>.
    /// </summary>
    internal sealed class ModuleProcessLauncher
    {
        private readonly ModuleTable _table;
        private readonly ModuleRegistry _registry;
        private readonly ModuleSupervisorOptions _options;
        private readonly string _modulesSocketPath;
        private readonly Action<string> _log;

        public ModuleProcessLauncher(ModuleTable table, ModuleRegistry registry, ModuleSupervisorOptions options, string modulesSocketPath, Action<string> log)
        {
            _table = table;
            _registry = registry;
            _options = options;
            _modulesSocketPath = modulesSocketPath;
            _log = log;
        }

        /// <summary>
        /// The stale-process check (D68), a new token (D17) and the spawn. <paramref name="keepProcessId"/> is the running instance an
        /// overlapping restart is replacing: the check leaves it alone (0 for a plain start). <paramref name="tail"/>, when given, keeps the
        /// last lines the process printed. Throws when the process cannot be started.
        /// </summary>
        public ModuleProcess Launch(string name, string executablePath, string directory, ModuleDescription description, int keepProcessId, OutputTail tail)
        {
            try
            {
                int stale = StaleModuleProcesses.Terminate(executablePath, _options.TerminateGrace, _log, keepProcessId);
                if (stale > 0) { _registry.Logs.Report(name, "Ended " + stale + " stale process(es) of module '" + name + "' before starting it."); }
            }
            catch (Exception ex)
            {
                _registry.Logs.Report(name, "The stale-process check for module '" + name + "' failed: " + ex.Message);
            }

            string token = _registry.Tokens.Issue(name);
            var startInfo = new ProcessStartInfo(executablePath)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (string argument in description.Arguments) { startInfo.ArgumentList.Add(argument); }
            ModuleProcessSupport.ApplyCleanEnvironment(startInfo);
            startInfo.Environment["MUD_MODULE_NAME"] = name;
            startInfo.Environment["MUD_MODULE_TOKEN"] = token;
            startInfo.Environment["MUD_CORE_SOCKET"] = _modulesSocketPath;

            Process process = Process.Start(startInfo);
            // Module logs: the child's standard output and error are re-logged by core with a [module:name] prefix (the systemd journal) and kept in the
            // module's ModuleLog (shown on the website Modules page). Flagged for the owner in the pull request.
            ModuleLog moduleLog = _registry.Logs.For(name);
            moduleLog.ProcessStarted(process.Id, description.Build);
            process.OutputDataReceived += (s, e) => Output(name, moduleLog, ModuleLogSource.Out, e.Data, tail);
            process.ErrorDataReceived += (s, e) => Output(name, moduleLog, ModuleLogSource.Err, e.Data, tail);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try { process.StandardInput.Close(); } catch (Exception) { }
            return new ModuleProcess(process);
        }

        private void Output(string name, ModuleLog moduleLog, ModuleLogSource source, string line, OutputTail tail)
        {
            if (line == null) { return; }
            _log("[module:" + name + "] " + line);
            moduleLog.Append(source, line);
            if (tail != null) { tail.Add(line); }
        }

        /// <summary>Terminates the record's process (terminate signal, grace, kill) and forgets its token.</summary>
        public void End(ModuleRecord record)
        {
            ModuleProcess process;
            lock (_table.Lock) { process = record.Process; }
            if (process != null)
            {
                int processId = process.Id;
                try
                {
                    if (!ModuleProcessSupport.TerminateProcess(processId, _options.TerminateGrace))
                    {
                        _registry.Logs.Report(record.Name, "WARNING: module '" + record.Name + "' (process " + processId + ") is still running after the kill signal.");
                    }
                }
                catch (Exception ex) { _registry.Logs.Report(record.Name, "Could not end module '" + record.Name + "': " + ex.Message); }
                process.Release();
            }
            lock (_table.Lock)
            {
                record.Process = null;
                record.ConnectionId = null;
                _registry.Tokens.Revoke(record.Name);
            }
        }

        /// <summary>Ends a process that is no longer the record's: terminate signal, grace, kill. Does not touch the record or the token.</summary>
        public void EndDetached(string name, ModuleProcess process)
        {
            if (process == null) { return; }
            int processId = process.Id;
            try
            {
                if (!ModuleProcessSupport.TerminateProcess(processId, _options.TerminateGrace))
                {
                    _registry.Logs.Report(name, "WARNING: module '" + name + "' (process " + processId + ") is still running after the kill signal.");
                }
            }
            catch (Exception ex) { _registry.Logs.Report(name, "Could not end module '" + name + "' (process " + processId + "): " + ex.Message); }
            process.Release();
        }
    }
}
