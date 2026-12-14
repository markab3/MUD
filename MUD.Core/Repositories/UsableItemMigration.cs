using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.Behaviors;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Repositories
{
    /// <summary>
    /// ONE-TIME START-UP STEP, to be deleted by a later card once it has run on the live database (specs/ITEM_TEMPLATES.md "Usable items").
    /// Food and Wand used to be behaviors (entries food/Food and wand/Wand on command.entered) with the components food.servings { servings }
    /// and wand.charges { current, max }. They are now the item types Food and Wand with the fields uses and maxUses. This step converts:
    ///   - every stored item (players: carried, held, worn; rooms: items on the floor and search rewards) that has the component or the entry:
    ///     it becomes a Food or a Wand (the class discriminator), uses and maxUses take the component's numbers (a Food has no maximum before,
    ///     so its maxUses is its servings; a missing component is 0), and the component and the entry are removed;
    ///   - every item template in the same way (usable, uses, maxUses fields); the version is not changed and the write is stamped "UsableItemMigration".
    /// An item with both a Food and a Wand marker becomes Food, and both sets are removed. Idempotent: a converted document has no marker left, so a
    /// second run finds nothing and writes nothing. It reads and writes stored documents only (it runs before the world has players online); a
    /// failure is logged and the next start tries again.
    /// </summary>
    public sealed class UsableItemMigration
    {
        public const string WriterName = "UsableItemMigration";

        private readonly IPlayerRepository _players;
        private readonly IRoomRepository _rooms;
        private readonly IItemTemplateRepository _templates;
        private readonly Action<string> _log;

        public UsableItemMigration(IPlayerRepository players, IRoomRepository rooms, IItemTemplateRepository templates, Action<string> log)
        {
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
            _log = log ?? (_ => { });
        }

        /// <summary>Stored items converted by the last Run (players, rooms and search rewards).</summary>
        public int Items { get; private set; }

        /// <summary>Item templates converted by the last Run.</summary>
        public int Templates { get; private set; }

        public void Run()
        {
            Items = 0;
            Templates = 0;
            foreach (BsonDocument stored in _players.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                var set = new BsonDocument();
                foreach (string field in new[] { "Inventory", "WornItems" })
                {
                    if (ConvertAll(stored.GetValue(field, BsonNull.Value))) { set[field] = stored[field]; }
                }
                BsonValue held = stored.GetValue("HeldItems", BsonNull.Value);
                if (held.IsBsonArray && held.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("Item", BsonNull.Value) : BsonNull.Value).Count(item => Convert(item)) > 0)
                {
                    set["HeldItems"] = held;
                }
                if (set.ElementCount > 0 && !_players.UpdateFields(id, set)) { _log(WriterName + ": player " + id + " could not be updated; it is tried again at the next start."); }
            }

            foreach (BsonDocument stored in _rooms.ListStoredItems())
            {
                string id = IdOf(stored);
                if (id == null) { continue; }
                var set = new BsonDocument();
                if (ConvertAll(stored.GetValue("Items", BsonNull.Value))) { set["Items"] = stored["Items"]; }
                BsonValue search = stored.GetValue("search", BsonNull.Value);
                BsonValue entries = search.IsBsonDocument ? search.AsBsonDocument.GetValue("entries", BsonNull.Value) : BsonNull.Value;
                if (entries.IsBsonArray && entries.AsBsonArray.Select(entry => entry.IsBsonDocument ? entry.AsBsonDocument.GetValue("reward", BsonNull.Value) : BsonNull.Value).Count(item => Convert(item)) > 0)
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

            if (Items > 0 || Templates > 0) { _log(WriterName + ": converted " + Items + " stored item(s) and " + Templates + " item template(s) to Food and Wand."); }
        }

        private static string IdOf(BsonDocument stored)
        {
            return stored.GetValue("_id", BsonNull.Value).IsString ? stored["_id"].AsString : null;
        }

        // Converts every item document of an array; true when any changed.
        private bool ConvertAll(BsonValue items)
        {
            return items.IsBsonArray && items.AsBsonArray.Count(item => Convert(item)) > 0;
        }

        // One stored item document, changed in place. False when it has no marker.
        private bool Convert(BsonValue value)
        {
            if (!value.IsBsonDocument) { return false; }
            BsonDocument item = value.AsBsonDocument;
            BsonDocument servings = Component(item, "food", "servings");
            BsonDocument charges = Component(item, "wand", "charges");
            bool foodEntry = RemoveEntry(item, "food", "Food");
            bool wandEntry = RemoveEntry(item, "wand", "Wand");
            if (servings == null && charges == null && !foodEntry && !wandEntry) { return false; }

            RemoveComponent(item, "food", "servings");
            RemoveComponent(item, "wand", "charges");

            bool food = servings != null || foodEntry;
            int uses = food ? Number(servings, "servings") : Number(charges, "current");
            int maxUses = food ? uses : Number(charges, "max");
            item["uses"] = uses;
            item["maxUses"] = maxUses;
            item["_t"] = new BsonArray { "Entity", "GameObject", "InventoryItem", "UsableItem", food ? nameof(Food) : nameof(Wand) };
            Items++;
            return true;
        }

        // The item template converted in place; false when it has no marker or is already usable.
        private static bool ConvertTemplate(ItemTemplate template)
        {
            if (template.Kind != null || template.LegacyUsable != null) { return false; }
            BsonDocument servings = TemplateComponent(template, "food", "servings");
            BsonDocument charges = TemplateComponent(template, "wand", "charges");
            bool foodEntry = template.Behaviors.RemoveAll(b => b != null && b.Module == "food" && b.Type == "Food") > 0;
            bool wandEntry = template.Behaviors.RemoveAll(b => b != null && b.Module == "wand" && b.Type == "Wand") > 0;
            if (servings == null && charges == null && !foodEntry && !wandEntry) { return false; }

            RemoveTemplateComponent(template, "food", "servings");
            RemoveTemplateComponent(template, "wand", "charges");

            bool food = servings != null || foodEntry;
            template.Kind = food ? Food.KindName : Wand.KindName;
            template.Uses = food ? Number(servings, "servings") : Number(charges, "current");
            template.MaxUses = food ? template.Uses : Number(charges, "max");
            return true;
        }

        private static int Number(BsonDocument data, string field)
        {
            if (data == null) { return 0; }
            BsonValue value = data.GetValue(field, BsonNull.Value);
            return value.IsNumeric ? Math.Max(0, value.ToInt32()) : 0;
        }

        // components.<module>.<name> of a stored item, or null.
        private static BsonDocument Component(BsonDocument item, string module, string name)
        {
            BsonValue components = item.GetValue("components", BsonNull.Value);
            if (!components.IsBsonDocument) { return null; }
            BsonValue moduleDocument = components.AsBsonDocument.GetValue(module, BsonNull.Value);
            if (!moduleDocument.IsBsonDocument) { return null; }
            BsonValue data = moduleDocument.AsBsonDocument.GetValue(name, BsonNull.Value);
            return data.IsBsonDocument ? data.AsBsonDocument : null;
        }

        // Removes the component and, when the module has nothing else, the module entry.
        private static void RemoveComponent(BsonDocument item, string module, string name)
        {
            BsonValue components = item.GetValue("components", BsonNull.Value);
            if (!components.IsBsonDocument || !components.AsBsonDocument.GetValue(module, BsonNull.Value).IsBsonDocument) { return; }
            BsonDocument moduleDocument = components[module].AsBsonDocument;
            moduleDocument.Remove(name);
            if (moduleDocument.ElementCount == 0) { components.AsBsonDocument.Remove(module); }
        }

        // Removes the behavior entries of the type from a stored item; true when any was there.
        private static bool RemoveEntry(BsonDocument item, string module, string type)
        {
            BsonValue behaviors = item.GetValue("behaviors", BsonNull.Value);
            if (!behaviors.IsBsonArray) { return false; }
            List<BsonValue> kept = behaviors.AsBsonArray.Where(entry => !IsEntry(entry, module, type)).ToList();
            if (kept.Count == behaviors.AsBsonArray.Count) { return false; }
            item["behaviors"] = new BsonArray(kept);
            return true;
        }

        private static bool IsEntry(BsonValue entry, string module, string type)
        {
            if (!entry.IsBsonDocument) { return false; }
            BsonDocument document = entry.AsBsonDocument;
            return document.GetValue("module", BsonNull.Value) == module && document.GetValue("type", BsonNull.Value) == type;
        }

        private static BsonDocument TemplateComponent(ItemTemplate template, string module, string name)
        {
            if (template.Components == null || !template.Components.GetValue(module, BsonNull.Value).IsBsonDocument) { return null; }
            BsonValue data = template.Components[module].AsBsonDocument.GetValue(name, BsonNull.Value);
            return data.IsBsonDocument ? data.AsBsonDocument : null;
        }

        private static void RemoveTemplateComponent(ItemTemplate template, string module, string name)
        {
            if (template.Components == null || !template.Components.GetValue(module, BsonNull.Value).IsBsonDocument) { return; }
            BsonDocument moduleDocument = template.Components[module].AsBsonDocument;
            moduleDocument.Remove(name);
            if (moduleDocument.ElementCount == 0) { template.Components.Remove(module); }
            if (template.Components.ElementCount == 0) { template.Components = null; }
        }
    }
}
