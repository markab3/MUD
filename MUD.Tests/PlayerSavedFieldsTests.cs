using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // ST-F1: a save makes the stored player document equal the live player. A field the snapshot omits at its default is removed from the
    // stored document ($unset in the same write as the $set). Both write paths are covered: the synchronous one (no sink) and the
    // persistence queue (PersistRequest.Unset through RepositoryPersistWriter). The in-memory repositories have $set / $unset semantics;
    // no real Mongo is involved.
    public class PlayerSavedFieldsTests
    {
        // Every field of the player document that the snapshot omits at its default (found by listing the Player class map against the snapshot of a new player).
        private static readonly Dictionary<string, (Action<Player> Give, Action<Player> Reset)> OmittedWhenDefault = new Dictionary<string, (Action<Player>, Action<Player>)>
        {
            { "skills", (p => p.Skills.Set(Skill.Slashing, 5), p => p.StoredSkills = null) },
            { "knownSpells", (p => p.KnownSpells = new[] { "fireball" }, p => p.KnownSpells = null) },
            { "modifiers", (p => p.AddSkillModifier("potion", Skill.Slashing, 5, 10), p => p.SkillModifiers = null) },
            { "mastery", (p => p.Mastery.Set("sword", 10), p => p.StoredMastery = null) },
            { "purse", (p => p.Purse.Add(5), p => p.Purse.Contents.Clear()) },
            { "stance", (p => p.Stance = Stance.Block, p => p.Stance = Stance.Dodge) },
            { "knowledge", (p => p.Knowledge.Add("0123456789abcdef0123456789abcdef", new[] { new KeyValuePair<string, long>("lore", 1) }), p => p.StoredKnowledge = null) },
            { "alacritySpent", (p => p.AlacritySpent = 3, p => p.AlacritySpent = 0) },
            { "dead", (p => p.Dead = true, p => p.Dead = false) },
            { "guild", (p => p.Guild = "Thieves", p => p.Guild = null) },
        };

        public static IEnumerable<object[]> Cases()
        {
            foreach (string field in OmittedWhenDefault.Keys)
            {
                yield return new object[] { field, false };
                yield return new object[] { field, true };
            }
        }

        private class Scene
        {
            public SyncPlayerRepo Repo = new SyncPlayerRepo();
            public PersistenceWorker Worker;
            public Player Ann;

            public Scene(bool queued)
            {
                Ann = new Player(null, new CommandQueue(new FakeClock()), Repo) { Id = "p.ann", PlayerName = "Ann", NameKey = "ann", Password = "secret", ShortDescription = "Ann", Race = "elf" };
                Repo.Stored[Ann.Id] = Ann.ToBsonDocument();
                if (queued)
                {
                    Worker = new PersistenceWorker(new RepositoryPersistWriter(collection => Repo), new FakeClock(), null);
                    Repo.Sink = Worker;
                }
            }

            public BsonDocument Stored { get { return Repo.Stored[Ann.Id]; } }

            public void Save()
            {
                Assert.True(Ann.Save(true));
                if (Worker != null) { Worker.Pump(); }
            }
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void AFieldBackAtItsDefault_IsRemovedFromTheStoredDocument_AndAReloadGivesTheDefault(string field, bool queued)
        {
            var s = new Scene(queued);
            Assert.False(s.Stored.Contains(field));

            OmittedWhenDefault[field].Give(s.Ann);
            s.Save();
            Assert.True(s.Stored.Contains(field), field + " should be stored while it has a value");

            OmittedWhenDefault[field].Reset(s.Ann);
            s.Save();
            Assert.False(s.Stored.Contains(field), field + " should be removed from the stored document");

            var reloaded = BsonSerializer.Deserialize<Player>(s.Stored);
            Assert.Equal(s.Ann.ToBsonDocument(), reloaded.ToBsonDocument());
        }

        [Fact]
        public void TheListOfOmittedWhenDefaultFields_IsEveryPlayerFieldTheSnapshotOmitsForANewPlayer()
        {
            var s = new Scene(false);
            var omitted = BsonClassMap.LookupClassMap(typeof(Player)).AllMemberMaps.Select(m => m.ElementName).Where(n => !s.Stored.Contains(n)).OrderBy(n => n).ToArray();
            Assert.Equal(OmittedWhenDefault.Keys.OrderBy(n => n).ToArray(), omitted);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FieldsTheWebsiteWrites_AndTheId_SurviveASave(bool queued)
        {
            var s = new Scene(queued);
            DateTime webTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            s.Stored[PlayerFields.WebUpdatedAt] = webTime;
            s.Stored["someWebOnlyField"] = "kept";
            OmittedWhenDefault["stance"].Give(s.Ann);
            s.Save();
            OmittedWhenDefault["stance"].Reset(s.Ann);
            s.Save();

            Assert.Equal(s.Ann.Id, s.Stored[PlayerFields.Id].AsString);
            Assert.Equal(webTime, s.Stored[PlayerFields.WebUpdatedAt].ToUniversalTime());
            Assert.Equal("kept", s.Stored["someWebOnlyField"].AsString);
            Assert.True(s.Stored.Contains(PlayerFields.Roles));
            Assert.True(s.Stored.Contains(PlayerFields.Retired));
            Assert.False(s.Stored.Contains("stance"));
        }

        [Fact]
        public void TheQueuedRequest_CarriesTheAbsentFields_AndTheFallbackIsTheWholeSnapshot()
        {
            var s = new Scene(false);
            var posted = new List<PersistRequest>();
            s.Repo.Sink = new RecordingSink(posted);
            s.Ann.Save(true);
            var request = posted.Single();
            Assert.Equal(PersistKind.SetFields, request.Kind);
            Assert.Equal(OmittedWhenDefault.Keys.OrderBy(n => n).ToArray(), request.Unset.OrderBy(n => n).ToArray());
            Assert.False(request.Doc.Contains(PlayerFields.Id));
            Assert.True(request.Fallback.Contains(PlayerFields.Id));
            Assert.Empty(request.Unset.Intersect(request.Fallback.Names));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ANewCharacter_IsWrittenWhole(bool queued)
        {
            var s = new Scene(queued);
            s.Repo.Stored.Clear();
            OmittedWhenDefault["purse"].Give(s.Ann);
            s.Save();
            if (!queued) { Assert.Equal(1, s.Repo.Replaces); }
            Assert.True(s.Stored.Contains("purse"));
            Assert.Equal(s.Ann.Id, s.Stored[PlayerFields.Id].AsString);
            Assert.Equal(s.Ann.ToBsonDocument(), s.Stored);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheCoinsInThePurse_ArePaidOutAndTheStoredPurseGoesWithThem(bool queued)
        {
            var s = new Scene(queued);
            s.Ann.Purse.Add(12);
            s.Save();
            Assert.Equal(12, BsonSerializer.Deserialize<Player>(s.Stored).Purse.Total);
            s.Ann.Purse.Take(12);
            s.Save();
            Assert.False(s.Stored.Contains("purse"));
            Assert.Equal(0, BsonSerializer.Deserialize<Player>(s.Stored).Purse.Total);
        }

        [Fact]
        public void TheSpoolFile_KeepsTheUnsetNames()
        {
            string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "spool-" + Guid.NewGuid().ToString("N"));
            try
            {
                var spool = new SpoolStore(directory);
                spool.Write(new PersistRequest { Collection = "player", Id = "p.ann", Kind = PersistKind.SetFields, Doc = new BsonDocument("a", 1), Unset = new List<string> { "stance", "purse" } });
                var read = spool.ReadAll().Single().Value;
                Assert.Equal(new[] { "stance", "purse" }, read.Unset);
            }
            finally { if (System.IO.Directory.Exists(directory)) { System.IO.Directory.Delete(directory, true); } }
        }

        private class RecordingSink : IPersistSink
        {
            private readonly List<PersistRequest> _posted;
            public RecordingSink(List<PersistRequest> posted) { _posted = posted; }
            public void Post(PersistRequest request) { _posted.Add(request); }
        }
    }
}
