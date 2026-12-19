using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.NpcTemplates;
using Xunit;

namespace MUD.Tests
{
    // The 'clone' command making NPCs from NPC templates (specs/NPC_TEMPLATES.md "Spawning"). In-memory only: nothing here ran against MongoDB
    // or a live game.
    public class CloneNpcTests
    {
        private class CloneNpcRecording : Player
        {
            public List<string> Messages = new List<string>();
            public CloneNpcRecording(World world) : base(world, null, new FakePlayerRepo()) { PlayerName = "Tester"; NameKey = "tester"; ShortDescription = "Tester"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private static CloneNpcRecording Person(bool creator, bool inARoom = true)
        {
            // World's constructor registers global Mongo class maps and races with other tests, so it is skipped.
            var world = (World)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(World));
            world.Players = new List<Player>();
            var p = new CloneNpcRecording(world);
            p.Roles.Creator = creator;
            if (inARoom)
            {
                var room = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
                p.CurrentLocation = room;
                p.CurrentLocationId = room.Id;
                room.EnterRoom(p, "Tester arrives.");
            }
            return p;
        }

        private static NpcTemplate Rat() { return new NpcTemplate { Id = "t.rat", Area = "t", Short = "a grey rat", Long = "A grey rat.", Handles = { "rat" }, Adjectives = { "grey" }, Plurals = { "rats" }, Version = 3 }; }

        private static ItemTemplate Lamp() { return new ItemTemplate { Id = "t.lamp", Area = "t", Short = "a brass lamp", Long = "A brass lamp.", Handles = { "lamp" }, Version = 4 }; }

        private static CloneCommand Command(ItemTemplate item = null, NpcTemplate npc = null)
        {
            return new CloneCommand(id => item != null && item.Id == id ? item : null, id => npc != null && npc.Id == id ? npc : null);
        }

        private static void Run(ICommand command, Living issuer, string input) { command.DoCommand(issuer, command.ParseCommand(issuer, input)); }

        private static NPC TheNpc(CloneNpcRecording p) { return Assert.IsType<NPC>(Assert.Single(p.CurrentLocation.Occupants.Where(o => !(o is Player)))); }

        // ---- syntax forms ----

        [Theory]
        [InlineData("clone npc t.rat")]
        [InlineData("clone t.rat")] // only an NPC template has the id
        public void ANpcIsMadeInTheCreatorsRoom(string input)
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, input);
            Assert.Equal("a grey rat", TheNpc(p).ShortDescription);
            Assert.Empty(p.Inventory);
        }

        [Theory]
        [InlineData("clone item t.lamp")]
        [InlineData("clone t.lamp")] // only an item template has the id
        public void AnItemGoesIntoTheInventory(string input)
        {
            var p = Person(creator: true);
            Run(Command(item: Lamp()), p, input);
            Assert.Equal("a brass lamp", Assert.Single(p.Inventory).ShortDescription);
            Assert.DoesNotContain(p.CurrentLocation.Occupants, o => o is NPC);
            Assert.Contains("You clone a brass lamp (t.lamp, version 4).", p.Messages);
        }

        [Theory]
        [InlineData("parry", "parry")]
        [InlineData("block", "block")]
        [InlineData(null, "dodge")]
        public void TheClonedNpcStartsInTheStanceOfTheTemplate(string templateStance, string expected)
        {
            var p = Person(creator: true);
            var rat = Rat(); rat.Stance = templateStance;
            Run(Command(npc: rat), p, "clone npc t.rat");
            Assert.Equal(expected, TheNpc(p).Stance.Name);
        }

        [Fact]
        public void WhenBothLibrariesHaveTheId_BareCloneDoesNothingAndSaysSo()
        {
            var p = Person(creator: true);
            var npc = Rat(); npc.Id = "t.lamp";
            Run(Command(Lamp(), npc), p, "clone t.lamp");
            Assert.Equal(new[] { "Both an item template and an NPC template have that id. Use clone item <id> or clone npc <id>." }, p.Messages);
            Assert.Empty(p.Inventory);
            Assert.DoesNotContain(p.CurrentLocation.Occupants, o => o is NPC);
        }

