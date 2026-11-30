using System.Collections.Generic;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The outcome of <see cref="ModuleGrants.Reload"/>. When the file exists but could not be read or parsed, <see cref="Succeeded"/> is false, the earlier
    /// grants stay in force and there are no changes. Otherwise <see cref="Changes"/> has one entry per module whose granted set differs from before, in module
    /// name order (a module that appears in the file or leaves it differs by all its capabilities; a module with no entry has no grants).
    /// </summary>
    public sealed class GrantsReload
    {
        public static readonly GrantsReload Failed = new GrantsReload(false, false, new ModuleGrantChange[0]);

        public GrantsReload(bool succeeded, bool fileMissing, IReadOnlyList<ModuleGrantChange> changes)
        {
            Succeeded = succeeded;
            FileMissing = fileMissing;
            Changes = changes;
        }

        public bool Succeeded { get; }

        /// <summary>The file does not exist, so no module has any grant.</summary>
        public bool FileMissing { get; }

        public IReadOnlyList<ModuleGrantChange> Changes { get; }
    }
}
