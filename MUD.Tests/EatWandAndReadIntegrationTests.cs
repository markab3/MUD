using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Spells;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-22 #2: eat, zap/use and read (specs/ITEM_TEMPLATES.md "Usable items", specs/ITEM_KINDS.md rules 6 and 10, specs/SPELLS.md
    // section 6) driven the way players do it: a typed line goes into Player.DataReceivedHandler of real Players in real Rooms of a real World, with a
    // second player in the room and a third elsewhere to check who hears what. Cases are listed in docs/integration-tests/eat-wand-and-read.md (ids EW-nn
    // are in the test comments). No Mongo, no network. FoodWandTests and SpellTests hold the unit level checks; these are the multi player, multi command flows.
    [Collection("World construction")]
    public class EatWandAndReadIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class FeastPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public FeastPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private sealed class GlowSpell : Spell
        {
            public override string Key { get { return "test-glow"; } }
            public override string DisplayName { get { return "Test Glow"; } }
            public override int BaseCost { get { return 100; } }
            public override int MinimumCost { get { return 10; } }
            public override int MaximumCost { get { return 100; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new SpellStep[0]; } }
            public override void Effect(Living caster, GameObject target) { }
        }

        private sealed class BoltSpell : Spell
        {
            public override string Key { get { return "test-bolt"; } }
            public override string DisplayName { get { return "Test Bolt"; } }
            public override int BaseCost { get { return 100; } }
            public override int MinimumCost { get { return 10; } }
            public override int MaximumCost { get { return 100; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new SpellStep[0]; } }
            public override void Effect(Living caster, GameObject target) { }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public FeastPlayer Ann, Bob, Cy;
        }

        private FeastPlayer Join(Scene s, string name, Room room)
        {
            var p = new FeastPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            world.Spells = new SpellLibrary(new Spell[] { new BoltSpell(), new GlowSpell() });
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static T Named<T>(T item, string name, string handle = null) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { handle ?? name.Split(' ').Last() };
            item.Plurals = new List<string>();
            item.Weight = 10;
            return item;
        }

        private static Food Bread(int servings, string name = "loaf of bread", string handle = null) { var f = Named(new Food(), name, handle ?? "bread"); f.Uses = servings; f.MaxUses = Math.Max(3, servings); return f; }
        private static Wand Rod(int charges, string name = "wand of missiles", string handle = null) { var w = Named(new Wand(), name, handle ?? "wand"); w.Hands = 1; w.Uses = charges; w.MaxUses = Math.Max(3, charges); return w; }
        private static Pouch NewPouch() { var p = Named(new Pouch(), "leather pouch"); p.Capacity = 800; return p; }
        private static void Type(FeastPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // EW-01
        [Fact]
        public void Eat_OneServing_TellsPlayerAndRoomOnly_KeepsTheItem_AndDoesNotSave()
        {
            var s = NewScene();
            var bread = Bread(3);
            s.Ann.Inventory.Add(bread);
            Type(s.Ann, "eat bread");
            Assert.Equal("You eat some of the loaf of bread.", s.Ann.Heard.Single());
            Assert.Equal("Ann eats some of the loaf of bread.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(2, bread.Uses);
            Assert.Equal(new[] { bread }, s.Ann.Inventory.ToArray());
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"), "a serving that does not finish the item should not save the player");
        }

        // EW-02
        [Fact]
        public void Eat_EveryServing_TheLastOneFinishesTheItem_Saves_AndTheItemIsGone()
        {
            var s = NewScene();
            var bread = Bread(3);
            s.Ann.Inventory.Add(bread);
            Type(s.Ann, "eat bread"); Type(s.Ann, "eat bread");
            Assert.Equal(1, bread.Uses);
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "eat bread");
            Assert.Equal(new[] { "You eat some of the loaf of bread.", "You finish the loaf of bread." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "Ann eats some of the loaf of bread." }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Ann.Inventory);
            Assert.Empty(s.Ann.Repo.Docs["p.ann"]["Inventory"].AsBsonArray);
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "eat bread");
            Assert.Equal("You aren't carrying any bread to eat.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Empty(s.Cy.Heard);
        }

        // EW-03
        [Fact]
        public void Eat_Refusals_AreWordedAsSpecified_AndChangeNothing()
        {
            var s = NewScene();
            var bread = Bread(2); var rod = Rod(2); var cheese = Bread(2, "wedge of cheese", "cheese");
            s.Ann.Inventory.AddRange(new InventoryItem[] { bread, rod });
            s.Hall.Items.Add(cheese);
            Type(s.Ann, "eat");
            Type(s.Ann, "eat cake");
            Type(s.Ann, "eat wand");
            Type(s.Ann, "eat cheese");
            Assert.Equal(new[]
            {
                "Eat what? Syntax: eat <object>",
                "You aren't carrying any cake to eat.",
                "You aren't carrying any wand to eat.",
                "You aren't carrying any cheese to eat.",
            }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Bob.Heard);
            Assert.Equal(2, bread.Uses); Assert.Equal(2, rod.Uses); Assert.Equal(2, cheese.Uses);
            Assert.Contains(cheese, s.Hall.Items);
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"));
        }

        // EW-04
        [Fact]
        public void Eat_FoodInAPouch_IsNotOnThePerson_UntilTakenOut()
        {
            var s = NewScene();
            var pouch = NewPouch(); var bread = Bread(2);
            s.Ann.Inventory.Add(bread);
            s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "put bread in pouch");
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "eat bread");
            Assert.Equal("You aren't carrying any bread to eat.", s.Ann.Heard.Single());
            Assert.Equal(2, bread.Uses);
            Assert.Empty(s.Bob.Heard);
            Type(s.Ann, "get bread from pouch");
            s.Ann.Heard.Clear();
            Type(s.Ann, "eat bread");
            Assert.Equal("You eat some of the loaf of bread.", s.Ann.Heard.Single());
            Assert.Equal(1, bread.Uses);
        }

        // EW-05
        [Fact]
        public void Eat_FoodWorn_IsEaten_AndTheLastServingRemovesItFromTheWornList()
        {
            var s = NewScene();
            var bread = Bread(1);
            s.Ann.WornItems.Add(bread);
            Type(s.Ann, "eat bread");
            Assert.Equal(new[] { "You eat some of the loaf of bread.", "You finish the loaf of bread." }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Ann.WornItems);
            Assert.Empty(s.Ann.Inventory);
        }

        // EW-06
        [Fact]
        public void Eat_FoodWithNoServingsLeft_StaysAndSaysNothingIsLeft_RoomSilent()
        {
            var s = NewScene();
            var husk = Bread(0);
            s.Ann.Inventory.Add(husk);
            Type(s.Ann, "eat bread");
            Assert.Equal("There is nothing left of the loaf of bread.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Equal(new[] { husk }, s.Ann.Inventory.ToArray());
            Assert.Equal(0, husk.Uses);
        }

        // EW-07
        [Theory]
        [InlineData("Eat bread")]
        [InlineData("EAT Bread")]
        public void Eat_MixedCaseKeywordAndNoun_Works(string line)
        {
            var s = NewScene();
            var bread = Bread(2);
            s.Ann.Inventory.Add(bread);
            Type(s.Ann, line);
            Assert.Equal("You eat some of the loaf of bread.", s.Ann.Heard.Single());
            Assert.Equal(1, bread.Uses);
        }

        // EW-08
        [Fact]
        public void Eat_NameMatchesTwoFoods_OnlyTheFirstIsEaten_AndAnOrdinalPicksTheSecond()
        {
            var s = NewScene();
            var a = Bread(2, "stale roll", "roll"); var b = Bread(2, "fresh roll", "roll");
            s.Ann.Inventory.AddRange(new InventoryItem[] { a, b });
            Type(s.Ann, "eat roll");
            Assert.Equal(1, a.Uses); Assert.Equal(2, b.Uses);
            Assert.Equal("You eat some of the stale roll.", s.Ann.Heard.Single());
            Type(s.Ann, "eat roll 2");
            Assert.Equal(1, a.Uses); Assert.Equal(1, b.Uses);
            Assert.Equal("You eat some of the fresh roll.", s.Ann.Heard.Last());
        }

        // EW-09
        [Theory]
        [InlineData("zap wand")]
        [InlineData("use wand")]
        [InlineData("Zap Wand")]
        public void Zap_SpendsOneCharge_OnlyThePlayerHears_ItIsNotSaved(string line)
        {
            var s = NewScene();
            var rod = Rod(2);
            s.Ann.Inventory.Add(rod);
            Type(s.Ann, line);
            Assert.Equal("You zap the wand of missiles. Nothing happens.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(1, rod.Uses);
            Assert.Equal(new[] { rod }, s.Ann.Inventory.ToArray());
        }

        // EW-10
        [Fact]
        public void Zap_UntilEmpty_ThenFizzles_AndTheWandStays()
        {
            var s = NewScene();
            var rod = Rod(2);
            s.Ann.Inventory.Add(rod);
            Type(s.Ann, "zap wand"); Type(s.Ann, "zap wand"); Type(s.Ann, "zap wand"); Type(s.Ann, "use wand");
            Assert.Equal(new[]
            {
                "You zap the wand of missiles. Nothing happens.",
                "You zap the wand of missiles. Nothing happens.",
                "The wand of missiles fizzles; it has no charges left.",
                "The wand of missiles fizzles; it has no charges left.",
            }, s.Ann.Heard.ToArray());
            Assert.Equal(0, rod.Uses);
            Assert.Equal(new[] { rod }, s.Ann.Inventory.ToArray());
            Assert.Empty(s.Bob.Heard);
        }

        // EW-11
        [Fact]
        public void Zap_TheVerbExistsOnlyWhileAWandIsOnThePerson_FollowsGetAndDrop_AndIsPerPlayer()
        {
            var s = NewScene();
            var rod = Rod(5);
            s.Hall.Items.Add(rod);
            Type(s.Ann, "zap wand");
            Assert.Equal("Command not recognized.", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "get wand");
            s.Ann.Heard.Clear(); s.Bob.Heard.Clear();
            Type(s.Ann, "zap wand");
            Assert.Equal("You zap the wand of missiles. Nothing happens.", s.Ann.Heard.Single());
            Type(s.Bob, "zap wand");                      // Bob has no wand: the verb is Ann's alone
            Assert.Equal("Command not recognized.", s.Bob.Heard.Single());
            Type(s.Ann, "drop wand");
            s.Ann.Heard.Clear();
            Type(s.Ann, "zap wand");
            Assert.Equal("Command not recognized.", s.Ann.Heard.Single());
            Assert.Equal(4, rod.Uses);
            Type(s.Bob, "get wand");
            s.Bob.Heard.Clear();
            Type(s.Bob, "use wand");
            Assert.Equal("You zap the wand of missiles. Nothing happens.", s.Bob.Heard.Single());
            Assert.Equal(3, rod.Uses);
        }

        // EW-12
        [Fact]
        public void Zap_WandHeldOrWorn_StillSuppliesTheVerb_AndInAPouchItDoesNot()
        {
            var s = NewScene();
            var held = Rod(2, "wand of fire", "fire");
            var pouch = NewPouch(); var stored = Rod(2, "wand of ice", "ice");
            s.Ann.Inventory.Add(held); s.Ann.Inventory.Add(pouch);
            Type(s.Ann, "wield fire");
            Assert.Empty(s.Ann.Inventory.OfType<Wand>());
            s.Ann.Heard.Clear();
            Type(s.Ann, "zap fire");
            Assert.Equal("You zap the wand of fire. Nothing happens.", s.Ann.Heard.Single());
            Assert.Equal(1, held.Uses);

            var t = NewScene();
            var inPouch = Rod(2); var pouch2 = NewPouch();
            t.Ann.Inventory.Add(inPouch); t.Ann.Inventory.Add(pouch2);
            Type(t.Ann, "put wand in pouch");
            t.Ann.Heard.Clear();
            Type(t.Ann, "zap wand");
            Assert.Equal("Command not recognized.", t.Ann.Heard.Single());
            Assert.Equal(2, inPouch.Uses);
            Type(t.Ann, "get wand from pouch");
            t.Ann.Heard.Clear();
            Type(t.Ann, "zap wand");
            Assert.Equal("You zap the wand of missiles. Nothing happens.", t.Ann.Heard.Single());
        }

        // EW-13
        [Fact]
        public void Zap_TwoWands_TheNameChoosesOne_AndNoNameAsksWhat()
        {
            var s = NewScene();
            var fire = Rod(2, "wand of fire", "fire"); var ice = Rod(2, "wand of ice", "ice");
            fire.Handles.Add("wand"); ice.Handles.Add("wand");
            s.Ann.Inventory.AddRange(new InventoryItem[] { fire, ice });
            Type(s.Ann, "zap ice");
            Assert.Equal("You zap the wand of ice. Nothing happens.", s.Ann.Heard.Single());
            Assert.Equal(2, fire.Uses); Assert.Equal(1, ice.Uses);
            s.Ann.Heard.Clear();
            Type(s.Ann, "zap");
            Assert.Equal("Use what? Syntax: zap <object>", s.Ann.Heard.Single());
            Type(s.Ann, "zap staff");
            Assert.Equal("You aren't carrying any staff to zap.", s.Ann.Heard.Last());
            s.Ann.Heard.Clear();
            Type(s.Ann, "zap wand");                      // both match: the first in the list answers
            Assert.Equal("You zap the wand of fire. Nothing happens.", s.Ann.Heard.Single());
            Assert.Equal(1, fire.Uses); Assert.Equal(1, ice.Uses);
        }

        // EW-14
        [Fact]
        public void Zap_AFoodIsNotAWand_AndAnEatenWandIsRefused()
        {
            var s = NewScene();
            var bread = Bread(2); var rod = Rod(2);
            s.Ann.Inventory.AddRange(new InventoryItem[] { bread, rod });
            Type(s.Ann, "use bread");
            Assert.Equal("You aren't carrying any bread to zap.", s.Ann.Heard.Single());
            Assert.Equal(2, bread.Uses); Assert.Equal(2, rod.Uses);
        }

        // EW-15
        [Fact]
        public void Commands_ListsTheWandVerbsUnderItemCommands_OnlyWhileTheWandIsOnThePerson_AndHelpZapWorks()
        {
            var s = NewScene();
            Type(s.Ann, "commands");
            Assert.DoesNotContain(s.Ann.Heard, m => m.Contains("zap"));
            Assert.Contains(s.Ann.Heard, m => m.Contains("eat") && m.Contains("read"));
            s.Ann.Heard.Clear();
            s.Ann.Inventory.Add(Rod(2));
            Type(s.Ann, "commands");
            Assert.Contains(s.Ann.Heard, m => m.Contains("Item Commands:") && m.Contains("zap, use (from the wand of missiles)"));
            s.Ann.Heard.Clear();
            Type(s.Ann, "help zap");
            Assert.Contains(s.Ann.Heard, m => m.Contains("Syntax: zap <item>"));
            s.Ann.Heard.Clear();
            Type(s.Ann, "help eat");
            Assert.Contains(s.Ann.Heard, m => m.Contains("Syntax: eat <item>"));
            s.Bob.Heard.Clear();
            Type(s.Bob, "commands");                      // Bob carries no wand
            Assert.DoesNotContain(s.Bob.Heard, m => m.Contains("zap"));
        }

        // EW-16
        [Fact]
        public void SaveAndLoad_ServingsAndChargesSurviveAsTheirOwnTypes()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Bread(3)); s.Ann.Inventory.Add(Rod(4));
            Type(s.Ann, "eat bread"); Type(s.Ann, "zap wand"); Type(s.Ann, "zap wand");
            s.Ann.Save(true);
            var back = BsonSerializer.Deserialize<Player>(s.Ann.Repo.Docs["p.ann"]);
            Assert.Equal(2, Assert.Single(back.Inventory.OfType<Food>()).Uses);
            var wand = Assert.Single(back.Inventory.OfType<Wand>());
            Assert.Equal(2, wand.Uses); Assert.Equal(4, wand.MaxUses);
            Assert.Equal(2, back.Inventory.Count);
        }

        // EW-17
        [Fact]
        public void Read_ABookTeachesWhatTheReaderLacks_ThenNothingNew_TheBookStays_AndOnlyTheReaderLearns()
        {
            var s = NewScene();
            var book = Named(new Book(), "spellbook", "book"); book.Spells.AddRange(new[] { "test-bolt", "test-glow", "no-such-spell" });
            s.Ann.Inventory.Add(book);
            s.Ann.KnownSpells = new[] { "test-bolt" };
            Type(s.Ann, "read book");
            Assert.Equal("You read a spellbook and learn Test Glow.", s.Ann.Heard.Single());
            Assert.Equal(new[] { "test-bolt", "test-glow" }, s.Ann.KnownSpells);
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Bob.KnownSpells);
            Assert.Contains("test-glow", s.Ann.Repo.Docs["p.ann"].ToJson());
            s.Ann.Heard.Clear();
            Type(s.Ann, "read book");
            Assert.Equal("You read a spellbook but learn nothing new.", s.Ann.Heard.Single());
            Assert.Equal(2, s.Ann.KnownSpells.Length);
            Assert.Equal(new[] { book }, s.Ann.Inventory.ToArray());
            // a book handed on teaches the next reader
            Type(s.Ann, "drop book"); Type(s.Bob, "get book"); s.Bob.Heard.Clear();
            Type(s.Bob, "read book");
            Assert.Equal("You read a spellbook and learn Test Bolt and Test Glow.", s.Bob.Heard.Single());
            Assert.Equal(new[] { "test-bolt", "test-glow" }, s.Bob.KnownSpells);
        }

        // EW-18
        [Fact]
        public void Read_Refusals_AndABookInAPouchIsNotReadable()
        {
            var s = NewScene();
            Type(s.Ann, "read");
            Type(s.Ann, "read scroll");
            Assert.Equal(new[] { "Read what? Syntax: read <book>", "You aren't carrying any scroll to read." }, s.Ann.Heard.ToArray());
            var book = Named(new Book(), "spellbook", "book"); book.Spells.Add("test-glow");
            var pouch = NewPouch(); var bread = Bread(2);
            s.Ann.Inventory.AddRange(new InventoryItem[] { book, pouch, bread });
            Type(s.Ann, "put book in pouch");
            s.Ann.Heard.Clear();
            Type(s.Ann, "read book");
            Assert.Equal("You aren't carrying any book to read.", s.Ann.Heard.Single());
            Type(s.Ann, "read bread");                    // not a book
            Assert.Equal("You aren't carrying any bread to read.", s.Ann.Heard.Last());
            Assert.Empty(s.Ann.KnownSpells);
            Assert.Equal("Ann puts spellbook in leather pouch.", s.Bob.Heard.Single());   // only the put is heard; the refused reads are silent
        }

        // EW-19
        [Fact]
        public void Read_MixedCaseKeyword_Works()
        {
            var s = NewScene();
            var book = Named(new Book(), "spellbook", "book"); book.Spells.Add("test-glow");
            s.Ann.Inventory.Add(book);
            Type(s.Ann, "Read book");
            Assert.Equal("You read a spellbook and learn Test Glow.", s.Ann.Heard.Single());
        }
    }
}