        [Fact]
        public void WhenBothLibrariesHaveTheId_TheExplicitFormsPickOne()
        {
            var npc = Rat(); npc.Id = "t.lamp";
            var asItem = Person(creator: true);
            Run(Command(Lamp(), npc), asItem, "clone item t.lamp");
            Assert.Single(asItem.Inventory);
            Assert.DoesNotContain(asItem.CurrentLocation.Occupants, o => o is NPC);

            var asNpc = Person(creator: true);
            Run(Command(Lamp(), npc), asNpc, "clone npc t.lamp");
            Assert.Empty(asNpc.Inventory);
            TheNpc(asNpc);
        }

        [Theory]
        [InlineData("clone t.nothing", "No such item or NPC template.")]
        [InlineData("clone item t.nothing", "No such item template.")]
        [InlineData("clone npc t.nothing", "No such NPC template.")]
        public void AMissingTemplateIsReportedPerForm(string input, string expected)
        {
            var p = Person(creator: true);
            Run(Command(), p, input);
            Assert.Equal(new[] { expected }, p.Messages);
            Assert.Empty(p.Inventory);
            Assert.DoesNotContain(p.CurrentLocation.Occupants, o => o is NPC);
        }

        [Fact]
        public void AnItemIdIsNotFoundByCloneNpc_AndAnNpcIdIsNotFoundByCloneItem()
        {
            var p = Person(creator: true);
            var command = Command(Lamp(), Rat());
            Run(command, p, "clone npc t.lamp");
            Run(command, p, "clone item t.rat");
            Assert.Equal(new[] { "No such NPC template.", "No such item template." }, p.Messages);
        }

        [Theory]
        [InlineData("clone")]
        [InlineData("clone npc")]
        [InlineData("clone item   ")]
        public void NoIdGivesTheSyntax(string input)
        {
            var p = Person(creator: true);
            int reads = 0;
            Run(new CloneCommand(id => { reads++; return Lamp(); }, id => { reads++; return Rat(); }), p, input);
            Assert.Equal(new[] { "Syntax: clone [item|npc] <area>.<local key>" }, p.Messages);
            Assert.Equal(0, reads);
        }

        [Fact]
        public void ANonCreatorIsRefused_AndNeitherLibraryIsRead()
        {
            var p = Person(creator: false);
            int reads = 0;
            Run(new CloneCommand(id => { reads++; return Lamp(); }, id => { reads++; return Rat(); }), p, "clone npc t.rat");
            Assert.Equal(new[] { "This is a creator only command. How did you get this?!" }, p.Messages);
            Assert.Equal(0, reads);
            Assert.DoesNotContain(p.CurrentLocation.Occupants, o => o is NPC);
        }

        [Fact]
        public void ACreatorWhoIsNotInARoomGetsNothingAndIsTold()
        {
            var p = Person(creator: true, inARoom: false);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            Assert.Equal(new[] { "You are not anywhere to put it." }, p.Messages);
        }

        [Fact]
        public void AnItemCanStillBeClonedWithoutARoom()
        {
            var p = Person(creator: true, inARoom: false);
            Run(Command(item: Lamp()), p, "clone item t.lamp");
            Assert.Single(p.Inventory);
        }

        // ---- library failures ----

        [Theory]
        [InlineData("clone npc t.rat", "NPC")]
        [InlineData("clone item t.lamp", "item")]
        [InlineData("clone t.rat", "item")] // a bare id reads the item library first
        public void ALibraryThatCannotBeRead_ReportsWithoutDetails_AndMakesNothing(string input, string library)
        {
            var p = Person(creator: true);
            var command = new CloneCommand(id => throw new InvalidOperationException("secret connection text"), id => throw new InvalidOperationException("secret connection text"));
            Run(command, p, input);
            var message = Assert.Single(p.Messages);
            Assert.Contains("The " + library + " template library could not be read", message);
            Assert.DoesNotContain("secret", message);
            Assert.Empty(p.Inventory);
            Assert.DoesNotContain(p.CurrentLocation.Occupants, o => o is NPC);
        }

        [Fact]
        public void ABareIdWithAnUnreadableNpcLibraryDoesNotCloneTheItem()
        {
            var p = Person(creator: true);
            Run(new CloneCommand(id => Lamp(), id => throw new InvalidOperationException("db down")), p, "clone t.lamp");
            Assert.Contains("The NPC template library could not be read", Assert.Single(p.Messages));
            Assert.Empty(p.Inventory);
        }

        // ---- what the NPC gets ----

