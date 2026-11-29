using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MUD.Core.Deployment
{
    /// <summary>The branch every comparison and update uses, and where that value comes from.</summary>
    public sealed class EffectiveBranch
    {
        public const string ConfigSource = "config default";
        public const string WebsiteSource = "set on the website";

        public string Branch = string.Empty;
        public string Source = ConfigSource;
        public string ChangedAt = string.Empty;
        public string ChangedBy = string.Empty;
    }

    /// <summary>
    /// The branch setting: &lt;deploy root&gt;/update-settings.json, <c>{branch, changedAt, changedBy}</c>, written atomically with mode 600. It lives in the
    /// deploy root because core must not rewrite its configuration and the release folder is replaced by every deploy. When the file is absent (or does not
    /// hold a valid branch) the configured default (WorldSettings:Update:Branch, else hermes) applies. Read on every call: it is a tiny file, and a second
    /// reader (the update wrapper is handed the effective branch by core, it never reads this file) never sees a half-written one because of the rename.
    /// </summary>
    public sealed class UpdateBranchStore
    {
        public const string FileName = "update-settings.json";
        public const int MaxFileBytes = 4096;

        private readonly string _deployRoot;
        private readonly string _defaultBranch;
        private readonly Func<DateTime> _now;
        private readonly object _gate = new object();

        public UpdateBranchStore(string deployRoot, string defaultBranch, Func<DateTime> utcNow = null)
        {
            _deployRoot = deployRoot;
            _defaultBranch = RepoInspector.ValidBranch(string.IsNullOrWhiteSpace(defaultBranch) ? "hermes" : defaultBranch.Trim()) ?? "hermes";
            _now = utcNow ?? (() => DateTime.UtcNow);
        }

        public string Path { get { return string.IsNullOrEmpty(_deployRoot) ? null : _deployRoot.TrimEnd('/') + "/" + FileName; } }

        public string DefaultBranch { get { return _defaultBranch; } }

        /// <summary>The stored branch when the file holds a valid one, else the configured default. Never throws.</summary>
        public EffectiveBranch Effective()
        {
            lock (_gate)
            {
                var fallback = new EffectiveBranch { Branch = _defaultBranch, Source = EffectiveBranch.ConfigSource };
                string path = Path;
                if (path == null) { return fallback; }
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > MaxFileBytes) { return fallback; }
                    using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
                    {
                        JsonElement root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object) { return fallback; }
                        string branch = Text(root, "branch");
                        if (RepoInspector.ValidBranch(branch) == null) { return fallback; }
                        return new EffectiveBranch { Branch = branch, Source = EffectiveBranch.WebsiteSource, ChangedAt = Text(root, "changedAt"), ChangedBy = Text(root, "changedBy") };
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException) { return fallback; }
            }
        }

        private static string Text(JsonElement root, string name)
        {
            JsonElement v;
            if (!root.TryGetProperty(name, out v) || v.ValueKind != JsonValueKind.String) { return string.Empty; }
            string s = v.GetString() ?? string.Empty;
            return s.Length > 200 ? s.Substring(0, 200) : s;
        }

        /// <summary>Writes the setting (temp file, mode 600, rename). The branch must already be valid. False when it could not be written.</summary>
        public bool Write(string branch, string changedBy)
        {
            string valid = RepoInspector.ValidBranch(branch);
            string path = Path;
            if (valid == null || path == null) { return false; }
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(_deployRoot);
                    string tmp = path + ".tmp";
                    string json = JsonSerializer.Serialize(new
                    {
                        branch = valid,
                        changedAt = _now().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                        changedBy = Clean(changedBy)
                    });
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
                    {
                        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                        byte[] bytes = new UTF8Encoding(false).GetBytes(json + "\n");
                        fs.Write(bytes, 0, bytes.Length);
                    }
                    File.Move(tmp, path, true);
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException) { return false; }
            }
        }

        private static string Clean(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text ?? string.Empty) { sb.Append(c < ' ' || c == '\x7f' ? ' ' : c); }
            string t = sb.ToString().Trim();
            return t.Length > 100 ? t.Substring(0, 100) : t;
        }
    }
}
