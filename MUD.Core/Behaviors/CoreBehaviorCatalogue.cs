using System.Collections.Generic;
using MUD.Core.Components;

namespace MUD.Core.Behaviors
{
    /// <summary>
    /// The metadata of the behaviors that ship inside core (specs/BEHAVIOR_CATALOGUE.md). InProcessBehaviorRegistry.CreateShared registers each
    /// handler together with the info built here, so a core behavior cannot exist without it. The config field names must equal the keys the
    /// behavior's class reads: MUD.Tests/BehaviorCatalogueTests compares them with the string literals in the class source.
    /// </summary>
    public static class CoreBehaviorCatalogue
    {
        private static BehaviorConfigField Text(string name, string description, string defaultValue = null, bool required = false)
        {
            return new BehaviorConfigField { Name = name, Type = BehaviorFieldTypes.String, Required = required, Default = defaultValue == null ? string.Empty : "\"" + defaultValue + "\"", Description = description };
        }

        public static BehaviorInfo Bleeding()
        {
            return new BehaviorInfo
            {
                Module = BleedingStatus.Module,
                Type = BleedingStatus.Type,
                Title = "Bleeding",
                Summary = "Counts down a living's bleeding and ends it.",
                Description = "Each heartbeat the living is told that it keeps bleeding and the remaining duration of the component status.bleeding goes down by one. "
                    + "When it reaches zero the component and this entry are removed and the living is told that the flow of blood stops.\n"
                    + "The game attaches this entry itself when a living starts bleeding, together with the component. It has no settings.",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = BehaviorHooks.Heartbeat, Required = true, Note = "Counts the duration down once per heartbeat." } },
                AppliesTo = new List<string> { BehaviorKinds.Living },
                Config = new List<BehaviorConfigField>(),
                ExampleJson = "{}",
                Notes = "Reads and writes the component status.bleeding (field duration). An entry added by hand without that component removes itself on the next heartbeat.",
            };
        }

        public static BehaviorInfo Food()
        {
            return new BehaviorInfo
            {
                Module = FoodBehavior.Module,
                Type = FoodBehavior.Type,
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
            };
        }

        public static BehaviorInfo Wand()
        {
            return new BehaviorInfo
            {
                Module = WandBehavior.Module,
                Type = WandBehavior.Type,
                Title = "Wand",
                Summary = "Lets the holder zap or use the item, spending one charge.",
                Description = "While the item is in a player's inventory, typing zap, use, zap (item name) or use (item name) spends one charge. "
                    + "A wand with no charges left fizzles and stays in the inventory. A zap has no other effect yet.\n"
                    + "The item stores its charges in the component wand.charges (fields current and max). The behavior has no settings of its own.",
                Hooks = new List<BehaviorHookInfo> { new BehaviorHookInfo { Hook = BehaviorHooks.CommandEntered, Required = true, Note = "Takes the verbs zap and use for an item the player holds." } },
                AppliesTo = new List<string> { BehaviorKinds.Item },
                Config = new List<BehaviorConfigField>(),
                ExampleJson = "{}",
                Notes = "Also needs the component wand.charges. Adding only the entry does not create it, and a wand without charges fizzles. Removing the entry loses the verbs but not the component.",
            };
        }

        public static BehaviorInfo SecretExit()
        {
            var config = new List<BehaviorConfigField>
            {
                Text("discovery", "The id of the discovery flag a player needs before the control answers. A search entry of the room grants it.", required: true),
                Text("to", "The key of the room the opened exit leads to.", required: true),
                Text("verb", "The word that triggers the control.", "press"),
                Text("noun", "The name of the control, typed after the verb.", "button"),
                Text("dir", "The name of the exit that opens.", "down"),
                new BehaviorConfigField { Name = "open_for_s", Type = BehaviorFieldTypes.Integer, Default = "60", Min = 1, Description = "How many seconds the exit stays open (measured to the next heartbeat)." },
                Text("press_msg", "Shown to the player who triggers it. Default: You press the (noun)."),
                Text("open_msg", "Shown to the room when the exit opens. Default: A hidden passage opens, leading (dir)."),
                Text("already_open_msg", "Shown when the exit is already open. Default: The way (dir) is already open."),
                Text("close_msg", "Shown to the room when the exit closes. Default: The way (dir) grinds shut again."),
                Text("close_dest_msg", "Shown in the destination room when the exit closes. Default: Far away, the passage grinds shut."),
            };
            return new BehaviorInfo
            {
                Module = SecretExitBehavior.Module,
                Type = SecretExitBehavior.Type,
                Title = "Secret exit",
                Summary = "A hidden control in a room opens a timed exit for players who found it.",
                Description = "A player who has found the discovery flag of this room can type the verb and noun (default: press button) to open an exit to another room for a short time. "
                    + "A player without the flag gets the normal answer of the game, so nothing shows that the control exists. The flag is granted by a search entry of the room.\n"
                    + "The room needs the entry under both hooks with the same config: command.entered takes the verb, heartbeat closes the exit when its time is up.",
                Hooks = new List<BehaviorHookInfo>
                {
                    new BehaviorHookInfo { Hook = BehaviorHooks.CommandEntered, Required = true, Note = "Takes the typed verb and noun and opens the exit." },
                    new BehaviorHookInfo { Hook = BehaviorHooks.Heartbeat, Required = true, Note = "Closes the exit when its time is up (at most one heartbeat late)." },
                },
                AppliesTo = new List<string> { BehaviorKinds.Room },
                Config = config,
                ExampleJson = "{\"discovery\":\"hidden_lever\",\"to\":\"cellar.vault\",\"verb\":\"press\",\"noun\":\"button\",\"dir\":\"down\",\"open_for_s\":60}",
                Notes = "The opened exit is never stored: a restart starts closed. The discovery flag is player state and comes from a search entry, not from this behavior.",
            };
        }
    }
}
