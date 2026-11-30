using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MUD.Core.Deployment
{
    /// <summary>The seam to the host: starts the transient unit, asks whether it still exists, asks the remote for the ref's head. Fakes in tests.</summary>
    public interface IUpdateRunner
    {
        /// <summary>Runs the argv (no shell) and returns true when it exited 0.</summary>
        bool Launch(IReadOnlyList<string> argv);

        /// <summary>True while the transient unit exists and is active or activating.</summary>
        bool UnitIsActive(string unit);

        /// <summary>The full sha the remote 'origin' holds for the ref in the repository, or null when it could not be read (at most 5 seconds).</summary>
        string RemoteHead(string repoPath, string gitRef);
    }
}
