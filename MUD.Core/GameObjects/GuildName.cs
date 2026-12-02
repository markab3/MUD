using System;
using System.Linq;

namespace MUD.Core.GameObjects
{
    /// <summary>
    /// The name of a guild, which is all a guild is (owner request 2026-12-01: guild membership is a string property on a living).
    /// This type holds what makes a guild name acceptable and how two spellings are compared; Living.Guild stays a plain string.
    /// A name is trimmed, at most 40 characters, and made of letters, digits, spaces and hyphens. Names are compared ignoring case;
    /// the owner's spelling is what gets stored. Empty text means no guild and is acceptable.
    /// </summary>
    public readonly struct GuildName
    {
        public const int MaxLength = 40;

        /// <summary>The guild of the thieves guild module (specs/MODULE_THIEVESGUILD.md).</summary>
        public const string Thieves = "Thieves Guild";

        public string Text { get; }

        private GuildName(string text) { Text = text; }

        /// <summary>The problem sentence for text that is not an acceptable guild name, or null when it is acceptable (empty included).</summary>
        public static string Check(string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length > MaxLength) { return "Guild must be at most " + MaxLength + " characters."; }
            if (!trimmed.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-')) { return "Guild may contain only letters, digits, spaces and hyphens."; }
            return null;
        }

        /// <summary>The trimmed name for acceptable text (empty text gives the empty name); null when Check finds a problem.</summary>
        public static GuildName? TryParse(string text)
        {
            return Check(text) == null ? new GuildName((text ?? string.Empty).Trim()) : (GuildName?)null;
        }

        public bool IsNone { get { return string.IsNullOrEmpty(Text); } }

        /// <summary>True when the other text names the same guild, ignoring case. No guild is never the same as a guild.</summary>
        public bool IsSameGuild(string other)
        {
            return !IsNone && string.Equals(Text, (other ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
