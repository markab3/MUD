using System.Collections.Generic;
using System.Linq;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using Xunit;

namespace MUD.Tests
{
    // The creator command dest: what it removes, what it refuses, what is saved and who is told. No Mongo: the fake repositories.
    public class DestCommandTests
    {
        private class DestWitness : Player
        {
            public readonly List<string> Messages = new List<string>();
            public DestWitness(FakePlayerRepo repo, string name) : base(null, null, repo)
            {
                Id = "p." + name;
                PlayerName = name;
                NameKey = name;
                ShortDescription = name;
                Handles = new List<string> { name.ToLowerInvariant() };
                Plurals = new List<string>();
            }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class DestCommandMob : NPC
        {
            public DestCommandMob(string name) : base(null)
            {
                ShortDescription = name;
                Handles = new List<string> { name };
                Plurals = new List<string>();
            }
        }

        private class Scene
        {
            public FakePlayerRepo Players = new FakePlayerRepo();
            public FakeRoomRepo Rooms = new FakeRoomRepo();
            public Room Room;
            public DestWitness Creator;
            public DestWitness Watcher;

            public Scene()
            {
                Room = new Room(Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A long hall." };
                Rooms.Insert(Room);
                Creator = new DestWitness(Players, "cris") { CurrentLocation = Room };
                Creator.Roles.Creator = true;
                Players.Insert(Creator);
                Room.Occupants.Add(Creator);
                Watcher = new DestWitness(Players, "ann") { CurrentLocation = Room };
                Players.Insert(Watcher);
                Room.Occupants.Add(Watcher);
            }

            public InventoryItem Item(string name)
            {
                return new InventoryItem { ShortDescription = name, Handles = new List<string> { name }, Plurals = new List<string>() };
            }

            public DestCommandMob AddMob(string name)
            {
                var mob = new DestCommandMob(name) { CurrentLocation = Room };
                Room.Occupants.Add(mob);
                return mob;
            }

            public string Dest(string line)
            {
                Creator.Messages.Clear();
                Watcher.Messages.Clear();
                var command = new DestCommand();
                command.DoCommand(Creator, command.ParseCommand(Creator, line));
                return string.Join("\n", Creator.Messages);
            }

            public string RoomWasTold() { return string.Join("\n", Watcher.Messages); }
        }

        [Fact]
        public void DestIsACreatorCommandWithHelpThatHasSyntaxAndAnExample()
        {
            var command = new DestCommand();
            Assert.Equal(new[] { "dest" }, command.CommandKeywords);
            Assert.Equal(CommandCategories.Creator, command.CommandCategory);
            Assert.Contains("Syntax: dest <target>", command.HelpText);
            Assert.Contains("Example: dest bread", command.HelpText);
        }

        [Fact]
        public void ANonCreatorIsRefusedAndNothingChanges()
        {
            var scene = new Scene();
            scene.Creator.Roles.Creator = false;
            scene.Room.Items.Add(scene.Item("bread"));

            Assert.Equal("This is a creator only command. How did you get this?!", scene.Dest("dest bread"));
            Assert.Single(scene.Room.Items);
        }

        [Fact]
        public void NoTargetShowsTheSyntax()
        {
            Assert.Equal("Syntax: dest <target>", new Scene().Dest("dest"));
        }

        [Fact]
        public void AnItemInTheRoomIsRemovedAndTheRoomIsSaved()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("bread"));
            scene.Room.SaveState();
            Assert.Single(scene.Rooms.Docs["t.hall"]["Items"].AsBsonArray);

            Assert.Equal("You destroy bread.", scene.Dest("dest bread"));

            Assert.Empty(scene.Room.Items);
            Assert.Empty(scene.Rooms.Docs["t.hall"]["Items"].AsBsonArray);
        }

        [Fact]
        public void TheRoomIsToldWhatTheCreatorDestroyedAndTheCreatorIsNot()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("bread"));

            scene.Dest("dest bread");

