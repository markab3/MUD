using System;
using System.Collections.Generic;
using System.Linq;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.CoreApi;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-20 #1: the communication feature (say, tell, chat, who, time) driven the way a player does it: a typed line
    // goes into Player.DataReceivedHandler, is resolved to a command by the player's real command sources and runs against a real World,
    // rooms and players. Cases are listed in docs/integration-tests/communication.md (ids COM-nn). No Mongo, no network.
    [Collection("World construction")]
    public class CommunicationIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class TalkPlayer : Player
        {
            public readonly List<(OutputChannel Channel, string Text)> Heard = new List<(OutputChannel, string)>();
            public TalkPlayer(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add((DeliveryChannel, message)); }
            public IEnumerable<string> Texts { get { return Heard.Select(h => h.Text); } }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public TalkPlayer Ann, Bob, Cy;
        }

        private TalkPlayer Join(Scene s, string name, Room room)
        {
            var p = new TalkPlayer(s.World) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static void Type(TalkPlayer p, string line) { p.DataReceivedHandler(null, line); }

        // COM-01
        [Fact]
        public void Say_TypedLine_SpeakerAndRoomHearIt_OtherRoomDoesNot()
        {
            var s = NewScene();
            Type(s.Ann, "say hello there");
            Assert.Equal(new[] { (OutputChannel.Say, "You say: hello there") }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { (OutputChannel.Say, "Ann says: hello there") }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
        }

        // COM-02
        [Fact]
        public void Say_ApostropheAliasWithSpace_IsSay()
        {
            var s = NewScene();
            Type(s.Ann, "' hi");
            Assert.Equal("You say: hi", s.Ann.Texts.Single());
            Assert.Equal("Ann says: hi", s.Bob.Texts.Single());
        }

        // COM-03
        [Theory]
        [InlineData("say")]
        [InlineData("say    ")]
        public void Say_WithNothingToSay_IsRefusedAndNobodyElseHearsAnything(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Equal("You must provide something to chat!", s.Ann.Texts.Single());
            Assert.Empty(s.Bob.Heard);
        }

        // COM-04
        [Fact]
        public void Say_LongerThan500_IsShortenedForEveryoneAndTheSpeakerIsTold()
        {
            var s = NewScene();
            string text = new string('x', 501);
            Type(s.Ann, "say " + text);
            Assert.Equal("You say: " + new string('x', 500), s.Ann.Texts.First());
            Assert.Equal(CommandExtensions.MessageShortenedNotice, s.Ann.Texts.Last());
            Assert.Equal("Ann says: " + new string('x', 500), s.Bob.Texts.Single());
        }

        // COM-05
        [Fact]
        public void Say_Exactly500_IsNotShortened()
        {
            var s = NewScene();
            Type(s.Ann, "say " + new string('y', 500));
            Assert.Single(s.Ann.Heard);
            Assert.DoesNotContain(CommandExtensions.MessageShortenedNotice, s.Ann.Texts);
        }

        // COM-06
        [Fact]
        public void Tell_ReachesAPlayerInAnotherRoom_OnTheTellChannel_NotTheRoom()
        {
            var s = NewScene();
            Type(s.Ann, "tell cy psst");
            Assert.Equal(new[] { (OutputChannel.Tell, "You tell Cy: psst") }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { (OutputChannel.Tell, "Ann tells you: psst") }, s.Cy.Heard.ToArray());
            Assert.Empty(s.Bob.Heard);
        }

        // COM-07
        [Fact]
        public void Tell_NameIsCaseInsensitive_AndTAliasWorks()
        {
            var s = NewScene();
            Type(s.Ann, "t CY hi");
            Assert.Equal("Ann tells you: hi", s.Cy.Texts.Single());
        }

        // COM-08
        [Fact]
        public void Tell_UnknownPlayer_SaysCouldNotFind()
        {
            var s = NewScene();
            Type(s.Ann, "tell Nobody hi");
            Assert.Equal("Could not find Nobody.", s.Ann.Texts.Single());
        }

        // COM-09
        [Theory]
        [InlineData("tell")]
        [InlineData("tell cy")]
        public void Tell_WithoutRecipientOrMessage_IsRefused(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Equal("Tell who what now?", s.Ann.Texts.Single());
            Assert.Empty(s.Cy.Heard);
        }

        // COM-10
        [Fact]
        public void Tell_ToSelf_IsDeliveredToTheSender()
        {
            var s = NewScene();
            Type(s.Ann, "tell ann note to self");
            Assert.Equal(new[] { "Ann tells you: note to self", "You tell Ann: note to self" }, s.Ann.Texts.ToArray());
        }

        // COM-11
        [Fact]
        public void Tell_Longer_Than500_IsShortened()
        {
            var s = NewScene();
            Type(s.Ann, "tell cy " + new string('z', 600));
            Assert.Equal("Ann tells you: " + new string('z', 500), s.Cy.Texts.Single());
            Assert.Equal(CommandExtensions.MessageShortenedNotice, s.Ann.Texts.Last());
        }

        // COM-12
        [Fact]
        public void Chat_ReachesEveryPlayerInTheWorld_IncludingTheSenderAndOtherRooms()
        {
            var s = NewScene();
            Type(s.Ann, "chat anyone around?");
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy })
            {
                Assert.Equal(new[] { (OutputChannel.Chat, "(Chat) Ann: anyone around?") }, p.Heard.ToArray());
            }
        }

        // COM-13
        [Fact]
        public void Chat_Empty_IsRefused_AndNobodyHearsIt()
        {
            var s = NewScene();
            Type(s.Ann, "chat");
            Assert.Equal("You must provide something to chat!", s.Ann.Texts.Single());
            Assert.Empty(s.Bob.Heard);
            Assert.Empty(s.Cy.Heard);
        }

        // COM-14
        [Fact]
        public void Chat_Longer_Than500_IsShortenedAndSenderIsToldOnce()
        {
            var s = NewScene();
            Type(s.Ann, "chat " + new string('c', 501));
            Assert.Equal("(Chat) Ann: " + new string('c', 500), s.Bob.Texts.Single());
            Assert.Equal(1, s.Ann.Texts.Count(t => t == CommandExtensions.MessageShortenedNotice));
        }

        // COM-15
        [Fact]
        public void Who_ListsPlayersWithTheRightGrammar()
        {
            var s = NewScene();
            Type(s.Ann, "who");
            Assert.Equal("Ann, Bob and Cy are logged on.", s.Ann.Texts.Single());
            s.World.Players.Remove(s.Cy); s.World.Players.Remove(s.Bob);
            s.Ann.Heard.Clear();
            Type(s.Ann, "who");
            Assert.Equal("Ann is logged on.", s.Ann.Texts.Single());
        }

        // COM-16
        [Fact]
        public void Who_TwoPlayers_UsesAnd()
        {
            var s = NewScene();
            s.World.Players.Remove(s.Cy);
            Type(s.Bob, "who");
            Assert.Equal("Ann and Bob are logged on.", s.Bob.Texts.Single());
        }

        // COM-17
        [Fact]
        public void Say_WhileHidden_EndsHidingAndTellsTheSpeaker()
        {
            var s = NewScene();
            Assert.True(s.Ann.Hide());
            Type(s.Ann, "say boo");
            Assert.False(s.Ann.IsHidden);
            Assert.Contains(Living.NoLongerHiddenMessage, s.Ann.Texts);
            Assert.Equal("Ann says: boo", s.Bob.Texts.Single());
        }

        // COM-18
        [Fact]
        public void Time_TypedLine_TellsHourAndDayOrNight()
        {
            var s = NewScene();
            Type(s.Ann, "time");
            string line = s.Ann.Texts.Single();
            var hour = s.World.WorldClock.Now.Hour;
            Assert.Equal(string.Format("It is {0}:00 in the game, and it is {1}.", hour, s.World.WorldClock.IsNight ? "night" : "day"), line);
        }

        // COM-19
        [Fact]
        public void Say_ControlSequencesAndColourTagsInTheMessage_AreDeliveredAsTypedByTheCommand()
        {
            // The command itself does not strip colour tags (the Telnet client does, InputSanitiseTests); this records what reaches the room
            // when a line carrying a tag gets to the command directly.
            var s = NewScene();
            Type(s.Ann, "say %^Red%^hi");
            Assert.Equal("Ann says: %^Red%^hi", s.Bob.Texts.Single());
        }

        // COM-21: finding COM-F1. The command is resolved case-insensitively (CommandSource.GetCommandFromInput) but the argument is cut
        // with a case-sensitive keyword match (CommandExtensions.StripKeyword), so "Say hi" runs say with no argument.
        [Theory(Skip = "Open finding COM-F1 (docs/integration-tests/communication.md): a keyword typed in other than lower case reaches the command with no argument")]
        [InlineData("Say hi", "Ann says: hi")]
        [InlineData("SAY hi", "Ann says: hi")]
        [InlineData("Chat hi", "(Chat) Ann: hi")]
        public void MixedCaseKeyword_RunsTheCommandWithItsArgument(string line, string heardByBob)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Equal(heardByBob, s.Bob.Texts.Single());
        }

        // COM-22: finding COM-F2. TellCommand.ParseCommand reads the null that StripKeyword returned.
        [Fact(Skip = "Open finding COM-F2 (docs/integration-tests/communication.md): 'Tell cy hi' throws NullReferenceException in TellCommand.ParseCommand")]
        public void Tell_MixedCaseKeyword_DoesNotThrow_AndDelivers()
        {
            var s = NewScene();
            Type(s.Ann, "Tell cy hi");
            Assert.Equal("Ann tells you: hi", s.Cy.Texts.Single());
        }

        // COM-20
        [Fact]
        public void UnknownCommand_IsAnswered_AndNothingIsBroadcast()
        {
            var s = NewScene();
            Type(s.Ann, "shout hello");
            Assert.Equal("Command not recognized.", s.Ann.Texts.Single());
            Assert.Empty(s.Bob.Heard);
        }
    }
}
