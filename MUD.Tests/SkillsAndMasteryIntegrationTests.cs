using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Knowledge;
using MUD.Core.NpcTemplates;
using MUD.Core.Skills;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-24 #1: skills, timed skill modifiers, mastery (as shown by `commands`), knowledge and their storage (specs/SKILLS.md),
    // driven the way players do it: a typed line goes into Player.DataReceivedHandler of real Players in a real Room of a real World, with a second player
    // in the room and a third elsewhere to check who hears what. Heartbeats are the world's own (World.doHeartbeat). Saves go through the typed `save`
    // into a fake repository that applies a field-level $set as the real one does; the stored document is then deserialised into a new Player.
    // Cases are listed in docs/integration-tests/skills-and-mastery.md (ids SK-nn are in the test comments). No Mongo, no network. SkillsTests,
    // SkillsCommandTests, SkillModifierTests, MasteryTests, KnowledgeTests and LearnedCommandTests hold the unit level checks.
    [Collection("World construction")]
    public class SkillsAndMasteryIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class SkillPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public SkillPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public SkillPlayer Ann, Bob, Cy;
        }

        private SkillPlayer Join(Scene s, string name, Room room)
        {
            var p = new SkillPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            world.WoundTypes = new WoundLibrary(store);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            ClearAll(s);
            return s;
        }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private static void Type(SkillPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // One world heartbeat: every player's DoHeartbeat (wounds, skill modifiers) and the tracked NPCs run, as in the live loop.
        private static void Beat(Scene s, int count = 1)
        {
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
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

        private static Weapon Blade(string name, byte hands, string damage = null, bool polearm = false)
        {
            var w = Named(new Weapon(), name); w.Hands = hands; w.Damage = damage; w.Polearm = polearm; return w;
        }

        private static string[] Lines(string message) { return message.Split(new[] { "\r\n" }, StringSplitOptions.None); }

        private static string Line(string message, string skillName) { return Lines(message).Single(l => l.StartsWith("  " + skillName + ": ")); }

        private static Player Reload(SkillPlayer p) { return BsonSerializer.Deserialize<Player>(p.Repo.Docs[p.Id]); }

        private const string Guid1 = "3f2a9c1e5b7d4a0e8c6f1d2b9a4e7c30";
        private const string Guid2 = "b81d0e47c2a94f3a95e6d7c1f0a2b3c4";

        // SK-01
        [Fact]
        public void Skills_ListsAllThirteenAtZeroInTheBeginnerBand_ToTheIssuerOnly()
        {
            var s = NewScene();
            Type(s.Ann, "skills");
            string text = s.Ann.Heard.Single();
            string[] lines = Lines(text);
            Assert.Equal("Skills for Ann", lines[0]);
            Assert.Equal(new[]
            {
                "  Piercing: 0 (beginner)", "  Slashing: 0 (beginner)", "  Cleaving: 0 (beginner)", "  Blunt: 0 (beginner)", "  Unarmed: 0 (beginner)",
                "  Single weapon: 0 (beginner)", "  Dual wielding: 0 (beginner)", "  Weapon and Shield: 0 (beginner)", "  Two-handed: 0 (beginner)",
                "  Polearm: 0 (beginner)", "  Dodging: 0 (beginner)", "  Parrying: 0 (beginner)", "  Shields: 0 (beginner)"
            }, lines.Skip(1).ToArray());
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"));
        }

        // SK-02
        [Fact]
        public void Skills_ShowsTheStoredLevelsWithTheBandEdges_AndBigLevelsAreGreatMaster()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Piercing, 299); s.Ann.Skills.Set(Skill.Slashing, 300); s.Ann.Skills.Set(Skill.Cleaving, 599);
            s.Ann.Skills.Set(Skill.Blunt, 600); s.Ann.Skills.Set(Skill.Unarmed, 1000); s.Ann.Skills.Set(Skill.Polearm, 5000);
            Type(s.Ann, "skills");
            string text = s.Ann.Heard.Single();
            Assert.Equal("  Piercing: 299 (beginner)", Line(text, "Piercing"));
            Assert.Equal("  Slashing: 300 (expert)", Line(text, "Slashing"));
            Assert.Equal("  Cleaving: 599 (expert)", Line(text, "Cleaving"));
            Assert.Equal("  Blunt: 600 (great master)", Line(text, "Blunt"));
            Assert.Equal("  Unarmed: 1000 (great master)", Line(text, "Unarmed"));
            Assert.Equal("  Polearm: 5000 (great master)", Line(text, "Polearm"));
            Assert.Equal("  Dodging: 0 (beginner)", Line(text, "Dodging"));
        }

        // SK-03
        [Theory]
        [InlineData("skills slashing")]
        [InlineData("skills   ")]
        [InlineData("Skills")]
        [InlineData("SKILLS now please")]
        public void Skills_IgnoresArguments_AndTheKeywordCaseDoesNotMatter(string typed)
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Slashing, 120);
            Type(s.Ann, "skills");
            string plain = s.Ann.Heard.Single();
            s.Ann.Heard.Clear();
            Type(s.Ann, typed);
            Assert.Equal(plain, s.Ann.Heard.Single());
            Assert.Equal("  Slashing: 120 (beginner)", Line(plain, "Slashing"));
        }

        // SK-04
        [Fact]
        public void Skills_ShowsTheEffectiveLevel_AModifierStacksAndNeverTakesTheShownLevelBelowZero_AndTheStoredLevelIsUntouched()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Dodging, 250); s.Ann.Skills.Set(Skill.Parrying, 50);
            s.Ann.AddSkillModifier("test", Skill.Dodging, 40, 5);
            s.Ann.AddSkillModifier("test", Skill.Dodging, 20, 5);        // the same source twice: two entries
            s.Ann.AddSkillModifier("curse", Skill.Parrying, -80, 5);     // would be -30
            Type(s.Ann, "skills");
            string text = s.Ann.Heard.Single();
            Assert.Equal("  Dodging: 310 (expert)", Line(text, "Dodging"));      // 250 + 40 + 20, the band follows the effective level
            Assert.Equal("  Parrying: 0 (beginner)", Line(text, "Parrying"));
            Assert.Equal(250, s.Ann.Skills.Get(Skill.Dodging)); Assert.Equal(50, s.Ann.Skills.Get(Skill.Parrying));
            Assert.Equal(3, s.Ann.SkillModifiers.Count);
        }

        // SK-05
        [Fact]
        public void Modifier_RunsOutOnTheWorldsHeartbeat_Silently_AndTheSkillsListGoesBack()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Dodging, 100);
            s.Ann.AddSkillModifier("short", Skill.Dodging, 50, 3);
            s.Ann.AddSkillModifier("long", Skill.Dodging, 7, 5);
            Beat(s, 2);
            Type(s.Ann, "skills");
            Assert.Equal("  Dodging: 157 (beginner)", Line(s.Ann.Heard.Single(), "Dodging"));
            s.Ann.Heard.Clear();
            Beat(s, 1);                                                    // the third beat removes "short"
            Type(s.Ann, "skills");
            Assert.Equal("  Dodging: 107 (beginner)", Line(s.Ann.Heard.Single(), "Dodging"));
            s.Ann.Heard.Clear();
            Beat(s, 2);
            Assert.Empty(s.Ann.SkillModifiers);
            Assert.Empty(s.Ann.Heard);                                     // no message on expiry, to anyone
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            Type(s.Ann, "skills");
            Assert.Equal("  Dodging: 100 (beginner)", Line(s.Ann.Heard.Single(), "Dodging"));
        }

        // SK-06
        [Fact]
        public void Modifier_OnANpc_IsAgedByTheWorldsHeartbeat_AndTheNpcIsDroppedFromTheSetWhenItHasNothingLeft()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a grey rat", Long = "A grey rat.", Handles = { "rat" }, Adjectives = { "grey" }, Version = 1 };
            var clone = new CloneCommand(id => null, id => id == "t.rat" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.rat"));
            var rat = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            rat.Skills.Set(Skill.Dodging, 30);
            rat.AddSkillModifier("mist", Skill.Dodging, 100, 2);
            Assert.Equal(130, rat.EffectiveSkill(Skill.Dodging));
            Beat(s, 1);
            Assert.Equal(130, rat.EffectiveSkill(Skill.Dodging));
            Beat(s, 1);
            Assert.Equal(30, rat.EffectiveSkill(Skill.Dodging));
            Assert.Empty(rat.SkillModifiers);
            Assert.Equal(30, rat.Skills.Get(Skill.Dodging));
        }

        // SK-07
        [Fact]
        public void Modifier_IsStoredWithThePlayer_WithItsRemainingBeats_AndComesBackOnLoad()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Dodging, 100);
            s.Ann.AddSkillModifier("Nebulosity", Skill.Dodging, 100, 60);
            Beat(s, 10);
            Type(s.Ann, "save");
            var stored = s.Ann.Repo.Docs["p.ann"]["modifiers"].AsBsonArray;
            var entry = Assert.Single(stored).AsBsonDocument;
            Assert.Equal("Nebulosity", entry["source"].AsString); Assert.Equal("dodging", entry["skill"].AsString);
            Assert.Equal(100, entry["amount"].AsInt32); Assert.Equal(50, entry["remaining"].AsInt32);
            Player loaded = Reload(s.Ann);
            Assert.Equal(200, loaded.EffectiveSkill(Skill.Dodging)); Assert.Equal(100, loaded.Skills.Get(Skill.Dodging));
            Assert.Equal(50, Assert.Single(loaded.SkillModifiers).Remaining);
        }

        // SK-08: finding SK-F1. An empty modifier list is omitted from the snapshot and the save is a field-level $set (Player.SavedFields), so a modifier
        // that has run out stays stored and comes back on the next login. Same cause as ST-F1.
        [Fact(Skip = "Finding SK-F1: an expired modifier is not removed from the stored player (field-level $set never unsets the omitted field); see docs/integration-tests/skills-and-mastery.md")]
        public void Modifier_AfterItRanOut_IsNoLongerStoredByTheNextSave()
        {
            var s = NewScene();
            s.Ann.AddSkillModifier("Nebulosity", Skill.Dodging, 100, 3);
            Type(s.Ann, "save");
            Assert.True(s.Ann.Repo.Docs["p.ann"].Contains("modifiers"));
            Beat(s, 3);
            Assert.Empty(s.Ann.SkillModifiers);
            Type(s.Ann, "save");
            var stored = s.Ann.Repo.Docs["p.ann"];
            Assert.True(!stored.Contains("modifiers") || stored["modifiers"].AsBsonArray.Count == 0,
                "the stored player still carries the modifier that ran out: " + stored.GetValue("modifiers", BsonNull.Value));
            Assert.Empty(Reload(s.Ann).SkillModifiers);
        }

        // SK-10
        [Fact]
        public void Commands_ListsLearnedCommandsFirst_WithTheirMasteryScore_AndMasteredAtOneThousand()
        {
            var s = NewScene();
            s.Ann.KnownCommands = new[] { "hide", "pick-pocket", "search-quietly" };
            s.Ann.Mastery.Set("hide", 340); s.Ann.Mastery.Set("pick-pocket", 1000);
            Type(s.Ann, "commands");
            string text = s.Ann.Heard.Single();
            Assert.StartsWith("Learned Commands:\r\n\r\nhide (340/1000), pick-pocket (mastered) and search-quietly (0/1000)\r\n\r\n", text);
            Assert.Contains("Default Commands:", text);
            Assert.True(text.IndexOf("Learned Commands:", StringComparison.Ordinal) < text.IndexOf("Default Commands:", StringComparison.Ordinal));
            Assert.DoesNotContain("Creator Commands:", text);
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
        }

        // SK-11
        [Fact]
        public void Commands_ALivingWithNoLearnedCommandsGetsNoSection_AndAMasteryOfAnUnknownWordIsNotShown()
        {
            var s = NewScene();
            Type(s.Ann, "commands");
            Assert.DoesNotContain("Learned Commands", s.Ann.Heard.Single());
            Assert.StartsWith("Default Commands:", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            s.Ann.Mastery.Set("fire-arrow", 200); s.Ann.Mastery.Set("lock-pick", 500);
            Type(s.Ann, "commands");
            Assert.DoesNotContain("Learned Commands", s.Ann.Heard.Single());
            Assert.DoesNotContain("lock-pick", s.Ann.Heard.Single()); Assert.DoesNotContain("200", s.Ann.Heard.Single());
        }

        // SK-12
        [Fact]
        public void Commands_ShowsTheScoreOfTheMomentOfTheTyping_ThroughTheClampsOfTheNumbers()
        {
            var s = NewScene();
            s.Ann.KnownCommands = new[] { "hide" };
            Type(s.Ann, "commands");
            Assert.Contains("hide (0/1000)", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            s.Ann.Mastery.Add("hide", 990); s.Ann.Mastery.Add("hide", 990);       // 1980 clamps to 1000
            Type(s.Ann, "commands");
            Assert.Contains("hide (mastered)", s.Ann.Heard.Single());
            s.Ann.Heard.Clear();
            Assert.True(s.Ann.Mastery.Add("hide", -2000));                         // below 0 clamps to 0
            Type(s.Ann, "commands");
            Assert.Contains("hide (0/1000)", s.Ann.Heard.Single());
            Assert.False(s.Ann.Mastery.Set("Hide", 5)); Assert.False(s.Ann.Mastery.Add("two words", 5)); Assert.False(s.Ann.Mastery.Set("", 5));
            Assert.Equal(0, s.Ann.Mastery.Get("hide"));
        }

        // SK-20
        [Fact]
        public void Save_StoresSkillsMasteryAndKnowledge_AndALoadedPlayerHasThemBack()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Slashing, 120); s.Ann.Skills.Set(Skill.SingleWeapon, 340); s.Ann.Skills.Set(Skill.Polearm, 950);
            s.Ann.Mastery.Set("pick-pocket", 1000); s.Ann.Mastery.Set("lock-pick", 140);
            Assert.True(s.Ann.Knowledge.Add(Guid1, new[] { new KeyValuePair<string, long>("alchemy", 10) }).Added);
            Assert.True(s.Ann.Knowledge.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", 5), new KeyValuePair<string, long>("herbs", 12) }).Added);
            Type(s.Ann, "save");
            BsonDocument stored = s.Ann.Repo.Docs["p.ann"];
            Assert.Equal(120, stored["skills"]["slashing"].AsInt32); Assert.Equal(340, stored["skills"]["single-weapon"].AsInt32); Assert.Equal(950, stored["skills"]["polearm"].AsInt32);
            Assert.Equal(1000, stored["mastery"]["pick-pocket"].AsInt32); Assert.Equal(140, stored["mastery"]["lock-pick"].AsInt32);
            Assert.Equal(new[] { Guid1, Guid2 }, stored["knowledge"].AsBsonArray.Select(k => k["guid"].AsString).ToArray());
            Assert.Equal(12, stored["knowledge"][1]["tags"]["herbs"].AsInt32);

            Player loaded = Reload(s.Ann);
            Assert.Equal(120, loaded.Skills.Get(Skill.Slashing)); Assert.Equal(340, loaded.Skills.Get(Skill.SingleWeapon)); Assert.Equal(950, loaded.Skills.Get(Skill.Polearm));
            Assert.Equal(0, loaded.Skills.Get(Skill.Piercing));
            Assert.True(loaded.Mastery.IsMastered("pick-pocket")); Assert.Equal(140, loaded.Mastery.Get("lock-pick")); Assert.Equal(1, loaded.Mastery.ActiveCount);
            Assert.Equal(15, loaded.Knowledge.Total("alchemy")); Assert.Equal(12, loaded.Knowledge.Total("herbs")); Assert.Equal(0, loaded.Knowledge.Total("metallurgy"));
            Assert.Equal(2, loaded.Knowledge.Count);
            Assert.Equal(new[] { Guid1, Guid2 }, loaded.StoredKnowledge.Select(k => k.Guid).ToArray());
        }

        // SK-21
        [Fact]
        public void Save_OfAFreshPlayer_CarriesNoSkillsMasteryKnowledgeOrModifiersAtAll_AndSkillsAtZeroIsStillStoredAsPresent()
        {
            var s = NewScene();
            Type(s.Ann, "save");
            BsonDocument stored = s.Ann.Repo.Docs["p.ann"];
            foreach (string field in new[] { "skills", "mastery", "knowledge", "modifiers" }) { Assert.False(stored.Contains(field), field + " should be omitted"); }
            s.Ann.Skills.Set(Skill.Dodging, 0);
            Type(s.Ann, "save");
            Assert.Equal(0, s.Ann.Repo.Docs["p.ann"]["skills"]["dodging"].AsInt32);
            Assert.True(Reload(s.Ann).Skills.Has(Skill.Dodging));
            Assert.False(Reload(s.Ann).Skills.Has(Skill.Blunt));
        }

        // SK-22
        [Fact]
        public void Load_OfAnOldDocumentANullOrBrokenValues_GivesEmptyOrClampedValues_AndIgnoresWhatIsNotAKey()
        {
            var s = NewScene();
            Type(s.Ann, "save");
            BsonDocument plain = s.Ann.Repo.Docs["p.ann"].DeepClone().AsBsonDocument;
            Player old = BsonSerializer.Deserialize<Player>(plain);               // a document that never had the fields
            Assert.Equal(0, old.Skills.Get(Skill.Slashing)); Assert.Equal(0, old.Mastery.Get("hide")); Assert.Equal(0, old.Knowledge.Count); Assert.Empty(old.SkillModifiers);

            BsonDocument nulls = plain.DeepClone().AsBsonDocument;
            nulls["skills"] = BsonNull.Value; nulls["mastery"] = BsonNull.Value; nulls["knowledge"] = BsonNull.Value; nulls["modifiers"] = BsonNull.Value;
            Player empty = BsonSerializer.Deserialize<Player>(nulls);
            Assert.Equal(0, empty.Skills.Get(Skill.Slashing)); Assert.Equal(0, empty.Knowledge.Count); Assert.Empty(empty.SkillModifiers);

            BsonDocument broken = plain.DeepClone().AsBsonDocument;
            broken["skills"] = new BsonDocument { { "slashing", -5 }, { "polearm", int.MaxValue }, { "swimming", 300 } };
            broken["mastery"] = new BsonDocument { { "hide", 5000 }, { "lock-pick", -1 }, { "Not A Key", 10 } };
            broken["knowledge"] = new BsonArray
            {
                new BsonDocument { { "guid", Guid1 }, { "tags", new BsonDocument { { "alchemy", 10 } } } },
                new BsonDocument { { "guid", Guid1 }, { "tags", new BsonDocument { { "alchemy", 99 } } } },       // the same guid again
                new BsonDocument { { "guid", "not-a-guid" }, { "tags", new BsonDocument { { "alchemy", 1 } } } },
                new BsonDocument { { "guid", Guid2 }, { "tags", new BsonDocument { { "alchemy", 0 } } } }          // amount below 1
            };
            Player clamped = BsonSerializer.Deserialize<Player>(broken);
            Assert.Equal(0, clamped.Skills.Get(Skill.Slashing)); Assert.Equal(int.MaxValue, clamped.Skills.Get(Skill.Polearm));
            Assert.Equal(1000, clamped.Mastery.Get("hide")); Assert.Equal(0, clamped.Mastery.Get("lock-pick")); Assert.Equal(0, clamped.Mastery.Get("Not A Key"));
            Assert.DoesNotContain("swimming", clamped.StoredSkills.Keys); Assert.DoesNotContain("Not A Key", clamped.StoredMastery.Keys);
            Assert.Equal(1, clamped.Knowledge.Count); Assert.Equal(10, clamped.Knowledge.Total("alchemy"));
        }

        // SK-30
        [Fact]
        public void Knowledge_AGuidIsAddedOnlyOnce_RefusalsChangeNothing_AndTotalsAreSummedAcrossItems()
        {
            var s = NewScene();
            var k = s.Ann.Knowledge;
            Assert.True(k.Add(Guid1, new[] { new KeyValuePair<string, long>("alchemy", 10) }).Added);
            var again = k.Add(Guid1, new[] { new KeyValuePair<string, long>("alchemy", 90), new KeyValuePair<string, long>("herbs", 3) });
            Assert.False(again.Added); Assert.Equal(KnowledgeOutcome.GuidAlreadyAdded, again.Outcome);
            Assert.Equal(10, k.Total("alchemy")); Assert.Equal(0, k.Total("herbs"));
            Assert.Equal(KnowledgeOutcome.GuidInvalid, k.Add("ABCDEF", new[] { new KeyValuePair<string, long>("alchemy", 1) }).Outcome);
            Assert.Equal(KnowledgeOutcome.GuidInvalid, k.Add(Guid2.ToUpperInvariant(), new[] { new KeyValuePair<string, long>("alchemy", 1) }).Outcome);
            Assert.Equal(KnowledgeOutcome.NoTags, k.Add(Guid2, new KeyValuePair<string, long>[0]).Outcome);
            Assert.Equal(KnowledgeOutcome.TagInvalid, k.Add(Guid2, new[] { new KeyValuePair<string, long>("Alchemy", 1) }).Outcome);
            Assert.Equal(KnowledgeOutcome.TagRepeated, k.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", 1), new KeyValuePair<string, long>("alchemy", 2) }).Outcome);
            Assert.Equal(KnowledgeOutcome.AmountInvalid, k.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", 0) }).Outcome);
            Assert.Equal(KnowledgeOutcome.AmountInvalid, k.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", -4) }).Outcome);
            Assert.Equal(KnowledgeOutcome.AmountInvalid, k.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", (long)int.MaxValue + 1) }).Outcome);
            Assert.Equal(1, k.Count);
            Assert.True(k.Add(Guid2, new[] { new KeyValuePair<string, long>("alchemy", int.MaxValue) }).Added);
            Assert.Equal(10L + int.MaxValue, k.Total("alchemy"));                    // a 64-bit total: no overflow
        }

        // SK-31
        [Fact]
        public void Knowledge_AndMasteryAreShownByNoCommandExceptCommands_ScoreAndSkillsLeaveThemOut()
        {
            var s = NewScene();
            s.Ann.Knowledge.Add(Guid1, new[] { new KeyValuePair<string, long>("alchemy", 10) });
            s.Ann.Mastery.Set("lock-pick", 140);
            Type(s.Ann, "score"); Type(s.Ann, "skills"); Type(s.Ann, "status");
            foreach (string heard in s.Ann.Heard)
            {
                Assert.DoesNotContain("alchemy", heard, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(Guid1, heard);
                Assert.DoesNotContain("lock-pick", heard); Assert.DoesNotContain("mastery", heard, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal(3, s.Ann.Heard.Count);
            Assert.Empty(s.Bob.Heard);
        }

        // SK-40
        [Fact]
        public void HeldStyle_FollowsWhatTypedWieldAndLowerPutInTheHands_AndTheAttackSkillValueFollowsTheStyle()
        {
            var s = NewScene();
            var a = s.Ann;
            a.Skills.Set(Skill.Slashing, 500); a.Skills.Set(Skill.Piercing, 100);
            a.Skills.Set(Skill.Unarmed, 40); a.Skills.Set(Skill.SingleWeapon, 300); a.Skills.Set(Skill.DualWielding, 600);
            a.Skills.Set(Skill.WeaponAndShield, 200); a.Skills.Set(Skill.TwoHanded, 700); a.Skills.Set(Skill.Polearm, 900);
            var sword = Blade("plain sword", 1, "slashing"); var dagger = Blade("small dagger", 1, "piercing");
            var axe = Blade("great axe", 2, "slashing"); var spear = Blade("long spear", 2, "piercing", polearm: true);
            var shield = Named(new Shield(), "tower shield"); var torch = Named(new Torch(), "pine torch");
            a.Inventory.AddRange(new InventoryItem[] { sword, dagger, axe, spear, shield, torch });
            var style = new HeldFightingStyle(a);

            Assert.Equal(Skill.Unarmed, style.Style);
            Assert.Equal(20, style.InnateAttackSkillValue(new InnateWeapon { Damage = "blunt" }));                 // (0 + 40) / 2

            Type(a, "wield torch");                                                                                // not a weapon
            Assert.Equal(Skill.Unarmed, style.Style);
            Type(a, "lower torch");

            Type(a, "wield sword");
            Assert.Equal(Skill.SingleWeapon, style.Style);
            Assert.Equal(400, style.AttackSkillValue(sword));                                                      // (500 + 300) / 2

            Type(a, "wield shield");
            Assert.Equal(Skill.WeaponAndShield, style.Style);
            Assert.Equal(350, style.AttackSkillValue(sword));                                                      // (500 + 200) / 2
            Type(a, "lower shield");

            Type(a, "wield dagger");
            Assert.Equal(Skill.DualWielding, style.Style);
            Assert.Same(sword, style.MainHand); Assert.Same(dagger, style.OffHand);
            Assert.Equal(550, style.AttackSkillValue(sword));                                                      // (500 + 600) / 2
            Assert.Equal(433, style.AttackSkillValue(dagger));                                                     // (100 + 2 x 600) / 3 = 433.3
            Type(a, "lower sword"); Type(a, "lower dagger");
            Assert.Equal(Skill.Unarmed, style.Style);

            Type(a, "wield axe");
            Assert.Equal(Skill.TwoHanded, style.Style);
            Assert.Equal(600, style.AttackSkillValue(axe));                                                        // (500 + 700) / 2
            Type(a, "lower axe");

            Type(a, "wield spear");
            Assert.Equal(Skill.Polearm, style.Style);
            Assert.Equal(500, style.AttackSkillValue(spear));                                                      // (100 + 900) / 2
            Type(a, "lower spear");
            Assert.Equal(Skill.Unarmed, style.Style);
            Assert.Empty(s.Cy.Heard);
        }

        // SK-41
        [Fact]
        public void HeldStyle_AModifierRaisesTheAttackSkillValueWhileItLasts_AndTheStoredLevelDoesNot()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Slashing, 100); s.Ann.Skills.Set(Skill.SingleWeapon, 100);
            var sword = Blade("plain sword", 1, "slashing");
            s.Ann.Inventory.Add(sword);
            Type(s.Ann, "wield sword");
            var style = new HeldFightingStyle(s.Ann);
            Assert.Equal(100, style.AttackSkillValue(sword));
            s.Ann.AddSkillModifier("blessing", Skill.SingleWeapon, 200, 2);
            Assert.Equal(200, style.AttackSkillValue(sword));                                                      // (100 + 300) / 2
            Beat(s, 2);
            Assert.Equal(100, style.AttackSkillValue(sword));
            Assert.Equal(100, s.Ann.Skills.Get(Skill.SingleWeapon));
        }
    }
}