            Assert.Equal("cris destroys bread.", scene.RoomWasTold());
        }

        [Fact]
        public void ACarriedItemIsRemovedAndTheCreatorIsSaved()
        {
            var scene = new Scene();
            scene.Creator.Inventory.Add(scene.Item("lamp"));
            scene.Creator.Save(true);
            Assert.Single(scene.Players.Docs["p.cris"]["Inventory"].AsBsonArray);

            Assert.Equal("You destroy lamp.", scene.Dest("dest lamp"));

            Assert.Empty(scene.Creator.Inventory);
            Assert.Empty(scene.Players.Docs["p.cris"]["Inventory"].AsBsonArray);
            Assert.Equal("cris destroys lamp.", scene.RoomWasTold());
        }

        [Fact]
        public void AHeldItemIsRemovedAndTheCreatorIsSaved()
        {
            var scene = new Scene();
            scene.Creator.HeldItems.Add(new HeldItem(scene.Item("sword"), Grip.Both));
            scene.Creator.Save(true);
            Assert.Single(scene.Players.Docs["p.cris"]["HeldItems"].AsBsonArray);

            Assert.Equal("You destroy sword.", scene.Dest("dest sword"));

            Assert.Empty(scene.Creator.HeldItems);
            Assert.Empty(scene.Players.Docs["p.cris"]["HeldItems"].AsBsonArray);
        }

        [Fact]
        public void AWornItemIsRemovedAndTheCreatorIsSaved()
        {
            var scene = new Scene();
            scene.Creator.WornItems.Add(scene.Item("cloak"));
            scene.Creator.Save(true);
            Assert.Single(scene.Players.Docs["p.cris"]["WornItems"].AsBsonArray);

            Assert.Equal("You destroy cloak.", scene.Dest("dest cloak"));

            Assert.Empty(scene.Creator.WornItems);
            Assert.Empty(scene.Players.Docs["p.cris"]["WornItems"].AsBsonArray);
        }

        [Fact]
        public void AnItemMadeFromATemplateLeavesTheTemplateUntouched()
        {
            var scene = new Scene();
            var templates = new FakeItemTemplateRepository();
            var template = new ItemTemplate { Id = "t.bread", Area = "t", Short = "a loaf of bread", Long = "A loaf.", Handles = { "bread" }, Version = 2 };
            templates.Items[template.Id] = template;
            var copy = scene.Item("bread");
            copy.TemplateId = "t.bread";
            copy.TemplateVersion = 2;
            scene.Room.Items.Add(copy);

            scene.Dest("dest bread");

            Assert.Empty(scene.Room.Items);
            Assert.Same(template, templates.Get("t.bread"));
            Assert.Equal(2, templates.Get("t.bread").Version);
            Assert.Equal(0, templates.Inserts);
        }

        [Fact]
        public void AnNpcIsRemovedFromTheRoomAndTheRoomIsToldItsDepartureMessage()
        {
            var scene = new Scene();
            var rat = scene.AddMob("rat");

            Assert.Equal("Rat vanishes.\nYou destroy rat.", scene.Dest("dest rat"));

            Assert.DoesNotContain(rat, scene.Room.Occupants);
            Assert.Null(rat.CurrentLocation);
            Assert.Equal("Rat vanishes.", scene.RoomWasTold());
        }

        [Fact]
        public void WhatAnNpcCarriesGoesWithItAndIsNotDroppedInTheRoom()
        {
            var scene = new Scene();
            var rat = scene.AddMob("rat");
            rat.Inventory.Add(scene.Item("cheese"));
            rat.WornItems.Add(scene.Item("collar"));
            rat.HeldItems.Add(new HeldItem(scene.Item("twig"), Grip.Both));

            scene.Dest("dest rat");

            Assert.Empty(scene.Room.Items);
            Assert.Empty(rat.Inventory);
            Assert.Empty(rat.WornItems);
            Assert.Empty(rat.HeldItems);
        }

        [Fact]
        public void NothingMatchingSaysSoAndChangesNothing()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("bread"));

            Assert.Equal("You cannot find 'cake'.", scene.Dest("dest cake"));
            Assert.Single(scene.Room.Items);
        }

        [Fact]
        public void SeveralMatchesAskForSomethingMoreSpecificAndRemoveNothing()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("bread"));
            scene.Creator.Inventory.Add(scene.Item("bread"));

            Assert.Equal("'bread' matches more than one thing; be more specific.", scene.Dest("dest bread"));
            Assert.Single(scene.Room.Items);
            Assert.Single(scene.Creator.Inventory);
        }

        [Theory]
        [InlineData("dest me")]
        [InlineData("dest here")]
        public void MeAndHereAreNotValidTargets(string line)
        {
            var scene = new Scene();
            Assert.Equal("'me' and 'here' are not valid targets for dest.", scene.Dest(line));
            Assert.Contains(scene.Creator, scene.Room.Occupants);
        }

        [Fact]
        public void APlayerIsRefused()
        {
            var scene = new Scene();
            Assert.Equal("Players are not destroyed with dest.", scene.Dest("dest ann"));
            Assert.Contains(scene.Watcher, scene.Room.Occupants);
        }

        [Fact]
        public void AFeatureIsRefused()
        {
            var scene = new Scene();
            scene.Room.Features.Add(new Feature { ShortDescription = "fountain", Handles = new List<string> { "fountain" }, Plurals = new List<string>() });

            Assert.Equal("Features belong to the room.", scene.Dest("dest fountain"));
            Assert.Single(scene.Room.Features);
        }

        [Fact]
        public void ACorpseIsJustAnItemAndMayBeRemoved()
        {
            var scene = new Scene();
            scene.Room.Items.Add(scene.Item("corpse"));

            Assert.Equal("You destroy corpse.", scene.Dest("dest corpse"));
            Assert.Empty(scene.Room.Items);
        }
    }
}
