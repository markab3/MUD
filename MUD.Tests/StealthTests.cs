using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using Xunit;

namespace MUD.Tests
{
    // The hidden state (specs/STEALTH.md): the flag, the visibility rule and the reveal rule. No Mongo.
    [Collection("World construction")]
    public class StealthTests
    {
        private readonly FakeClock _clock = new FakeClock();

        // One log shared by everyone in a scene, so a test can see the order things were heard in. Each entry also records whether
        // the hider was still hidden at that moment.
        private class StealthPerson : Living
        {
            private readonly List<string> _log;
            public Living Hider;
            public readonly List<string> Messages = new List<string>();
            public StealthPerson(World world, string name, List<string> log) : base(world) { ShortDescription = name; Id = "living." + name; Race = "human"; _log = log; }
            public override void ReceiveMessage(string message)
            {
                Messages.Add(message);
                _log.Add(ShortDescription + (Hider != null && Hider.IsHidden ? "[hider hidden]" : "[hider visible]") + ": " + message);
            }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public StealthPerson Ann, Bob, Cy;
            public List<string> Log = new List<string>();
        }

        private Scene NewScene()
        {
            var scene = new Scene { World = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock) };
            scene.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            scene.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            scene.Ann = Place(scene, "ann", scene.Hall);
            scene.Bob = Place(scene, "bob", scene.Hall);
            scene.Cy = Place(scene, "cy", scene.Hall);
            scene.Bob.Hider = scene.Ann;
            scene.Cy.Hider = scene.Ann;
            scene.Ann.Hider = scene.Ann;
            return scene;
        }

        private static StealthPerson Place(Scene scene, string name, Room room)
        {
            var person = new StealthPerson(scene.World, name, scene.Log);
            room.EnterRoom(person, name + " arrives");
            person.CurrentLocation = room;
            person.CurrentLocationId = room.Id;
            return person;
        }

        // ---- visibility ----

