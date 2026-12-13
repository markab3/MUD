using System.Text.RegularExpressions;

namespace MUD.Core.Mastery
{
    // The key naming one command or spell a living can master (specs/SKILLS.md 4.1). There is no list of masteries,
    // so a key is only checked for its form: 1 to 40 characters, lowercase letters, digits and single hyphens between them.
    public static class MasteryKey
    {
        public const int MaxLength = 40;
        private static readonly Regex Form = new Regex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);

        public static bool IsValid(string key)
        {
            return key != null && key.Length >= 1 && key.Length <= MaxLength && Form.IsMatch(key);
        }
    }
}
