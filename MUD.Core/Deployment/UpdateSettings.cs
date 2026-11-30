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
    /// <summary>
    /// Settings of the website's Update page (WorldSettings section "Update"). Everything the update runs comes from here and never from a
    /// request: the website only asks core to start it. Disabled unless the host's own configuration enables it.
    /// </summary>
    public sealed class UpdateSettings
    {
        /// <summary>Whether the website may start an update on this host. Default false.</summary>
        public bool Enabled { get; set; }

        /// <summary>The repository checkout holding scripts/deploy.sh and scripts/update-run.sh. Default ~/Repos/MUD.</summary>
        public string RepoPath { get; set; }

        /// <summary>The ref to build and deploy (a branch name). Default hermes. Superseded by Branch when that is set; both are only the DEFAULT:
        /// a branch an admin set on the website (update-settings.json in the deploy root) wins.</summary>
        public string Ref { get; set; } = "hermes";

        /// <summary>The default branch (WorldSettings:Update:Branch). Empty means Ref.</summary>
        public string Branch { get; set; }

        /// <summary>Length of the restart countdown for Update Core, in seconds (WorldSettings:Update:CountdownSeconds). 0 = the default 30; clamped to 10..300.</summary>
        public int CountdownSeconds { get; set; }

        /// <summary>The deploy root (releases, current, update-status.json). Default ~/.local/share/mud.</summary>
        public string DeployRoot { get; set; }
    }
}
