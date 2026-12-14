using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/ITEM_KINDS.md section 6).
    /// An item used to be a plain InventoryItem whose flags said what it was; it is now a Weapon, Armor, Clothing, Shield (or Food, Wand). This step
    /// gives every stored item and item template its kind, in this order, the first rule that fits winning:
    ///   1. a template's old field "usable" is renamed to "kind";
    ///   2. an item that already is a kind (Food, Wand, or one of the new ones) stays; Food and Wand that also carry wound bands, armor, covers or
    ///      wearable are listed in the log;
    ///   3. wound bands: a Weapon, with handling and damage read from components.weaponSkills (which is then removed);
    ///   4. wearable with armor above 0 or covers: Armor;
    ///   5. any other wearable: Clothing;
    ///   6. a plain item with hands above 0 and no wound bands: a plain Holdable (logged);
    ///   7. everything else stays plain.
    /// It visits what UsableItemMigration visits: players' carried, held and worn items, rooms' floor items and search rewards, and every item template.
    /// Idempotent: a converted document is a kind and has nothing left to decide. It reads and writes stored documents only (it runs before the
    /// world has players online); a failure is logged and the next start tries again. Every item or template that needed a decision (it fits two kinds,
    /// has no hands, has no usable handling or damage) is listed in the log, with where it was found.
    /// </summary>
    public sealed class ItemKindMigration
    {
        public const string WriterName = "ItemKindMigration";

        private static readonly string[] KindClasses = { nameof(Food), nameof(Wand), nameof(Holdable), nameof(Weapon), nameof(GameObjects.Armor), nameof(Clothing), nameof(Shield) };

        private readonly IPlayerRepository _players;
        private readonly IRoomRepository _rooms;
        private readonly IItemTemplateRepository _templates;
        private readonly Action<string> _log;
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();

        public ItemKindMigration(IPlayerRepository players, IRoomRepository rooms, IItemTemplateRepository templates, Action<string> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
            _log = log ?? (_ => { });
        }

        /// <summary>Stored items given a kind by the last Run (players, rooms and search rewards).</summary>
        public int Items { get; private set; }

        /// <summary>Item templates changed by the last Run (given a kind or renamed from usable).</summary>
        public int Templates { get; private set; }

        /// <summary>Items and templates listed in the log by the last Run.</summary>
        public int Listed { get; private set; }

        /// <summary>How many items and templates the last Run made of each kind word (weapon, armor, clothing).</summary>
        public IReadOnlyDictionary<string, int> Made { get { return _counts; } }

        public void Run()
        {
            Items = 0;
            Templates = 0;
            Listed = 0;
            _counts.Clear();

            foreach (BsonDocument stored in _players.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                string where = "player " + id;
                var set = new BsonDocument();
                foreach (string field in new[] { "Inventory", "WornItems" })
                {
                    if (ConvertAll(stored.GetValue(field, BsonNull.Value), where + " " + field)) { set[field] = stored[field]; }
                }
                BsonValue held = stored.GetValue("HeldItems", BsonNull.Value);
                if (held.IsBsonArray && held.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("Item", BsonNull.Value) : BsonNull.Value).Count(item => Convert(item, where + " HeldItems")) > 0)
                {
                    set["HeldItems"] = held;
                }
                if (set.ElementCount > 0 && !_players.UpdateFields(id, set)) { _log(WriterName + ": player " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (BsonDocument stored in _rooms.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                string where = "room " + id;
                var set = new BsonDocument();
                if (ConvertAll(stored.GetValue("Items", BsonNull.Value), where + " Items")) { set["Items"] = stored["Items"]; }
                BsonValue search = stored.GetValue("search", BsonNull.Value);
                BsonValue entries = search.IsBsonDocument ? search.AsBsonDocument.GetValue("entries", BsonNull.Value) : BsonNull.Value;
                if (entries.IsBsonArray && entries.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("reward", BsonNull.Value) : BsonNull.Value).Count(item => Convert(item, where + " search reward")) > 0)
                {
                    set["search"] = search;
                }
                if (set.ElementCount > 0 && !_rooms.UpdateFields(id, set)) { _log(WriterName + ": room " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (ItemTemplate template in _templates.List())
            {
                if (!ConvertTemplate(template)) { continue; }
                if (_templates.Replace(template, WriterName)) { Templates++; }
                else { _log(WriterName + ": item template " + template.Id + " could not be updated; it is tried again at the next start."); }
            }

            if (Items > 0 || Templates > 0 || Listed > 0)
            {
                _log(WriterName + ": " + Items + " stored item(s) and " + Templates + " item template(s) changed; made " + Count(Holdable.KindName) + " Holdable(s), " + Count(Weapon.KindName) + " Weapon(s), "
                    + Count(GameObjects.Armor.KindName) + " Armor, " + Count(Clothing.KindName) + " Clothing; " + Listed + " listed above.");
            }
        }

        private int Count(string kind) { return _counts.TryGetValue(kind, out int n) ? n : 0; }

        private void Made1(string kind) { _counts[kind] = Count(kind) + 1; }

        private void List(string where, string what) { Listed++; _log(WriterName + ": " + where + ": " + what); }

        private static string IdOf(BsonDocument stored)
        {
            return stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
        }

        private bool ConvertAll(BsonValue items, string where)
        {
            return items.IsBsonArray && items.AsBsonArray.Count(item => Convert(item, where)) > 0;
        }

        private static string ClassOf(BsonDocument item)
        {
            BsonValue t = item.GetValue("_t", BsonNull.Value);
            return t.IsBsonArray && t.AsBsonArray.Count > 0 ? t.AsBsonArray.Last().AsString : t.IsString ? t.AsString : null;
        }

        private static bool Has(BsonDocument item, string field)
        {
            BsonValue value = item.GetValue(field, BsonNull.Value);
            return value.IsBsonArray ? value.AsBsonArray.Count > 0 : !value.IsBsonNull;
        }

        // One stored item document, changed in place. False when it stays as it is.
        private bool Convert(BsonValue value, string where)
        {
            if (!value.IsBsonDocument) { return false; }
            BsonDocument item = value.AsBsonDocument;
            string id = item.GetValue("_id", BsonNull.Value).IsString ? item["_id"].AsString : "?";
            string label = "item " + id + " (" + where + ")";
            string current = ClassOf(item);
            bool bands = Has(item, "woundBands");
            bool wearable = item.GetValue("wearable", false) == BsonBoolean.True;
            bool armored = Has(item, "covers") || (item.GetValue("armor", 0).IsNumeric && item.GetValue("armor", 0).ToInt32() > 0);

            if (KindClasses.Contains(current))
            {
                if ((current == nameof(Food) || current == nameof(Wand)) && (bands || wearable || armored))
                {
                    List(label, "is " + current + " and also has " + Fields(bands, wearable, armored) + "; it stays " + current + " and the next save drops them.");
                }
                return false;
            }

            string kind;
            if (bands) { kind = Weapon.KindName; }
            else if (wearable && armored) { kind = GameObjects.Armor.KindName; }
            else if (wearable) { kind = Clothing.KindName; }
            else if (item.GetValue("hands", 0).IsNumeric && item.GetValue("hands", 0).ToInt32() > 0)
            {
                // A plain item that is held and has no wound bands (a torch): a plain Holdable, keeping its hands. Listed.
                List(label, "is a plain item with hands " + item.GetValue("hands", 0).ToInt32() + " and no wound bands; it becomes a Holdable.");
                item["_t"] = new BsonArray { "Entity", "GameObject", "InventoryItem", nameof(Holdable) };
                Items++;
                Made1(Holdable.KindName);
                return true;
            }
            else { return false; }

            if (kind == Weapon.KindName)
            {
                if (wearable || armored) { List(label, "has wound bands and also " + Fields(false, wearable, armored) + "; it becomes a Weapon and the next save drops them."); }
                string handling = WeaponSkill(item.GetValue("components", BsonNull.Value), "handling", Weapon.Handlings);
                string damage = WeaponSkill(item.GetValue("components", BsonNull.Value), "damage", Weapon.Damages);
                if (handling != null) { item["handling"] = handling; }
                if (damage != null) { item["damage"] = damage; }
                if (handling != null && damage != null) { RemoveWeaponSkills(item); }
                else { List(label, "becomes a Weapon with no " + (handling == null ? "handling" : "") + (handling == null && damage == null ? " or " : "") + (damage == null ? "damage" : "") + " set."); }
                int hands = item.GetValue("hands", 0).IsNumeric ? item.GetValue("hands", 0).ToInt32() : 0;
                if (hands != 1 && hands != 2) { List(label, "becomes a Weapon with hands " + hands + "; it cannot be held until a creator fixes it."); }
                foreach (string dropped in new[] { "wearable", "slots", "armor", "covers" }) { item.Remove(dropped); }
            }
            else
            {
                item["wearable"] = true;
                if (kind == Clothing.KindName) { item.Remove("armor"); item.Remove("covers"); }
                item.Remove("hands");
                item.Remove("woundBands");
            }
            item["_t"] = new BsonArray { "Entity", "GameObject", "InventoryItem", kind == Weapon.KindName ? nameof(Weapon) : kind == Clothing.KindName ? nameof(Clothing) : nameof(GameObjects.Armor) };
            Items++;
            Made1(kind);
            return true;
        }

        private static string Fields(bool bands, bool wearable, bool armored)
        {
            var names = new List<string>();
            if (bands) { names.Add("wound bands"); }
            if (wearable) { names.Add("wearable"); }
            if (armored) { names.Add("armor or covers"); }
            return string.Join(", ", names);
        }

        // components.weaponSkills.<name> when it is a string among the valid words, else null.
        private static string WeaponSkill(BsonValue components, string name, IReadOnlyList<string> valid)
        {
            if (!components.IsBsonDocument) { return null; }
            BsonValue skills = components.AsBsonDocument.GetValue("weaponSkills", BsonNull.Value);
            if (!skills.IsBsonDocument) { return null; }
            BsonValue word = skills.AsBsonDocument.GetValue(name, BsonNull.Value);
            return word.IsString && valid.Contains(word.AsString) ? word.AsString : null;
        }

        private static void RemoveWeaponSkills(BsonDocument item)
        {
            BsonValue components = item.GetValue("components", BsonNull.Value);
            if (!components.IsBsonDocument) { return; }
            components.AsBsonDocument.Remove("weaponSkills");
        }

        // The item template converted in place; false when it needs nothing.
        private bool ConvertTemplate(ItemTemplate template)
        {
            bool changed = false;
            if (template.LegacyUsable != null)
            {
                if (template.Kind == null) { template.Kind = template.LegacyUsable; }
                template.LegacyUsable = null;
                changed = true;
            }
            string label = "item template " + template.Id;
            bool bands = template.WoundBands.Count > 0;
            bool wearable = template.Wearable;
            bool armored = template.Covers.Count > 0 || template.Armor > 0;

            if (template.Kind != null)
            {
                if ((template.Kind == Food.KindName || template.Kind == Wand.KindName) && (bands || wearable || armored))
                {
                    List(label, "is " + template.Kind + " and also has " + Fields(bands, wearable, armored) + "; it stays " + template.Kind + " and the next save drops them.");
                }
                return changed;
            }

            string kind;
            if (bands) { kind = Weapon.KindName; }
            else if (wearable && armored) { kind = GameObjects.Armor.KindName; }
            else if (wearable) { kind = Clothing.KindName; }
            else if (template.Hands > 0)
            {
                List(label, "is a plain template with hands " + template.Hands + " and no wound bands; it becomes a Holdable.");
                template.Kind = Holdable.KindName;
                Made1(Holdable.KindName);
                return true;
            }
            else { return changed; }

            template.Kind = kind;
            if (kind == Weapon.KindName)
            {
                if (wearable || armored) { List(label, "has wound bands and also " + Fields(false, wearable, armored) + "; it becomes a Weapon and the next save drops them."); }
                BsonValue components = template.Components == null ? BsonNull.Value : template.Components;
                string handling = WeaponSkill(components, "handling", Weapon.Handlings);
                string damage = WeaponSkill(components, "damage", Weapon.Damages);
                template.Handling = handling;
                template.Damage = damage;
                if (handling != null && damage != null)
                {
                    template.Components.Remove("weaponSkills");
                    if (template.Components.ElementCount == 0) { template.Components = null; }
                }
                else { List(label, "becomes a Weapon with no " + (handling == null ? "handling" : "") + (handling == null && damage == null ? " or " : "") + (damage == null ? "damage" : "") + " set."); }
                if (template.Hands != 1 && template.Hands != 2) { List(label, "becomes a Weapon with hands " + template.Hands + "; it cannot be held until a creator fixes it."); }
            }
            Made1(kind);
            return true;
        }
    }
}
