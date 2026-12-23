using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.NpcTemplates;
using MUD.Core.Skills;
using MUD.Core.Spells;
using MUD.Core.Wounds;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-23 #4: spells and casting (specs/SPELLS.md) driven the way players do it: a typed line goes into
    // Player.DataReceivedHandler of real Players in real Rooms of a real World (the REAL spell library: Fire Arrow and Nebulosity), with a second player
    // in the room and a third elsewhere to check who hears what. Heartbeats are the world's own (World.doHeartbeat) so the casting clock, the alacrity
    // recovery and the skill modifiers age as they do live. Cases are listed in docs/integration-tests/spells-and-casting.md (ids SC-nn are in the test
    // comments). No Mongo, no network. SpellTests and FireSpellTests hold the unit level checks (one living, test doubles); these are the typed, multi
    // player, multi command flows with the shipped spells.
    [Collection("World construction")]
    public class SpellsIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        // World whose GetRoom reads from a dictionary instead of Mongo (trans and moving look rooms up through it).
        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class CasterPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public CasterPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public CasterPlayer Ann, Bob, Cy;
        }

        private CasterPlayer Join(Scene s, string name, Room room)
        {
            var p = new CasterPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new TestWorld(_clock);
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            world.WoundTypes = new WoundLibrary(store);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Hall.Exits.Add(new Exit { Name = "north", DestinationId = "t.cellar" });
            s.Cellar.Exits.Add(new Exit { Name = "south", DestinationId = "t.hall" });
            world.Rooms[s.Hall.Id] = s.Hall;
            world.Rooms[s.Cellar.Id] = s.Cellar;
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            ClearAll(s);
            return s;
        }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private static void Type(CasterPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // One world heartbeat: every player's DoHeartbeat (casting steps, alacrity recovery, skill modifiers) runs, as in the live loop.
        private static void Beat(Scene s, int count = 1)
        {
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
        }

        private static void Learn(CasterPlayer p, params string[] keys)
        {
            foreach (var key in keys) { Assert.True(p.World.Spells.Get(key).TeachTo(p)); }
        }

        private static T Named<T>(T item, string name) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() };
            item.Plurals = new List<string>();
            item.Weight = 10;
            return item;
        }

        private static string[] Wounds(Living who) { return who.Wounds.Select(w => w.Type).ToArray(); }

        // The spell's first step is shown by the cast command itself (delay 0), the second one heartbeat later.
        private const string FireStep1Caster = "You hold out a hand and flame gathers in your palm.";
        private const string FireStep2Caster = "The flame stretches into an arrow aimed at Bob.";

        // SC-01
        [Fact]
        public void Spells_NobodyKnowsAnySpellByDefault_AndTheListSaysSo()
        {
            var s = NewScene();
            Type(s.Ann, "spells");
            Assert.Equal("You know no spells.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            s.Ann.Heard.Clear();
            Type(s.Ann, "cast fire arrow at bob");
            Assert.Equal("You don't know a spell called fire arrow at bob.", s.Ann.Heard.Single());
            Assert.Equal(0, s.Ann.AlacritySpent);
        }

        // SC-02
        [Fact]
        public void Teach_ByACreator_TeachesASpellByKey_ToldToBothSides_Saved_AndListedBySpells()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            Type(s.Ann, "teach bob fire-arrow");
            Assert.Equal("Bob has learned the fire-arrow spell.", s.Ann.Heard.Single());
            Assert.Equal("You have learned the Fire Arrow spell.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(new[] { "fire-arrow" }, s.Bob.KnownSpells);
            Assert.Empty(s.Bob.KnownCommands);
            Assert.Equal(new[] { "fire-arrow" }, s.Bob.Repo.Docs["p.bob"]["knownSpells"].AsBsonArray.Select(v => v.AsString).ToArray());
            ClearAll(s);
            Type(s.Bob, "spells");
            Assert.Equal("Spells you know\r\n  Fire Arrow: 0/1000", s.Bob.Heard.Single());
            ClearAll(s);
            Type(s.Ann, "teach bob fire-arrow");
            Assert.Equal("Bob already knows the fire-arrow spell.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Type(s.Ann, "teach bob nebulosity");
            Assert.Equal(new[] { "fire-arrow", "nebulosity" }, s.Bob.KnownSpells);
        }

        // SC-03
        [Fact]
        public void Teach_Refusals_AnUnknownKey_AnOfflinePlayer_ANonCreator_AndAMissingWord()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            Type(s.Ann, "teach bob fireball");
            Assert.Equal("There is no learned command called fireball.", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "teach dan fire-arrow");
            Assert.Equal("dan is not online. Only online players can be taught.", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Type(s.Ann, "teach bob");
            Assert.Equal("Syntax: teach <player name> <command word>", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.KnownSpells);
            ClearAll(s);
            Type(s.Bob, "teach ann fire-arrow");
            Assert.Equal("Command not recognized.", s.Bob.Heard.Single());
            Assert.Empty(s.Ann.KnownSpells);
            Assert.Empty(s.Ann.Heard);
        }

        // SC-04
        [Fact]
        public void Cast_Refusals_AreWordedAsSpecified_SpendNothing_AndTheRoomHearsNothing()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow", "nebulosity");
            var cases = new[]
            {
                new[] { "cast", "Cast what? " + CastCommand.Usage },
                new[] { "cast fireball", "You don't know a spell called fireball." },
                new[] { "cast fire", "You don't know a spell called fire." },
                new[] { "cast fire arrow", "Cast Fire Arrow at whom? " + CastCommand.Usage },
                new[] { "cast fire arrow at", "Cast Fire Arrow at whom? " + CastCommand.Usage },
                new[] { "cast fire arrow at dragon", "You don't see any dragon here." },
                new[] { "cast fire arrow at cy", "You don't see any cy here." },
            };
            foreach (var c in cases)
            {
                ClearAll(s);
                Type(s.Ann, c[0]);
                Assert.Equal(c[1], s.Ann.Heard.Single());
                Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            }
            Assert.Equal(0, s.Ann.AlacritySpent);
            Assert.Null(s.Ann.Casting);
            Assert.Equal(1000, s.Ann.Alacrity);
            // a spell the world has but Bob lacks reads as unknown to him
            ClearAll(s);
            Type(s.Bob, "cast nebulosity");
            Assert.Equal("You don't know a spell called nebulosity.", s.Bob.Heard.Single());
        }

        // SC-05
        [Fact]
        public void FireArrow_AtAPlayer_ShowsItsStepsToCasterAndRoomOnly_ThenWoundsTheTarget_AndRaisesMasteryBy5()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow");
            s.World.Combat.Dice = new FixedDice(60, 4); // roll 60 (net 60 against a dodging target with no skill), body part 4
            Type(s.Ann, "cast fire arrow at bob");
            Assert.Equal(new[] { FireStep1Caster }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "Ann holds out a hand and flame gathers in it." }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(850, s.Ann.Alacrity);
            Assert.NotNull(s.Ann.Casting);
            Assert.Empty(s.Bob.Wounds);
            ClearAll(s);
            Beat(s);
            Assert.Equal(FireStep2Caster, s.Ann.Heard.First());
            Assert.Equal("The flame in Ann's hand stretches into an arrow.", s.Bob.Heard.First());
            Assert.Empty(s.Cy.Heard);
            Assert.Null(s.Ann.Casting);
            Assert.Equal(new[] { "burn" }, Wounds(s.Bob));
            Assert.Contains(s.Ann.Heard, m => m.Contains("burn") && m.Contains("with a fire arrow"));
            Assert.Contains(s.Bob.Heard, m => m.Contains("burn") && m.Contains("with a fire arrow"));
            Assert.Equal(5, s.Ann.Mastery.Get("fire-arrow"));
            Assert.Equal(0, s.Bob.Mastery.Get("fire-arrow"));
            // the cast finished: the player was saved with the new mastery
            Assert.True(s.Ann.Repo.Docs.ContainsKey("p.ann"));
            ClearAll(s);
            Type(s.Ann, "spells");
            Assert.Equal("Spells you know\r\n  Fire Arrow: 5/1000", s.Ann.Heard.Single());
        }

        // SC-06
        [Fact]
        public void FireArrow_ThatMisses_StillFinishesTheCast_AndRaisesMastery_WithNoWound()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow");
            s.World.Combat.Dice = new FixedDice(10, 4); // below the miss line 20
            Type(s.Ann, "cast fire arrow at bob");
            Beat(s);
            Assert.Contains(s.Ann.Heard, m => m == "You miss Bob with a fire arrow.");
            Assert.Empty(s.Bob.Wounds);
            Assert.Equal(5, s.Ann.Mastery.Get("fire-arrow"));
            Assert.Null(s.Ann.Casting);
        }

        // SC-07
        [Fact]
        public void FireArrow_NetRollBands_PickTheBurnTiers_AtTheEdgesOfEachBand()
        {
            // net roll = roll minus the target's stance defence; a dodging target with no dodging skill defends with 0 (spec 9.1: bare roll)
            foreach (var row in new[] { new object[] { 20, "singe" }, new object[] { 44, "singe" }, new object[] { 45, "burn" }, new object[] { 74, "burn" }, new object[] { 75, "deep_burn" }, new object[] { 94, "deep_burn" }, new object[] { 95, "immolation" } })
            {
                var s = NewScene();
                Learn(s.Ann, "fire-arrow");
                s.World.Combat.Dice = new FixedDice((int)row[0], 4);
                Type(s.Ann, "cast fire arrow at bob");
                Beat(s);
                Assert.True(s.Bob.Wounds.Count > 0, "roll " + row[0] + " should wound");
                Assert.Equal((string)row[1], Wounds(s.Bob).First());
            }
        }

        // SC-08
        [Fact]
        public void Nebulosity_CostsAlacrity_ShowsSteps_RaisesDodgingBy100_ForSixtyHeartbeats_AndEndsSilently()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            int before = s.Ann.EffectiveSkill(Skill.Dodging);
            Type(s.Ann, "cast nebulosity");
            Assert.Equal("You murmur a word and a pale mist begins to rise about you.", s.Ann.Heard.Single());
            Assert.Equal("Ann murmurs a word and a pale mist begins to rise.", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(900, s.Ann.Alacrity);
            Assert.Equal(before, s.Ann.EffectiveSkill(Skill.Dodging));
            ClearAll(s);
            Beat(s);
            Assert.Equal("The mist thickens until you are hard to see.", s.Ann.Heard.Single());
            Assert.Equal("The mist thickens until Ann is hard to see.", s.Bob.Heard.Single());
            Assert.Equal(before + Nebulosity.DodgingBonus, s.Ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(before, s.Ann.Skills.Get(Skill.Dodging));
            Assert.Equal(5, s.Ann.Mastery.Get("nebulosity"));
            ClearAll(s);
            Beat(s, Nebulosity.DurationBeats - 2);
            Assert.Equal(before + Nebulosity.DodgingBonus, s.Ann.EffectiveSkill(Skill.Dodging));
            Beat(s, 3);
            Assert.Equal(before, s.Ann.EffectiveSkill(Skill.Dodging));
            Assert.Empty(s.Ann.Heard); Assert.Empty(s.Bob.Heard);
        }

        // SC-09
        [Fact]
        public void Nebulosity_IgnoresWordsAfterItsName_ASecondCastStacks_AndTheSkillsListShowsIt()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            int before = s.Ann.EffectiveSkill(Skill.Dodging);
            Type(s.Ann, "cast nebulosity at bob please"); Beat(s);
            Type(s.Ann, "cast nebulosity"); Beat(s);
            Assert.Equal(before + 2 * Nebulosity.DodgingBonus, s.Ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(10, s.Ann.Mastery.Get("nebulosity"));
            ClearAll(s);
            Type(s.Ann, "skills");
            Assert.Contains("Dodging: " + (before + 2 * Nebulosity.DodgingBonus), s.Ann.Heard.Single());
        }

        // SC-10
        [Fact]
        public void Cast_WhileAlreadyCasting_IsRefused_SpendsNothingMore_AndTheFirstCastFinishes()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow", "nebulosity");
            s.World.Combat.Dice = new FixedDice(60, 4);
            Type(s.Ann, "cast fire arrow at bob");
            ClearAll(s);
            Type(s.Ann, "cast nebulosity");
            Type(s.Ann, "cast fire arrow at bob");
            Assert.Equal(new[] { "You are already casting Fire Arrow.", "You are already casting Fire Arrow." }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Bob.Heard);
            Assert.Equal(150, s.Ann.AlacritySpent);
            Beat(s);
            Assert.Equal(new[] { "burn" }, Wounds(s.Bob));
            Assert.Equal(0, s.Ann.Mastery.Get("nebulosity"));
            // finished: casting again is allowed
            ClearAll(s);
            Type(s.Ann, "cast nebulosity");
            Assert.Equal("You murmur a word and a pale mist begins to rise about you.", s.Ann.Heard.Single());
        }

        // SC-11
        [Fact]
        public void Cast_WithTooLittleAlacrity_GivesTheOwnersSentence_AndSpendsNothing_UntilItComesBack()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            s.Ann.CastState.AlacritySpent = 950; // 50 left, the cost at mastery 0 is 100
            Assert.Equal(50, s.Ann.Alacrity);
            Type(s.Ann, "cast nebulosity");
            Assert.Equal("You can't seem to focus on this spell right now.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Equal(950, s.Ann.AlacritySpent);
            Assert.Null(s.Ann.Casting);
            Beat(s, 5); // 10 a heartbeat comes back
            Assert.Equal(900, s.Ann.AlacritySpent);
            ClearAll(s);
            Type(s.Ann, "cast nebulosity");
            Assert.Equal("You murmur a word and a pale mist begins to rise about you.", s.Ann.Heard.Single());
            Assert.Equal(1000, s.Ann.AlacritySpent);
        }

        // SC-12
        [Fact]
        public void Cast_SpentAlacrity_ComesBackTenAHeartbeat_DownToZero_AndIsStoredWithThePlayer()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            Type(s.Ann, "cast nebulosity");
            Beat(s); // step two; the cast finishes and the player is saved; 10 comes back in the same beat
            Assert.Equal(90, s.Ann.AlacritySpent);
            Beat(s, 3);
            Assert.Equal(60, s.Ann.AlacritySpent);
            Type(s.Ann, "save");
            Assert.Equal(60, s.Ann.Repo.Docs["p.ann"]["alacritySpent"].AsInt32);
            Beat(s, 10);
            Assert.Equal(0, s.Ann.AlacritySpent);
            Assert.Equal(1000, s.Ann.Alacrity);
            Type(s.Ann, "save");
            Assert.False(s.Ann.Repo.Docs["p.ann"].Contains("alacritySpent") && s.Ann.Repo.Docs["p.ann"]["alacritySpent"].AsInt32 == 0, "0 spent should be omitted from the snapshot");
        }

        // SC-13
        [Fact]
        public void Cast_Interrupted_ByMoving_ByGet_AndByWield_NothingRefunded_NoEffect_NoMastery()
        {
            foreach (var how in new[] { "north", "get rock", "wield sword" })
            {
                var s = NewScene();
                Learn(s.Ann, "nebulosity");
                s.Hall.Items.Add(Named(new Clothing(), "grey rock"));
                s.Ann.Inventory.Add(Named(new Weapon { Hands = 1 }, "plain sword"));
                int before = s.Ann.EffectiveSkill(Skill.Dodging);
                Type(s.Ann, "cast nebulosity");
                Type(s.Ann, how);
                string reason = how == "north" ? "you moved" : how == "get rock" ? "you picked something up" : "you took hold of something";
                Assert.Contains("Your Nebulosity spell is interrupted because " + reason + ".", s.Ann.Heard);
                Assert.Null(s.Ann.Casting);
                Assert.Equal(100, s.Ann.AlacritySpent);
                Beat(s, 3);
                Assert.Equal(before, s.Ann.EffectiveSkill(Skill.Dodging));
                Assert.Equal(0, s.Ann.Mastery.Get("nebulosity"));
                Assert.DoesNotContain("The mist thickens until you are hard to see.", s.Ann.Heard);
                Assert.DoesNotContain(s.Bob.Heard, m => m.Contains("hard to see"));
            }
        }

        // SC-14
        [Fact]
        public void Cast_IsNotInterrupted_ByDropping_Wearing_Looking_OrTalking()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            var rock = Named(new Clothing(), "grey rock");
            s.Ann.Inventory.Add(rock);
            Type(s.Ann, "cast nebulosity");
            Type(s.Ann, "drop rock");
            Type(s.Ann, "look");
            Type(s.Ann, "say hello");
            Type(s.Ann, "inventory");
            Assert.NotNull(s.Ann.Casting);
            Assert.DoesNotContain(s.Ann.Heard, m => m.Contains("interrupted"));
            Beat(s);
            Assert.Null(s.Ann.Casting);
            Assert.Contains("The mist thickens until you are hard to see.", s.Ann.Heard);
            Assert.Equal(5, s.Ann.Mastery.Get("nebulosity"));
        }

        // SC-15
        [Fact]
        public void Cast_Interrupted_ByBeingMovedBySomeoneElse_Trans()
        {
            var s = NewScene();
            Learn(s.Ann, "nebulosity");
            s.Bob.Roles.Creator = true;
            Type(s.Ann, "cast nebulosity");
            ClearAll(s);
            Type(s.Bob, "trans ann t.cellar");
            Assert.Contains("Your Nebulosity spell is interrupted because you moved.", s.Ann.Heard);
            Assert.Null(s.Ann.Casting);
            Assert.Equal(0, s.Ann.Mastery.Get("nebulosity"));
        }

        // SC-16
        [Fact]
        public void Cast_MixedCaseKeywordAndSpellName_Works()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow", "nebulosity");
            s.World.Combat.Dice = new FixedDice(60, 4);
            Type(s.Ann, "Cast FIRE Arrow AT Bob");
            Assert.Equal(FireStep1Caster, s.Ann.Heard.First());
            Beat(s);
            Assert.Equal(new[] { "burn" }, Wounds(s.Bob));
            ClearAll(s);
            Type(s.Ann, "CAST Nebulosity");
            Assert.Equal("You murmur a word and a pale mist begins to rise about you.", s.Ann.Heard.Single());
        }

        // SC-17
        [Fact]
        public void Mastery_LowersTheCostPaid_ToHalfAtMastered_AndTheListSaysMastered()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow");
            s.Ann.Mastery.Set("fire-arrow", 1000);
            Type(s.Ann, "spells");
            Assert.Equal("Spells you know\r\n  Fire Arrow: mastered", s.Ann.Heard.Single());
            Type(s.Ann, "cast fire arrow at bob");
            Assert.Equal(75, s.Ann.AlacritySpent);
            Beat(s);
            Assert.Equal(1000, s.Ann.Mastery.Get("fire-arrow")); // clamped at 1000
            // mastery 400: 150 x (1 - 0.2) = 120
            var t = NewScene();
            Learn(t.Ann, "fire-arrow");
            t.Ann.Mastery.Set("fire-arrow", 400);
            Type(t.Ann, "cast fire arrow at bob");
            Assert.Equal(120, t.Ann.AlacritySpent);
        }

        // SC-18
        [Fact]
        public void FireArrow_WhenTheTargetHasLeftBeforeTheEffect_StillResolvesAgainstIt_AsTheSpecFlags()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow");
            s.World.Combat.Dice = new FixedDice(60, 4);
            Type(s.Ann, "cast fire arrow at bob");
            Type(s.Bob, "north");
            ClearAll(s);
            Beat(s);
            // specs/SPELLS.md 9.1: the target is not checked again when the effect runs
            Assert.Equal(new[] { "burn" }, Wounds(s.Bob));
            Assert.Equal(5, s.Ann.Mastery.Get("fire-arrow"));
        }

        // SC-19
        [Fact]
        public void CommandsAndHelp_ListCastAndSpells_WithTheirSyntaxLines()
        {
            var s = NewScene();
            Type(s.Ann, "help cast");
            Assert.Contains("Syntax: cast <spell name> [at <target>]", s.Ann.Heard.Single());
            ClearAll(s);
            Type(s.Ann, "help spells");
            Assert.Contains("Syntax: spells", s.Ann.Heard.Single());
            ClearAll(s);
            Type(s.Ann, "commands");
            string list = s.Ann.Heard.Single();
            Assert.Contains("cast", list);
            Assert.Contains("spells", list);
        }

        // SC-20
        [Fact]
        public void SavedPlayer_KeepsItsSpellsAndMastery_AcrossSaveAndLoad_AndCanCastAfterwards()
        {
            var s = NewScene();
            Learn(s.Ann, "fire-arrow", "nebulosity");
            s.World.Combat.Dice = new FixedDice(10, 4);
            Type(s.Ann, "cast fire arrow at bob"); Beat(s);
            Type(s.Ann, "save");
            var doc = s.Ann.Repo.Docs["p.ann"];
            Assert.Equal(new[] { "fire-arrow", "nebulosity" }, doc["knownSpells"].AsBsonArray.Select(v => v.AsString).ToArray());
            var loaded = BsonSerializer.Deserialize<Player>(doc);
            Assert.Equal(new[] { "fire-arrow", "nebulosity" }, loaded.KnownSpells);
            Assert.Equal(5, loaded.Mastery.Get("fire-arrow"));
            Assert.Equal(0, loaded.Mastery.Get("nebulosity"));
            Assert.Null(loaded.Casting); // a cast in progress is runtime only
        }

        // SC-21
        [Fact]
        public void Npc_ClonedFromATemplateWithKnownSpells_CastsFireArrowAtAPlayer_OnItsOwnHeartbeat()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.mage", Area = "t", Short = "a grey mage", Long = "A grey mage.", Handles = { "mage" }, Version = 1, KnownSpells = new List<string> { "fire-arrow" } };
            var clone = new CloneCommand(id => null, id => id == "t.mage" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.mage"));
            var mage = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            Assert.Equal(new[] { "fire-arrow" }, mage.KnownSpells);
            ClearAll(s);
            s.World.Combat.Dice = new FixedDice(60, 4);
            ICommand cast = mage.ResolveCommand("cast fire arrow at ann");
            Assert.NotNull(cast);
            cast.DoCommand(mage, cast.ParseCommand(mage, "cast fire arrow at ann"));
            Assert.Equal("A grey mage holds out a hand and flame gathers in it.", s.Ann.Heard.First());
            Assert.Equal("A grey mage holds out a hand and flame gathers in it.", s.Bob.Heard.First());
            Assert.Equal(850, mage.Alacrity);
            ClearAll(s);
            Beat(s); // the world heartbeat ticks World.WoundedNpcs, which holds an NPC that is casting (specs/SPELLS.md 3.4)
            Assert.Null(mage.Casting);
            Assert.Equal(new[] { "burn" }, Wounds(s.Ann));
            Assert.Equal(5, mage.Mastery.Get("fire-arrow"));
        }
    }
}
