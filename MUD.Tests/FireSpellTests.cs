using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using MUD.Core.Spells;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Fire Arrow and Nebulosity (specs/SPELLS.md section 9) through the cast command, with fixed dice and a fake clock. Fakes only, no Mongo.
    [Collection("World construction")]
    public class FireSpellTests
    {
        private sealed class Caster : Player
        {
            public readonly List<string> Messages = new List<string>();
            public Caster(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class Mob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public Mob(World world) : base(world) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class Scene
        {
            public World World;
            public Caster Ann;
            public Mob Wolf, Watcher;
        }

        private static Scene NewScene()
        {
            var clock = new FakeClock();
            var s = new Scene { World = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) };
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            s.World.WoundTypes = new WoundLibrary(store);
            var hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Ann = new Caster(s.World, new CommandQueue(clock), new FakePlayerRepo()) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", KnownCommands = new string[0] };
            s.Ann.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            Place(hall, s.Ann);
            s.Wolf = new Mob(s.World) { Id = "n.wolf", ShortDescription = "wolf", Handles = new List<string> { "wolf" }, KnownCommands = new string[0] };
            Place(hall, s.Wolf);
            s.Watcher = new Mob(s.World) { Id = "n.bob", ShortDescription = "bob", Handles = new List<string> { "bob" }, KnownCommands = new string[0] };
            Place(hall, s.Watcher);
            s.World.Spells.Get("fire-arrow").TeachTo(s.Ann);
            s.World.Spells.Get("nebulosity").TeachTo(s.Ann);
            s.Ann.Messages.Clear(); s.Wolf.Messages.Clear(); s.Watcher.Messages.Clear();
            return s;
        }

        private static void Place(Room room, Living living)
        {
            room.EnterRoom(living, null);
            living.CurrentLocation = room;
            living.CurrentLocationId = room.Id;
        }

        private static void Say(Living living, string line)
        {
            ICommand command = living.ResolveCommand(line);
            Assert.NotNull(command);
            command.DoCommand(living, command.ParseCommand(living, line));
        }

        private static void Beats(Living living, int count) { for (int i = 0; i < count; i++) { living.DoHeartbeat(); } }

        // ---------------------------------------------------------------- registry

        [Fact]
        public void BothSpellsAreInTheCodeDefinedRegistry_WithTheirKeysAndNames()
        {
            var library = new SpellLibrary();
            Assert.Equal("Fire Arrow", library.Get("fire-arrow").DisplayName);
            Assert.Equal("Nebulosity", library.Get("nebulosity").DisplayName);
            Assert.Equal(SpellTargetRule.Living, library.Get("fire-arrow").TargetRule);
            Assert.Equal(SpellTargetRule.None, library.Get("nebulosity").TargetRule);
            Assert.Empty(library.Get("fire-arrow").Components);
            Assert.Empty(library.Get("nebulosity").Components);
        }

        [Fact]
        public void NobodyKnowsThemByDefault()
        {
            var s = NewScene();
            Assert.Empty(new Mob(s.World).KnownSpells);
            Assert.Empty(new Caster(s.World, new CommandQueue(new FakeClock()), new FakePlayerRepo()).KnownSpells);
        }

        // ---------------------------------------------------------------- Fire Arrow

        [Fact]
        public void FireArrow_NeedsATarget_AndALivingInTheRoom()
        {
            var s = NewScene();
            Say(s.Ann, "cast fire arrow");
            Assert.Equal("Cast Fire Arrow at whom? " + CastCommand.Usage, s.Ann.Messages.Last());
            Say(s.Ann, "cast fire arrow at dragon");
            Assert.Equal("You don't see any dragon here.", s.Ann.Messages.Last());
            Assert.Equal(1000, s.Ann.Alacrity);
        }

        [Fact]
        public void FireArrow_CostsAlacrity_ShowsItsStepsToCasterAndRoom_ThenAttacks()
        {
            var s = NewScene();
            s.World.Combat.Dice = new FixedDice(60, 4); // a roll of 60 (a hit), then body part number 4
            Say(s.Ann, "cast fire arrow at wolf");
            Assert.Equal(850, s.Ann.Alacrity);
            Assert.Equal("You hold out a hand and flame gathers in your palm.", s.Ann.Messages.Last());
            Assert.Equal("Ann holds out a hand and flame gathers in it.", s.Watcher.Messages.Last());
            Assert.Empty(s.Wolf.Wounds);
            Beats(s.Ann, 1);
            Assert.Equal("The flame stretches into an arrow aimed at wolf.", s.Ann.Messages[1]);
            Assert.Equal(new[] { "burn" }, s.Wolf.Wounds.Select(w => w.Type));
            Assert.Equal(5, s.Ann.Mastery.Get("fire-arrow"));
        }

        [Theory]
        [InlineData(20, "singe")]
        [InlineData(44, "singe")]
        [InlineData(45, "burn")]
        [InlineData(74, "burn")]
        [InlineData(75, "deep_burn")]
        [InlineData(94, "deep_burn")]
        [InlineData(95, "immolation")]
        [InlineData(99, "immolation")]
        public void FireArrow_ABurnWoundIsAppliedAtEachTier_ByTheRoll(int roll, string wound)
        {
            var s = NewScene();
            s.World.Combat.Dice = new FixedDice(roll, 0);
            Say(s.Ann, "cast fire arrow at wolf");
            Beats(s.Ann, 1);
            Assert.Equal(new[] { wound }, s.Wolf.Wounds.Select(w => w.Type));
            Assert.Equal("fire", s.World.WoundTypes.Get(wound).DamageType);
            Assert.Contains("You inflict a " + s.World.WoundTypes.Get(wound).Name + " on wolf's", s.Ann.Messages.Last());
            Assert.EndsWith(" with a fire arrow.", s.Ann.Messages.Last());
            Assert.Contains("inflicts a", s.Watcher.Messages.Last());
        }

        [Fact]
        public void FireArrow_ARollBelowTwenty_Misses_AndWoundsNothing()
        {
            var s = NewScene();
            s.World.Combat.Dice = new FixedDice(19);
            Say(s.Ann, "cast fire arrow at wolf");
            Beats(s.Ann, 1);
            Assert.Equal("You miss wolf with a fire arrow.", s.Ann.Messages.Last());
            Assert.Equal("Ann misses wolf with a fire arrow.", s.Watcher.Messages.Last());
            Assert.Empty(s.Wolf.Wounds);
        }

        [Fact]
        public void FireArrow_TheTargetsDodgeLowersTheNetRoll()
        {
            var s = NewScene();
            s.Wolf.Skills.Set(Skill.Dodging, 300);       // defence 30: a roll of 40 is a net 10, below the miss line 20
            s.World.Combat.Dice = new FixedDice(40);
            Say(s.Ann, "cast fire arrow at wolf");
            Beats(s.Ann, 1);
            Assert.Equal("You miss wolf with a fire arrow.", s.Ann.Messages.Last());
        }

        [Fact]
        public void FireArrow_ArmorSavesApplyToABurn_AndTheArrowsPenetrationOf60ReachesThroughThinArmor()
        {
            var s = NewScene();
            s.Wolf.WornItems.Add(new Armor { ShortDescription = "a hide coat", Armor = 40, Covers = BodyPart.All.Select(p => p.Name).ToList() });
            s.World.Combat.Dice = new FixedDice(60, 0, 0);   // 40 - 60 = 0: the coat asks no dice, so the third value is never read
            Say(s.Ann, "cast fire arrow at wolf");
            Beats(s.Ann, 1);
            Assert.Equal(new[] { "burn" }, s.Wolf.Wounds.Select(w => w.Type));

            s.Wolf.WornItems[0].Armor = 90;                  // 90 - 60 = a 30 percent save
            s.Wolf.Wounds.Clear();
            s.World.Combat.Dice = new FixedDice(60, 0, 29);
            s.Ann.AlacritySpent = 0;
            Say(s.Ann, "cast fire arrow at wolf");
            Beats(s.Ann, 1);
            Assert.Contains("is deflected by a hide coat with a fire arrow.", s.Ann.Messages.Last());
            Assert.Empty(s.Wolf.Wounds);
        }

        [Fact]
        public void FireArrow_NotKnown_CannotBeCast()
        {
            var s = NewScene();
            s.Ann.KnownSpells = new string[0];
            Say(s.Ann, "cast fire arrow at wolf");
            Assert.Equal("You don't know a spell called fire arrow at wolf.", s.Ann.Messages.Last());
        }

        [Fact]
        public void FireArrow_AnNpcCastsItAtAPlayer()
        {
            var s = NewScene();
            s.World.Spells.Get("fire-arrow").TeachTo(s.Wolf);
            s.World.Combat.Dice = new FixedDice(80, 0);
            Say(s.Wolf, "cast fire arrow at ann");
            s.World.WoundedNpcs.Heartbeat();
            Assert.Equal(new[] { "deep_burn" }, s.Ann.Wounds.Select(w => w.Type));
        }

        // ---------------------------------------------------------------- Nebulosity

        [Fact]
        public void Nebulosity_RaisesTheEffectiveDodging_ThenExpires_WithoutChangingTheStoredLevel()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Dodging, 200);
            Say(s.Ann, "cast nebulosity");
            Assert.Equal(900, s.Ann.Alacrity);
            Assert.Equal("You murmur a word and a pale mist begins to rise about you.", s.Ann.Messages.Last());
            Assert.Equal("Ann murmurs a word and a pale mist begins to rise.", s.Watcher.Messages.Last());
            Assert.Equal(200, s.Ann.EffectiveSkill(Skill.Dodging));
            Beats(s.Ann, 1);
            Assert.Equal("The mist thickens until you are hard to see.", s.Ann.Messages.Last());
            Assert.Equal(300, s.Ann.EffectiveSkill(Skill.Dodging));
            Assert.Equal(200, s.Ann.Skills.Get(Skill.Dodging));
            Beats(s.Ann, Nebulosity.DurationBeats - 1);
            Assert.Equal(300, s.Ann.EffectiveSkill(Skill.Dodging));
            Beats(s.Ann, 1);
            Assert.Equal(200, s.Ann.EffectiveSkill(Skill.Dodging));
            Assert.Empty(s.Ann.SkillModifiers);
        }

        [Fact]
        public void Nebulosity_IgnoresATarget_AndAnNpcCanCastIt()
        {
            var s = NewScene();
            s.World.Spells.Get("nebulosity").TeachTo(s.Wolf);
            Say(s.Wolf, "cast nebulosity at ann");
            s.World.WoundedNpcs.Heartbeat();
            Assert.Equal(Nebulosity.DodgingBonus, s.Wolf.EffectiveSkill(Skill.Dodging));
            Assert.Equal(0, s.Ann.EffectiveSkill(Skill.Dodging));
        }

        // ---------------------------------------------------------------- the seeder

        [Fact]
        public void TheSeeder_AddsTheBurnWounds_WithoutTouchingTheExistingOnes()
        {
            var store = new FakeWoundTypeRepository();
            store.Insert(new WoundType { Id = "scratch", Name = "mine", Health = -77, Duration = 3, DamageType = "slashing" }, "Cora");
            store.Insert(new WoundType { Id = "burn", Name = "my burn", Health = -5, Duration = 2, DamageType = "heat" }, "Cora");

            int inserted = WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);

            Assert.Equal(21, inserted); // 23 shipped, 2 present
            Assert.Equal(("mine", (short)-77, "Cora"), (store.Get("scratch").Name, store.Get("scratch").Health, store.Get("scratch").UpdatedBy));
            Assert.Equal(("my burn", (short)-5, "heat", "Cora"), (store.Get("burn").Name, store.Get("burn").Health, store.Get("burn").DamageType, store.Get("burn").UpdatedBy));
            foreach (string id in new[] { "singe", "deep_burn", "immolation", "scorching" }) { Assert.Equal("fire", store.Get(id).DamageType); }
        }
    }
}
