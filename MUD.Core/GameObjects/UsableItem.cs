using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.Behaviors;
using MUD.Core.Commands;
using MUD.Core.Events;

namespace MUD.Core.GameObjects
{
    // An item that can be used a number of times with a verb: Food (eat) and Wand (zap, use). The command eat is EatCommand (a default command); zap and use are supplied by the wand itself (WandCommand);
    // this type holds the state (uses left and the most it ever had), the verb, the text of an empty one, and what becomes of the item
    // when the uses run out. What a use does beyond the built-in messages is answered by behaviors on the hook item.used
    // (specs/ITEM_TEMPLATES.md "Usable items"). Stored as the item's flat fields "uses" and "maxUses"; the class discriminator names the subclass.
    public abstract class UsableItem : InventoryItem
    {
        // The words for the item type in an item template (field "usable").
        public static readonly IReadOnlyList<string> Kinds = new[] { Food.KindName, Wand.KindName };

        // A new item of the kind, or null for an unknown kind.
        public static UsableItem Create(string kind)
        {
            if (kind == Food.KindName) { return new Food(); }
            if (kind == Wand.KindName) { return new Wand(); }
            return null;
        }

        [BsonElement("uses")]
        public int Uses { get; set; }

        [BsonElement("maxUses")]
        public int MaxUses { get; set; }

        // The word of the kind in an item template.
        [BsonIgnore]
        public abstract string Kind { get; }

        // The word the player types for the main command of this kind.
        [BsonIgnore]
        public abstract string Verb { get; }

        // The answer when the item is used with no uses left.
        public abstract string EmptyText();

        // The command this item supplies to a living who has it on their person, or null when it supplies none (Food: eat is a default command).
        public virtual ICommand SuppliedCommand() { return null; }

        // Called after the last use was spent and the user was told: what becomes of the item.
        public abstract void RunOut(Living user);

        // Spends one use and raises item.used (an After event: the use is spent whatever a behavior does with it). Returns the uses left.
        public int Use(Living user)
        {
            Uses--;
            EventDispatcher dispatcher = user.World == null ? null : user.World.Events;
            if (dispatcher != null)
            {
                var parties = new List<EventParty>(2)
                {
                    new EventParty("item", this, new[] { BehaviorHooks.ItemUsed }),
                    new EventParty("actor", user, new[] { BehaviorHooks.ItemUsed })
                };
                dispatcher.EmitAfter(EventNames.ItemUsed, parties, new Dictionary<string, object> { { "actor", user.Id }, { "item", Id }, { "uses_left", Uses } });
            }
            return Uses;
        }
    }
}
