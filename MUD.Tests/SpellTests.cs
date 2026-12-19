using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.NpcTemplates;
using MUD.Core.Spells;
using Xunit;

namespace MUD.Tests
{
    // The spell framework (specs/SPELLS.md): cost curve, the cast command and its refusals, steps, interruption, components, knowing, books, NPCs, mastery
    // and the stored shape. Fakes only, no Mongo. The only spells here are test doubles.
    [Collection("World construction")]
    public class SpellTests
    {
        // A spell at a living: three steps (now, one beat later, one beat later), costs 100 at mastery 0 within 40..100.
        private sealed class TestBolt : Spell
        {
            public readonly List<string> Effects = new List<string>();
            public override string Key { get { return "test-bolt"; } }
            public override string DisplayName { get { return "Test Bolt"; } }
            public override int BaseCost { get { return 100; } }
            public override int MinimumCost { get { return 40; } }
            public override int MaximumCost { get { return 100; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.Living; } }
            public override IReadOnlyList<SpellStep> Steps
            {
                get
                {
                    return new[]
                    {
                        new SpellStep("You gather power.", "{caster} gathers power.", 0),
                        new SpellStep("The power crackles at {target}.", "The power around {caster} crackles at {target}.", 1),
                        new SpellStep("You loose it.", "{caster} looses it.", 1),
                    };
                }
            }
            public override void Effect(Living caster, GameObject target) { Effects.Add(caster.ShortDescription + ">" + ((Living)target).ShortDescription); }
        }

        // A spell with no target, no steps and a clamp that bites: base 1000 within 300..800.
        private sealed class TestGlow : Spell
        {
            public int Cast;
            public override string Key { get { return "test-glow"; } }
            public override string DisplayName { get { return "Test Glow"; } }
            public override int BaseCost { get { return 1000; } }
            public override int MinimumCost { get { return 300; } }
            public override int MaximumCost { get { return 800; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new SpellStep[0]; } }
            public override void Effect(Living caster, GameObject target) { Cast++; }
        }

