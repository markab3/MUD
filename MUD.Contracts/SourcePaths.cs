using System;
using System.Runtime.CompilerServices;

namespace MUD.Contracts
{
    /// <summary>
    /// The one helper that turns the compiler's source file path into a repository-relative one (specs/BEHAVIOR_CATALOGUE.md "Source file").
    /// A declaration captures its own file with [CallerFilePath] at build time (Capture, or the SDK's ModuleDefinition.Behavior), so a path
    /// is never typed by hand and cannot rot when a file moves. The compiler stores the absolute path of the machine that built it, in the
    /// style of that machine (Windows or Linux), so the path is cut after the solution folder: everything up to and including the last
    /// directory whose name starts with "MUD." (the project folders MUD.Core, MUD.Modules.Desert, ...) is kept from that folder on.
    /// </summary>
    public static class SourcePaths
    {
        public const int MaxLength = 200;

        /// <summary>The file this is called from, relative to the repository root ("MUD.Core/Behaviors/Livings/BleedingBehavior.cs"); empty when it cannot be told.</summary>
        public static string Capture([CallerFilePath] string absolutePath = "")
        {
            return Relative(absolutePath);
        }

        /// <summary>
        /// True for a path a module may report: relative, "/" separators, plain characters, no ".." or "." parts, within MaxLength, ending in a file name.
        /// Core checks what a module's --describe says with it, because the text is shown on the website.
        /// </summary>
        public static bool IsSafeRelative(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > MaxLength || path[0] == '/') { return false; }
            foreach (char c in path)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '/' || c == '.' || c == '_' || c == '-' || c == '+' || c == ' ')) { return false; }
            }
            foreach (string part in path.Split('/'))
            {
                if (part.Length == 0 || part == "." || part == "..") { return false; }
            }
            return true;
        }

        /// <summary>
        /// "C:\src\MUD\MUD.Core\Components\X.cs" and "/home/a/MUD/.worktrees/t_1/MUD.Core/Components/X.cs" both give "MUD.Core/Components/X.cs".
        /// Separators are always '/'. A path with no project folder (a rewritten or foreign path) gives an empty string, never a guess.
        /// </summary>
        public static string Relative(string absolutePath)
        {
            if (string.IsNullOrWhiteSpace(absolutePath)) { return string.Empty; }
            string[] parts = absolutePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            int start = -1;
            for (int i = 0; i < parts.Length - 1; i++)   // the last part is the file name: never a project folder
            {
                if (parts[i].StartsWith("MUD.", StringComparison.Ordinal)) { start = i; }
            }
            if (start < 0) { return string.Empty; }
            string relative = string.Join("/", parts, start, parts.Length - start);
            return relative.Length > MaxLength ? string.Empty : relative;
        }
    }
}
