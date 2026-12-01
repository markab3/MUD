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
        private class Person : Living
        {
            public readonly List<string> Messages = new List<string>();
            public Person(World world, string name) : base(world) { ShortDescription = name; Id = "living." + name; Race = "human"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Mob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public Mob(World world, string name) : base(world) { ShortDescription = name; Id = "npc." + name; Race = "rat"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private World _world;
        private Room _hall, _cellar;
        private readonly AttackCommand _attack;

        public CombatTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            _cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            _attack = new AttackCommand(_world);
        }

        private T Place<T>(T living, Room room) where T : Living
        {
            room.EnterRoom(living, "x arrives");
            living.CurrentLocation = room;
            living.CurrentLocationId = room.Id;
            return living;
        }

        private Person Human(string name, Room room = null) { return Place(new Person(_world, name), room ?? _hall); }

        private void Beats(int count)
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private void Run(Living who, string line) { _attack.DoCommand(who, _attack.ParseCommand(who, line)); }

        private static void Clear(params Person[] people) { foreach (Person p in people) { p.Messages.Clear(); } }

        [Fact]
        public void SuccessTellsActorTargetAndRoomApart()
        {
            Person ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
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
            Person ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Assert.True(_world.Combat.IsFighting(ann, bob));
            Assert.True(_world.Combat.IsFighting(bob, ann));
        }

        [Fact]
        public void Refusals()
        {
            Person ann = Human("ann"), bob = Human("bob");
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
            Person ann = Human("ann"), bob = Human("bob");
            bob.Hide();
            Run(ann, "attack bob");
            Assert.Equal("There is no bob here to attack.", ann.Messages.Last());
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void ATargetInAnotherRoomIsNotFound()
        {
            Person ann = Human("ann"); Human("bob", _cellar);
            Run(ann, "attack bob");
            Assert.Equal("There is no bob here to attack.", ann.Messages.Last());
        }

        [Fact]
        public void NoOutputBeforeTheNthHeartbeatThenExactlyTwoLines()
        {
            Person ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Clear(ann, bob);
            Beats(Combat.HeartbeatsPerRound - 1);
            Assert.Empty(ann.Messages); Assert.Empty(bob.Messages);
            Beats(1);
            Assert.Equal(new[] { "Ann continues fighting bob.", "Bob continues fighting ann." }, ann.Messages);
            Assert.Equal(new[] { "Ann continues fighting bob.", "Bob continues fighting ann." }, bob.Messages);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(4, ann.Messages.Count);
        }

        [Fact]
        public void BystandersHearTheRoundToo()
        {
            Person ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
            Run(ann, "attack bob");
            Clear(cy);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(2, cy.Messages.Count);
        }

        [Fact]
        public void AnNpcTargetGetsLinesWithoutAHeartbeatEntryAndPlayersHearThem()
        {
            Person ann = Human("maurlorn");
            Mob rat = Place(new Mob(_world, "giant rat"), _hall);
            Run(ann, "attack rat");
            Assert.Contains("You attack giant rat.", ann.Messages);
            Assert.Contains("Maurlorn attacks you!", rat.Messages); // an NPC just records; real NPCs have no output
            Clear(ann);
            Beats(Combat.HeartbeatsPerRound);
            Assert.Equal(new[] { "Maurlorn continues fighting giant rat.", "Giant rat continues fighting maurlorn." }, ann.Messages);
        }

        [Fact]
        public void ApartTheFightIsKeptButSilentAndTheCountOnlyRunsWhileTogether()
        {
            Person ann = Human("ann"), bob = Human("bob");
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
            Person ann = Human("ann"), bob = Human("bob"), cy = Human("cy");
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
            Person bob = Human("bob"), cy = Human("cy");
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
            Person bob = Human("bob");
            Run(player, "attack bob");
            player.Quit();
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void AnNpcLeavingTheWorldEndsItsFights()
        {
            Person ann = Human("ann");
            Mob rat = Place(new Mob(_world, "rat"), _hall);
            Run(ann, "attack rat");
            _world.Combat.EndFightsOf(rat); // there is no NPC removal path yet; this is the one entry point it will use
            Assert.Empty(_world.Combat.Fights);
        }

        [Fact]
        public void FightsAreNotStoredAnywhere()
        {
            Assert.DoesNotContain(typeof(Living).GetProperties(), p => p.PropertyType == typeof(Fight) || p.PropertyType == typeof(Combat));
            var bson = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(new Person(_world, "ann"));
            Assert.False(bson.Contains("Combat") || bson.Contains("Fights"));
            Person ann = Human("ann"), bob = Human("bob");
            Run(ann, "attack bob");
            Assert.Empty(new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock()).Combat.Fights);
        }
    }
}
