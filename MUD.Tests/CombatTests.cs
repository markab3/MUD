using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // The first combat slice (specs/COMBAT.md): the attack command, the fights, and the round of "continues fighting" lines. No Mongo.
    [Collection("World construction")]
    public class CombatTests
    {
        private class CombatPerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public CombatPerson(World world, string name) : base(world) { ShortDescription = name; Id = "living." + name; Race = "human"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class CombatMob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public CombatMob(World world, string name) : base(world) { ShortDescription = name; Id = "npc." + name; Race = "rat"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private World _world;
        private Room _hall, _cellar;
        private readonly AttackCommand _attack;
        private readonly YieldCommand _yield;

        public CombatTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            _cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            _world.Combat.Dice = new FixedDice(0);
            _attack = new AttackCommand(_world);
            _yield = new YieldCommand(_world);
        }

        private T Place<T>(T living, Room room) where T : Living
        {
            room.EnterRoom(living, "x arrives");
            living.CurrentLocation = room;
            living.CurrentLocationId = room.Id;
            return living;
        }

        private CombatPerson Human(string name, Room room = null) { return Place(new CombatPerson(_world, name), room ?? _hall); }

        private void Beats(int count)
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private void Run(Living who, string line) { _attack.DoCommand(who, _attack.ParseCommand(who, line)); }

        private void Yield(Living who, string line) { _yield.DoCommand(who, _yield.ParseCommand(who, line)); }

        private static void Clear(params CombatPerson[] people) { foreach (CombatPerson p in people) { p.Messages.Clear(); } }

        [Fact]
        public void SuccessTellsActorTargetAndRoomApart()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Assert.Equal(new[] { "You attack bob." }, ann.Messages.Skip(0).Where(m => m.StartsWith("You")).ToArray());
            Assert.Contains("Ann attacks you!", bob.Messages);
            Assert.Contains("Ann attacks bob.", cy.Messages);
            Assert.DoesNotContain("Ann attacks bob.", bob.Messages);
            Assert.DoesNotContain("Ann attacks bob.", ann.Messages);
        }

        [Fact]
        public void TheFightIsMutual()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Assert.True(_world.Combat.IsFighting(ann, bob));
            Assert.True(_world.Combat.IsFighting(bob, ann));
        }

        [Fact]
        public void Refusals()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack");
            Assert.Equal("Attack whom? Syntax: attack <target>", ann.Messages.Last());
            Run(ann, "attack zed");
            Assert.Equal("There is no zed here to attack.", ann.Messages.Last());
            Run(ann, "attack ann");
            Assert.Equal("You can't attack yourself.", ann.Messages.Last());
            Run(ann, "attack bob");
            Run(ann, "attack bob");
            Assert.Equal("You are already fighting bob.", ann.Messages.Last());
            Run(bob, "attack ann"); // a second attack on someone who already fights you is refused the same way
            Assert.Equal("You are already fighting ann.", bob.Messages.Last());
            Assert.Single(_world.Combat.Fights);
        }

        [Fact]
        public void AHiddenTargetIsNotFound()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            bob.Hide();
            Run(ann, "attack bob");
            Assert.Equal("There is no bob here to attack.", ann.Messages.Last());
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void ATargetInAnotherRoomIsNotFound()
        {
            CombatPerson ann = Human("ann"); Human("bob", _cellar);
            Run(ann, "attack bob");
            Assert.Equal("There is no bob here to attack.", ann.Messages.Last());
        }

        [Fact]
        public void NoOutputBeforeTheNthHeartbeatThenExactlyTwoLines()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Clear(ann, bob);
            Beats(Combat.HeartbeatsPerRound - 1);
            Assert.Empty(ann.Messages); Assert.Empty(bob.Messages);
            Beats(1);
            // The dice always roll 0: both attacks miss (the round's texts are tested in CombatRoundTests).
            Assert.Equal(new[] { "You miss bob.", "Bob misses you." }, ann.Messages);
            Assert.Equal(new[] { "Ann misses you.", "You miss ann." }, bob.Messages);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(4, ann.Messages.Count);
        }

        [Fact]
        public void BystandersHearTheRoundToo()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Clear(cy);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(2, cy.Messages.Count);
        }

        [Fact]
        public void AnNpcTargetGetsLinesWithoutAHeartbeatEntryAndPlayersHearThem()
        {
            CombatPerson ann = Human("maurlorn");
            CombatMob rat = Place(new CombatMob(_world, "giant rat"), _hall);
            Run(ann, "attack rat");
            Assert.Contains("You attack giant rat.", ann.Messages);
            Assert.Contains("Maurlorn attacks you!", rat.Messages); // an NPC just records; real NPCs have no output
            Clear(ann);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(new[] { "You miss giant rat.", "Giant rat misses you." }, ann.Messages);
        }

        [Fact]
        public void ApartTheFightIsKeptButSilentAndTheCountOnlyRunsWhileTogether()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Beats(2); // two beats together
            Place(bob, _cellar); _hall.ExitRoom(bob); _hall.Occupants.Remove(bob);
            Clear(ann, bob);
            Beats(10);
            Assert.Empty(ann.Messages); Assert.Empty(bob.Messages);
            Assert.True(_world.Combat.IsFighting(ann, bob));
            Place(ann, _cellar); _hall.Occupants.Remove(ann);
            Clear(ann, bob);
            Beats(1); // the third beat together overall
            Assert.Equal(2, ann.Messages.Count);
        }

        [Fact]
        public void OneLivingCanHaveSeveralFights()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Run(ann, "attack cy");
            Assert.Equal(2, _world.Combat.FightsOf(ann).Count);
            Assert.Single(_world.Combat.FightsOf(bob));
            Clear(ann);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(4, ann.Messages.Count);
        }

        [Fact]
        public void RemovingAPlayerEndsItsFights()
        {
            var repo = new FakePlayerRepo();
            var player = new Player(_world, null, repo) { Id = "p.dan", PlayerName = "dan", ShortDescription = "dan" };
            _world.Players.Add(player);
            Place(player, _hall);
            CombatPerson bob = Human("bob"), cy = Human("cy");
            Run(player, "attack bob"); Run(cy, "attack bob");
            _world.RemovePlayer(player);
            Assert.Empty(_world.Combat.FightsOf(player));
            Assert.Single(_world.Combat.Fights);
            Assert.DoesNotContain(_world.Combat.Fights, f => f.Involves(player));
        }

        [Fact]
        public void QuitEndsItsFights()
        {
            var repo = new FakePlayerRepo();
            var player = new Player(_world, null, repo) { Id = "p.dan", PlayerName = "dan", ShortDescription = "dan", Password = "x" };
            _world.Players.Add(player);
            Place(player, _hall);
            CombatPerson bob = Human("bob");
            Run(player, "attack bob");
            player.Quit();
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void AnNpcLeavingTheWorldEndsItsFights()
        {
            CombatPerson ann = Human("ann");
            CombatMob rat = Place(new CombatMob(_world, "rat"), _hall);
            Run(ann, "attack rat");
            _world.Combat.EndFightsOf(rat); // there is no NPC removal path yet; this is the one entry point it will use
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void FightsAreNotStoredAnywhere()
        {
            Assert.DoesNotContain(typeof(Living).GetProperties(), p => p.PropertyType == typeof(Fight) || p.PropertyType == typeof(Combat));
            var bson = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(new CombatPerson(_world, "ann"));
            Assert.False(bson.Contains("Combat") || bson.Contains("Fights"));
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Assert.Empty(new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock()).Combat.Fights);
        }

        // ---- attacking reveals a hidden attacker ----

        [Fact]
        public void AttackingWhileHiddenRevealsFirstThenTheAttackMessages()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            ann.Hide(); Clear(ann, bob, cy);
            Run(ann, "attack bob");
            Assert.False(ann.IsHidden);
            Assert.Equal(new[] { "You are no longer hidden.", "You attack bob." }, ann.Messages);
            Assert.Equal(new[] { "Ann attacks you!" }, bob.Messages);
            Assert.Equal(new[] { "Ann attacks bob." }, cy.Messages);
        }

        [Fact]
        public void TheRevealIsToldOnceAcrossTwoAttacks()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            ann.Hide(); Clear(ann, bob, cy);
            Run(ann, "attack bob"); Run(ann, "attack cy");
            Assert.Single(ann.Messages, m => m == "You are no longer hidden.");
        }

        [Fact]
        public void RefusalsDoNotReveal()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            ann.Hide();
            Clear(ann);
            Run(ann, "attack"); Run(ann, "attack nobody"); Run(ann, "attack ann"); Run(ann, "attack bob");
            Assert.True(ann.IsHidden);
            Assert.DoesNotContain("You are no longer hidden.", ann.Messages);
        }

        [Fact]
        public void AttackingAHiddenTargetStillFailsAndDoesNotRevealTheAttacker()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            ann.Hide(); bob.Hide(); Clear(ann, bob);
            Run(ann, "attack bob");
            Assert.Equal(new[] { "There is no bob here to attack." }, ann.Messages);
            Assert.True(ann.IsHidden);
        }

        // ---- yield ----

        [Fact]
        public void YieldWithNoFightSaysSo()
        {
            CombatPerson ann = Human("ann");
            Yield(ann, "yield");
            Assert.Equal(new[] { "You are not fighting anyone." }, ann.Messages);
            Yield(ann, "yield bob");
            Assert.Equal("You are not fighting anyone.", ann.Messages.Last());
        }

        [Fact]
        public void YieldWithNoArgumentEndsTheFightAndTellsActorPartnerAndRoom()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Clear(ann, bob, cy);
            Yield(ann, "yield");
            Assert.Equal(new[] { "You yield to bob." }, ann.Messages);
            Assert.Equal(new[] { "Ann yields." }, bob.Messages);
            Assert.Equal(new[] { "Ann yields to bob." }, cy.Messages);
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void EitherSideCanYield()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Yield(bob, "yield");
            Assert.Empty(_world.Combat.Fights);
            Assert.Contains("You yield to ann.", bob.Messages);
            Assert.Contains("Bob yields.", ann.Messages);
        }

        [Fact]
        public void YieldWithATargetEndsOnlyThatFight()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob"); Run(ann, "attack cy");
            Yield(ann, "yield bob");
            Assert.False(_world.Combat.IsFighting(ann, bob));
            Assert.True(_world.Combat.IsFighting(ann, cy));
        }

        [Fact]
        public void YieldWithAWrongTargetChangesNothing()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Clear(ann, bob, cy);
            Yield(ann, "yield cy");
            Assert.Equal(new[] { "You are not fighting cy." }, ann.Messages);
            Assert.Empty(bob.Messages); Assert.Empty(cy.Messages);
            Assert.True(_world.Combat.IsFighting(ann, bob));
        }

        [Fact]
        public void YieldWithNoArgumentEndsEveryFightOneLineEach()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob"); Run(ann, "attack cy");
            Clear(ann);
            Yield(ann, "yield");
            Assert.Equal(new[] { "You yield to bob.", "You yield to cy." }, ann.Messages);
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void YieldWorksWhileApartAndTheRoomOfTheActorHearsIt()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Place(bob, _cellar); _hall.Occupants.Remove(bob);
            Clear(ann, bob, cy);
            Yield(ann, "yield bob");
            Assert.Empty(_world.Combat.Fights);
            Assert.Equal(new[] { "Ann yields." }, bob.Messages);
            Assert.Equal(new[] { "Ann yields to bob." }, cy.Messages);
        }

        [Fact]
        public void AfterYieldingTheContinuesFightingLinesStop()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Yield(bob, "yield");
            Clear(ann, bob);
            Beats(Combat.HeartbeatsPerRound * 2);
            Assert.Empty(ann.Messages); Assert.Empty(bob.Messages);
        }

        [Fact]
        public void ANewAttackAfterYieldingBeginsANewFight()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Yield(ann, "yield");
            Clear(ann);
            Run(ann, "attack bob");
            Assert.Equal(new[] { "You attack bob." }, ann.Messages);
            Assert.True(_world.Combat.IsFighting(ann, bob));
        }

        [Fact]
        public void YieldingDoesNotRevealAHiddenLiving()
        {
            CombatPerson ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            ann.Hide();
            Clear(ann);
            Yield(ann, "yield");
            Assert.True(ann.IsHidden);
            Assert.DoesNotContain("You are no longer hidden.", ann.Messages);
        }

        [Fact]
        public void YieldingToAnNpcWorks()
        {
            CombatPerson ann = Human("ann");
            CombatMob rat = Place(new CombatMob(_world, "giant rat"), _hall);
            Run(ann, "attack rat");
            Yield(ann, "yield rat");
            Assert.Equal("You yield to giant rat.", ann.Messages.Last());
            Assert.Contains("Ann yields.", rat.Messages);
            Assert.Empty(_world.Combat.Fights);
        }
    }
}
