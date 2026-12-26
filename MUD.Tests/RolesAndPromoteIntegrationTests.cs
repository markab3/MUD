using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Data;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using MUD.CoreApi;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-25 #2: roles and the admin command promote (player, creator, admin; specs/ARCHITECTURE_V2.md command
    // resolution, MUD.Core/Components/Roles.cs, the HelpText of PromoteCommand). A typed line goes into Player.DataReceivedHandler of real
    // Players in a real Room of a real World; the command classes are the ones the world discovers itself. No Mongo, no network.
    // Cases are listed in docs/integration-tests/roles-and-promote.md (ids RP-nn are in the test comments).
    [Collection("World construction")]
    public class RolesAndPromoteIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class TestWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private sealed class RecordingSink : IFrontEndSink
        {
            public readonly List<string> Shown = new List<string>();
            public void Output(SessionId id, OutputChannel channel, string markupText, bool flush) { Shown.Add(markupText); }
            public void SetEchoHidden(SessionId id, bool hidden) { }
            public void Prompt(SessionId id, string text) { Shown.Add(text); }
            public void Close(SessionId id, string farewellMarkup, bool flush) { }
            public void SetTerminal(SessionId id, string terminalName) { }
            public void SessionEnded(SessionId id, SessionEndReason reason) { }
            public string All { get { return string.Join("\n", Shown); } }
        }

        private class RolePlayer : Player
        {
            public readonly FakePlayerRepo Repo;
            public readonly RecordingSink Sink;
            public RolePlayer(World world, CommandQueue queue, FakePlayerRepo repo, RecordingSink sink) : base(world, queue, repo) { Repo = repo; Sink = sink; }
        }

        private class Scene
        {
            public TestWorld World;
            public Room Hall;
            public RolePlayer Ada, Bob, Cy; // Ada: admin, Bob: plain player, Cy: creator
        }

        private static CommandQueue WorldQueue(World world)
        {
            return (CommandQueue)typeof(World).GetField("_commandQueue", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(world);
        }

        private RolePlayer Join(Scene s, string name, bool creator, bool admin)
        {
            var sink = new RecordingSink();
            var repo = new FakePlayerRepo();
            var p = new RolePlayer(s.World, WorldQueue(s.World), repo, sink)
            {
                Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf",
                KnownCommands = new string[0]
            };
            p.Roles.Creator = creator; p.Roles.Admin = admin;
            p.Attach(new SessionId("s." + name.ToLower()), sink, "5.6.7.8");
            s.Hall.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = s.Hall; p.CurrentLocationId = s.Hall.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            repo.Insert(p);
            return p;
        }

        private Scene NewScene()
        {
            var s = new Scene { World = new TestWorld(_clock) };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall." };
            s.World.Rooms[s.Hall.Id] = s.Hall;
            s.Ada = Join(s, "Ada", true, true);
            s.Bob = Join(s, "Bob", false, false);
            s.Cy = Join(s, "Cy", true, false);
            Clear(s);
            return s;
        }

        private static void Clear(Scene s) { foreach (var p in new[] { s.Ada, s.Bob, s.Cy }) { p.Sink.Shown.Clear(); } }

        private static void Type(RolePlayer p, string line) { p.DataReceivedHandler(null, line); }

        private static Player Reload(RolePlayer p) { return BsonSerializer.Deserialize<Player>(p.Repo.Docs[p.Id]); }

        // ---- who may use promote and the creator commands ----

        // RP-01
        [Theory]
        [InlineData("promote bob to creator")]
        [InlineData("promote")]
        public void APlainPlayerAndACreatorCannotUsePromote_TheCommandIsNotRecognized_AndNothingChanges(string line)
        {
            var s = NewScene();
            Type(s.Bob, line);
            Type(s.Cy, line);
            Assert.Equal("Command not recognized.", s.Bob.Sink.Shown.Single());
            Assert.Equal("Command not recognized.", s.Cy.Sink.Shown.Single());
            Assert.False(s.Bob.Roles.Creator || s.Bob.Roles.Admin);
            Assert.True(s.Cy.Roles.Creator && !s.Cy.Roles.Admin);
            Assert.Empty(s.Ada.Sink.Shown);
        }

        // RP-02
        [Fact]
        public void ACreatorCommandIsRefusedToAPlainPlayer_AndRunsForACreator()
        {
            var s = NewScene();
            Type(s.Bob, "cd /area/one");
            Assert.Equal("Command not recognized.", s.Bob.Sink.Shown.Single());
            Assert.Null(s.Bob.Roles.CurrentDirectory);
            Type(s.Cy, "cd /area/one");
            Assert.Equal("/area/one>", s.Cy.Sink.Shown.Single());
            Assert.Equal("/area/one", s.Cy.Roles.CurrentDirectory);
        }

        // RP-03
        [Fact]
        public void ACreatorCannotUseAdminCommandsButAnAdminCanUseBothAdminAndCreatorCommands()
        {
            var s = NewScene();
            Type(s.Ada, "cd /x");
            Assert.Equal("/x>", s.Ada.Sink.Shown.Single());
            s.Ada.Sink.Shown.Clear();
            Type(s.Ada, "promote bob to player");
            Assert.Equal("Bob has been promoted to player.", s.Ada.Sink.Shown.Single());
            Assert.Equal("Command not recognized.", RunAndRead(s.Cy, "promote bob to player"));
        }

        // Player.Save shows the player the save line; a promoted player sees it too (RP-F3, observation).
        private const string Saving = "%^Bold%^%^Yellow%^Saving...%^Reset%^";

        private static List<string> Said(RolePlayer p) { return p.Sink.Shown.Where(x => x != Saving).ToList(); }

        private static string RunAndRead(RolePlayer p, string line) { p.Sink.Shown.Clear(); Type(p, line); return Said(p).Single(); }

        // ---- the commands listing and help per role ----

        // RP-04
        [Fact]
        public void TheCommandsListing_ShowsCreatorAndAdminSectionsOnlyToThoseRoles()
        {
            var s = NewScene();
            string bob = RunAndRead(s.Bob, "commands");
            string cy = RunAndRead(s.Cy, "commands");
            string ada = RunAndRead(s.Ada, "commands");
            Assert.Contains("Default Commands:", bob);
            Assert.DoesNotContain("Creator Commands:", bob);
            Assert.DoesNotContain("Admin Commands:", bob);
            Assert.DoesNotContain("promote", bob);
            Assert.Contains("Creator Commands:", cy);
            Assert.DoesNotContain("Admin Commands:", cy);
            Assert.DoesNotContain("promote", cy);
            Assert.Contains("Creator Commands:", ada);
            Assert.Contains("Admin Commands:", ada);
            Assert.Contains("promote", ada.Substring(ada.IndexOf("Admin Commands:", StringComparison.Ordinal)));
        }

        // RP-05
        [Fact]
        public void HelpPromote_ShowsTheSyntaxAndRanksToAnAdmin_AndNothingToAnyoneElse()
        {
            var s = NewScene();
            string ada = RunAndRead(s.Ada, "help promote");
            Assert.Contains("Syntax: promote <player> to <rank>", ada);
            Assert.Contains("player, creator and admin", ada);
            s.Bob.Sink.Shown.Clear(); s.Cy.Sink.Shown.Clear();
            Type(s.Bob, "help promote"); Type(s.Cy, "help promote");
            Assert.Empty(s.Bob.Sink.Shown);
            Assert.Empty(s.Cy.Sink.Shown);
        }

        // ---- promote: each rank ----

        // RP-10
        [Fact]
        public void PromoteToCreator_TellsBothSides_GivesTheCreatorCommandsAtOnce_AndStoresTheRole()
        {
            var s = NewScene();
            Type(s.Ada, "promote bob to creator");
            Assert.Equal("Bob has been promoted to creator.", s.Ada.Sink.Shown.Single());
            Assert.Equal(new[] { Saving, "You have been promoted to creator." }, s.Bob.Sink.Shown.ToArray());
            Assert.Empty(s.Cy.Sink.Shown);
            Assert.True(s.Bob.Roles.Creator);
            Assert.False(s.Bob.Roles.Admin);
            Assert.Equal("/h>", RunAndRead(s.Bob, "cd /h")); // no new login needed
            Assert.Equal("Command not recognized.", RunAndRead(s.Bob, "promote cy to admin"));
            Player stored = Reload(s.Bob);
            Assert.True(stored.Roles.Creator);
            Assert.False(stored.Roles.Admin);
            Assert.True(s.Bob.Repo.Docs[s.Bob.Id]["roles"]["creator"].AsBoolean);
        }

        // RP-11
        [Fact]
        public void PromoteToAdmin_MakesTheTargetCreatorAndAdmin_AndTheNewAdminCanPromoteInTurn()
        {
            var s = NewScene();
            Type(s.Ada, "promote cy to admin");
            Assert.Equal("Cy has been promoted to admin.", s.Ada.Sink.Shown.Single());
            Assert.Equal("You have been promoted to admin.", Said(s.Cy).Single());
            Assert.True(s.Cy.Roles.Creator && s.Cy.Roles.Admin);
            Player stored = Reload(s.Cy);
            Assert.True(stored.Roles.Creator && stored.Roles.Admin);
            Assert.Equal("Bob has been promoted to creator.", RunAndRead(s.Cy, "promote bob to creator"));
            Assert.True(s.Bob.Roles.Creator);

            // a plain player promoted straight to admin also gets the creator role (rank admin sets both)
            var s2 = NewScene();
            Type(s2.Ada, "promote bob to admin");
            Assert.True(s2.Bob.Roles.Creator && s2.Bob.Roles.Admin);
            Assert.Contains("Admin Commands:", RunAndRead(s2.Bob, "commands"));
        }

        // RP-12
        [Fact]
        public void PromoteToPlayer_RemovesBothRoles_ClearsTheCurrentDirectory_AndTheCreatorCommandsAreGone()
        {
            var s = NewScene();
            Type(s.Cy, "cd /area/one");
            Assert.Equal("/area/one", s.Cy.Roles.CurrentDirectory);
            s.Cy.Sink.Shown.Clear();
            Type(s.Ada, "promote cy to player");
            Assert.Equal("Cy has been promoted to player.", s.Ada.Sink.Shown.Single());
            Assert.Equal("You have been promoted to player.", Said(s.Cy).Single());
            Assert.False(s.Cy.Roles.Creator);
            Assert.False(s.Cy.Roles.Admin);
            Assert.Null(s.Cy.Roles.CurrentDirectory);
            Assert.Equal("Command not recognized.", RunAndRead(s.Cy, "cd /again"));
            Player stored = Reload(s.Cy);
            Assert.False(stored.Roles.Creator);
            Assert.False(stored.Roles.Admin);
            Assert.Null(stored.Roles.CurrentDirectory);

            // and an admin lowered to player loses the admin commands
            Type(s.Cy, "commands");
            Assert.DoesNotContain("Creator Commands:", s.Cy.Sink.Shown.Last());
        }

        // RP-13
        [Fact]
        public void PromoteAnAdminToCreator_KeepsCreator_DropsAdmin_AndKeepsTheCurrentDirectory()
        {
            var s = NewScene();
            Type(s.Ada, "promote cy to admin");
            Type(s.Cy, "cd /keep");
            Type(s.Ada, "promote cy to creator");
            Assert.True(s.Cy.Roles.Creator);
            Assert.False(s.Cy.Roles.Admin);
            Assert.Equal("/keep", s.Cy.Roles.CurrentDirectory);
            Assert.Equal("Command not recognized.", RunAndRead(s.Cy, "promote bob to creator"));
            Assert.False(Reload(s.Cy).Roles.Admin);
        }

        // RP-14
        [Fact]
        public void AnAdminMayPromoteThemselves_ToTheirOwnRank_AndDemoteThemselves()
        {
            var s = NewScene();
            Type(s.Ada, "promote ada to admin"); // no check that nothing changes: both lines go to the same person
            Assert.Equal(new[] { "You have been promoted to admin.", "Ada has been promoted to admin." }, Said(s.Ada).ToArray());
            Assert.True(s.Ada.Roles.Admin);
            Type(s.Ada, "promote ada to player");
            Assert.False(s.Ada.Roles.Admin);
            Assert.Equal("Command not recognized.", RunAndRead(s.Ada, "promote ada to admin"));
        }

        // ---- promote: input handling ----

        // RP-20
        [Fact]
        public void PromoteAnUnknownPlayer_SaysSo_AndChangesNothing()
        {
            var s = NewScene();
            Type(s.Ada, "promote nobody to admin");
            Assert.Equal("Could not find player nobody.", s.Ada.Sink.Shown.Single());
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // RP-21
        [Fact]
        public void PromoteAPlayerWhoIsNotLoggedIn_IsRefused_BecauseOnlyLoggedInPlayersAreSearched()
        {
            var s = NewScene();
            s.World.Players.Remove(s.Bob); // Bob quit: still a stored character
            Type(s.Ada, "promote bob to creator");
            Assert.Equal("Could not find player bob.", s.Ada.Sink.Shown.Single());
            Assert.False(Reload(s.Bob).Roles.Creator);
        }

        // RP-22
        [Fact(Skip = "Finding RP-F1: the invalid rank message names the player (\"bob is not a valid rank\") instead of the rank; see docs/integration-tests/roles-and-promote.md")]
        public void PromoteToAnInvalidRank_NamesTheRankAndListsTheValidOnes()
        {
            var s = NewScene();
            Type(s.Ada, "promote bob to wizard");
            Assert.Equal("wizard is not a valid rank. Available ranks include player, creator and admin.", s.Ada.Sink.Shown.Single());
            Assert.False(s.Bob.Roles.Creator);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // RP-23
        [Theory]
        [InlineData("promote")]
        [InlineData("promote bob")]
        [InlineData("promote bob to")]
        [InlineData("promote bob admin")]
        [InlineData("promote to admin")]
        public void PromoteWithMissingOrMisplacedParts_ShowsTheSyntax_AndChangesNothing(string line)
        {
            var s = NewScene();
            Type(s.Ada, line);
            Assert.Equal("Could not match input. Syntax: promote <player> to <rank>", s.Ada.Sink.Shown.Single());
            Assert.False(s.Bob.Roles.Creator);
            Assert.Empty(s.Bob.Sink.Shown);
        }

        // RP-24
        [Theory]
        [InlineData("promote BOB to CREATOR")]
        [InlineData("promote bOb to Creator")]
        public void PromoteIgnoresTheCaseOfTheNameAndTheRank(string line)
        {
            var s = NewScene();
            Type(s.Ada, line);
            Assert.Equal("Bob has been promoted to creator.", s.Ada.Sink.Shown.Single());
            Assert.True(s.Bob.Roles.Creator);
        }

        // RP-25 (RP-F2: PromoteCommand matches the keyword with a case-sensitive regex, so a capital keyword is resolved and then not parsed)
        [Fact(Skip = "Finding RP-F2: PromoteCommand.ParseCommand matches 'promote' with a case-sensitive regex, so 'Promote bob to creator' answers 'Could not match input'; see docs/integration-tests/roles-and-promote.md")]
        public void PromoteWithACapitalKeyword_RunsLikeThelowercaseLine()
        {
            var s = NewScene();
            Type(s.Ada, "Promote bob to creator");
            Assert.Equal("Bob has been promoted to creator.", s.Ada.Sink.Shown.Single());
            Assert.True(s.Bob.Roles.Creator);
        }

        // RP-26
        [Fact]
        public void PromoteAPlayerByANameWithSpaces_OrWithATrailingSpace_ObservedBehaviour()
        {
            var s = NewScene();
            Type(s.Ada, "promote bob to creator ");
            Assert.Equal("Could not match input. Syntax: promote <player> to <rank>", s.Ada.Sink.Shown.Single()); // trailing space: documented as not matched
            Assert.False(s.Bob.Roles.Creator);
        }

        // RP-27
        [Fact]
        public void PromoteToTheSameRank_AnnouncesItAgain_AndStaysConsistent()
        {
            var s = NewScene();
            Type(s.Ada, "promote cy to creator");
            Assert.Equal("Cy has been promoted to creator.", s.Ada.Sink.Shown.Single());
            Assert.Equal("You have been promoted to creator.", Said(s.Cy).Single());
            Assert.True(s.Cy.Roles.Creator && !s.Cy.Roles.Admin);
        }

        // RP-30
        [Fact]
        public void TheRoleSurvivesALogoutAndLogin_TheStoredCharacterHasTheRoles()
        {
            var s = NewScene();
            Type(s.Ada, "promote bob to admin");
            Player loaded = Reload(s.Bob);
            Assert.True(loaded.Roles.Creator && loaded.Roles.Admin);
            // after a later ordinary save the roles are still stored
            s.Bob.Experience = 5;
            Type(s.Bob, "save");
            Player again = Reload(s.Bob);
            Assert.True(again.Roles.Creator && again.Roles.Admin);
            Assert.Equal(5, again.Experience);
        }

        // RP-40 (RP-F4, observation: specs/CONFIGURATION.md 4 names an admin command shutdown, but Commands/Admin/ShutdownCommand.cs is an empty file;
        // specs/ARCHITECTURE_V2.md lists it as not implemented. This test records the present behaviour and must change when the command is built.)
        [Fact]
        public void ShutdownIsNotAnInGameCommandYet_EvenForAnAdmin_AndPromoteIsTheOnlyAdminCommand()
        {
            var s = NewScene();
            Assert.Equal("Command not recognized.", RunAndRead(s.Ada, "shutdown"));
            string listing = RunAndRead(s.Ada, "commands");
            string adminPart = listing.Substring(listing.IndexOf("Admin Commands:", StringComparison.Ordinal));
            Assert.Equal("promote", adminPart.Replace("Admin Commands:", "").Trim());
        }

        // RP-31
        [Fact]
        public void APromotionIsPrivate_NobodyElseInTheRoomHearsIt()
        {
            var s = NewScene();
            Type(s.Ada, "promote bob to creator");
            Assert.Empty(s.Cy.Sink.Shown);
        }
    }
}