        // A spell needing two components: a pinch of dust (consumed) and a focus (kept). Its name starts with the words of TestBolt's.
        private sealed class TestBoltStorm : Spell
        {
            public int Cast;
            public override string Key { get { return "test-bolt-storm"; } }
            public override string DisplayName { get { return "Test Bolt Storm"; } }
            public override int BaseCost { get { return 50; } }
            public override int MinimumCost { get { return 10; } }
            public override int MaximumCost { get { return 50; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellComponent> Components { get { return new[] { new SpellComponent("t.dust", true), new SpellComponent("t.focus", false) }; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new[] { new SpellStep("The storm breaks.", "{caster} calls a storm.", 0), new SpellStep("It passes.", string.Empty, 1) }; } }
            public override void Effect(Living caster, GameObject target) { Cast++; }
        }

        private sealed class SpellPlayer : Player
        {
            public readonly List<string> Messages = new List<string>();
            public SpellPlayer(World world, CommandQueue queue, FakePlayerRepo repo) : base(world, queue, repo) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class SpellMob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public SpellMob(World world) : base(world) { }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private sealed class Scene
        {
            public World World;
            public Room Hall, Yard;
            public SpellPlayer Ann;
            public SpellMob Wolf, Watcher;
            public TestBolt Bolt = new TestBolt();
            public TestGlow Glow = new TestGlow();
            public TestBoltStorm Storm = new TestBoltStorm();
        }

        private static Scene NewScene()
        {
            var clock = new FakeClock();
            var s = new Scene { World = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) };
            s.World.Spells = new SpellLibrary(new Spell[] { s.Bolt, s.Glow, s.Storm });
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Yard = new Room(new FakeRoomRepo()) { Id = "t.yard", ShortDescription = "a yard", LongDescription = "A yard." };
            s.Ann = new SpellPlayer(s.World, new CommandQueue(clock), new FakePlayerRepo()) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann", KnownCommands = new string[0] };
            s.Ann.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            Place(s.Hall, s.Ann);
            s.Wolf = new SpellMob(s.World) { Id = "n.wolf", ShortDescription = "wolf", Handles = new List<string> { "wolf" }, KnownCommands = new string[0] };
            Place(s.Hall, s.Wolf);
            s.Watcher = new SpellMob(s.World) { Id = "n.bob", ShortDescription = "bob", Handles = new List<string> { "bob" }, KnownCommands = new string[0] };
            Place(s.Hall, s.Watcher);
            s.Ann.LearnSpell("test-bolt");
            s.Ann.Messages.Clear(); s.Wolf.Messages.Clear(); s.Watcher.Messages.Clear(); // the arrivals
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

        private static InventoryItem Item(string template, string name) { return new InventoryItem { Id = "i." + name, TemplateId = template, ShortDescription = name, Handles = new List<string> { name } }; }

        // ---------------------------------------------------------------- cost curve and clamping

        [Theory]
        [InlineData(0, 100)]
        [InlineData(500, 75)]
        [InlineData(1000, 50)]
        public void TheCostFallsWithMasteryAsBaseTimesOneMinusHalfMasteryOverAThousand(int mastery, int expected)
        {
            // CurveSpell: base 100 with a range wide enough that the clamp does not bite.
            Assert.Equal(expected, new CurveSpell().CostFor(mastery));
        }

        private sealed class CurveSpell : Spell
        {
            public override string Key { get { return "curve"; } }
            public override string DisplayName { get { return "Curve"; } }
            public override int BaseCost { get { return 100; } }
            public override int MinimumCost { get { return 0; } }
            public override int MaximumCost { get { return 1000; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new SpellStep[0]; } }
            public override void Effect(Living caster, GameObject target) { }
        }

        [Fact]
        public void TheCostIsClampedAtTheMinimumAndTheMaximum()
        {
            var glow = new TestGlow(); // base 1000, range 300..800
            Assert.Equal(800, glow.CostFor(0));    // the curve gives 1000: the maximum holds
            Assert.Equal(800, glow.CostFor(400));  // 800 exactly
            Assert.Equal(700, glow.CostFor(600));  // inside the range
            Assert.Equal(500, glow.CostFor(1000)); // 500 is inside
            Assert.Equal(60, new LowFloor().CostFor(1000)); // base 100, range 60..100: the curve gives 50 at mastery 1000, the minimum holds
            Assert.Equal(75, new LowFloor().CostFor(500));  // inside the range
        }

        private sealed class LowFloor : Spell
        {
            public override string Key { get { return "low-floor"; } }
            public override string DisplayName { get { return "Low Floor"; } }
            public override int BaseCost { get { return 100; } }
            public override int MinimumCost { get { return 60; } }
            public override int MaximumCost { get { return 100; } }
            public override SpellTargetRule TargetRule { get { return SpellTargetRule.None; } }
            public override IReadOnlyList<SpellStep> Steps { get { return new SpellStep[0]; } }
            public override void Effect(Living caster, GameObject target) { }
        }

        [Fact]
        public void AMasteryOutsideTheRangeCountsAsTheNearestEdge()
        {
            var curve = new CurveSpell();
            Assert.Equal(100, curve.CostFor(-50));
            Assert.Equal(50, curve.CostFor(5000));
        }

        [Fact]
        public void TheCostRoundsToTheNearestWholeNumber()
        {
            Assert.Equal(99, new CurveSpell().CostFor(30)); // 100 x (1 - 0.015) = 98.5: halves round away from zero
            Assert.Equal(99, new CurveSpell().CostFor(20)); // 99.0
            Assert.Equal(98, new CurveSpell().CostFor(36)); // 98.2
        }

        [Fact]
        public void TwoSpellsWithTheSameKeyAreRefusedByTheLibrary()
        {
            Assert.Throws<ArgumentException>(() => new SpellLibrary(new Spell[] { new TestGlow(), new TestGlow() }));
            Assert.Equal(new[] { "fire-arrow", "nebulosity" }, new SpellLibrary().All.Select(s => s.Key).OrderBy(k => k, StringComparer.Ordinal)); // the code-defined spells
        }

        // ---------------------------------------------------------------- the refusals

        [Fact]
        public void CastWithNothingTypedAsksWhatToCast()
        {
            Scene s = NewScene();
            Say(s.Ann, "cast");
            Assert.Equal("Cast what? " + CastCommand.Usage, s.Ann.Messages.Last());
        }

        [Fact]
        public void AnUnknownSpellIsRefused_AndSoIsASpellTheWorldHasButTheCasterDoesNot()
        {
            Scene s = NewScene();
            Say(s.Ann, "cast fire arrow at wolf");
            Assert.Equal("You don't know a spell called fire arrow at wolf.", s.Ann.Messages.Last());
            Say(s.Ann, "cast test glow");
            Assert.Equal("You don't know a spell called test glow.", s.Ann.Messages.Last());
            Assert.Equal(0, s.Ann.AlacritySpent);
        }

        [Fact]
        public void ASpellThatNeedsATargetRefusesNoTarget_AndATargetThatIsNotHere()
        {
            Scene s = NewScene();
            Say(s.Ann, "cast test bolt");
            Assert.Equal("Cast Test Bolt at whom? " + CastCommand.Usage, s.Ann.Messages.Last());
            Say(s.Ann, "cast test bolt at");
            Assert.Equal("Cast Test Bolt at whom? " + CastCommand.Usage, s.Ann.Messages.Last());
            Say(s.Ann, "cast test bolt at dragon");
            Assert.Equal("You don't see any dragon here.", s.Ann.Messages.Last());
            Assert.Null(s.Ann.Casting);
            Assert.Equal(0, s.Ann.AlacritySpent);
        }

        [Fact]
        public void AMissingComponentIsRefusedBeforeAnyAlacrityIsSpent()
        {
            Scene s = NewScene();
            s.Ann.LearnSpell("test-bolt-storm");
            s.Ann.Inventory.Add(Item("t.focus", "focus"));
            Say(s.Ann, "cast test bolt storm");
            Assert.Equal("You lack a component for Test Bolt Storm: t.dust.", s.Ann.Messages.Last());
            Assert.Equal(0, s.Ann.AlacritySpent);
            Assert.Null(s.Ann.Casting);
        }

        [Fact]
        public void TooLittleAlacrityGivesTheOwnersExactSentence_AndSpendsNothing()
        {
            Scene s = NewScene();
            s.Ann.SpendAlacrity(950); // 50 left, the spell costs 100 at mastery 0
            Say(s.Ann, "cast test bolt at wolf");
            Assert.Equal("You can't seem to focus on this spell right now.", s.Ann.Messages.Last());
            Assert.Equal(950, s.Ann.AlacritySpent);
            Assert.Null(s.Ann.Casting);
        }

        [Fact]
        public void ACasterAlreadyCastingIsToldSo()
        {
            Scene s = NewScene();
            Say(s.Ann, "cast test bolt at wolf");
            Say(s.Ann, "cast test bolt at wolf");
            Assert.Equal("You are already casting Test Bolt.", s.Ann.Messages.Last());
            Assert.Equal(100, s.Ann.AlacritySpent);
        }

        // ---------------------------------------------------------------- steps, messages, alacrity

        [Fact]
        public void TheStepsRunOnTheHeartbeat_WithMessagesToTheCasterAndTheRoom_AndTheEffectAfterTheLast()
        {
            Scene s = NewScene();
            Say(s.Ann, "cast TEST bolt AT wolf"); // case does not matter
            Assert.Equal(new[] { "You gather power." }, s.Ann.Messages);
            Assert.Equal(new[] { "Ann gathers power." }, s.Watcher.Messages);
            Assert.Equal(new[] { "Ann gathers power." }, s.Wolf.Messages);
            Assert.Equal(900, s.Ann.Alacrity); // spent at the start
            Assert.Empty(s.Bolt.Effects);

            s.Ann.DoHeartbeat();
            Assert.Equal("The power crackles at wolf.", s.Ann.Messages.Last());
            Assert.Equal("The power around Ann crackles at wolf.", s.Watcher.Messages.Last());
            Assert.Empty(s.Bolt.Effects);

            s.Ann.DoHeartbeat();
            Assert.Equal("You loose it.", s.Ann.Messages.Last());
            Assert.Equal("Ann looses it.", s.Watcher.Messages.Last());
            Assert.Equal(new[] { "ann>wolf" }, s.Bolt.Effects);
            Assert.Null(s.Ann.Casting);
            Assert.DoesNotContain(s.Ann.Messages, m => m.StartsWith("Ann "));
        }

        [Fact]
        public void ASpellWithNoStepsRunsItsEffectAtOnce_AndIgnoresAnyTarget()
        {
            Scene s = NewScene();
            s.Ann.LearnSpell("test-glow");
            Say(s.Ann, "cast test glow at wolf");
            Assert.Equal(1, s.Glow.Cast);
            Assert.Null(s.Ann.Casting);
        }

        [Fact]
        public void SpentAlacrityComesBackEachHeartbeat()
        {
            Scene s = NewScene();
            s.Ann.SpendAlacrity(25);
            Assert.Equal(975, s.Ann.Alacrity);
            s.Ann.DoHeartbeat();
            s.Ann.DoHeartbeat();
            s.Ann.DoHeartbeat();
            Assert.Equal(1000, s.Ann.Alacrity);
            Assert.Equal(0, s.Ann.AlacritySpent);
        }

        [Fact]
        public void TheLongestKnownSpellNameThatStartsTheWordsIsTheSpell()
        {
            Scene s = NewScene();
            s.Ann.LearnSpell("test-bolt-storm");
            s.Ann.Inventory.Add(Item("t.dust", "dust"));
            s.Ann.Inventory.Add(Item("t.focus", "focus"));
            Say(s.Ann, "cast test bolt storm"); // both Test Bolt and Test Bolt Storm start the words
            Assert.Equal("Test Bolt Storm", s.Ann.Casting.Spell.DisplayName);
        }

        // ---------------------------------------------------------------- interruption

        [Fact]
        public void MovingInterruptsTheCast_RefundsNothing_AndTakesNoComponent()
        {
            Scene s = NewScene();
            s.Ann.LearnSpell("test-bolt-storm");
            InventoryItem dust = Item("t.dust", "dust");
            s.Ann.Inventory.Add(dust);
            s.Ann.Inventory.Add(Item("t.focus", "focus"));
            Say(s.Ann, "cast test bolt storm");
            Assert.NotNull(s.Ann.Casting);
            s.Ann.MoveToRoom(s.Yard, "ann leaves.", null);
            Assert.Null(s.Ann.Casting);
            Assert.Equal("Your Test Bolt Storm spell is interrupted because you moved.", s.Ann.Messages.First(m => m.Contains("interrupted")));
            Assert.Equal(50, s.Ann.AlacritySpent);
            Assert.Contains(dust, s.Ann.Inventory);
            Beats(s.Ann, 3);
            Assert.Equal(0, s.Storm.Cast);
            Assert.Equal(0, s.Ann.Mastery.Get("test-bolt-storm"));
        }

        [Fact]
        public void PickingSomethingUpInterruptsTheCast()
        {
            Scene s = NewScene();
            s.Hall.Items.Add(Item("t.rock", "rock"));
            Say(s.Ann, "cast test bolt at wolf");
            Say(s.Ann, "get rock");
            Assert.Null(s.Ann.Casting);
            Assert.Contains("Your Test Bolt spell is interrupted because you picked something up.", s.Ann.Messages);
            Assert.Equal(100, s.Ann.AlacritySpent);
            Beats(s.Ann, 3);
            Assert.Empty(s.Bolt.Effects);
        }

        [Fact]
        public void WieldingInterruptsTheCast()
        {
            Scene s = NewScene();
            s.Ann.Inventory.Add(new Torch { Id = "i.torch", ShortDescription = "torch", Handles = new List<string> { "torch" } });
            Say(s.Ann, "cast test bolt at wolf");
            Say(s.Ann, "wield torch");
            Assert.Null(s.Ann.Casting);
            Assert.Contains("Your Test Bolt spell is interrupted because you took hold of something.", s.Ann.Messages);
            Beats(s.Ann, 3);
            Assert.Empty(s.Bolt.Effects);
        }

        [Fact]
        public void MovingWithNoCastInProgressSaysNothing()
        {
            Scene s = NewScene();
            s.Ann.MoveToRoom(s.Yard, "ann leaves.", null);
            Assert.DoesNotContain(s.Ann.Messages, m => m.Contains("interrupted"));
        }

        // ---------------------------------------------------------------- components

        [Fact]
        public void AConsumedComponentGoesAfterTheLastStep_AndAKeptOneStays()
        {
            Scene s = NewScene();
            s.Ann.LearnSpell("test-bolt-storm");
            InventoryItem dust = Item("t.dust", "dust");
            InventoryItem focus = Item("t.focus", "focus");
            s.Ann.Inventory.Add(dust);
            s.Ann.HeldItems.Add(new HeldItem(focus, Grip.Right)); // a component may be held; it is found on the person
            Say(s.Ann, "cast test bolt storm");
            Assert.Contains(dust, s.Ann.Inventory); // not taken at the start
            Assert.Equal(0, s.Storm.Cast);
            s.Ann.DoHeartbeat();
            Assert.Equal(1, s.Storm.Cast);
            Assert.DoesNotContain(dust, s.Ann.Inventory);
            Assert.True(s.Ann.IsOnPerson(focus));
        }

        // ---------------------------------------------------------------- knowing: teach and books

        private static World WorldWithPlayers(Scene s, params Player[] players)
        {
            foreach (Player p in players) { s.World.Players.Add(p); }
            return s.World;
        }

        [Fact]
        public void TeachTeachesASpellByItsKey_AndACommandStillTeachesACommand()
        {
            Scene s = NewScene();
            var bea = new SpellPlayer(s.World, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { Id = "p.bea", PlayerName = "bea", NameKey = "bea", ShortDescription = "bea", KnownCommands = new string[0] };
            Place(s.Hall, bea);
            s.World.Players.Add(bea);
            var teach = new TeachCommand(s.World);
            teach.DoCommand(s.Ann, teach.ParseCommand(s.Ann, "teach bea test-bolt"));
            Assert.Equal(new[] { "test-bolt" }, bea.KnownSpells);
            Assert.Empty(bea.KnownCommands);
            Assert.Equal("You have learned the Test Bolt spell.", bea.Messages.Last());
            Assert.Equal("bea has learned the test-bolt spell.", s.Ann.Messages.Last());
            teach.DoCommand(s.Ann, teach.ParseCommand(s.Ann, "teach bea test-bolt"));
            Assert.Equal("bea already knows the test-bolt spell.", s.Ann.Messages.Last());
            Assert.Single(bea.KnownSpells);
            teach.DoCommand(s.Ann, teach.ParseCommand(s.Ann, "teach bea nonsuch"));
            Assert.Equal("There is no learned command called nonsuch.", s.Ann.Messages.Last());
        }

        [Fact]
        public void ReadingABookTeachesEachSpellTheReaderDoesNotKnow_Once()
        {
            Scene s = NewScene();
            var book = new Book { Id = "i.book", ShortDescription = "spellbook", Handles = new List<string> { "spellbook", "book" }, Spells = { "test-bolt", "test-glow", "no-such-spell" } };
            s.Ann.Inventory.Add(book);
            Say(s.Ann, "read book");
            Assert.Equal(new[] { "test-bolt", "test-glow" }, s.Ann.KnownSpells); // test-bolt was known, test-glow is new, an unregistered key teaches nothing
            Assert.Equal("You read a spellbook and learn Test Glow.", s.Ann.Messages.Last());
            Say(s.Ann, "read book");
            Assert.Equal("You read a spellbook but learn nothing new.", s.Ann.Messages.Last());
            Assert.Equal(2, s.Ann.KnownSpells.Length);
            Assert.Contains(book, s.Ann.Inventory); // the book is not used up
        }

        [Fact]
        public void ReadingWhatIsNotCarriedIsRefused_AndABookIsNotAContainer()
        {
            Scene s = NewScene();
            Say(s.Ann, "read");
            Assert.Equal("Read what? Syntax: read <book>", s.Ann.Messages.Last());
            Say(s.Ann, "read book");
            Assert.Equal("You aren't carrying any book to read.", s.Ann.Messages.Last());
            Assert.False(new Book() is IContainer);
            Assert.Equal("book", new Book().Kind);
        }

        [Fact]
        public void TheSpellsCommandListsKnownSpellsWithMastery()
        {
            Scene s = NewScene();
            Say(s.Ann, "spells");
            Assert.Equal("Spells you know\r\n  Test Bolt: 0/1000", s.Ann.Messages.Last());
            s.Ann.Mastery.Set("test-bolt", 340);
            s.Ann.LearnSpell("test-glow");
            s.Ann.Mastery.Set("test-glow", 1000);
            Say(s.Ann, "spells");
            Assert.Equal("Spells you know\r\n  Test Bolt: 340/1000\r\n  Test Glow: mastered", s.Ann.Messages.Last());
            Say(s.Wolf, "spells");
            Assert.Equal("You know no spells.", s.Wolf.Messages.Last());
        }

        // ---------------------------------------------------------------- NPCs, mastery

        [Fact]
        public void AnNpcCastsThroughTheSameCommand_OnTheWoundClock()
        {
            Scene s = NewScene();
            s.Wolf.LearnSpell("test-bolt");
            Say(s.Wolf, "cast test bolt at ann");
            Assert.NotNull(s.Wolf.Casting);
            Assert.Equal(900, s.Wolf.Alacrity);
            Assert.Equal(1, s.World.WoundedNpcs.Count);
            s.World.WoundedNpcs.Heartbeat();
            s.World.WoundedNpcs.Heartbeat();
            Assert.Equal(new[] { "wolf>ann" }, s.Bolt.Effects);
            Assert.Equal("Wolf gathers power.", s.Ann.Messages.First(m => m.Contains("gathers")));
            // the alacrity is still being given back, so the NPC stays on the list until it is whole
            Assert.Equal(1, s.World.WoundedNpcs.Count);
            for (int i = 0; i < 9; i++) { s.World.WoundedNpcs.Heartbeat(); }
            Assert.Equal(0, s.World.WoundedNpcs.Count);
            Assert.Equal(1000, s.Wolf.Alacrity);
        }

        [Fact]
        public void EachFinishedCastRaisesTheMasteryByFive_AndAnInterruptedOneDoesNot()
        {
            Scene s = NewScene();
            Assert.Equal(5, Spell.MasteryGainPerCast);
            Say(s.Ann, "cast test bolt at wolf");
            Beats(s.Ann, 2);
            Assert.Equal(5, s.Ann.Mastery.Get("test-bolt"));
            Say(s.Ann, "cast test bolt at wolf");
            s.Ann.MoveToRoom(s.Yard, "ann leaves.", null);
            Assert.Equal(5, s.Ann.Mastery.Get("test-bolt"));
        }

        [Fact]
        public void MasteryLowersTheCostPaid()
        {
            Scene s = NewScene();
            s.Ann.Mastery.Set("test-bolt", 1000);
            Say(s.Ann, "cast test bolt at wolf");
            Assert.Equal(50, s.Ann.AlacritySpent);
        }

        // ---------------------------------------------------------------- stored shape

        [Fact]
        public void KnownSpellsAndSpentAlacrityAreStoredWithTheLiving_AndOmittedWhenEmpty()
        {
            var empty = new SpellMob(null).ToBsonDocument();
            Assert.False(empty.Contains("knownSpells"));
            Assert.False(empty.Contains("alacritySpent"));
            var mob = new SpellMob(null);
            mob.LearnSpell("test-bolt");
            mob.LearnSpell("test-glow");
            mob.SpendAlacrity(30);
            BsonDocument doc = mob.ToBsonDocument();
            Assert.Equal(new BsonArray { "test-bolt", "test-glow" }, doc["knownSpells"]);
            Assert.Equal(30, doc["alacritySpent"].AsInt32);
            Assert.False(doc.Contains("Casting"));
            doc.Remove("_t");
            var back = BsonSerializer.Deserialize<NPC>(new BsonDocument(mob.ToBsonDocument()));
            Assert.Equal(new[] { "test-bolt", "test-glow" }, back.KnownSpells);
            Assert.Equal(30, back.AlacritySpent);
            var old = BsonSerializer.Deserialize<NPC>(new BsonDocument { { "_id", "n.old" }, { "_t", new BsonArray { "Entity", "GameObject", "Living", "NPC" } } });
            Assert.Empty(old.KnownSpells);
            Assert.Equal(0, old.AlacritySpent);
        }

        [Fact]
        public void ABookIsStoredWithItsSpells_OmittedWhenEmpty()
        {
            NewScene(); // constructing a World registers the item class maps
            var book = new Book { Id = "i.b", Spells = { "test-bolt" } };
            Assert.Equal(new BsonArray { "test-bolt" }, book.ToBsonDocument()["spells"]);
            Assert.False(new Book { Id = "i.c" }.ToBsonDocument().Contains("spells"));
            // Items are stored through the InventoryItem type (a list of them), which is what writes the class discriminator.
            BsonDocument stored = ((InventoryItem)book).ToBsonDocument();
            // The discriminator is a string or an array depending on which class maps the process registered first; either names the Book last.
            Assert.Equal("Book", stored["_t"].IsBsonArray ? stored["_t"].AsBsonArray.Last().AsString : stored["_t"].AsString);
            var back = Assert.IsType<Book>(BsonSerializer.Deserialize<InventoryItem>(stored));
            Assert.Equal(new[] { "test-bolt" }, back.Spells);
        }

        // ---------------------------------------------------------------- NPC templates

        [Fact]
        public void ANpcTemplateStoresItsSpells_ToNpcCopiesThem_AndTheAreaFileRoundTrips()
        {
            var template = new NpcTemplate { Id = "t.mage", Area = "t", Short = "a mage", Long = "A mage.", KnownSpells = new List<string> { "test-bolt" } };
            Assert.Equal(new BsonArray { "test-bolt" }, template.ToDefinitionDocument()["knownSpells"]);
            Assert.False(new NpcTemplate { Id = "t.x", Area = "t", Short = "x", Long = "x" }.ToDefinitionDocument().Contains("knownSpells"));
            Scene s = NewScene();
            Assert.Equal(new[] { "test-bolt" }, template.ToNpc(s.World).KnownSpells);

            string yaml = "area:\n  schema_version: 1\n  prefix: t\n  name: T\nrooms:\n  - key: hall\n    short: a hall\n    long: A hall.\nnpcs:\n  - key: mage\n    short: a mage\n    long: A mage.\n    knownSpells: [\"test-bolt\", \"test-glow\"]\n";
            AreaParseResult parsed = AreaParser.Parse(yaml);
            Assert.Empty(parsed.Errors);
            Assert.Equal(new[] { "test-bolt", "test-glow" }, parsed.Area.Npcs.Single().KnownSpells);
            string bad = yaml.Replace("\"test-glow\"", "\"Bad Key\"");
            Assert.Contains(AreaParser.Parse(bad).Errors, e => e.Contains("Spell key 'Bad Key'"));
        }
    }
}