        [Fact]
        public void ARoomDescriptionOmitsAHiddenOccupantForOthersButNotForItself()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            Assert.DoesNotContain("ann", s.Hall.Examine(s.Bob));
            Assert.Contains("cy is here.", s.Hall.Examine(s.Bob));
            Assert.Contains("bob and cy are here.", s.Hall.Examine(s.Ann));
        }

        [Fact]
        public void MatchObjectsOmitsAHiddenOccupantForOthersAndIncludesItForItself()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            Assert.Empty(s.Bob.MatchObjects("ann"));
            Assert.Same(s.Ann, Assert.Single(s.Ann.MatchObjects("ann")));
            Assert.Same(s.Cy, Assert.Single(s.Bob.MatchObjects("cy")));
        }

        [Fact]
        public void TwoHiddenAndOneVisibleOccupantAreSeparatedCorrectly()
        {
            Scene s = NewScene();
            s.Ann.Hide();
            s.Bob.Hide();

            Assert.DoesNotContain("ann", s.Hall.Examine(s.Cy));
            Assert.DoesNotContain("bob", s.Hall.Examine(s.Cy));
            Assert.DoesNotContain("bob", s.Hall.Examine(s.Ann)); // a hider does not see another hider either
            Assert.Contains("cy is here.", s.Hall.Examine(s.Ann));
        }

        [Fact]
        public void LookAtAHiddenTargetFindsNothingAndLookAtYourselfStillWorks()
        {
            Scene s = NewScene();
            s.Ann.Hide();
            var look = new LookCommand();

            look.DoCommand(s.Bob, new object[] { "ann" });
            Assert.Contains("There is no ann to look at.", s.Bob.Messages.Last());

            look.DoCommand(s.Ann, new object[] { "ann" });
            Assert.DoesNotContain("There is no", s.Ann.Messages.Last());
        }

        [Fact]
        public void TheCreatorToolsCanStillFindAHiddenOccupant()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            Assert.Empty(s.Bob.MatchObjects("ann"));
            Assert.Same(s.Ann, Assert.Single(s.Bob.MatchObjects("ann", true, true, true, false, true)));
            Assert.Contains(s.Ann, s.Hall.Occupants); // the room itself (admin API, website) still holds everyone
        }

        // ---- reveal on move ----

        [Theory]
        [InlineData("walk")]
        [InlineData("teleport")]
        [InlineData("forced")]
        public void MovingRevealsBeforeTheOthersHearTheLeaveMessage(string reason)
        {
            Scene s = NewScene();
            s.Ann.Hide();

            s.Ann.MoveToRoom(s.Cellar, "ann leaves.", null, reason);

            Assert.False(s.Ann.IsHidden);
            Assert.Single(s.Ann.Messages, "You are no longer hidden.");
            Assert.Contains("bob[hider visible]: ann leaves.", s.Log);
        }

        [Fact]
        public void MovingWhenNotHiddenSaysNothingExtra()
        {
            Scene s = NewScene();

            s.Ann.MoveToRoom(s.Cellar, "ann leaves.", null, "walk");

            Assert.DoesNotContain("You are no longer hidden.", s.Ann.Messages);
        }

        // ---- reveal on talk ----

        [Fact]
        public void SayingRevealsBeforeTheWordsAreHeard()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            new SayCommand().DoCommand(s.Ann, new object[] { "hello" });

            Assert.False(s.Ann.IsHidden);
            Assert.Single(s.Ann.Messages, "You are no longer hidden.");
            Assert.Contains("bob[hider visible]: ann says: hello", s.Log);
        }

        [Fact]
        public void TellingRevealsBeforeTheWordsAreHeard()
        {
            Scene s = NewScene();
            var annPlayer = new TalkingPlayer(s.World, s.Log) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann" };
            var bobPlayer = new TalkingPlayer(s.World, s.Log) { Id = "p.bob", PlayerName = "bob", ShortDescription = "bob", Hider = annPlayer };
            s.World.Players.Add(annPlayer);
            s.World.Players.Add(bobPlayer);
            annPlayer.Hide();

            new TellCommand(s.World).DoCommand(annPlayer, new object[] { "bob", "psst" });

            Assert.False(annPlayer.IsHidden);
            Assert.Equal("You are no longer hidden.", annPlayer.Messages.First());
            Assert.Contains("bob[hider visible]: ann tells you: psst", s.Log);
        }

        [Fact]
        public void ChattingRevealsBeforeTheWordsAreHeard()
        {
            Scene s = NewScene();
            var annPlayer = new TalkingPlayer(s.World, s.Log) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann" };
            var bobPlayer = new TalkingPlayer(s.World, s.Log) { Id = "p.bob", PlayerName = "bob", ShortDescription = "bob", Hider = annPlayer };
            s.World.Players.Add(annPlayer);
            s.World.Players.Add(bobPlayer);
            annPlayer.Hide();

            new ChatCommand(s.World).DoCommand(annPlayer, new object[] { "anyone" });

            Assert.False(annPlayer.IsHidden);
            Assert.Contains("bob[hider visible]: (Chat) ann: anyone", s.Log);
        }

        [Fact]
        public void EmptyTalkDoesNotReveal()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            new SayCommand().DoCommand(s.Ann, new object[] { "  " });

            Assert.True(s.Ann.IsHidden);
        }

        [Fact]
        public void OtherActionsDoNotReveal()
        {
            Scene s = NewScene();
            s.Ann.Hide();

            new LookCommand().DoCommand(s.Ann, new object[] { "ann" });
            new LookCommand().DoCommand(s.Ann, new object[] { null });

            Assert.True(s.Ann.IsHidden);
        }

        private class TalkingPlayer : Player
        {
            private readonly List<string> _log;
            public Living Hider;
            public readonly List<string> Messages = new List<string>();
            public TalkingPlayer(World world, List<string> log) : base(world, null, new FakePlayerRepo()) { _log = log; }
            public override void ReceiveMessage(string message)
            {
                Messages.Add(message);
                _log.Add(ShortDescription + (Hider != null && Hider.IsHidden ? "[hider hidden]" : "[hider visible]") + ": " + message);
            }
        }

        // ---- not stored; cleared by quit ----

        [Fact]
        public void HiddenIsNeverStoredAndAnOldDocumentStillLoads()
        {
            var repo = new FakePlayerRepo();
            var player = new QuietPlayer(repo) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann" };
            BsonDocument before = player.ToBsonDocument();

            player.Hide();
            BsonDocument whileHidden = player.ToBsonDocument();

            Assert.Equal(before, whileHidden); // saving a hidden player writes no new field
            Assert.DoesNotContain(whileHidden.Names, n => n.ToLowerInvariant().Contains("hid") || n.ToLowerInvariant().Contains("conceal"));
            var loaded = BsonSerializer.Deserialize<Player>(before); // a document from before this feature
            Assert.False(loaded.IsHidden);
        }

        [Fact]
        public void QuitClearsHiding()
        {
            var repo = new FakePlayerRepo();
            var player = new QuietPlayer(repo) { Id = "p.ann", PlayerName = "ann", ShortDescription = "ann" };
            player.Hide();

            player.Quit();

            Assert.False(player.IsHidden);
        }

        [Fact]
        public void HidingTwiceChangesNothingAndRevealingWhenNotHiddenSaysNothing()
        {
            Scene s = NewScene();

            Assert.True(s.Ann.Hide());
            Assert.False(s.Ann.Hide());
            Assert.True(s.Ann.Reveal());
            Assert.False(s.Ann.Reveal());
            Assert.Single(s.Ann.Messages, "You are no longer hidden.");
        }
    }
}
