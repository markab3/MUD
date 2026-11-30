using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace MUD.Tests
{
    /// <summary>
    /// specs/PROJECT_LAYOUT.md maps the solution and its folders. This keeps it from rotting: every repository path the document writes in
    /// backticks (MUD.*, scripts/, contracts/, specs/) must exist, and every project folder of the repository must be mentioned.
    /// A token with a placeholder (&lt;Name&gt;), a wildcard, a space, a backslash or a .dll is a pattern, not a path, and is skipped.
    /// </summary>
    public class ProjectLayoutTests
    {
        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "MUD.sln"))) { directory = directory.Parent; }
            Assert.NotNull(directory);
            return directory!.FullName;
        }

        private static string LayoutText()
        {
            return File.ReadAllText(Path.Combine(RepositoryRoot(), "specs", "PROJECT_LAYOUT.md"));
        }

        private static bool LooksLikeRepositoryPath(string token)
        {
            if (token.IndexOfAny(new[] { '<', '>', '*', '{', '}', ' ', '\\', '(', ')', '|' }) >= 0) { return false; }
            if (token.EndsWith(".dll", StringComparison.Ordinal)) { return false; }
            return token.StartsWith("MUD.", StringComparison.Ordinal)
                || token.StartsWith("scripts/", StringComparison.Ordinal)
                || token.StartsWith("contracts/", StringComparison.Ordinal)
                || token.StartsWith("specs/", StringComparison.Ordinal);
        }

        [Fact]
        public void EveryPathTheLayoutDocumentNamesExists()
        {
            string root = RepositoryRoot();
            var missing = new List<string>();
            int checkedCount = 0;
            foreach (Match match in Regex.Matches(LayoutText(), "`([^`\\n]+)`"))
            {
                string token = match.Groups[1].Value.TrimEnd('/');
                if (!LooksLikeRepositoryPath(token)) { continue; }
                checkedCount++;
                string path = Path.Combine(root, token.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path) && !Directory.Exists(path)) { missing.Add(token); }
            }
            Assert.True(checkedCount > 50, "the document names far fewer paths than expected (" + checkedCount + "); has the format changed?");
            Assert.True(missing.Count == 0, "specs/PROJECT_LAYOUT.md names paths that do not exist: " + string.Join(", ", missing.Distinct()));
        }

        [Fact]
        public void EveryProjectFolderIsMentionedInTheLayoutDocument()
        {
            string root = RepositoryRoot();
            string text = LayoutText();
            var unmentioned = Directory.GetDirectories(root, "MUD.*")
                .Where(folder => Directory.GetFiles(folder, "*.csproj").Length > 0)
                .Select(folder => Path.GetFileName(folder))
                .Where(name => !text.Contains("`" + name + "`", StringComparison.Ordinal))
                .ToList();
            Assert.True(unmentioned.Count == 0, "projects missing from specs/PROJECT_LAYOUT.md: " + string.Join(", ", unmentioned));
        }
    }
}
