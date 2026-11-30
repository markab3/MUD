using System.Collections.Generic;

namespace MUD.Core.Modules
{
    /// <summary>What one grants reload changed for one module: the capabilities it is granted now and was not before, and the other way round.</summary>
    public sealed class ModuleGrantChange
    {
        public ModuleGrantChange(string module, IReadOnlyList<string> added, IReadOnlyList<string> removed)
        {
            Module = module;
            Added = added;
            Removed = removed;
        }

        public string Module { get; }
        public IReadOnlyList<string> Added { get; }
        public IReadOnlyList<string> Removed { get; }

        /// <summary>The change as the admin reads it, e.g. "+state +timer.schedule -read".</summary>
        public string Describe()
        {
            var parts = new List<string>();
            foreach (string capability in Added) { parts.Add("+" + capability); }
            foreach (string capability in Removed) { parts.Add("-" + capability); }
            return string.Join(" ", parts);
        }
    }
}
