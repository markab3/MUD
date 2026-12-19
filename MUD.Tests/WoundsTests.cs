using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Wounds core (specs/WOUNDS.md): the wound library and its seeding, wounds on livings, derived vitals, the wound clock for players and
    // NPCs, and the condition and wound commands. Fakes only, no Mongo.
    [Collection("World construction")]
    public class WoundsTests
    {
        private static readonly DateTime Stamp = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

        private class WoundsPerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public WoundsPerson(World world, string name) : base(world) { ShortDescription = name; Id = "living." + name; Race = "human"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
            public string Text { get { return string.Join("\n", Messages); } }
        }

        private class WoundsMob : NPC
        {
            public readonly List<string> Messages = new List<string>();
            public WoundsMob(World world, string name) : base(world) { ShortDescription = name; Id = "npc." + name; Race = "rat"; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly FakeWoundTypeRepository _store = new FakeWoundTypeRepository();
        private readonly Room _hall;

        public WoundsTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            WoundTypeSeeder.Run(_store, WoundTypeSeeder.ReadEmbedded(), null);
            _world.WoundTypes = new WoundLibrary(_store);
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
        }

        private T Place<T>(T living) where T : Living
        {
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private WoundsPerson Human(string name) { return Place(new WoundsPerson(_world, name)); }

        // Everybody in the room has heard the arrivals; what follows is what the test is about.
        private static void Quiet(params WoundsPerson[] people) { foreach (WoundsPerson p in people) { p.Messages.Clear(); } }

        private WoundType Type(string id) { return _store.Get(id); }

        private static void Beat(Living living, int count = 1) { for (int i = 0; i < count; i++) { living.DoHeartbeat(); } }

        private void WorldBeats(int count)
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private static void Do(ICommand command, Living who, string line) { command.DoCommand(who, command.ParseCommand(who, line)); }

        // ---- the wound library: the stored shape ----

        [Fact]
        public void WoundTypeDocument_ReadsAndWritesTheGoldenShape()
        {
            var golden = new BsonDocument
            {
                { "_id", "nasty_slash" }, { "name", "nasty slash" }, { "damageType", "slashing" }, { "health", -300 }, { "fatigue", 0 }, { "alacrity", -5 }, { "duration", 20 }, { "perHeartbeat", "blood_loss" },
                { "messages", new BsonDocument { { "inflictedActor", "a" }, { "inflictedTarget", "t" }, { "inflictedRoom", "r" }, { "healed", "h" } } },
                { "version", 2 }, { "updatedAt", Stamp }, { "updatedBy", "Cora" },
            };

            var type = BsonSerializer.Deserialize<WoundType>(golden);
            BsonDocument back = type.ToBsonDocument(typeof(WoundType));

            Assert.Equal(golden.Names.OrderBy(n => n, StringComparer.Ordinal).ToList(), back.Names.OrderBy(n => n, StringComparer.Ordinal).ToList());
            foreach (BsonElement e in golden) { Assert.Equal(e.Value, back[e.Name]); Assert.Equal(e.Value.BsonType, back[e.Name].BsonType); }
            Assert.Equal(BsonType.String, back["_id"].BsonType);
            Assert.Equal(((short)-300, (short)0, (short)-5, 20, "blood_loss", 2, "slashing"), (type.Health, type.Fatigue, type.Alacrity, type.Duration, type.PerHeartbeat, type.Version, type.DamageType));
            Assert.Equal(("a", "t", "r", "h"), (type.Messages.InflictedActor, type.Messages.InflictedTarget, type.Messages.InflictedRoom, type.Messages.Healed));
        }

        [Fact]
        public void WoundTypeDocument_WithoutPerHeartbeatStoresNone_AndMissingEffectsAreZero()
        {
            var golden = new BsonDocument
            {
                { "_id", "bruise" }, { "name", "bruise" }, { "duration", 4 }, { "messages", new BsonDocument() }, { "version", 1 }, { "updatedAt", Stamp }, { "updatedBy", "x" },
            };

            var type = BsonSerializer.Deserialize<WoundType>(golden);

            Assert.Null(type.PerHeartbeat);
            Assert.False(type.ToBsonDocument(typeof(WoundType)).Contains("perHeartbeat"));
            // a record stored before the damage type existed reads as "" and is written back with an empty damageType
            Assert.Equal(string.Empty, type.DamageType);
            Assert.Equal(string.Empty, type.ToBsonDocument(typeof(WoundType))["damageType"].AsString);
            Assert.Equal((0, 0, 0), ((int)type.Health, (int)type.Fatigue, (int)type.Alacrity));
        }

        [Fact]
        public void WoundOnALivingDocument_IsTypeAndRemaining()
        {
            var golden = new BsonDocument { { "type", "gash" }, { "remaining", 7 } };
            var wound = BsonSerializer.Deserialize<Wound>(golden);
            Assert.Equal(("gash", 7), (wound.Type, wound.Remaining));
            Assert.Equal(golden, wound.ToBsonDocument());
        }

        // ---- the seeding ----

        [Fact]
        public void TheSeedIsTheOwnersLibrary_WithTheChosenDurations()
        {
            Assert.Equal(new[] { "blood_loss", "bruise", "burn", "chip", "chop", "cleave", "contusion", "crushed_ribs", "deep_burn", "deep_chop", "deep_stab", "gash", "immolation", "impalement", "internal_injury", "nasty_slash", "prick", "pulverized", "puncture", "savage_slash", "scorching", "scratch", "singe" }, _store.List().Select(t => t.Id).ToArray());
            Assert.Equal(((short)-10, (short)0, (short)0, 15, (string)null), (Type("scratch").Health, Type("scratch").Fatigue, Type("scratch").Alacrity, Type("scratch").Duration, Type("scratch").PerHeartbeat));
            Assert.Equal(((short)-100, (short)-50, (short)0, 45, (string)null), (Type("gash").Health, Type("gash").Fatigue, Type("gash").Alacrity, Type("gash").Duration, Type("gash").PerHeartbeat));
            Assert.Equal(((short)-300, (short)0, (short)0, 20, "blood_loss"), (Type("nasty_slash").Health, Type("nasty_slash").Fatigue, Type("nasty_slash").Alacrity, Type("nasty_slash").Duration, Type("nasty_slash").PerHeartbeat));
            Assert.Equal(((short)-30, (short)-40, (short)0, 15, (string)null), (Type("blood_loss").Health, Type("blood_loss").Fatigue, Type("blood_loss").Alacrity, Type("blood_loss").Duration, Type("blood_loss").PerHeartbeat));
            Assert.All(_store.List(), t => Assert.Equal("startup", t.UpdatedBy));
        }

        [Fact]
        public void SeedingTwiceInsertsNothingTheSecondTime()
        {
            var store = new FakeWoundTypeRepository();
            Assert.Equal(23, WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(0, WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(23, store.List().Count);
        }

        [Fact]
        public void SeedingNeverOverwritesAnEditMadeLater()
        {
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            WoundType edited = store.Get("gash");
            edited.Health = -999; edited.Name = "deep gash"; edited.Version = 2;
            store.Replace(edited, "Cora");

            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);

            Assert.Equal(((short)-999, "deep gash", 2, "Cora"), (store.Get("gash").Health, store.Get("gash").Name, store.Get("gash").Version, store.Get("gash").UpdatedBy));
        }

        [Fact]
        public void SeedingFillsOnlyTheMissingTypes_AndLogsEachOne()
        {
            var store = new FakeWoundTypeRepository();
            store.Insert(new WoundType { Id = "scratch", Name = "mine", Duration = 3 }, "Cora");
            var log = new List<string>();

            Assert.Equal(22, WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), log.Add));

            Assert.Equal("mine", store.Get("scratch").Name);
            Assert.Equal(22, log.Count);
        }

        [Fact]
        public void SeedingWithNoStoreOrNoFileDoesNothing()
        {
            Assert.Equal(0, WoundTypeSeeder.Run(null, WoundTypeSeeder.ReadEmbedded(), null));
            Assert.Equal(0, WoundTypeSeeder.Run(new FakeWoundTypeRepository(), null, null));
        }

        [Fact]
        public void TheLibraryReadsTheStoreOnFirstUseAndAgainOnRefresh_AndFindsByIdOrName()
        {
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            var library = new WoundLibrary(store);
            store.Reads = 0;

            Assert.Equal("gash", library.Get("gash").Id);
            Assert.Null(library.Get("nope"));
            Assert.Null(library.Get(null));
            Assert.Equal("nasty_slash", library.Find("Nasty Slash").Id);
            Assert.Equal("nasty_slash", library.Find("nasty_slash").Id);
            Assert.Null(library.Find("  "));
            Assert.Null(library.Find("nasty"));

            store.Delete("gash");
            Assert.NotNull(library.Get("gash"));   // a snapshot, until it is refreshed
            library.Refresh();
            Assert.Null(library.Get("gash"));
        }

        // ---- derived vitals ----

        [Fact]
        public void ALivingWithNoWoundsHasItsMaximums_AndNeedsNoLibrary()
        {
            var living = new WoundsPerson(null, "x") { MaxHealth = 600, MaxStamina = 500, MaxAlacrity = 400 };
            Assert.Equal((600, 500, 400), ((int)living.Health, (int)living.Stamina, (int)living.Alacrity));
            Assert.Empty(living.Wounds);
        }

        [Fact]
        public void VitalsAreTheMaximumMinusTheSumOfTheEffectsOfTheActiveWounds()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("scratch")); ann.AddWound(Type("gash")); ann.AddWound(Type("gash"));

            Assert.Equal(1000 - 10 - 100 - 100, ann.Health);
            Assert.Equal(1000 - 50 - 50, ann.Stamina);
            Assert.Equal(1000, ann.Alacrity);
        }

        [Fact]
        public void VitalsAreMeasuredFromTheLivingsOwnMaximum()
        {
            WoundsPerson ann = Human("ann");
            ann.MaxHealth = 200; ann.MaxStamina = 300;
            ann.AddWound(Type("gash"));
            Assert.Equal((100, 250), ((int)ann.Health, (int)ann.Stamina));
        }

        [Fact]
        public void VitalsNeverGoBelowZero()
        {
            WoundsPerson ann = Human("ann");
            for (int i = 0; i < 12; i++) { ann.AddWound(Type("gash")); }
            Assert.Equal((0, 400), ((int)ann.Health, (int)ann.Stamina));
            for (int i = 0; i < 12; i++) { ann.AddWound(Type("gash")); }
            Assert.Equal(0, ann.Stamina);
        }

        [Fact]
        public void AWoundThatRaisesAVitalIsClampedAtTheMaximum_AndAlacrityEffectsCount()
        {
            _store.Insert(new WoundType { Id = "tonic", Name = "tonic", Health = 500, Alacrity = -25, Duration = 3 }, "t");
            _world.WoundTypes.Refresh();
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("tonic"));
            Assert.Equal((1000, 975), ((int)ann.Health, (int)ann.Alacrity));
            ann.AddWound(Type("gash"));
            Assert.Equal(1000, ann.Health);
        }

        [Fact]
        public void AWoundWhoseTypeNoLongerExistsContributesNothing_AndIsDroppedAtTheNextHeartbeat()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("gash"));
            ann.Wounds.Add(new Wound { Type = "deleted_type", Remaining = 9 });
            Assert.Equal(900, ann.Health);

            Beat(ann);

            Assert.Equal(new[] { "gash" }, ann.Wounds.Select(w => w.Type).ToArray());
            Assert.Equal(900, ann.Health);
            Assert.Empty(ann.Messages);
        }

        [Fact]
        public void EditingAWoundTypeChangesTheWoundsAlreadyOnLivings_AfterARefresh()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("gash"));
            WoundType edited = Type("gash"); edited.Health = -400;
            _store.Replace(edited, "Cora");
            _world.WoundTypes.Refresh();
            Assert.Equal(600, ann.Health);
        }

        // ---- the wound clock ----

        [Fact]
        public void AddedWoundHasTheFullDuration_AndExpiresAfterThatManyHeartbeats_AndTheLivingIsToldItHealed()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("scratch"));
            Assert.Equal(15, Assert.Single(ann.Wounds).Remaining);

            Beat(ann, 14);
            Assert.Equal(1, Assert.Single(ann.Wounds).Remaining);
            Assert.Equal(990, ann.Health);
            Assert.Empty(ann.Messages);

            Beat(ann);
            Assert.Empty(ann.Wounds);
            Assert.Equal(1000, ann.Health);
            Assert.Equal(new[] { "Your scratch heals." }, ann.Messages.ToArray());
        }

        [Fact]
        public void AHealedWoundWithNoHealedTextTellsNothing()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("blood_loss"));
            Beat(ann, 15);
            Assert.Empty(ann.Wounds);
            Assert.Empty(ann.Messages);
        }

        [Fact]
        public void ANastySlashAppliesOneBloodLossEveryHeartbeatWhileItLasts_AndTheyStack()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("nasty_slash"));
            Assert.Equal((700, 1000), ((int)ann.Health, (int)ann.Stamina));

            Beat(ann);
            Assert.Equal(1, ann.Wounds.Count(w => w.Type == "blood_loss"));
            Assert.Equal((670, 960), ((int)ann.Health, (int)ann.Stamina));   // as the spec's example C

            Beat(ann);
            Assert.Equal(2, ann.Wounds.Count(w => w.Type == "blood_loss"));
            Assert.Equal((640, 920), ((int)ann.Health, (int)ann.Stamina));

            Beat(ann, 8);   // ten beats in: ten blood losses, none expired yet
            Assert.Equal(10, ann.Wounds.Count(w => w.Type == "blood_loss"));
            Assert.Equal(700 - 300, ann.Health);
        }

        [Fact]
        public void TheBleedRunsForTheWholeDurationOfTheSlash_AndThenEverythingHealsOneByOne()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("nasty_slash"));

            Beat(ann, 20);   // the slash ends on its 20th heartbeat, which still bled
            Assert.DoesNotContain(ann.Wounds, w => w.Type == "nasty_slash");
            Assert.Equal(15, ann.Wounds.Count(w => w.Type == "blood_loss"));   // the first five have expired, the last fifteen remain
            Assert.Equal(1000 - 15 * 30, ann.Health);
            Assert.Equal(1000 - 15 * 40, ann.Stamina);
            Assert.Equal(new[] { "Your nasty slash closes." }, ann.Messages.ToArray());

            Beat(ann, 15);
            Assert.Empty(ann.Wounds);
            Assert.Equal((1000, 1000), ((int)ann.Health, (int)ann.Stamina));
        }

        [Fact]
        public void ABleedWhoseWoundTypeIsMissingAddsNothing()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("nasty_slash"));
            _store.Delete("blood_loss");
            _world.WoundTypes.Refresh();

            Beat(ann, 2);

            Assert.Equal(new[] { "nasty_slash" }, ann.Wounds.Select(w => w.Type).ToArray());
        }

        [Fact]
        public void APlayersWoundsAgeOnTheWorldHeartbeat()
        {
            var player = new RecordingPlayer(_world, "Ann");
            _world.Players.Add(player);
            player.AddWound(Type("scratch"));

            WorldBeats(3);

            Assert.Equal(12, Assert.Single(player.Wounds).Remaining);
        }

        // ---- an NPC with a wound ----

        [Fact]
        public void AnNpcsWoundsAgeOnTheWorldHeartbeatWithNoHeartbeatEntry()
        {
            var rat = Place(new WoundsMob(_world, "rat"));
            rat.AddWound(Type("gash"));
            Assert.Equal(900, rat.Health);
            Assert.Equal(1, _world.WoundedNpcs.Count);

            WorldBeats(5);
            Assert.Equal(40, Assert.Single(rat.Wounds).Remaining);

            WorldBeats(40);
            Assert.Empty(rat.Wounds);
            Assert.Equal(1000, rat.Health);
            Assert.Equal(0, _world.WoundedNpcs.Count);
            Assert.Equal(new[] { "Your gash heals." }, rat.Messages.ToArray());
        }

        [Fact]
        public void AnNpcWithANastySlashBleedsAndIsNotTrackedTwice()
        {
            var rat = Place(new WoundsMob(_world, "rat"));
            rat.AddWound(Type("nasty_slash")); rat.AddWound(Type("scratch"));
            Assert.Equal(1, _world.WoundedNpcs.Count);

            WorldBeats(3);

            Assert.Equal(3, rat.Wounds.Count(w => w.Type == "blood_loss"));
            Assert.Equal(1000 - 300 - 10 - 90, rat.Health);
        }

        [Fact]
        public void AnNpcRemovedFromTheWorldIsNoLongerAged()
        {
            var rat = Place(new WoundsMob(_world, "rat"));
            rat.AddWound(Type("gash"));

            rat.RemoveFromWorld();
            WorldBeats(2);

            Assert.Equal(0, _world.WoundedNpcs.Count);
            Assert.Equal(45, Assert.Single(rat.Wounds).Remaining);
        }

        [Fact]
        public void APlayerWoundIsNotTrackedAsAnNpc()
        {
            var player = new RecordingPlayer(_world, "Ann");
            player.AddWound(Type("gash"));
            Assert.Equal(0, _world.WoundedNpcs.Count);
        }

        // ---- persistence ----

        [Fact]
        public void WoundsRoundTripWithThePlayerAndTheNpc_AndTheCurrentValuesAreNotStored()
        {
            var player = new Player(_world, null, null) { Id = "p1", PlayerName = "Ann" };
            player.AddWound(Type("nasty_slash")); player.AddWound(Type("blood_loss"));
            player.Wounds[1].Remaining = 4;

            BsonDocument doc = player.ToBsonDocument();
            var back = BsonSerializer.Deserialize<Player>(doc);

            Assert.False(doc.Contains("Health")); Assert.False(doc.Contains("Stamina")); Assert.False(doc.Contains("Alacrity"));
            Assert.Equal(new[] { ("nasty_slash", 20), ("blood_loss", 4) }, back.Wounds.Select(w => (w.Type, w.Remaining)).ToArray());
            Assert.Equal(new BsonArray { new BsonDocument { { "type", "nasty_slash" }, { "remaining", 20 } }, new BsonDocument { { "type", "blood_loss" }, { "remaining", 4 } } }, doc["wounds"]);

            var npc = new NPC(_world) { Id = "n1" };
            npc.AddWound(Type("gash"));
            var npcBack = BsonSerializer.Deserialize<NPC>(npc.ToBsonDocument());
            Assert.Equal(("gash", 45), (npcBack.Wounds.Single().Type, npcBack.Wounds.Single().Remaining));
        }

        [Fact]
        public void AStoredLivingWithNoWoundsElementOrANullOneLoadsWithNoWounds()
        {
            BsonDocument doc = new NPC(null) { Id = "n1" }.ToBsonDocument();
            doc.Remove("wounds");
            Assert.Empty(BsonSerializer.Deserialize<NPC>(doc).Wounds);

            doc["wounds"] = new BsonArray();
            Assert.Empty(BsonSerializer.Deserialize<NPC>(doc).Wounds);
        }

        // ---- the condition command ----

        [Fact]
        public void Condition_WithNoWoundsSaysSo()
        {
            WoundsPerson ann = Human("ann");
            Do(new ConditionCommand(), ann, "condition");
            Assert.Equal(new[] { ConditionCommand.NoWounds }, ann.Messages.ToArray());
        }

        [Fact]
        public void Condition_ListsEachWoundWithItsNameAndTheTimeLeftInPlainWords()
        {
            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("gash"));           // 45 heartbeats = 90 seconds
            ann.AddWound(Type("scratch"));        // 15 = 30 seconds
            ann.AddWound(Type("blood_loss"));
            ann.Wounds[2].Remaining = 1;          // 2 seconds
            ann.AddWound(Type("gash"));
            ann.Wounds[3].Remaining = 30;         // 60 seconds: exactly a minute
            ann.AddWound(Type("scratch"));
            ann.Wounds[4].Remaining = 31;         // 62 seconds
            ann.AddWound(Type("scratch"));
            ann.Wounds[5].Remaining = 61;         // 122 seconds: 2 minutes 2 seconds

            Do(new ConditionCommand(), ann, "condition");

            Assert.Equal(
                ConditionCommand.Header + "\r\n  gash: 1 minute 30 seconds left\r\n  scratch: 30 seconds left\r\n  blood loss: 2 seconds left\r\n"
                + "  gash: 1 minute left\r\n  scratch: 1 minute 2 seconds left\r\n  scratch: 2 minutes 2 seconds left",
                Assert.Single(ann.Messages));
        }

        [Fact]
        public void Condition_AWoundOfAMissingTypeIsNotListed()
        {
            _store.Insert(new WoundType { Id = "odd", Name = "odd", Duration = 9 }, "t");
            _world.WoundTypes.Refresh();
            WoundsPerson ann = Human("ann");
            ann.Wounds.Add(new Wound { Type = "odd", Remaining = 1 });
            ann.Wounds.Add(new Wound { Type = "gone", Remaining = 5 });

            Do(new ConditionCommand(), ann, "condition");

            Assert.Equal(ConditionCommand.Header + "\r\n  odd: 2 seconds left", Assert.Single(ann.Messages));
        }

        [Fact]
        public void Condition_WithOnlyAMissingTypeSaysThereAreNoWounds_AndAWorldlessLivingHasNone()
        {
            WoundsPerson ann = Human("ann");
            ann.Wounds.Add(new Wound { Type = "gone", Remaining = 5 });
            Do(new ConditionCommand(), ann, "condition");
            Assert.Equal(new[] { ConditionCommand.NoWounds }, ann.Messages.ToArray());

            var loner = new WoundsPerson(null, "loner");
            Do(new ConditionCommand(), loner, "condition");
            Assert.Equal(new[] { ConditionCommand.NoWounds }, loner.Messages.ToArray());
        }

        [Fact]
        public void Condition_IsADefaultCommand_AndScoreAndLookDoNotListWounds()
        {
            Assert.Equal(CommandCategories.Default, new ConditionCommand().CommandCategory);
            Assert.Equal(new[] { "condition" }, new ConditionCommand().CommandKeywords);

            WoundsPerson ann = Human("ann");
            ann.AddWound(Type("nasty_slash"));
            Do(new ScoreCommand(), ann, "score");
            Assert.DoesNotContain("slash", ann.Text);
            Assert.DoesNotContain("blood", ann.Text);
            Assert.DoesNotContain("slash", ann.Examine(ann));
        }

        // ---- the wound command ----

        private WoundsPerson Creator(string name)
        {
            WoundsPerson p = Human(name);
            p.Roles.Creator = true;
            return p;
        }

        [Fact]
        public void Wound_IsACreatorCommand_AndAPlayerWhoGetsToItIsRefused()
        {
            Assert.Equal(CommandCategories.Creator, new WoundCommand().CommandCategory);
            WoundsPerson ann = Human("ann"), bob = Human("bob");
            Do(new WoundCommand(), ann, "wound bob gash");
            Assert.Empty(bob.Wounds);
            Assert.Contains("creator only", ann.Text);
        }

        [Fact]
        public void Wound_PutsTheWoundOnALivingInTheRoom_AndTellsEveryone()
        {
            WoundsPerson cora = Creator("cora"), bob = Human("bob"), cy = Human("cy");
            Quiet(cora, bob, cy);

            Do(new WoundCommand(), cora, "wound bob gash");

            Assert.Equal(("gash", 45), (bob.Wounds.Single().Type, bob.Wounds.Single().Remaining));
            Assert.Equal(900, bob.Health);
            Assert.Equal(new[] { "You give bob a gash." }, cora.Messages.ToArray());
            Assert.Equal(new[] { "You are gashed!" }, bob.Messages.ToArray());
            Assert.Equal(new[] { "bob is gashed." }, cy.Messages.Where(m => m.Contains("gashed")).ToArray());
        }

        [Fact]
        public void Wound_TakesAWoundTypeByItsNameWithSeveralWords_AndALivingWithSeveralWords()
        {
            WoundsPerson cora = Creator("cora");
            var rat = Place(new WoundsMob(_world, "a big rat"));

            Do(new WoundCommand(), cora, "wound a big rat Nasty Slash");

            Assert.Equal("nasty_slash", rat.Wounds.Single().Type);
            Assert.Equal(1, _world.WoundedNpcs.Count);
        }

        [Fact]
        public void Wound_StacksTheSameTypeOnTheSameLiving()
        {
            WoundsPerson cora = Creator("cora"), bob = Human("bob");
            Do(new WoundCommand(), cora, "wound bob blood_loss");
            Do(new WoundCommand(), cora, "wound bob blood_loss");
            Assert.Equal(2, bob.Wounds.Count);
            Assert.Equal(940, bob.Health);
        }

        [Fact]
        public void Wound_CanWoundTheCreator()
        {
            WoundsPerson cora = Creator("cora");
            Do(new WoundCommand(), cora, "wound me scratch");
            Assert.Equal(990, cora.Health);
        }

        [Fact]
        public void Wound_RefusesAnUnknownTypeAndChangesNothing()
        {
            WoundsPerson cora = Creator("cora"), bob = Human("bob");
            Quiet(cora);
            Do(new WoundCommand(), cora, "wound bob paper cut");
            Assert.Empty(bob.Wounds);
            Assert.Equal(new[] { "There is no wound type 'paper cut'." }, cora.Messages.ToArray());
        }

        [Fact]
        public void Wound_RefusesAnUnknownLiving()
        {
            WoundsPerson cora = Creator("cora");
            Do(new WoundCommand(), cora, "wound nobody gash");
            Assert.Equal(new[] { "You cannot find 'nobody'." }, cora.Messages.ToArray());
        }

        [Fact]
        public void Wound_WithTooFewWordsShowsTheSyntax()
        {
            WoundsPerson cora = Creator("cora");
            Do(new WoundCommand(), cora, "wound");
            Do(new WoundCommand(), cora, "wound bob");
            Assert.Equal(new[] { WoundCommand.Usage, WoundCommand.Usage }, cora.Messages.ToArray());
        }

        [Fact]
        public void Wound_FindsAnOnlinePlayerInAnotherRoomByName_AndTheRoomIsNotToldBecauseTheyAreApart()
        {
            WoundsPerson cora = Creator("cora");
            var elsewhere = new Room(new FakeRoomRepo()) { Id = "t.far", ShortDescription = "far", LongDescription = "Far." };
            var ann = new RecordingPlayer(_world, "Ann");
            elsewhere.EnterRoom(ann, "x arrives"); ann.CurrentLocation = elsewhere; ann.CurrentLocationId = elsewhere.Id;
            _world.Players.Add(ann);
            var cy = Human("cy");
            Quiet(cora, cy); ann.Messages.Clear();

            Do(new WoundCommand(), cora, "wound ann gash");

            Assert.Equal(900, ann.Health);
            Assert.Equal(new[] { "You give Ann a gash.", }, cora.Messages.ToArray());
            Assert.Contains("You are gashed!", ann.Messages);
            Assert.Empty(cy.Messages);
        }

        [Fact]
        public void Wound_ATypeWithNoTextsSaysNothingToTheWoundedOrTheRoom()
        {
            WoundsPerson cora = Creator("cora"), bob = Human("bob"), cy = Human("cy");
            Quiet(cora, bob, cy);
            Do(new WoundCommand(), cora, "wound bob blood_loss");
            Assert.Equal(new[] { "You give bob a blood loss." }, cora.Messages.ToArray());
            Assert.Empty(bob.Messages);
            Assert.Empty(cy.Messages);
        }
    }
}
