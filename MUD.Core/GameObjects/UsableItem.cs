using System.Collections.Generic;
using MUD.Core.Behaviors;
using MUD.Core.Commands;
using MUD.Core.Events;

namespace MUD.Core.GameObjects
{
    // An item that can be used a number of times with a verb: Food (eat) and Wand (zap, use). The command eat is EatCommand (a default command); zap and use
    // are supplied by the wand itself (WandCommand); this type holds the state (uses left and the most it ever had), the verb, the text of an empty one,
    // and what becomes of the item when the uses run out. What a use does beyond the built-in messages is answered by behaviors on the hook item.used
    // (specs/ITEM_TEMPLATES.md "Usable items"). Stored as the item's flat fields "uses" and "maxUses" on the class itself.
    // An interface and not a base class because a Wand is an IHoldable and Food is not (specs/ITEM_KINDS.md section 2): C# has one base class per type.
    public interface IUsable
    {
        // The item itself (the interface is implemented by Food and Wand, which are items).
        InventoryItem Item { get; }

        int Uses { get; set; }

        int MaxUses { get; set; }

        // The word the player types for the main command of this kind.
        string Verb { get; }

        // The answer when the item is used with no uses left.
        string EmptyText();

        // The command this item supplies to a living who has it on their person, or null when it supplies none (Food: eat is a default command).
        ICommand SuppliedCommand();

        // Called after the last use was spent and the user was told: what becomes of the item.
        void RunOut(Living user);

        string ShortDescription { get; }

        // Spends one use and raises item.used (an After event: the use is spent whatever a behavior does with it). Returns the uses left.
        int Use(Living user)
        {
            Uses--;
            EventDispatcher dispatcher = user.World == null ? null : user.World.Events;
            if (dispatcher != null)
            {
                var parties = new List<EventParty>(2)
                {
                    new EventParty("item", Item, new[] { BehaviorHooks.ItemUsed }),
                    new EventParty("actor", user, new[] { BehaviorHooks.ItemUsed })
                };
                dispatcher.EmitAfter(EventNames.ItemUsed, parties, new Dictionary<string, object> { { "actor", user.Id }, { "item", Item.Id }, { "uses_left", Uses } });
            }
            return Uses;
        }
    }
}
