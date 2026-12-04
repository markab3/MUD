using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core.Repositories;
using Xunit;

namespace MUD.Tests
{
    /// <summary>The one-time step that teaches hide to the Thieves Guild and removes the retired ThievesGuildHide behavior (ThievesGuildHideMigration). No Mongo.</summary>
    public class ThievesGuildHideMigrationTests
    {
        private static BsonDocument Behavior(string type) { return new BsonDocument { { "hook", "command.entered" }, { "module", "thievesguild" }, { "type", type }, { "priority", 0 } }; }

        private static SyncPlayerRepo Repo(params BsonDocument[] players)
        {
            var repo = new SyncPlayerRepo();
            foreach (BsonDocument player in players) { repo.Stored[player["_id"].AsString] = player; }
            return repo;
        }

        private static ThievesGuildHideMigration Run(SyncPlayerRepo repo, List<string> log = null)
        {
            var migration = new ThievesGuildHideMigration(repo, line => log?.Add(line));
            migration.Run();
            return migration;
        }

        [Fact]
        public void AMemberIsTaughtHideAndLosesTheEntryAndOtherBehaviorsStay()
        {
            var repo = Repo(new BsonDocument
            {
                { "_id", "p1" }, { "guild", "Thieves Guild" }, { "KnownCommands", new BsonArray { "whistle" } },
                { "behaviors", new BsonArray { Behavior("ThievesGuildHide"), Behavior("Other") } }
            });

            ThievesGuildHideMigration migration = Run(repo);

            Assert.Equal(1, migration.Taught);
            Assert.Equal(1, migration.Cleaned);
            Assert.Equal(new BsonArray { "whistle", "hide" }, repo.Stored["p1"]["KnownCommands"]); // appended, order kept
            BsonArray behaviors = repo.Stored["p1"]["behaviors"].AsBsonArray;
            Assert.Equal("Other", Assert.Single(behaviors).AsBsonDocument["type"].AsString);
        }

        [Fact]
        public void AMemberWithNoStoredListGetsAListOfJustHide()
        {
            var repo = Repo(new BsonDocument { { "_id", "p1" }, { "guild", "Thieves Guild" } });
            Run(repo);
            Assert.Equal(new BsonArray { "hide" }, repo.Stored["p1"]["KnownCommands"]);
        }

        [Fact]
        public void ARunTwiceChangesNothingTheSecondTime()
        {
            var repo = Repo(new BsonDocument { { "_id", "p1" }, { "guild", "Thieves Guild" }, { "behaviors", new BsonArray { Behavior("ThievesGuildHide") } } });
            Run(repo);
            BsonDocument afterFirst = repo.Stored["p1"].DeepClone().AsBsonDocument;
            int writes = repo.FieldWrites.Count;

            ThievesGuildHideMigration second = Run(repo);

            Assert.Equal(0, second.Taught);
            Assert.Equal(0, second.Cleaned);
            Assert.Equal(writes, repo.FieldWrites.Count); // nothing was written
            Assert.Equal(afterFirst, repo.Stored["p1"]);
        }

        [Fact]
        public void AnyoneNotInTheGuildIsNotTaughtEvenWithTheEntryOrAnotherSpellingOfTheGuild()
        {
            var repo = Repo(
                new BsonDocument { { "_id", "wizard" }, { "guild", "Mages Guild" } },
                new BsonDocument { { "_id", "none" } },
                new BsonDocument { { "_id", "lower" }, { "guild", "thieves guild" } },
                new BsonDocument { { "_id", "longer" }, { "guild", "Thieves Guild of the East" } },
                new BsonDocument { { "_id", "entry" }, { "guild", "Mages Guild" }, { "behaviors", new BsonArray { Behavior("ThievesGuildHide") } } });

            ThievesGuildHideMigration migration = Run(repo);

            Assert.Equal(0, migration.Taught);
            Assert.Equal(1, migration.Cleaned); // the retired entry goes from everyone
            foreach (string id in new[] { "wizard", "none", "lower", "longer", "entry" }) { Assert.False(repo.Stored[id].Contains("KnownCommands"), id); }
            Assert.Empty(repo.Stored["entry"]["behaviors"].AsBsonArray);
        }

        [Fact]
        public void AMemberWhoAlreadyKnowsHideIsLeftAloneAndTheCountsAndTheLogLineSayWhatHappened()
        {
            var log = new List<string>();
            var repo = Repo(
                new BsonDocument { { "_id", "a" }, { "guild", "Thieves Guild" }, { "KnownCommands", new BsonArray { "hide" } } },
                new BsonDocument { { "_id", "b" }, { "guild", "Thieves Guild" } },
                new BsonDocument { { "_id", "c" }, { "behaviors", new BsonArray { Behavior("ThievesGuildHide") } } });

            ThievesGuildHideMigration migration = Run(repo, log);

            Assert.Equal(1, migration.Taught);
            Assert.Equal(1, migration.Cleaned);
            Assert.Equal(new BsonArray { "hide" }, repo.Stored["a"]["KnownCommands"]);
            Assert.Equal(1, repo.FieldWrites.Count(w => w.Contains("KnownCommands")));
            Assert.Contains("taught hide to 1 player(s) and removed the ThievesGuildHide behavior from 1 player(s)", Assert.Single(log));
        }

        [Fact]
        public void NothingToDoLogsNothing()
        {
            var log = new List<string>();
            Run(Repo(new BsonDocument { { "_id", "p1" }, { "guild", "Mages Guild" } }), log);
            Assert.Empty(log);
        }
    }
}
