using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Data;

namespace MUD.Core.Commands
{
    // Lets a creator set one basic stored property (text, a whole number, true/false or a named value) of themselves, the room
    // or a living or item in reach to a value. The rules (which properties, what fits, what is saved) live here.
    public class TweakCommand : ICommand
    {
        private const string Usage = "Syntax: tweak <target> <property> <value>";

        // <target> is one word; <property> is one word; the value is the rest of the line, spaces included.
        private static readonly Regex Pattern = new Regex(@"^(?<target>\S+)\s+(?<property>\S+)\s+(?<value>.+)$", RegexOptions.Singleline);

        public string[] CommandKeywords { get => new string[] { "tweak" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Set one basic property of yourself, this room or something you can reach to a value, and save it.\r\n \r\n" + Usage + "\r\n \r\n" +
                "The target is 'me' (yourself), 'here' (this room), or one word that names a living or an item in this room or on you (a handle such as 'sword').\r\n" +
                "The property is matched ignoring case. The value is the rest of the line, so it may contain spaces. Only text, whole numbers, true/false and named values (an enum, by name) can be set;\r\n" +
                "lists, nested things, the id and values worked out from wounds (health, stamina, alacrity) cannot. Name a property that cannot be set and the ones that can are listed.\r\n" +
                "Where the website checks the same property (guild, descriptions, race, gender, class, area) the same check applies here.\r\n \r\n" +
                "Example: tweak me guild Thieves Guild";
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) ?? "" };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (!commandIssuer.Roles.Creator)
            {
                commandIssuer.ReceiveMessage("This is a creator only command. How did you get this?!");
                return;
            }

            var args = ((commandArgs != null && commandArgs.Length > 0 ? commandArgs[0] as string : null) ?? "").Trim();
            var match = Pattern.Match(args);
            if (!match.Success) { commandIssuer.ReceiveMessage(Usage); return; }

            string targetText = match.Groups["target"].Value;
            string propertyText = match.Groups["property"].Value;
            string valueText = match.Groups["value"].Value.Trim();

            var target = ResolveTarget(commandIssuer, targetText, out string targetProblem);
            if (target == null) { commandIssuer.ReceiveMessage(targetProblem); return; }

            PropertyInfo[] settable = SettableProperties(target);
            PropertyInfo property = settable.FirstOrDefault(p => string.Equals(p.Name, propertyText, StringComparison.OrdinalIgnoreCase));
            if (property == null)
            {
                commandIssuer.ReceiveMessage("'" + propertyText + "' is not a basic property that can be set on " + Describe(target) + ". These can be set: " + string.Join(", ", settable.Select(p => p.Name.ToLowerInvariant())) + ".");
                return;
            }

            string adminProblem = CheckAdminRule(target, property, ref valueText);
            if (adminProblem != null) { commandIssuer.ReceiveMessage(adminProblem); return; }

            if (!TryConvert(property.PropertyType, valueText, out object value))
            {
                commandIssuer.ReceiveMessage("'" + valueText + "' is not " + DescribeType(property.PropertyType) + ".");
                return;
            }

            property.SetValue(target, value);
            string saved = Convert.ToString(property.GetValue(target), CultureInfo.InvariantCulture);
            string what = "Set " + property.Name.ToLowerInvariant() + " of " + Describe(target) + " to " + (string.IsNullOrEmpty(saved) ? "nothing" : saved) + ".";

            if (!Save(commandIssuer, target)) { commandIssuer.ReceiveMessage(what + " Saving failed."); return; }
            commandIssuer.ReceiveMessage(target is Living && !(target is Player) ? what + " It is not stored, so this lasts only while it exists." : what);
        }

        // Same resolution as BehaviorCommand.ResolveTarget (and, smaller, ApplyStatusCommand and RaiseCommand): me, then the room, then a name
        // among the creator's items and the room's items and occupants. Left as copies: no name for the shared idea yet.
        private static GameObject ResolveTarget(Living issuer, string targetText, out string problem)
        {
            problem = null;
            string lowered = targetText.ToLowerInvariant();
            if (lowered == "me") { return issuer; }
            if (issuer.CurrentLocation == null) { problem = "You are not in a room."; return null; }
            if (lowered == "here") { return issuer.CurrentLocation; }

            var matches = issuer.MatchObjects(targetText, true, true, true, false, true);
            if (matches.Length == 0) { problem = "You cannot find '" + targetText + "'."; return null; }
            if (matches.Length > 1) { problem = "'" + targetText + "' matches more than one thing; be more specific."; return null; }
            return matches[0];
        }

