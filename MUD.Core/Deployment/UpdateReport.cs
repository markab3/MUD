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
    /// <summary>What GetUpdateStatus reports (before it is mapped to the contract).</summary>
    public sealed class UpdateReport
    {
        public bool Enabled;
        public bool Running;
        public string ConfiguredRef = string.Empty;
        public string LiveRef = string.Empty;
        public string LiveSha = string.Empty;
        public string LiveRelease = string.Empty;
        public UpdateRun Last;              // null when there is no readable status file
        public List<string> LogTail = new List<string>();
        public string RemoteHead = string.Empty;
        public string Branch = string.Empty;
        public string BranchSource = string.Empty;
        public int CountdownSeconds;
        /// <summary>Module updates: what happened to each module so far (empty for any other operation).</summary>
        public ModuleUpdateProgress Modules = new ModuleUpdateProgress();
    }
}
