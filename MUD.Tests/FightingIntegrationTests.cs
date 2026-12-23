using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.NpcTemplates;
using MUD.Core.Skills;
using MUD.Core.Wounds;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-23 #1: fighting (attack, yield, the round tick, innate weapons, armor, ending, death; specs/COMBAT.md).
    // A typed line goes into Player.DataReceivedHandler of real Players in real Rooms of a real World; a second player in the room and a third in
    // the next room show who hears what; rounds run through the world's own heartbeat with fixed dice. Cases are listed in
    // docs/integration-tests/fighting.md (ids FT-nn are in the test comments). No Mongo, no network. CombatTests, CombatRoundTests, DeathTests and
    // InnateWeaponTests hold the unit level checks; these are the typed, multi player, multi round flows.
    [Collection("World construction")]
    public class FightingIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class FightWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public FightWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class Fighter : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public Fighter(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public FightWorld World;
            public Room Hall, Cellar;
            public Fighter Ann, Bob, Cy;
        }

        private Fighter Join(Scene s, string name, Room room)
        {
            var p = new Fighter(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Hall --north--> Cellar (and back south). Ann and Bob in the hall, Cy in the cellar.
        private Scene NewScene()
        {
            var world = new FightWorld(_clock);
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            world.WoundTypes = new WoundLibrary(store);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            world.Rooms[s.Hall.Id] = s.Hall; world.Rooms[s.Cellar.Id] = s.Cellar;
            s.Hall.Exits.Add(new Exit { Name = "north", DestinationId = "t.cellar" });
            s.Cellar.Exits.Add(new Exit { Name = "south", DestinationId = "t.hall" });
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            ClearAll(s);
            return s;
        }

        private static void Type(Fighter p, string line) { p.DataReceivedHandler(null, line); }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private static T Named<T>(T item, string name) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() };
            item.Plurals = new List<string>();
            item.Weight = 10;
            return item;
        }

        private static WoundBand Band(int from, int to, string wound) { return new WoundBand { Part = "any", From = from, To = to, Wound = wound }; }

        // Miss line 25, bands scratch 25-54, gash 55-84 (specs/COMBAT.md R6 slashing, shortened).
        private static Weapon Sabre()
        {
            var w = Named(new Weapon(), "sharp sabre");
            w.Hands = 1; w.Damage = "slashing"; w.MissLine = 25; w.Penetration = 10;
            w.WoundBands = new List<WoundBand> { Band(25, 54, "scratch"), Band(55, 84, "gash") };
            return w;
        }

        // Hits from 30 up but has no wound bands: every landed blow is a glancing blow.
        private static Weapon Stick()
        {
            var w = Named(new Weapon(), "bare stick");
            w.Hands = 1; w.Damage = "blunt";
            return w;
        }

        private static Armor Cuirass(int armor, params string[] covers)
        {
            var a = Named(new Armor(), "plate cuirass");
            a.Armor = armor; a.Covers = covers.ToList();
            return a;
        }

        private static void Heartbeats(Scene s, int count, params int[] dice)
        {
            s.World.Combat.Dice = new FixedDice(dice);
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
        }

        // Nine gashes of -100 health each: health 100 left, none bleeds, none heals during the few heartbeats of a test.
        private static void Weaken(Living who, WoundType gash) { for (int i = 0; i < 9; i++) { who.AddWound(gash); } }

        // FT-01
        [Fact]
        public void Attack_WithNoTarget_GetsTheSyntax_AndNoFightBegins()
        {
            var s = NewScene();
            Type(s.Ann, "attack"); Type(s.Ann, "attack   ");
            Assert.Equal(new[] { "Attack whom? Syntax: attack <target>", "Attack whom? Syntax: attack <target>" }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-02
        [Fact]
        public void Attack_NobodyHere_AndSomeoneInAnotherRoom_AreRefused()
        {
            var s = NewScene();
            Type(s.Ann, "attack nobody"); Type(s.Ann, "attack cy");
            Assert.Equal(new[] { "There is no nobody here to attack.", "There is no cy here to attack." }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-03
        [Fact]
        public void Attack_YourselfIsRefused()
        {
            var s = NewScene();
            Type(s.Ann, "attack ann");
            Assert.Equal("You can't attack yourself.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-04
        [Fact]
        public void Attack_Success_TellsActorTargetAndRoomApart_AndBeginsOneMutualFight()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob");
            Assert.Equal("You attack Bob.", s.Ann.Heard.Single());
            Assert.Equal("Ann attacks you!", s.Bob.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            var fight = Assert.Single(s.World.Combat.Fights);
            Assert.Same(s.Ann, fight.Attacker); Assert.Same(s.Bob, fight.Defender);
            Assert.True(s.World.Combat.IsFighting(s.Bob, s.Ann));
        }

        // FT-04b: the third person line, with a bystander in the room.
        [Fact]
        public void Attack_AThirdPersonInTheRoom_HearsAnnAttacksBob()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall); ClearAll(s); dan.Heard.Clear();
            Type(s.Ann, "attack bob");
            Assert.Equal("Ann attacks Bob.", dan.Heard.Single());
            Assert.Empty(s.Cy.Heard);
        }

        // FT-05
        [Fact]
        public void Attack_AlreadyFighting_IsRefused_ForBothSides_AndTheFightIsUnchanged()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); ClearAll(s);
            Type(s.Ann, "attack bob");
            Assert.Equal("You are already fighting Bob.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
            s.Ann.Heard.Clear();
            Type(s.Bob, "attack ann");
            Assert.Equal("You are already fighting Ann.", s.Bob.Heard.Single());
            Assert.Empty(s.Ann.Heard);
            Assert.Single(s.World.Combat.Fights);
        }

        // FT-06
        [Theory]
        [InlineData("Attack bob")]
        [InlineData("ATTACK BOB")]
        [InlineData("attack    bob  ")]
        public void Attack_KeywordAndTargetInAnyCase_AndExtraSpaces_Work(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Equal("You attack Bob.", s.Ann.Heard.Single());
            Assert.Single(s.World.Combat.Fights);
        }

        // FT-07
        [Fact]
        public void Fight_NoRoundBeforeTheThirdHeartbeat_ThenOneRoundAndTheCounterRestarts()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); ClearAll(s);
            Heartbeats(s, 2, 0);
            Assert.Empty(s.Ann.Heard); Assert.Empty(s.Bob.Heard);
            Heartbeats(s, 1, 0);
            Assert.Equal(new[] { "You miss Bob with a fist.", "You miss Bob with a foot.", "Bob misses you with a fist.", "Bob misses you with a foot." }, s.Ann.Heard.ToArray());
            s.Ann.Heard.Clear();
            Heartbeats(s, 2, 0);
            Assert.Empty(s.Ann.Heard);
            Heartbeats(s, 1, 0);
            Assert.Equal(4, s.Ann.Heard.Count);
        }

        // FT-08
        [Fact]
        public void Round_Unarmed_EachFighterAttacksWithFistAndFoot_TheThreeAudiencesGetTheirLines_AndTheWoundIsInflicted()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall); ClearAll(s);
            Type(s.Ann, "attack bob"); ClearAll(s); dan.Heard.Clear();
            // Ann fist: roll 10, a miss. Ann foot: roll 50, part 3 (torso), a bruise (30-69). Bob fist and foot: 0, misses.
            Heartbeats(s, 3, 10, 50, 3, 0, 0);
            Assert.Equal(new[] { "You miss Bob with a fist.", "You inflict a bruise on Bob's torso with a foot.", "Bob misses you with a fist.", "Bob misses you with a foot." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "Ann misses you with a fist.", "Ann inflicts a bruise on your torso with a foot.", "You miss Ann with a fist.", "You miss Ann with a foot." }, s.Bob.Heard.ToArray());
            Assert.Equal(new[] { "Ann misses Bob with a fist.", "Ann inflicts a bruise on Bob's torso with a foot.", "Bob misses Ann with a fist.", "Bob misses Ann with a foot." }, dan.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Equal(new[] { "bruise" }, s.Bob.Wounds.Select(w => w.Type).ToArray());
            Assert.Empty(s.Ann.Wounds);
        }

        // FT-09
        [Fact]
        public void Round_BothSidesAreWoundedInTheSameRound()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); ClearAll(s);
            // Ann fist 40 hit torso (bruise), foot 40 hit torso (bruise); Bob fist 40 hit torso, foot 40 hit torso.
            Heartbeats(s, 3, 40, 3, 40, 3, 40, 3, 40, 3);
            Assert.Equal(2, s.Bob.Wounds.Count); Assert.Equal(2, s.Ann.Wounds.Count);
        }

        // FT-10
        [Fact]
        public void Round_AWieldedWeaponReplacesTheInnateOnes_AndItsTextsHaveNoWithSuffix()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            Type(s.Ann, "attack bob"); ClearAll(s);
            // Ann: one attack, roll 60 (net 60, 55-84 gash), part 3. Bob: fist and foot, 0, misses.
            Heartbeats(s, 3, 60, 3, 0, 0);
            Assert.Equal(new[] { "You inflict a gash on Bob's torso.", "Bob misses you with a fist.", "Bob misses you with a foot." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "gash" }, s.Bob.Wounds.Select(w => w.Type).ToArray());
        }

        // FT-11
        [Fact]
        public void Round_ABlowThatLandsOnAWeaponWithNoBands_WoundsNothing()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Stick()); Type(s.Ann, "wield stick");
            Type(s.Ann, "attack bob"); ClearAll(s);
            Heartbeats(s, 3, 60, 3, 0, 0);
            Assert.Equal("You hit Bob's torso, but wound nothing.", s.Ann.Heard.First());
            Assert.Equal("Ann hits your torso, but wounds nothing.", s.Bob.Heard.First());
            Assert.Empty(s.Bob.Wounds);
        }

        // FT-12
        [Fact]
        public void Round_WornArmorCoveringThePartDeflects_ArmorNotCoveringItDoesNot()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            s.Bob.Inventory.Add(Cuirass(90, "torso")); Type(s.Bob, "wear cuirass");
            Type(s.Ann, "attack bob"); ClearAll(s);
            // Save chance 90 - penetration 10 = 80; the draw 5 is below it: deflected.
            Heartbeats(s, 3, 60, 3, 5, 0, 0);
            Assert.Equal("Your blow at Bob's torso is deflected by plate cuirass.", s.Ann.Heard.First());
            Assert.Equal("Ann's blow at your torso is deflected by plate cuirass.", s.Bob.Heard.First());
            Assert.Empty(s.Bob.Wounds);
            ClearAll(s);
            // The draw 95 is not below 80: not saved, a gash.
            Heartbeats(s, 3, 60, 3, 95, 0, 0);
            Assert.Equal("You inflict a gash on Bob's torso.", s.Ann.Heard.First());
            Assert.Equal(new[] { "gash" }, s.Bob.Wounds.Select(w => w.Type).ToArray());
            // Part 0 (head) is not covered by the cuirass: no save is rolled, so the next draws are Bob's own two attacks.
            ClearAll(s);
            Heartbeats(s, 3, 60, 0, 0, 0);
            Assert.Equal("You inflict a gash on Bob's head.", s.Ann.Heard.First());
        }

        // FT-13
        [Fact]
        public void Yield_WithNoFight_ToldSo()
        {
            var s = NewScene();
            Type(s.Ann, "yield");
            Assert.Equal("You are not fighting anyone.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard);
        }

        // FT-14
        [Fact]
        public void Yield_EndsTheFightForBoth_TheThreeAudiencesAreTold_AndNoMoreRoundsRun()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall);
            Type(s.Ann, "attack bob"); ClearAll(s); dan.Heard.Clear();
            Type(s.Bob, "yield");
            Assert.Equal("You yield to Ann.", s.Bob.Heard.Single());
            Assert.Equal("Bob yields.", s.Ann.Heard.Single());
            Assert.Equal("Bob yields to Ann.", dan.Heard.Single());
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.World.Combat.Fights);
            ClearAll(s);
            Heartbeats(s, 6, 0);
            Assert.Empty(s.Ann.Heard); Assert.Empty(s.Bob.Heard);
        }

        // FT-15
        [Fact]
        public void Yield_ThenAttackAgain_BeginsANewFight()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); Type(s.Ann, "yield"); ClearAll(s);
            Type(s.Ann, "attack bob");
            Assert.Equal("You attack Bob.", s.Ann.Heard.Single());
            Assert.Single(s.World.Combat.Fights);
        }

        // FT-16
        [Fact]
        public void Yield_WithSeveralFights_NoWordEndsAll_ANamedPartnerEndsOnlyThatOne_AStrangerIsRefused()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall);
            Type(s.Ann, "attack bob"); Type(s.Ann, "attack dan"); ClearAll(s); dan.Heard.Clear();
            Type(s.Ann, "yield cy");
            Assert.Equal("You are not fighting cy.", s.Ann.Heard.Single());
            Assert.Equal(2, s.World.Combat.Fights.Count);
            s.Ann.Heard.Clear();
            Type(s.Ann, "yield dan");
            Assert.Equal("You yield to Dan.", s.Ann.Heard.Single());
            Assert.Equal("Ann yields.", dan.Heard.Single());
            Assert.Equal("Ann yields to Dan.", s.Bob.Heard.Last());
            var left = Assert.Single(s.World.Combat.Fights);
            Assert.Same(s.Bob, left.Defender);
            Type(s.Ann, "attack dan"); ClearAll(s);
            Type(s.Ann, "yield");
            Assert.Equal(new[] { "You yield to Bob.", "You yield to Dan." }, s.Ann.Heard.OrderBy(x => x).ToArray());
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-17
        [Fact]
        public void Yield_APartnerInAnotherRoom_CanStillBeYieldedTo_AndIsToldButTheRoomHearsNothingOfIt()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob");
            Type(s.Bob, "north"); ClearAll(s);
            Type(s.Ann, "yield");
            Assert.Equal("You yield to Bob.", s.Ann.Heard.Single());
            Assert.Equal("Ann yields.", s.Bob.Heard.Single());
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-18
        [Fact]
        public void Fight_WhileApartTheFightIsKeptAndSilent_AndContinuesWhereItWasWhenTheyMeetAgain()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); ClearAll(s);
            Heartbeats(s, 2, 0);                       // two beats together
            Type(s.Bob, "north"); ClearAll(s);
            Heartbeats(s, 9, 0);                       // apart: nothing happens
            Assert.Empty(s.Ann.Heard); Assert.Empty(s.Bob.Heard);
            Assert.Single(s.World.Combat.Fights);
            Type(s.Bob, "south"); ClearAll(s);
            Heartbeats(s, 1, 0);                       // the third beat together: the round
            Assert.Equal(4, s.Ann.Heard.Count);
        }

        // FT-19
        [Fact]
        public void Quit_EndsTheFightsOfTheLeavingPlayer()
        {
            var s = NewScene();
            Type(s.Ann, "attack bob"); Type(s.Bob, "quit"); ClearAll(s);
            Assert.Empty(s.World.Combat.Fights);
            Heartbeats(s, 6, 0);
            Assert.Empty(s.Ann.Heard);
        }

        // FT-20
        [Fact]
        public void Death_APlayerWhoseHealthReachesZeroInARound_IsToldTheRoomHearsIt_FightsEnd_AndACorpseLies()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall);
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            Weaken(s.Bob, s.World.WoundTypes.Get("gash"));
            Assert.Equal(100, s.Bob.Health);
            Type(s.Ann, "attack bob"); ClearAll(s); dan.Heard.Clear();
            Heartbeats(s, 3, 60, 3, 0, 0);            // a tenth gash: health 0
            Assert.True(s.Bob.Dead);
            Assert.Contains("You have died.", s.Bob.Heard);
            Assert.Contains("Bob dies.", s.Ann.Heard);
            Assert.Contains("Bob dies.", dan.Heard);
            Assert.DoesNotContain("Bob dies.", s.Bob.Heard);
            Assert.Empty(s.Cy.Heard);
            Assert.Empty(s.World.Combat.Fights);
            Assert.Contains(s.Hall.Items, i => i.ShortDescription == "corpse");
        }

        // FT-21
        [Fact]
        public void Death_AttackingTheDead_IsRefused_AndTheDeadIsMarkedInTheRoomView()
        {
            var s = NewScene();
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            Weaken(s.Bob, s.World.WoundTypes.Get("gash"));
            Type(s.Ann, "attack bob"); Heartbeats(s, 3, 60, 3, 0, 0); ClearAll(s);
            Type(s.Ann, "attack bob");
            Assert.Equal("Bob is already dead.", s.Ann.Heard.Single());
            Assert.Empty(s.World.Combat.Fights);
            s.Ann.Heard.Clear();
            Type(s.Ann, "look");
            Assert.Contains("Bob (dead)", s.Ann.Heard.Single());
        }

        // FT-22
        [Fact]
        public void Death_BothFightersCanDieInTheSameRound()
        {
            var s = NewScene();
            Weaken(s.Ann, s.World.WoundTypes.Get("gash")); Weaken(s.Bob, s.World.WoundTypes.Get("gash"));
            Type(s.Ann, "attack bob"); ClearAll(s);
            // Health 100 each. Every attack rolls 90 on the torso: a contusion (-80) from the fist (85-100) and another from the foot (70-100),
            // 160 in all, so each dies in the round.
            Heartbeats(s, 3, 90, 3, 90, 3, 90, 3, 90, 3);
            Assert.True(s.Ann.Dead); Assert.True(s.Bob.Dead);
            Assert.Empty(s.World.Combat.Fights);
        }

        // FT-23
        [Fact]
        public void Death_AnNpcThatDiesLeavesTheWorld_DropsWhatItCarries_AndItsFightsEnd()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat.", Handles = { "rat" }, Version = 1 };
            var clone = new CloneCommand(id => null, id => id == "t.rat" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.rat"));
            var rat = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            Weaken(rat, s.World.WoundTypes.Get("gash"));
            rat.Inventory.Add(Named(new Weapon(), "rusty knife"));
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            Type(s.Ann, "attack rat"); ClearAll(s);
            Heartbeats(s, 3, 60, 3, 0, 0);
            Assert.True(rat.Dead);
            Assert.Contains("A rat dies.", s.Ann.Heard);
            Assert.DoesNotContain(s.Hall.Occupants, o => ReferenceEquals(o, rat));
            Assert.Contains(s.Hall.Items, i => i.ShortDescription == "corpse");
            Assert.Contains(s.Hall.Items, i => i.ShortDescription == "rusty knife");
            Assert.Empty(s.World.Combat.Fights);
            Type(s.Ann, "attack rat");
            Assert.Equal("There is no rat here to attack.", s.Ann.Heard.Last());
        }

        // FT-24
        [Fact]
        public void Fight_APlayerCanFightTwoAtOnce_AndEachFightRunsItsOwnRound()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall);
            Type(s.Ann, "attack bob"); Type(s.Ann, "attack dan"); ClearAll(s); dan.Heard.Clear();
            Heartbeats(s, 3, 0);
            // Two fights, each a round: Ann's fist and foot against each, and each defender's fist and foot: 8 lines for Ann.
            Assert.Equal(8, s.Ann.Heard.Count);
            // Bob is in the room of the second fight too: his own four lines and the four room lines of Ann against Dan.
            Assert.Equal(8, s.Bob.Heard.Count);
            Assert.Equal(4, s.Bob.Heard.Count(m => m.Contains("Dan")));
            Assert.Equal(8, dan.Heard.Count);
        }
    }
}
