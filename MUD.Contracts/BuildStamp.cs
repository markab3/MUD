using System;
using System.Reflection;
using System.Text.RegularExpressions;

namespace MUD.Contracts
{
    /// <summary>
    /// The build stamp of an executable: the branch and the full commit it was published from. scripts/deploy.sh passes
    /// <c>-p:InformationalVersion=&lt;branch&gt;+&lt;commit&gt;</c> to every dotnet publish, so the value is compiled into the assembly and cannot drift from
    /// the release folder it sits in. This is the one helper (specs/DEPLOYMENT.md "Deploy records"); MUD.Core, the website, the telnet host and the module
    /// SDK all reach it through MUD.Contracts, which every one of them already references. A build that was not made by deploy.sh (a developer's
    /// <c>dotnet build</c>) has no stamp: Branch and Commit are empty and <see cref="IsStamped"/> is false.
    /// </summary>
    public sealed class BuildStamp
    {
        private static readonly Regex BranchText = new Regex(@"^[A-Za-z0-9._/-]{1,100}$", RegexOptions.CultureInvariant);
        private static readonly Regex VersionText = new Regex(@"^[0-9]+(\.[0-9]+)*$", RegexOptions.CultureInvariant);
        private static readonly Regex FullSha = new Regex(@"^[0-9a-f]{40}$", RegexOptions.CultureInvariant);

        public static readonly BuildStamp Unstamped = new BuildStamp(string.Empty, string.Empty);

        public string Branch { get; }
        public string Commit { get; }
        public bool IsStamped { get { return Commit.Length > 0; } }

        public BuildStamp(string branch, string commit)
        {
            Branch = branch ?? string.Empty;
            Commit = commit ?? string.Empty;
        }

        /// <summary>Parses "&lt;branch&gt;+&lt;40 hex&gt;" (the branch never contains '+'). Anything else is unstamped.</summary>
        public static BuildStamp Parse(string informationalVersion)
        {
            if (string.IsNullOrEmpty(informationalVersion)) { return Unstamped; }
            int plus = informationalVersion.LastIndexOf('+');
            if (plus <= 0) { return Unstamped; }
            string branch = informationalVersion.Substring(0, plus);
            string commit = informationalVersion.Substring(plus + 1);
            if (!BranchText.IsMatch(branch) || !FullSha.IsMatch(commit)) { return Unstamped; }
            // The SDK itself appends "+<sha>" to its default version ("1.0.0+<sha>") in a plain developer build. A version number is not a branch.
            if (VersionText.IsMatch(branch)) { return Unstamped; }
            return new BuildStamp(branch, commit);
        }

        /// <summary>The stamp compiled into the given assembly.</summary>
        public static BuildStamp Of(Assembly assembly)
        {
            if (assembly == null) { return Unstamped; }
            var attribute = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            return Parse(attribute == null ? null : attribute.InformationalVersion);
        }

        /// <summary>The stamp of the running executable (the entry assembly).</summary>
        public static BuildStamp Current { get { return Of(Assembly.GetEntryAssembly()); } }
    }
}
