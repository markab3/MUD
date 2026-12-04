using System;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.NpcTemplates;

namespace MUD.Core.Commands
{
    // 'clone [item|npc] <area>.<local>': makes something from a template (specs/ITEM_TEMPLATES.md, specs/NPC_TEMPLATES.md). An item template
    // puts a copy in the creator's inventory; an NPC template creates an NPC in the creator's room. Not a new command class: this is the
    // existing 'clone' stub, now with a body.
    public class CloneCommand : ICommand
    {
        public const string NoSuchTemplate = "No such item template.";
        public const string NoSuchNpcTemplate = "No such NPC template.";
        public const string NoSuchItemOrNpcTemplate = "No such item or NPC template.";
        public const string BothKinds = "Both an item template and an NPC template have that id. Use clone item <id> or clone npc <id>.";
        public const string NotInARoom = "You are not anywhere to put it.";
        public const string Syntax = "Syntax: clone [item|npc] <area>.<local key>";

        private readonly Func<string, ItemTemplate> _lookupItem;
        private readonly Func<string, NpcTemplate> _lookupNpc;

        // World's DI scan builds the command with the two template repositories.
        public CloneCommand(IItemTemplateRepository items, INpcTemplateRepository npcs) : this(id => items.Get(id), id => npcs.Get(id)) { }

        // Test seams, as for regen and update: the template lookups are supplied instead of built from a database. Internal, so World's DI scan
        // (which only considers public constructors) never sees them. With only an item lookup, no NPC template exists.
        internal CloneCommand(Func<string, ItemTemplate> lookupItem) : this(lookupItem, id => null) { }

        internal CloneCommand(Func<string, ItemTemplate> lookupItem, Func<string, NpcTemplate> lookupNpc)
        {
            _lookupItem = lookupItem;
            _lookupNpc = lookupNpc;
        }

        public string[] CommandKeywords { get => new string[] { "clone" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Creator; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText
        {
            get => "Make something from a template in the library. An item template puts a copy of the item into your inventory: its descriptions, words, components and behaviors are copied from the template as it is now, and later changes to the template do not change it. An NPC template creates an NPC in the room you are standing in, with the descriptions, words, vitals, experience and ability scores of the template (anything the template leaves unset gets the usual default, and its health, stamina and alacrity start full). The NPC has no inventory, behaviors or AI, and it exists only until the core restarts: it is not stored." +
                "\r\n \r\nSyntax: clone <area>.<local key>   (for example: clone temple.brass_lamp)" +
                "\r\n        clone item <area>.<local key>" +
                "\r\n        clone npc <area>.<local key>" +
                "\r\nWithout item or npc the id is looked up as an item template and as an NPC template; if both exist you must say which.";
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Roles creatorStatusObj = commandIssuer.Roles.Creator ? commandIssuer.Roles : null;
            if (creatorStatusObj == null)
            {
                commandIssuer.ReceiveMessage("This is a creator only command. How did you get this?!");
                return;
            }

            string typed = ((commandArgs != null && commandArgs.Length > 0 ? commandArgs[0] as string : null) ?? string.Empty).Trim();
            TemplateReference reference = TemplateReference.Parse(typed);
            if (reference.Id.Length == 0)
            {
                commandIssuer.ReceiveMessage(Syntax);
                return;
            }

            ItemTemplate item = null;
            NpcTemplate npc = null;
            if (reference.MayBeItem && !TryFind("item", () => _lookupItem(reference.Id), commandIssuer, out item)) { return; }
            if (reference.MayBeNpc && !TryFind("NPC", () => _lookupNpc(reference.Id), commandIssuer, out npc)) { return; }

            if (item != null && npc != null) { commandIssuer.ReceiveMessage(BothKinds); }
            else if (item != null) { CloneItem(commandIssuer, item); }
            else if (npc != null) { SpawnNpc(commandIssuer, npc); }
            else { commandIssuer.ReceiveMessage(reference.NotFoundMessage); }
        }

        // Reads one library. False (after telling the creator, without details) when the library cannot be read; found is null when the id is not in it.
        private static bool TryFind<T>(string libraryName, Func<T> read, Living creator, out T found) where T : class
        {
            found = null;
            try { found = read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                creator.ReceiveMessage("The " + libraryName + " template library could not be read (" + ex.GetType().Name + "). See the server log.");
                return false;
            }
            return true;
        }

        private static void CloneItem(Living creator, ItemTemplate template)
        {
            InventoryItem item = template.ToItem();
            creator.Inventory.Add(item);
            // Write-through like 'get': the player is saved so the item survives a restart.
            (creator as Player)?.Save(true);
            creator.ReceiveMessage("You clone " + item.ShortDescription + " (" + template.Id + ", version " + template.Version + ").");
        }

        // The NPC enters the creator's room the normal way (Room.EnterRoom), so every occupant rule applies. It is runtime only: nothing is saved.
        private static void SpawnNpc(Living creator, NpcTemplate template)
        {
            Room room = creator.CurrentLocation;
            if (room == null)
            {
                creator.ReceiveMessage(NotInARoom);
                return;
            }

            NPC npc = template.ToNpc(creator.World);
            npc.CurrentLocation = room;
            npc.CurrentLocationId = room.Id;
            string shortText = npc.ShortDescription ?? string.Empty;
            string appears = (shortText.Length == 0 ? shortText : char.ToUpperInvariant(shortText[0]) + shortText.Substring(1)) + " appears.";
            room.EnterRoom(npc, appears);
            creator.ReceiveMessage("You clone " + npc.ShortDescription + " (" + template.Id + ", version " + template.Version + ").");
        }

        // What the creator typed after 'clone': an id, optionally preceded by 'item' or 'npc' naming the library it is in. Without the word the id
        // may name either kind, and the answers differ (which library is searched, what is said when nothing is found).
        private sealed class TemplateReference
        {
            private enum Kind { Either, Item, Npc }

            private readonly Kind _kind;

            public string Id { get; }

            public bool MayBeItem { get { return _kind != Kind.Npc; } }

            public bool MayBeNpc { get { return _kind != Kind.Item; } }

            public string NotFoundMessage
            {
                get { return _kind == Kind.Item ? NoSuchTemplate : _kind == Kind.Npc ? NoSuchNpcTemplate : NoSuchItemOrNpcTemplate; }
            }

            private TemplateReference(Kind kind, string id)
            {
                _kind = kind;
                Id = id;
            }

            public static TemplateReference Parse(string typed)
            {
                string[] parts = typed.Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[0].Equals("item", StringComparison.OrdinalIgnoreCase)) { return new TemplateReference(Kind.Item, parts[1].Trim()); }
                if (parts.Length == 2 && parts[0].Equals("npc", StringComparison.OrdinalIgnoreCase)) { return new TemplateReference(Kind.Npc, parts[1].Trim()); }
                if (parts.Length == 1 && (parts[0].Equals("item", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("npc", StringComparison.OrdinalIgnoreCase))) { return new TemplateReference(Kind.Either, string.Empty); }
                return new TemplateReference(Kind.Either, typed);
            }
        }
    }
}