        // Public instance properties with a public setter and a basic type. Left out: the id; anything marked BsonIgnore (not stored, so it
        // would not survive a restart: Health, Stamina and Alacrity are also get-only, derived from wounds); a player's Password (the stored
        // one wins on the next save and the password flow is separate). Nullable whole numbers count as whole numbers.
        private static PropertyInfo[] SettableProperties(GameObject target)
        {
            return target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetSetMethod() != null && p.GetIndexParameters().Length == 0)
                .Where(p => !string.Equals(p.Name, "Id", StringComparison.OrdinalIgnoreCase))
                .Where(p => !Attribute.IsDefined(p, typeof(BsonIgnoreAttribute)))
                .Where(p => !(target is Player && p.Name == "Password"))
                .Where(p => IsBasic(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType))
                .GroupBy(p => p.Name).Select(g => g.First())
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static readonly Type[] WholeNumberTypes = { typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong) };

        private static bool IsBasic(Type type)
        {
            return type == typeof(string) || type == typeof(bool) || type.IsEnum || WholeNumberTypes.Contains(type);
        }

        // Where the admin API already checks the same property of the same kind of object, the same rule is called here:
        // guild (GuildName.Check, any living); a player's or room's short and long description (RoomRules after NormalizeText);
        // a player's race, gender and class (AdminPlayerRules.CheckFreeText); a room's area (RoomRules.CheckAreaPrefix and CheckKeyMatchesArea).
        // The text is replaced by its normalized form where the admin API stores the normalized form. Returns the problem sentence or null.
        private static string CheckAdminRule(GameObject target, PropertyInfo property, ref string text)
        {
            string name = property.Name;
            if (name == "Guild" && target is Living) { return GuildName.Check(text); }

            if ((target is Player || target is Room) && name == "ShortDescription")
            {
                text = RoomRules.NormalizeText(text);
                return Capitalized(RoomRules.CheckShort(text));
            }
            if ((target is Player || target is Room) && name == "LongDescription")
            {
                text = RoomRules.NormalizeText(text);
                return Capitalized(RoomRules.CheckLong(text));
            }
            if (target is Player && (name == "Race" || name == "Gender" || name == "Class"))
            {
                text = text.Trim();
                return AdminPlayerRules.CheckFreeText(name, text);
            }
            if (target is Room room && name == "Area")
            {
                text = text.Trim();
                return Capitalized(RoomRules.CheckAreaPrefix(text) ?? RoomRules.CheckKeyMatchesArea(room.Id, text));
            }
            return null;
        }

        private static string Capitalized(string problem)
        {
            return problem == null ? null : AdminPlayerValidator.Capitalize(problem);
        }

        private static bool TryConvert(Type propertyType, string text, out object value)
        {
            Type type = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            value = null;
            if (type == typeof(string)) { value = text; return true; }
            if (type == typeof(bool))
            {
                bool flag;
                if (!bool.TryParse(text, out flag)) { return false; }
                value = flag;
                return true;
            }
            if (type.IsEnum)
            {
                string name = Enum.GetNames(type).FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
                if (name == null) { return false; }
                value = Enum.Parse(type, name);
                return true;
            }
            try
            {
                value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
                return true;
            }
            catch (FormatException) { return false; }
            catch (OverflowException) { return false; }
        }

        private static string DescribeType(Type propertyType)
        {
            Type type = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            if (type == typeof(bool)) { return "true or false"; }
            if (type.IsEnum) { return "one of " + string.Join(", ", Enum.GetNames(type)); }
            return "a whole number of the type " + type.Name + " (" + type.GetField("MinValue").GetValue(null) + " to " + type.GetField("MaxValue").GetValue(null) + ")";
        }

        // A room saves itself (its repository); a player saves with the player record (Player.Save); an item on the creator is saved with the
        // creator, an item in the room with the room's state; a living that is not a player is not stored, so there is nothing to save.
        private static bool Save(Living issuer, GameObject target)
        {
            if (target is Room room) { return room.Save(); }
            if (target is Player player) { return player.Save(true); }
            if (target is Living) { return true; }

            if (target is InventoryItem item)
            {
                if (issuer.IsOnPerson(item)) { return !(issuer is Player issuingPlayer) || issuingPlayer.Save(true); }
                if (issuer.CurrentLocation != null && issuer.CurrentLocation.Items.Contains(item)) { return issuer.CurrentLocation.SaveState(); }
            }
            return false;
        }

        private static string Describe(GameObject target)
        {
            if (target is Room room) { return "room " + room.Id; }
            return string.IsNullOrEmpty(target.ShortDescription) ? target.Id : target.ShortDescription;
        }
    }
}
