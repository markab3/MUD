using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-30 #1: creator building, the in-game workflow of a creator who shapes the world by typing
    // (build, build feature, terraform link/unlink, tweak, dest, navigate, trans, cd, create; specs/ARCHITECTURE_V2.md creator tools,
    // specs/ROOM_FILES.md creator tools). The creator commands are the real classes built with their public constructors over an
    // in-memory room store (the world's discovery would build them over a Mongo that is not there); real Players in real Rooms of a real
    // World walk and look through Player.DataReceivedHandler afterwards, so every case ends with what a player sees. build also runs over
    // the real RoomRepository class (its Id guard fires before any network use). Cases are listed in
    // docs/integration-tests/creator-building.md (ids CB-nn are in the test comments). No Mongo, no network.
    [Collection("World construction")]
    public class CreatorBuildingIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class TestWorld : World
        {
            public readonly SyncRoomRepo Rooms;
            public TestWorld(IClock clock, SyncRoomRepo rooms, WorldSettings settings) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), settings, clock) { Rooms = rooms; }
            public override Room GetRoom(string roomId) { return Rooms.Get(roomId); }
        }

        private class Person : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Person(World world) : base(world, new CommandQueue(new FakeClock()), new FakePlayerRepo()) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
            public string All { get { return string.Join("\n", Heard); } }
        }

        private class Mob : NPC
        {
            public Mob(string name) : base(null) { ShortDescription = name; Handles = new List<string> { name }; Plurals = new List<string>(); }
        }

        private class Scene
        {
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public WorldSettings Settings = new WorldSettings { StartRoomKey = "t.street" };
            public TestWorld World;
            public Room Street, Hall;
            public Person Cy, Ann, Ada; // creator, plain player, admin
            public BuildCommand Build; public TerraformCommand Terraform; public TransCommand Trans; public TweakCommand Tweak;
            public DestCommand Dest; public NavigateCommand Navigate; public CDCommand Cd; public CreateCommand Create;
        }

        private Scene NewScene(IRoomRepository buildRepo = null)
        {
            var s = new Scene();
            s.World = new TestWorld(_clock, s.Rooms, s.Settings);
            s.Street = new Room(s.Rooms) { Id = "t.street", ShortDescription = "a quiet street", LongDescription = "A quiet cobbled street.", Exits = new List<Exit> { new Exit { Name = "north", DestinationId = "t.hall" } } };
            s.Hall = new Room(s.Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A fine hall.", Exits = new List<Exit> { new Exit { Name = "south", DestinationId = "t.street" } } };
            s.Rooms.Insert(s.Street); s.Rooms.Insert(s.Hall);
            s.Street.RebuildExitCommands(); s.Hall.RebuildExitCommands();
            s.Cy = Join(s, "Cy", s.Street); s.Cy.Roles.Creator = true;
            s.Ann = Join(s, "Ann", s.Street);
            s.Ada = Join(s, "Ada", s.Street); s.Ada.Roles.Creator = true; s.Ada.Roles.Admin = true;
            s.Build = new BuildCommand(buildRepo ?? s.Rooms, s.Settings);
            s.Terraform = new TerraformCommand(s.World);
            s.Trans = new TransCommand(s.World);
            s.Tweak = new TweakCommand(); s.Dest = new DestCommand(); s.Navigate = new NavigateCommand(); s.Cd = new CDCommand(); s.Create = new CreateCommand();
            Clear(s);
            return s;
        }

        private static Person Join(Scene s, string name, Room room)
        {
            var p = new Person(s.World) { Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            return p;
        }

        private static void Clear(Scene s) { foreach (var p in new[] { s.Cy, s.Ann, s.Ada }) { p.Heard.Clear(); } }

        // Runs a creator command class directly, as the command queue does after resolution.
        private static string Run(ICommand command, Person who, string line)
        {
            who.Heard.Clear();
            command.DoCommand(who, command.ParseCommand(who, (command.CommandKeywords[0] + " " + line).TrimEnd()));
            return who.All;
        }

        private static string Type(Person p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.All; }

        private static InventoryItem Item(string name)
        {
            return new InventoryItem { ShortDescription = name, Handles = new List<string> { name }, Plurals = new List<string>() };
        }

        private static BsonArray StoredExits(Scene s, string roomId) { return s.Rooms.Stored[roomId]["Exits"].AsBsonArray; }

        private static string FirstLine(string text) { return text.Split('\n')[0].TrimEnd('\r'); }

        // ---------------------------------------------------------------- who may use the creator commands

        // CB-01
        [Theory]
        [InlineData("build")]
        [InlineData("build feature list")]
        [InlineData("terraform link t.hall east")]
        [InlineData("tweak me guild x")]
        [InlineData("dest rock")]
        [InlineData("navigate t.hall")]
        [InlineData("trans cy")]
        [InlineData("cd /x")]
        [InlineData("create item")]
        public void APlainPlayerTypingACreatorCommand_IsToldItIsNotRecognized_AndNothingChanges(string line)
        {
            var s = NewScene();
            Assert.Equal("Command not recognized.", Type(s.Ann, line));
            Assert.Equal(new[] { "t.hall", "t.street" }, s.Rooms.Stored.Keys.OrderBy(k => k).ToArray());
            Assert.Single(s.Street.Exits);
            Assert.Same(s.Street, s.Ann.CurrentLocation);
        }

        // ---------------------------------------------------------------- build: a new room

        // CB-02
        [Fact]
        public void Build_MakesAStoredRoom_WithAnExitOutToTheStartRoom_AndTheCreatorCanWalkInAndOut()
        {
            var s = NewScene();
            string said = Run(s.Build, s.Cy, "");
            Assert.StartsWith("Room built! Id: ", said);
            string id = said.Substring("Room built! Id: ".Length).Trim();
            Assert.Matches("^[0-9a-f]{24}$", id);
            Assert.Equal("A small, abandoned shop", s.Rooms.Stored[id]["ShortDescription"].AsString);
            var exits = s.Rooms.Stored[id]["Exits"].AsBsonArray;
            Assert.Equal("out", exits.Single()["Name"].AsString);
            Assert.Equal("t.street", exits.Single()["DestinationId"].AsString);
            Run(s.Navigate, s.Cy, id);
            Assert.Contains("debris litters the floor", s.Cy.All);
            Type(s.Cy, "out");
            Assert.Same(s.Street, s.Cy.CurrentLocation);
        }

        // CB-03: finding CB-F1. A room the store refuses (here the real RoomRepository with no database behind it) is announced as built.
        [Fact(Skip = "Finding CB-F1: build says 'Room built!' when the room could not be saved (BuildCommand ignores the result of Room.Save)")]
        public void Build_WhenTheRoomCannotBeSaved_DoesNotSayItWasBuilt()
        {
            var real = new RoomRepository(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300&connectTimeoutMS=300"), new WorldSettings { DatabaseName = "cbint" });
            var s = NewScene(real);
            string said = Run(s.Build, s.Cy, "");
            Assert.DoesNotContain("Room built!", said);
        }

        // ---------------------------------------------------------------- build feature

        // CB-10
        [Fact]
        public void BuildFeature_AddSetRemove_IsSeenByPlayersAtOnce_AndStored()
        {
            var s = NewScene();
            Assert.Contains("added with handle 'chair'", Run(s.Build, s.Cy, "feature add oak chair"));
            Assert.Contains("updated", Run(s.Build, s.Cy, "feature set oak chair = long A sturdy chair of black oak."));
            Assert.Contains("updated", Run(s.Build, s.Cy, "feature set oak chair = handles chair seat"));
            Assert.Equal("A sturdy chair of black oak.", Type(s.Ann, "look chair").Trim());
            Assert.Equal("A sturdy chair of black oak.", Type(s.Ann, "look seat").Trim());
            var stored = s.Rooms.Stored["t.street"]["Features"].AsBsonArray;
            Assert.Single(stored);
            Assert.Equal("oak chair", stored[0]["ShortDescription"].AsString);
            Assert.Contains("removed", Run(s.Build, s.Cy, "feature remove OAK CHAIR"));
            Assert.DoesNotContain("black oak", Type(s.Ann, "look chair"));
            Assert.Empty(s.Rooms.Stored["t.street"]["Features"].AsBsonArray);
        }

        // ---------------------------------------------------------------- terraform

        // CB-20
        [Fact]
        public void TerraformLink_WithAReturnExit_JoinsTwoRoomsBothWays_AndPlayersWalkTheNewExits()
        {
            var s = NewScene();
            var cellar = new Room(s.Rooms) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A damp cellar." };
            s.Rooms.Insert(cellar);
            string said = Run(s.Terraform, s.Cy, "link t.cellar down up");
            Assert.Contains("a quiet street", said);
            Assert.Equal(2, s.Street.Exits.Count);
            Assert.Single(cellar.Exits);
            Assert.Equal(new[] { "down", "north" }, StoredExits(s, "t.street").Select(e => e["Name"].AsString).OrderBy(n => n).ToArray());
            Assert.Equal("up", StoredExits(s, "t.cellar")[0]["Name"].AsString);
            Type(s.Ann, "down");
            Assert.Same(cellar, s.Ann.CurrentLocation);
            Assert.Contains("A damp cellar.", s.Ann.All);
            Type(s.Ann, "up");
            Assert.Same(s.Street, s.Ann.CurrentLocation);
        }

        // CB-21
        [Fact]
        public void TerraformLink_Refusals_SayWhy_AndChangeNothing()
        {
            var s = NewScene();
            Assert.Equal("Room with id of t.nowhere was not found.", Run(s.Terraform, s.Cy, "link t.nowhere west"));
            Assert.Equal("The room with id of t.hall is already linked here.", FirstLine(Run(s.Terraform, s.Cy, "link t.hall west")));
            var cellar = new Room(s.Rooms) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A damp cellar." };
            s.Rooms.Insert(cellar);
            Assert.Equal("This room already has a north exit.", FirstLine(Run(s.Terraform, s.Cy, "link t.cellar north")));
            Assert.Contains("You must provide a room id and an exit name", Run(s.Terraform, s.Cy, "link t.cellar"));
            Assert.Single(s.Street.Exits);
            Assert.Empty(cellar.Exits);
        }

        // CB-22: spec ROOM_FILES: creator tools change Exits and save them; a removed exit must not come back after a reload.
        [Fact]
        public void TerraformUnlink_RemovesTheExitForPlayers()
        {
            var s = NewScene();
            Run(s.Terraform, s.Cy, "unlink north");
            Assert.Empty(s.Street.Exits);
            Assert.Equal("Command not recognized.", Type(s.Ann, "north"));
            Assert.Same(s.Street, s.Ann.CurrentLocation);
        }

        [Fact(Skip = "Finding CB-F4: terraform unlink removes the exit from the live room but never saves the room, so the stored room still has it")]
        public void TerraformUnlink_AlsoRemovesTheExitFromTheStoredRoom()
        {
            var s = NewScene();
            Run(s.Terraform, s.Cy, "unlink north");
            Assert.Empty(StoredExits(s, "t.street"));
        }

        // CB-23: unlink by the destination key, by a capital exit name, and an unknown exit.
        [Fact]
        public void TerraformUnlink_ByDestinationKeyOrCapitalName_AndAnUnknownExit()
        {
            var s = NewScene();
            Assert.Equal("Did not find an exit here for west.", Run(s.Terraform, s.Cy, "unlink west"));
            Run(s.Terraform, s.Cy, "unlink NORTH");
            Assert.Empty(s.Street.Exits);
            Run(s.Terraform, s.Cy, "link t.hall north");
            Assert.Single(s.Street.Exits);
            Run(s.Terraform, s.Cy, "unlink t.hall");
            Assert.Empty(s.Street.Exits);
        }

        // CB-24: the command is one object for the whole world; the option typed last time must not stay behind.
        [Fact(Skip = "Finding CB-F2: TerraformCommand keeps the option of the previous line in a field, so 'terraform bogus' runs the previous option again")]
        public void Terraform_AnOptionFromAnEarlierLine_DoesNotRunAgainOnALineWithNoValidOption()
        {
            var s = NewScene();
            Run(s.Terraform, s.Cy, "unlink north");
            Assert.Empty(s.Street.Exits);
            string said = Run(s.Terraform, s.Cy, "bogus");
            Assert.StartsWith("Valid terraform option not provided.", said);
        }

        // CB-25
        [Fact]
        public void Terraform_WithNoOption_ListsTheOptions_AndTheHelpNamesThem()
        {
            var s = NewScene();
            Assert.StartsWith("Valid terraform option not provided. Available options are:", Run(s.Terraform, s.Cy, ""));
            Assert.Contains("LINK", s.Terraform.HelpText);
            Assert.Contains("UNLINK", s.Terraform.HelpText);
            Assert.Single(s.Street.Exits);
        }

        // CB-26: observation. The help lists create, setshort and setlong; the code does nothing for them.
        [Theory]
        [InlineData("create")]
        [InlineData("setshort a new name")]
        [InlineData("setlong a new description")]
        public void Terraform_CreateSetshortAndSetlong_AreListedInTheHelpButDoNothing(string line)
        {
            var s = NewScene();
            Assert.Equal("", Run(s.Terraform, s.Cy, line));
            Assert.Equal("a quiet street", s.Street.ShortDescription);
            Assert.Equal("A quiet cobbled street.", s.Street.LongDescription);
        }

        // ---------------------------------------------------------------- navigate and trans

        // CB-30
        [Fact]
        public void Navigate_TakesTheCreatorToARoomByKey_AndTellsTheOthers_AndAnUnknownKeyIsBlocked()
        {
            var s = NewScene();
            Run(s.Navigate, s.Cy, "t.hall");
            Assert.Same(s.Hall, s.Cy.CurrentLocation);
            Assert.Contains("A fine hall.", s.Cy.All);
            Assert.Contains("Cy leaves.", s.Ann.All);
            Assert.Equal("The way is blocked.", Run(s.Navigate, s.Cy, "t.nowhere"));
            Assert.Same(s.Hall, s.Cy.CurrentLocation);
            Assert.Equal("You have to have somewhere to go!", Run(s.Navigate, s.Cy, ""));
        }

        // CB-31
        [Fact]
        public void Trans_BringsAPlayerToTheCreator_OrSendsThemToARoomKey_AndTheyLookAround()
        {
            var s = NewScene();
            Run(s.Navigate, s.Cy, "t.hall");
            Clear(s);
            Assert.EndsWith("Ann has been moved.", Run(s.Trans, s.Cy, "ann"));
            Assert.Same(s.Hall, s.Ann.CurrentLocation);
            Assert.Contains("You have been moved by Cy.", s.Ann.All);
            Assert.Contains("A fine hall.", s.Ann.All);
            Assert.Equal("Ann is already there.", Run(s.Trans, s.Cy, "ann"));
            Assert.EndsWith("Ann has been moved.", Run(s.Trans, s.Cy, "ann t.street"));
            Assert.Same(s.Street, s.Ann.CurrentLocation);
            Assert.Equal("There is no room with the key t.nowhere. Nobody was moved.", Run(s.Trans, s.Cy, "ann t.nowhere"));
            Assert.Same(s.Street, s.Ann.CurrentLocation);
            Assert.Equal("zed is not online. Only online players can be moved.", Run(s.Trans, s.Cy, "zed"));
        }

        // CB-32
        [Fact]
        public void Trans_OnlyMovesStrictlyLowerRoles_AndNotYourself()
        {
            var s = NewScene();
            Assert.StartsWith("You cannot move Ada", Run(s.Trans, s.Cy, "ada t.hall"));
            Assert.StartsWith("You cannot trans yourself", Run(s.Trans, s.Cy, "cy t.hall"));
            Assert.EndsWith("Cy has been moved.", Run(s.Trans, s.Ada, "cy t.hall"));
            Assert.Same(s.Hall, s.Cy.CurrentLocation);
            Assert.Same(s.Street, s.Ada.CurrentLocation);
        }

        // ---------------------------------------------------------------- tweak and dest

        // CB-40
        [Fact]
        public void TweakHere_ChangesTheRoomDescriptionPlayersSee_AndIsStored()
        {
            var s = NewScene();
            Assert.Equal("Set longdescription of room t.street to The street is now lit by lamps..", Run(s.Tweak, s.Cy, "here longdescription The street is now lit by lamps."));
            Assert.Contains("The street is now lit by lamps.", Type(s.Ann, "look"));
            Assert.Equal("The street is now lit by lamps.", s.Rooms.Stored["t.street"]["LongDescription"].AsString);
        }

        // CB-41
        [Fact]
        public void TweakAnItemInTheRoom_AndDestOfIt_AreSeenByPlayers()
        {
            var s = NewScene();
            s.Street.Items.Add(Item("rock"));
            Assert.Contains("Set shortdescription of granite rock to granite rock.", Run(s.Tweak, s.Cy, "rock shortdescription granite rock"));
            Assert.Contains("granite rock", Type(s.Ann, "look"));
            Assert.Equal("You destroy granite rock.", Run(s.Dest, s.Cy, "rock"));
            Assert.Contains("Cy destroys granite rock.", s.Ann.All);
            Assert.DoesNotContain("granite rock", Type(s.Ann, "look"));
            Assert.Empty(s.Street.Items);
        }

        // CB-42
        [Fact]
        public void Dest_OfAnNpc_RemovesItFromTheRoom_AndTheRoomIsToldItLeft()
        {
            var s = NewScene();
            var rat = new Mob("rat") { CurrentLocation = s.Street };
            s.Street.Occupants.Add(rat);
            Assert.Equal("Rat vanishes.\nYou destroy rat.", Run(s.Dest, s.Cy, "rat"));
            Assert.Contains("Rat vanishes.", s.Ann.All);
            Assert.DoesNotContain(rat, s.Street.Occupants);
        }

        // CB-43
        [Fact]
        public void TweakAndDest_Refusals()
        {
            var s = NewScene();
            Assert.Equal("Syntax: tweak <target> <property> <value>", Run(s.Tweak, s.Cy, "here"));
            Assert.Equal("You cannot find 'rock'.", Run(s.Tweak, s.Cy, "rock shortdescription x"));
            Assert.Contains("is not a basic property that can be set on", Run(s.Tweak, s.Cy, "here nosuch x"));
            Assert.Equal("Syntax: dest <target>", Run(s.Dest, s.Cy, ""));
            Assert.Equal("'me' and 'here' are not valid targets for dest.", Run(s.Dest, s.Cy, "here"));
            Assert.Equal("Players are not destroyed with dest.", Run(s.Dest, s.Cy, "ann"));
            Assert.Equal("You cannot find 'rock'.", Run(s.Dest, s.Cy, "rock"));
        }

        // ---------------------------------------------------------------- cd and create

        // CB-50
        [Fact]
        public void Cd_SetsAndShowsTheCurrentDirectory()
        {
            var s = NewScene();
            Assert.Equal("/area/one>", Run(s.Cd, s.Cy, "/area/one"));
            Assert.Equal("/area/one", Run(s.Cd, s.Cy, ""));
        }

        // CB-51: observation CB-F3 (records present behaviour; change it when the command is built or removed). `create` has no body and its
        // arguments are cast wrongly, so any use throws and the player is told there was an error.
        [Fact]
        public void Create_IsAKnownCreatorCommandThatOnlyAnswersWithAnError_AndTheEmptyCommandFilesAreNotCommands()
        {
            var s = NewScene();
            Assert.Equal("There was an error executing your command.", Type(s.Cy, "create item"));
            Assert.Equal("Command not recognized.", Type(s.Cy, "edit here"));
            Assert.Equal("Command not recognized.", Type(s.Cy, "ls"));
            Assert.Equal("Command not recognized.", Type(s.Cy, "rm rock"));
            Assert.Equal("Command not recognized.", Type(s.Cy, "proto"));
        }
    }
}
