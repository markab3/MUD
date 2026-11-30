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
    /// <summary>The real host seam: systemd-run, systemctl --user and git, all by argv (never a shell), with a short timeout.</summary>
    public sealed class SystemUpdateRunner : IUpdateRunner
    {
        private static ProcessStartInfo Start(string file, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
            foreach (string a in args) { psi.ArgumentList.Add(a); }
            // XDG_RUNTIME_DIR (and so the user bus) is inherited from the unit core runs in; verified in specs/DEPLOYMENT.md.
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            return psi;
        }

        private static bool Run(ProcessStartInfo psi, TimeSpan timeout, out string output)
        {
            output = string.Empty;
            using (Process p = Process.Start(psi))
            {
                p.StandardInput.Close();
                var outTask = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    return false;
                }
                output = outTask.Wait(1000) ? outTask.Result : string.Empty;
                return p.ExitCode == 0;
            }
        }

        public bool Launch(IReadOnlyList<string> argv)
        {
            if (argv == null || argv.Count == 0) { return false; }
            string ignored;
            return Run(Start(argv[0], argv.Skip(1)), TimeSpan.FromSeconds(15), out ignored);
        }

        public bool UnitIsActive(string unit)
        {
            string output;
            Run(Start("systemctl", new[] { "--user", "is-active", unit + ".service" }), TimeSpan.FromSeconds(5), out output);
            string state = output.Trim();
            return state == "active" || state == "activating";
        }

        public string RemoteHead(string repoPath, string gitRef)
        {
            string output;
            if (!Run(Start("git", new[] { "-C", repoPath, "ls-remote", "origin", gitRef }), TimeSpan.FromSeconds(5), out output)) { return null; }
            string first = output.Split('\n').FirstOrDefault(l => l.Length > 0);
            if (first == null) { return null; }
            string sha = first.Split('\t', ' ')[0];
            return sha;
        }
    }
}
