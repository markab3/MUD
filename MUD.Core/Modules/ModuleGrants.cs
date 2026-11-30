using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The owner-edited grants file (owner decisions D18, D65), by default ~/.config/mud/module-grants.yaml. Read by core only
    /// and reloadable without restarting core. D65 gives the vocabulary (one capability per line per module); the file layout
    /// below was chosen by card P4-2 and is flagged in its pull request:
    ///
    ///   modules:
    ///     desert:
    ///       - emit:entity.move
    ///       - timer.schedule
    ///       - state
    ///       - read
    ///
    /// A module with no entry, or a missing file, has no grants. A file that cannot be parsed leaves the earlier grants in force.
    /// </summary>
    public sealed class ModuleGrants
    {
        private sealed class GrantsDocument
        {
            public Dictionary<string, List<string>> Modules { get; set; }
        }

        private readonly string _path;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private Dictionary<string, HashSet<string>> _granted = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        public ModuleGrants(string path, Action<string> log = null)
        {
            _path = path;
            _log = log ?? Console.WriteLine;
        }

        public static string DefaultPath
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "mud", "module-grants.yaml"); }
        }

        public string FilePath { get { return _path; } }

        /// <summary>
        /// Reads the file and says which modules' grants changed. A file that exists but cannot be read or parsed keeps the earlier grants
        /// and answers <see cref="GrantsReload.Failed"/>.
        /// </summary>
        public GrantsReload Reload()
        {
            if (!File.Exists(_path))
            {
                var none = new GrantsReload(true, true, Replace(new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)));
                _log("Module grants file not found at " + _path + ": no module has any grant.");
                return none;
            }
            try
            {
                WarnIfReadableByOthers();
                string text = File.ReadAllText(_path);
                var deserializer = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build();
                var document = deserializer.Deserialize<GrantsDocument>(text);
                var loaded = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                if (document != null && document.Modules != null)
                {
                    foreach (var entry in document.Modules)
                    {
                        var set = new HashSet<string>(StringComparer.Ordinal);
                        if (entry.Value != null)
                        {
                            foreach (string capability in entry.Value)
                            {
                                if (!string.IsNullOrWhiteSpace(capability)) { set.Add(capability.Trim()); }
                            }
                        }
                        loaded[entry.Key] = set;
                    }
                }
                var reload = new GrantsReload(true, false, Replace(loaded));
                _log("Module grants loaded from " + _path + " (" + loaded.Count + " module(s)).");
                return reload;
            }
            catch (Exception ex)
            {
                _log("Module grants file " + _path + " could not be read; the earlier grants stay in force: " + ex.Message);
                return GrantsReload.Failed;
            }
        }

        /// <summary>Makes the new grants the current ones and compares them with the ones they replace.</summary>
        private IReadOnlyList<ModuleGrantChange> Replace(Dictionary<string, HashSet<string>> loaded)
        {
            Dictionary<string, HashSet<string>> before;
            lock (_lock)
            {
                before = _granted;
                _granted = loaded;
            }
            var changes = new List<ModuleGrantChange>();
            foreach (string module in before.Keys.Union(loaded.Keys, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal))
            {
                HashSet<string> was, now;
                if (!before.TryGetValue(module, out was)) { was = new HashSet<string>(StringComparer.Ordinal); }
                if (!loaded.TryGetValue(module, out now)) { now = new HashSet<string>(StringComparer.Ordinal); }
                List<string> added = now.Except(was).OrderBy(c => c, StringComparer.Ordinal).ToList();
                List<string> removed = was.Except(now).OrderBy(c => c, StringComparer.Ordinal).ToList();
                if (added.Count > 0 || removed.Count > 0) { changes.Add(new ModuleGrantChange(module, added, removed)); }
            }
            return changes;
        }

        /// <summary>True when the module is granted the capability (exact match of the string).</summary>
        public bool IsGranted(string moduleName, string capability)
        {
            lock (_lock)
            {
                HashSet<string> set;
                return _granted.TryGetValue(moduleName, out set) && set.Contains(capability);
            }
        }

        private void WarnIfReadableByOthers()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { return; }
            UnixFileMode mode = File.GetUnixFileMode(_path);
            UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((mode & others) != 0)
            {
                _log("WARNING: " + _path + " should be mode 600 (owner only); its mode is " + Convert.ToString((int)mode, 8) + ".");
            }
        }
    }
}
