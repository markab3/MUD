using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Death (specs/WOUNDS.md section 10): the dead flag, (dead) after the name, the corpse, the NPC leaving the world, attack refusal and
    // the raise command. Fakes only, no Mongo. Dice order as in CombatRoundTests: a roll, then (not for a miss) a body part number; 3 is the torso.
    [Collection("World construction")]
    public class DeathTests
    {
        private class DeathPerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public DeathPerson(World world, string name) : base(world) { ShortDescription = name; Id = "living.id" + name; Race = "human"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class DeathMob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public DeathMob(World world, string name) : base(world) { ShortDescription = name; Id = "npc.id" + name; Race = "rat"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly Room _hall;

        public DeathTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            _world.WoundTypes = new WoundLibrary(store);
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
        }

        private T Place<T>(T living) where T : Living
        {
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private WoundType Type(string id) { return _world.WoundTypes.Get(id); }

        // Three nasty slashes: health 1000 - 900 = 100.
        private void Weaken(Living who) { for (int i = 0; i < 3; i++) { who.AddWound(Type("nasty_slash")); } }

        // One more nasty slash on top of Weaken: health 0 (-1200 clamps to 0).
        private void Finish(Living who) { who.AddWound(Type("nasty_slash")); }

        private static InventoryItem Sword() { return new Weapon { ShortDescription = "a sword", Hands = 1, WoundBands = new List<WoundBand> { new WoundBand { Part = "any", From = 0, To = 100, Wound = "gash" } } }; }

        private void WorldBeats(int count)
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private static void Do(ICommand command, Living who, string line) { command.DoCommand(who, command.ParseCommand(who, line)); }

        private static DeathPerson Quiet(DeathPerson p) { p.Messages.Clear(); return p; }

        // ---- death from wounds (the heartbeat) ----

        [Fact]
        public void ALivingWhoseHealthReachesZeroOnTheHeartbeatDies_Told_AndTheRoomHearsIt()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob"));
            Weaken(ann); Finish(ann);
            Quiet(ann); Quiet(bob);

            ann.DoHeartbeat();

            Assert.True(ann.Dead);
            Assert.Equal(0, ann.Health);
            Assert.Contains("You have died.", ann.Messages);
            Assert.Equal(new[] { "Ann dies." }, bob.Messages.ToArray());
        }

        [Fact]
        public void ALivingWithHealthLeftDoesNotDie_AndADeadOneDiesOnlyOnce()
        {
            var ann = Place(new DeathPerson(_world, "ann"));
            Weaken(ann);
            ann.DoHeartbeat();
            Assert.False(ann.Dead);
            Assert.Empty(_hall.Items);

            Finish(ann);
            ann.DoHeartbeat();
            ann.DoHeartbeat();
            Assert.True(ann.Dead);
            Assert.Equal(1, _hall.Items.Count(i => i.ShortDescription == "corpse"));
            Assert.Equal(1, ann.Messages.Count(m => m == "You have died."));
        }

        [Fact]
        public void ADeadLivingsFightsEnd_AndNothingElseIsBlockedForIt()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob"));
            _world.Combat.Begin(ann, bob);
            Weaken(ann); Finish(ann);

            ann.DoHeartbeat();

            Assert.Empty(_world.Combat.FightsOf(ann));
            Assert.Empty(_world.Combat.Fights);
            Quiet(ann);
            Do(new SayCommand(), ann, "say hello");
            Assert.Equal(new[] { "You say: hello" }, ann.Messages.ToArray());
        }

        // ---- death from a round ----

        [Fact]
        public void ADefenderWhoseHealthReachesZeroInARoundDies_AndTheFightEnds()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob"));
            ann.HeldItems.Add(new HeldItem(Sword(), Grip.Right));
            Weaken(bob); // health 100; a gash takes 100
            _world.Combat.Begin(ann, bob);
            Quiet(ann); Quiet(bob);
            _world.Combat.Dice = new FixedDice(100, 3, 0); // ann hits the torso, bob misses

            WorldBeats(Combat.HeartbeatsPerRound);

            Assert.True(bob.Dead);
            Assert.False(ann.Dead);
            Assert.Contains("You have died.", bob.Messages);
            Assert.Contains("Bob dies.", ann.Messages);
            Assert.Empty(_world.Combat.Fights);
            Assert.Single(_hall.Items, i => i.ShortDescription == "corpse");
        }

        [Fact]
        public void BothFightersCanDieInTheSameRound()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob"));
            ann.HeldItems.Add(new HeldItem(Sword(), Grip.Right)); bob.HeldItems.Add(new HeldItem(Sword(), Grip.Right));
            Weaken(ann); Weaken(bob);
            _world.Combat.Begin(ann, bob);
            _world.Combat.Dice = new FixedDice(100, 3, 100, 3);

            WorldBeats(Combat.HeartbeatsPerRound);

            Assert.True(ann.Dead); Assert.True(bob.Dead);
            Assert.Equal(2, _hall.Items.Count(i => i.ShortDescription == "corpse"));
        }

        // ---- (dead) shown ----

        [Fact]
        public void TheDeadMarkShowsAfterTheNameInTheRoomListLookAndTheRoomMessages()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob")); var cy = Place(new DeathPerson(_world, "cy"));
            Assert.DoesNotContain("(dead)", _hall.Examine(ann));
            Assert.Equal("bob", bob.DisplayName);

            bob.Dead = true;

            Assert.Equal("bob (dead)", bob.DisplayName);
            Assert.Contains("bob (dead) and cy are here.", _hall.Examine(ann));
            Assert.Contains("ann and cy are here.", _hall.Examine(bob)); // a dead living sees the others normally
            Quiet(ann);
            Do(new LookCommand(), ann, "look bob");
            Assert.Contains("Here stands bob (dead), a prime example of a human.", ann.Messages[0]);
            Quiet(ann);
            Do(new SayCommand(), bob, "say hi");
            Assert.Equal("bob (dead) says: hi", ann.Messages.Single());
        }

        [Fact]
        public void TheDeadMarkShowsInWhoChatTellAndScoreForAPlayer()
        {
            var ann = new RecordingPlayer(_world, "Ann"); var bob = new RecordingPlayer(_world, "Bob");
            _world.Players.Add(ann); _world.Players.Add(bob);
            Place(ann); Place(bob);
            bob.Dead = true;
            ann.Messages.Clear(); bob.Messages.Clear();

            Do(new WhoCommand(_world), ann, "who");
            Assert.Equal("Ann and Bob (dead) are logged on.", ann.Messages.Single());

            ann.Messages.Clear();
            Do(new ChatCommand(_world), bob, "chat hello");
            Assert.Equal("(Chat) Bob (dead): hello", ann.Messages.Single());

            ann.Messages.Clear(); bob.Messages.Clear();
            Do(new TellCommand(_world), bob, "tell ann hi");
            Assert.Equal("Bob (dead) tells you: hi", ann.Messages.Single());
            Assert.Equal("You tell Ann: hi", bob.Messages.Single());

            ann.Messages.Clear();
            Do(new TellCommand(_world), ann, "tell bob hi");
            Assert.Equal("You tell Bob (dead): hi", ann.Messages.Single());

            bob.Messages.Clear();
            Do(new ScoreCommand(), bob, "score");
            Assert.StartsWith("Score for Bob (dead)", bob.Messages.Single());
        }

        // ---- attack refusal ----

        [Fact]
        public void ADeadLivingCannotBeAttacked_AndNoFightBegins()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var bob = Place(new DeathPerson(_world, "bob"));
            bob.Dead = true;
            Quiet(ann); Quiet(bob);

            Do(new AttackCommand(_world), ann, "attack bob");

            Assert.Equal(new[] { "Bob is already dead." }, ann.Messages.ToArray());
            Assert.Empty(bob.Messages);
            Assert.Empty(_world.Combat.Fights);
        }

        // ---- the corpse ----

        [Fact]
        public void APlayersCorpseIsAPlainItemInTheRoom_AndThePlayerAndItsItemsStayPut()
        {
            var ann = Place(new RecordingPlayer(_world, "Ann"));
            var coin = new InventoryItem { ShortDescription = "a coin" };
            ann.Inventory.Add(coin);
            Weaken(ann); Finish(ann);

            ann.DoHeartbeat();

            InventoryItem corpse = Assert.Single(_hall.Items);
            Assert.Equal("corpse", corpse.ShortDescription);
            Assert.Equal((0, 0, 0, false), ((int)corpse.Weight, corpse.Properties.Hands, corpse.Armor, corpse.Properties.Wearable));
            Assert.Empty(corpse.Behaviors); Assert.Empty(corpse.WoundBands); Assert.Empty(corpse.Properties.Slots);
            Assert.Same(_hall, ann.CurrentLocation);
            Assert.Contains(ann, _hall.Occupants);
            Assert.Contains(coin, ann.Inventory);
        }

        [Fact]
        public void AnNpcThatDiesLeavesTheWorld_ItsFightsEnd_AndTheCorpseAndItsBelongingsLieInTheRoom()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var rat = Place(new DeathMob(_world, "rat"));
            var tooth = new InventoryItem { ShortDescription = "a tooth" };
            var cloth = new Clothing { ShortDescription = "a rag" };
            var stick = new InventoryItem { ShortDescription = "a stick" };
            rat.Inventory.Add(tooth); rat.WornItems.Add(cloth); rat.HeldItems.Add(new HeldItem(stick, Grip.Right));
            _world.Combat.Begin(ann, rat);
            Weaken(rat); Finish(rat);
            Assert.Equal(1, _world.WoundedNpcs.Count);
            Quiet(ann);

            WorldBeats(1);

            Assert.True(rat.Dead);
            Assert.DoesNotContain(rat, _hall.Occupants);
            Assert.Null(rat.CurrentLocation);
            Assert.Empty(_world.Combat.Fights);
            Assert.Equal(0, _world.WoundedNpcs.Count);
            Assert.Equal(new[] { "Rat dies." }, ann.Messages.ToArray());
            Assert.Equal(new[] { "corpse", "a tooth", "a stick", "a rag" }, _hall.Items.Select(i => i.ShortDescription).ToArray());
            Assert.Empty(rat.Inventory); Assert.Empty(rat.WornItems); Assert.Empty(rat.HeldItems);
        }

        [Fact]
        public void AnNpcKilledInARoundIsRemovedToo()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var rat = Place(new DeathMob(_world, "rat"));
            ann.HeldItems.Add(new HeldItem(Sword(), Grip.Right));
            Weaken(rat);
            _world.Combat.Begin(ann, rat);
            _world.Combat.Dice = new FixedDice(100, 3, 0);

            WorldBeats(Combat.HeartbeatsPerRound);

            Assert.True(rat.Dead);
            Assert.DoesNotContain(rat, _hall.Occupants);
            Assert.Single(_hall.Items, i => i.ShortDescription == "corpse");
        }

        [Fact]
        public void RemovingAnNpcFromTheWorldEndsItsFights()
        {
            var ann = Place(new DeathPerson(_world, "ann")); var rat = Place(new DeathMob(_world, "rat"));
            _world.Combat.Begin(ann, rat);

            rat.RemoveFromWorld();

            Assert.Empty(_world.Combat.Fights);
        }

        // ---- raise ----

        private DeathPerson Creator(string name) { DeathPerson p = Place(new DeathPerson(_world, name)); p.Roles.Creator = true; return p; }

        [Fact]
        public void Raise_IsACreatorCommand_AndAPlayerWhoGetsToItIsRefused()
        {
            Assert.Equal(CommandCategories.Creator, new RaiseCommand(_world).CommandCategory);
            var ann = Place(new DeathPerson(_world, "ann"));
            var bob = new RecordingPlayer(_world, "Bob") { Dead = true };
            _world.Players.Add(bob);

            Do(new RaiseCommand(_world), ann, "raise bob");

            Assert.True(bob.Dead);
            Assert.Equal(new[] { "This is a creator only command. How did you get this?!" }, ann.Messages.ToArray());
        }

        [Fact]
        public void Raise_RemovesTheDeadFlagAndAllWounds_AndTellsBoth()
        {
            DeathPerson cora = Creator("cora");
            var bob = Place(new RecordingPlayer(_world, "Bob"));
            _world.Players.Add(bob);
            Weaken(bob); Finish(bob);
            bob.DoHeartbeat();
            Assert.True(bob.Dead);
            Quiet(cora); bob.Messages.Clear();

            Do(new RaiseCommand(_world), cora, "raise BOB");

            Assert.False(bob.Dead);
            Assert.Empty(bob.Wounds);
            Assert.Equal(bob.MaxHealth, bob.Health);
            Assert.Equal(new[] { "You raise Bob." }, cora.Messages.ToArray());
            Assert.Equal(new[] { "You are raised." }, bob.Messages.ToArray());
            bob.DoHeartbeat();
            Assert.False(bob.Dead);
        }

        [Fact]
        public void Raise_RefusesAPlayerWhoIsNotDead_AndAnUnknownPlayer_AndNoName()
        {
            DeathPerson cora = Creator("cora");
            var bob = new RecordingPlayer(_world, "Bob");
            _world.Players.Add(bob);
            bob.AddWound(Type("gash"));
            Quiet(cora);

            Do(new RaiseCommand(_world), cora, "raise bob");
            Do(new RaiseCommand(_world), cora, "raise nobody");
            Do(new RaiseCommand(_world), cora, "raise");

            Assert.Equal(new[] { "Bob is not dead.", "You cannot find 'nobody'.", RaiseCommand.Usage }, cora.Messages.ToArray());
            Assert.Single(bob.Wounds);
            Assert.Empty(bob.Messages);
        }

        // ---- persistence ----

        [Fact]
        public void TheDeadFlagIsStoredOnPlayersAndNpcs_OmittedWhenFalse_AndAStoredLivingWithoutItIsAlive()
        {
            var player = new Player(_world, null, null) { Id = "p1", PlayerName = "Ann", Dead = true };
            BsonDocument doc = player.ToBsonDocument();
            Assert.Equal(true, doc["dead"].AsBoolean);
            Assert.True(BsonSerializer.Deserialize<Player>(doc).Dead);

            var npc = new NPC(_world) { Id = "n1", Dead = true };
            Assert.True(BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument()).Dead);

            BsonDocument alive = new Player(_world, null, null) { Id = "p2", PlayerName = "Bob" }.ToBsonDocument();
            Assert.False(alive.Contains("dead"));
            Assert.False(BsonSerializer.Deserialize<Player>(alive).Dead);
        }

        [Fact]
        public void ADeadPlayerWhoseWoundsHealStaysDeadUntilRaised()
        {
            var ann = Place(new RecordingPlayer(_world, "Ann"));
            _world.Players.Add(ann);
            Weaken(ann); Finish(ann);
            ann.DoHeartbeat();
            Assert.True(ann.Dead);

            WorldBeats(60);

            Assert.Empty(ann.Wounds);
            Assert.True(ann.Dead);
        }
    }
}
