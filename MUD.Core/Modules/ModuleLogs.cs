using System;
using System.Collections.Concurrent;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The module logs of this core run, one <see cref="ModuleLog"/> per module name, created on first use. Owned by the <see cref="ModuleRegistry"/>
    /// (the supervisor reaches it through the registry). <see cref="Report"/> is how core says something about a module: the line goes to core's own
    /// log (the journal) exactly as before and into that module's log.
    /// </summary>
    public sealed class ModuleLogs
    {
        private readonly ConcurrentDictionary<string, ModuleLog> _byName = new ConcurrentDictionary<string, ModuleLog>(StringComparer.Ordinal);
        private readonly Action<string> _journal;
        private readonly int _linesPerModule;

        public ModuleLogs(Action<string> journal, int linesPerModule)
        {
            _journal = journal ?? throw new ArgumentNullException(nameof(journal));
            _linesPerModule = linesPerModule;
        }

        /// <summary>The log of the module with this name (an empty one when nothing was reported yet).</summary>
        public ModuleLog For(string module)
        {
            return _byName.GetOrAdd(module, _ => new ModuleLog(_linesPerModule));
        }

        /// <summary>A line core says about a module: written to the journal as given and kept in the module's log, tagged core.</summary>
        public void Report(string module, string line)
        {
            _journal(line);
            For(module).Append(ModuleLogSource.Core, line);
        }
    }
}