        [Fact]
        public void TheNpcGetsTheTemplatesDescriptionsAndWords_AndRemembersTheTemplate()
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            NPC npc = TheNpc(p);
            Assert.Equal(("a grey rat", "A grey rat."), (npc.ShortDescription, npc.LongDescription));
            Assert.Equal(new[] { "rat" }, npc.Handles);
            Assert.Equal(new[] { "grey" }, npc.Adjectives);
            Assert.Equal(new[] { "rats" }, npc.Plurals);
            Assert.Equal(("t.rat", (int?)3), (npc.TemplateId, npc.TemplateVersion));
            Assert.Empty(npc.Inventory);
            Assert.Empty(npc.Behaviors);
            Assert.Empty(npc.Components);
            Assert.Same(p.World, npc.World);
            Assert.Equal(p.CurrentLocation.Id, npc.CurrentLocationId);
        }

        [Fact]
        public void StatsSetOnTheTemplateAreUsed_AndCurrentValuesStartAtTheMaxima()
        {
            var t = Rat();
            t.MaxHealth = 300; t.MaxStamina = 200; t.MaxAlacrity = 100; t.Experience = 5_000_000_000;
            t.Strength = 18; t.Dexterity = 7; t.Intelligence = 3; t.Wisdom = 255; t.Constitution = 0; t.Charisma = 12;
            var p = Person(creator: true);
            Run(Command(npc: t), p, "clone npc t.rat");
            NPC n = TheNpc(p);
            Assert.Equal((300, 200, 100), ((int)n.MaxHealth, (int)n.MaxStamina, (int)n.MaxAlacrity));
            Assert.Equal((300, 200, 100), ((int)n.Health, (int)n.Stamina, (int)n.Alacrity));
            Assert.Equal(5_000_000_000, n.Experience);
            Assert.Equal(new[] { 18, 7, 3, 255, 0, 12 }, new[] { n.Strength, n.Dexterity, n.Intelligence, n.Wisdom, n.Constitution, n.Charisma }.Select(b => (int)b));
        }

        [Fact]
        public void StatsNotSetOnTheTemplateGetTheLivingDefaults()
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            NPC n = TheNpc(p);
            var fresh = new NPC(null);
            Assert.Equal((fresh.MaxHealth, fresh.MaxStamina, fresh.MaxAlacrity, fresh.Experience), (n.MaxHealth, n.MaxStamina, n.MaxAlacrity, n.Experience));
            Assert.Equal((fresh.Health, fresh.Stamina, fresh.Alacrity), (n.Health, n.Stamina, n.Alacrity));
            Assert.Equal(new[] { fresh.Strength, fresh.Dexterity, fresh.Intelligence, fresh.Wisdom, fresh.Constitution, fresh.Charisma },
                new[] { n.Strength, n.Dexterity, n.Intelligence, n.Wisdom, n.Constitution, n.Charisma });
            Assert.Equal(NpcTemplateRules.DefaultAbility, n.Strength);
            Assert.Equal(NpcTemplateRules.DefaultVital, n.MaxHealth);
        }

        [Fact]
        public void ZeroIsAValueNotUnset()
        {
            var t = Rat(); t.Strength = 0; t.Experience = 0; t.MaxHealth = 0;
            var p = Person(creator: true);
            Run(Command(npc: t), p, "clone npc t.rat");
            Assert.Equal(0, TheNpc(p).Strength);
            // Living keeps a maximum within 1..1000, so a template maximum of 0 is clamped there (not by this command).
            Assert.Equal(1, TheNpc(p).MaxHealth);
        }

        [Fact]
        public void ChangingTheTemplateAfterwardsDoesNotChangeTheNpc()
        {
            var t = Rat();
            var p = Person(creator: true);
            Run(Command(npc: t), p, "clone npc t.rat");
            t.Handles.Add("vermin"); t.Short = "a white rat";
            Assert.Equal("a grey rat", TheNpc(p).ShortDescription);
            Assert.Equal(new[] { "rat" }, TheNpc(p).Handles);
        }

        // ---- messages and the room ----

        [Fact]
        public void TheCreatorAndTheRoomAreTold()
        {
            var p = Person(creator: true);
            var watcher = new CloneNpcRecording(p.World) { PlayerName = "Watcher" };
            p.CurrentLocation.EnterRoom(watcher, "Watcher arrives.");
            p.Messages.Clear(); watcher.Messages.Clear();

            Run(Command(npc: Rat()), p, "clone npc t.rat");

            Assert.Equal(new[] { "A grey rat appears.", "You clone a grey rat (t.rat, version 3)." }, p.Messages);
            Assert.Equal(new[] { "A grey rat appears." }, watcher.Messages);
        }

        [Fact]
        public void TheCreatorIsToldWithTheRightArticle()
        {
            var t = Rat(); t.Short = "an old rat";
            var p = Person(creator: true);
            Run(Command(npc: t), p, "clone npc t.rat");
            Assert.Contains("You clone an old rat (t.rat, version 3).", p.Messages);
            Assert.Contains("An old rat appears.", p.Messages);
        }

        [Fact]
        public void LookListsTheNpc_AndLookByHandleFindsIt()
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            p.Messages.Clear();

            var look = new LookCommand();
            Run(look, p, "look");
            Assert.Contains("a grey rat is here.", p.Messages.Single());

            p.Messages.Clear();
            Run(look, p, "look rat");
            Assert.Contains("a grey rat", p.Messages.Single());
            Assert.DoesNotContain("There is no", p.Messages.Single());

            p.Messages.Clear();
            Run(look, p, "look grey rat");
            Assert.DoesNotContain("There is no", p.Messages.Single());
        }

        [Fact]
        public void TwoSpawnsMakeTwoIndependentNpcs()
        {
            var p = Person(creator: true);
            var command = Command(npc: Rat());
            Run(command, p, "clone npc t.rat");
            Run(command, p, "clone npc t.rat");

            List<NPC> npcs = p.CurrentLocation.Occupants.OfType<NPC>().ToList();
            Assert.Equal(2, npcs.Count);
            Assert.NotEqual(npcs[0].Id, npcs[1].Id);
            npcs[0].Wounds.Add(new MUD.Core.Wounds.Wound { Type = "gash", Remaining = 5 });
            npcs[0].Handles.Add("fat");
            Assert.Empty(npcs[1].Wounds);
            Assert.Equal(npcs[1].MaxHealth, npcs[1].Health);
            Assert.DoesNotContain("fat", npcs[1].Handles);
        }

        // ---- the removal path ----

        [Fact]
        public void RemovingAnNpcTakesItOutOfTheRoomAndTellsTheRoom()
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            NPC npc = TheNpc(p);
            Room room = p.CurrentLocation;
            p.Messages.Clear();

            Assert.True(npc.RemoveFromWorld("A grey rat vanishes."));

            Assert.DoesNotContain(npc, room.Occupants);
            Assert.Equal(new[] { "A grey rat vanishes." }, p.Messages);
            Assert.Null(npc.CurrentLocation);
            Assert.Null(npc.CurrentLocationId);
            Run(new LookCommand(), p, "look rat");
            Assert.Contains("There is no", p.Messages.Last());
        }

        [Fact]
        public void RemovingAnNpcWithoutAMessageIsSilent_AndRemovingTwiceIsHarmless()
        {
            var p = Person(creator: true);
            Run(Command(npc: Rat()), p, "clone npc t.rat");
            NPC npc = TheNpc(p);
            p.Messages.Clear();
            Assert.True(npc.RemoveFromWorld());
            Assert.Empty(p.Messages);
            Assert.False(npc.RemoveFromWorld());
        }

        [Fact]
        public void RemovingAnNpcLeavesTheOtherNpcAndThePlayerInTheRoom()
        {
            var p = Person(creator: true);
            var command = Command(npc: Rat());
            Run(command, p, "clone npc t.rat");
            Run(command, p, "clone npc t.rat");
            List<NPC> npcs = p.CurrentLocation.Occupants.OfType<NPC>().ToList();
            npcs[0].RemoveFromWorld();
            Assert.Equal(new Living[] { p, npcs[1] }, p.CurrentLocation.Occupants);
        }

        // ---- help text ----

        [Fact]
        public void TheHelpSaysAllThreeFormsAndThatTheNpcIsNotStored()
        {
            string help = Command().HelpText;
            Assert.Contains("clone item <area>.<local key>", help);
            Assert.Contains("clone npc <area>.<local key>", help);
            Assert.Contains("until the core restarts", help);
            Assert.Contains("not stored", help);
        }
    }
}
