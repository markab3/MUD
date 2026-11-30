using System.Collections.Generic;
using MUD.Core.Behaviors.Catalogue;
using MongoDB.Bson;
using MUD.Core.Events;
using MUD.Core.GameObjects;
using MUD.Core.Behaviors;

namespace MUD.Core.Behaviors.Items
{
    // Food as a behavior any item can carry (replaces the retired Food subclass). The state is the component
    // "food.servings" { servings }; the verb comes from a command.entered entry (food, Food), so the holder can "eat"
    // only while the item is in their inventory. Both are stored with the item, so they survive a restart.
    public sealed class FoodBehavior : ItemVerbBehavior
    {
        public const string Module = "food";
        public const string Type = "Food";

        // The catalogue entry of this behavior; SourceFile is this file, captured at build time (MUD.Contracts.SourcePaths).
        public static BehaviorInfo Info()
        {
            return new BehaviorInfo
            {
                Module = Module,
                Type = Type,
                Title = "Food",
                Summary = "Lets the holder eat the item, one serving at a time.",
                Description = "While the item is in a player's inventory, typing eat or eat (item name) uses up one serving and tells the player and the room. "
                    + "When the last serving is eaten the item is removed from the inventory.\n"
                    + "The item stores its servings in the component food.servings (field servings). The behavior has no settings of its own.",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = BehaviorHooks.CommandEntered, Required = true, Note = "Takes the verb eat for an item the player holds." } },
                AppliesTo = new List<string> { BehaviorKinds.Item },
                Config = new List<BehaviorConfigField>(),
                ExampleJson = "{}",
                Notes = "Also needs the component food.servings. Adding only the entry does not create it, and an item without servings answers that there is nothing left. Removing the entry loses the verb but not the component.",
                SourceFile = MUD.Contracts.SourcePaths.Capture(),
            };
        }

        public const string ComponentFullName = "food.servings";
        public const string ServingsField = "servings";

        public override string[] Verbs { get { return new[] { "eat" }; } }

        // Makes the item edible with the given number of servings (replacing any earlier state).
        public static void Attach(InventoryItem item, int servings)
        {
            item.SetComponent(ComponentFullName, new BsonDocument(ServingsField, servings < 0 ? 0 : servings));
            if (!item.Behaviors.Exists(b => b.HasSameBinding(BehaviorHooks.CommandEntered, Module, Type)))
            {
                item.Behaviors.Add(new BehaviorRef(BehaviorHooks.CommandEntered, Module, Type));
            }
        }

        public static int Servings(InventoryItem item)
        {
            return ReadInt(item, ComponentFullName, ServingsField);
        }

        protected override Verdict Act(Living actor, InventoryItem item, string noun)
        {
            if (noun.Length == 0) { return Verdict.Handled("Eat what? Syntax: eat <object>"); }

            string name = item.ShortDescription;
            int servings = Servings(item);
            if (servings <= 0) { return Verdict.Handled(string.Format("There is nothing left of the {0}.", name)); }

            servings--;
            item.SetComponent(ComponentFullName, new BsonDocument(ServingsField, servings));
            actor.ReceiveMessage(string.Format("You eat some of the {0}.", name));
            actor.CurrentLocation?.TellRoom(string.Format("{0} eats some of the {1}.", actor.ShortDescription, name), new Living[] { actor });

            if (servings <= 0)
            {
                // The last serving: the item is gone, and the player is saved so it stays gone.
                actor.Inventory.Remove(item);
                actor.ReceiveMessage(string.Format("You finish the {0}.", name));
                (actor as Player)?.Save(true);
            }
            return Verdict.Handled();
        }
    }
}
