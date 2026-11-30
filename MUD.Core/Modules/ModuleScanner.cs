using System;
using System.Collections.Generic;
using System.IO;

namespace MUD.Core.Modules
{
    /// <summary>
    /// Discovering module folders and describing them (D67). One scan reads the modules directory (one folder per module, the executable
    /// inside named after the folder), runs `--describe` only for an executable that is new or whose modified time changed, and writes what
    /// it found into the module's <see cref="ModuleRecord"/>. Running modules are never touched. Owned by <see cref="ModuleSupervisor"/>;
    /// called on the supervisor thread.
    /// </summary>
    internal sealed class ModuleScanner
    {
        private readonly ModuleTable _table;
        private readonly ModuleSupervisorOptions _options;
        private readonly ModuleDescriber _describer;
        private readonly Action<string> _log;
        private readonly ModuleLogs _logs;

        public ModuleScanner(ModuleTable table, ModuleSupervisorOptions options, ModuleDescriber describer, ModuleLogs logs, Action<string> log)
        {
            _table = table;
            _options = options;
            _describer = describer;
            _log = log;
            _logs = logs;
        }

        public void Scan()
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            string[] directories = new string[0];
            if (!string.IsNullOrWhiteSpace(_options.ModulesDirectory) && Directory.Exists(_options.ModulesDirectory))
            {
                try { directories = Directory.GetDirectories(_options.ModulesDirectory); }
                catch (Exception ex) { _log("Could not read the modules directory " + _options.ModulesDirectory + ": " + ex.Message); }
                Array.Sort(directories, StringComparer.Ordinal);
            }
            else
            {
                _log("Modules directory " + (_options.ModulesDirectory ?? "(not set)") + " does not exist: no modules.");
            }

            foreach (string directory in directories)
            {
                string name = Path.GetFileName(directory);
                found.Add(name);
                string executable = Path.Combine(directory, name);
                DateTime modified;
                try { modified = File.Exists(executable) ? File.GetLastWriteTimeUtc(executable) : DateTime.MinValue; }
                catch (Exception) { modified = DateTime.MinValue; }

                ModuleRecord record;
                bool isNew;
                bool pinned;
                lock (_table.Lock)
                {
                    record = _table.GetOrAdd(name, out isNew);
                    pinned = record.PinnedFolder;
                }
                // A module handed over to a newer release runs from that release's folder; the start-up directory still holds the old build (5.3b).
                if (pinned) { continue; }
                lock (_table.Lock)
                {
                    record.Directory = directory;
                    record.ExecutablePath = executable;
                    record.FolderMissing = false;
                }

                if (modified == DateTime.MinValue)
                {
                    SetProblem(record, "the folder has no executable named '" + name + "'");
                    continue;
                }
                // The cache: --describe runs only for an executable that is new or whose modified time changed (D67).
                if (!isNew && record.ExecutableModifiedUtc == modified && (record.Description != null || record.Problem != null)) { continue; }
                record.ExecutableModifiedUtc = modified;
                DescribeInto(record);
            }

            lock (_table.Lock)
            {
                foreach (ModuleRecord record in _table.Snapshot())
                {
                    if (!found.Contains(record.Name) && !record.FolderMissing && !record.PinnedFolder)
                    {
                        record.FolderMissing = true;
                        _logs.Report(record.Name, "Module folder '" + record.Name + "' is gone from " + _options.ModulesDirectory + ". "
                            + (record.State == ModuleState.Stopped ? "It is not running." : "Its process keeps running; stop it with `modules stop " + record.Name + "`."));
                    }
                }
                _table.Scanned = true;
            }
        }

        private void SetProblem(ModuleRecord record, string problem)
        {
            lock (_table.Lock)
            {
                if (record.Problem != problem) { _logs.Report(record.Name, "Module '" + record.Name + "' cannot be started: " + problem + "."); }
                record.Problem = problem;
                record.Description = null;
            }
        }

        private void DescribeInto(ModuleRecord record)
        {
            string output, failure;
            if (!_describer.Run(record.Name, record.ExecutablePath, record.Directory, out output, out failure))
            {
                SetProblem(record, failure);
                return;
            }
            string parseProblem;
            ModuleDescription description = ModuleDescription.Parse(output, out parseProblem);
            if (description == null)
            {
                SetProblem(record, parseProblem);
                return;
            }
            if (!string.Equals(description.Name, record.Name, StringComparison.Ordinal))
            {
                SetProblem(record, "its --describe output names '" + description.Name + "' but the folder is '" + record.Name + "'");
                return;
            }
            if (description.ContractVersion != MUD.Contracts.ContractVersion.Current)
            {
                string message = "contract version mismatch: module '" + record.Name + "' reports version " + description.ContractVersion
                    + ", core speaks version " + MUD.Contracts.ContractVersion.Current + ". Strict equality is required; rebuild the module against the current contracts";
                _logs.Report(record.Name, "Module scan refused: " + message + ".");
                lock (_table.Lock) { record.Problem = message; record.Description = description; }
                return;
            }
            lock (_table.Lock)
            {
                record.Description = description;
                record.LastGoodDescription = description;
                record.Problem = null;
            }
            foreach (string warning in description.MetadataWarnings) { _logs.Report(record.Name, "Module '" + record.Name + "': " + warning); }
            _logs.Report(record.Name, "Module '" + record.Name + "' (version " + description.Version + ", " + (description.Required ? "required" : "not required") + ") found at " + record.ExecutablePath + ".");
        }
    }
}
