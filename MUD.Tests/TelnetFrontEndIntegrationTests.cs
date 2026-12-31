using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.CoreApi;
using MUD.Telnet;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-31 #1: the telnet front end, played over a real TCP socket. A raw TCP peer connects to the real Server on loopback, the
    // real TelnetFrontEnd gives it a session on the real World (the ICoreApi that core serves), the game loop runs on its own thread, and the players
    // are real Player objects in real Rooms with in-memory repositories. Nothing but the Mongo driver and the gRPC hop to the telnet host process is
    // replaced (the hop is covered by TelnetHostTests; the whole chain with a real core is RealMongo, which starts no telnet host).
    // Cases are listed in docs/integration-tests/telnet-front-end.md (ids TF-nn are in the test comments).
    // The peer sees exactly the bytes a player's client would: telnet negotiation (IAC ...) is kept apart from the text.
    [Collection("World construction")]
    public class TelnetFrontEndIntegrationTests : IDisposable
    {
        private const byte Iac = TelnetPeer.Iac, Dont = TelnetPeer.Dont, Do = TelnetPeer.Do, Wont = TelnetPeer.Wont, Will = TelnetPeer.Will, Sb = TelnetPeer.Sb, Se = TelnetPeer.Se;
        private const byte OptEcho = 1, OptTerminalType = 24, OptNaws = 31, OptUnknown = 99;


        private sealed class Rig : IDisposable
        {
            public World World;
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public Server Server;
            public int Port;
            public Thread GameThread;
            public volatile bool Pumping = true;
            public readonly List<TelnetPeer> Peers = new List<TelnetPeer>();
            public readonly List<string> Log = new List<string>();

            public TelnetPeer Connect()
            {
                var peer = new TelnetPeer(Port);
                lock (Peers) { Peers.Add(peer); }
                return peer;
            }

            public void Dispose()
            {
                Pumping = false;
                lock (Peers) { foreach (TelnetPeer p in Peers) { p.Dispose(); } }
                try { Server.StopAccepting(); } catch (Exception) { }
                if (GameThread != null) { GameThread.Join(3000); }
            }
        }

        private readonly List<Rig> _rigs = new List<Rig>();

        public void Dispose() { foreach (Rig rig in _rigs) { rig.Dispose(); } }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private Rig NewRig(TelnetLimits limits = null, bool throttle = false)
        {
            var rig = new Rig();
            _rigs.Add(rig);
            rig.World = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings { StartRoomKey = "t.start" }, new FakeClock());
            World world = rig.World;
            var queue = (CommandQueue)typeof(World).GetField("_commandQueue", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(world);
            var services = new ServiceCollection()
                .AddSingleton<IPlayerRepository>(rig.Players)
                .AddSingleton<IRoomRepository>(rig.Rooms)
                .AddTransient<Player>(sp => new Player(world, queue, rig.Players))
                .BuildServiceProvider();
            typeof(World).GetField("_serviceProvider", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(world, services);
            if (throttle) { world.LoginThrottle = new LoginThrottle(3, TimeSpan.FromMinutes(5)); }

            var room = new Room(rig.Rooms) { Id = "t.start", ShortDescription = "the start", LongDescription = "A quiet start room.", Area = "t" };
            rig.Rooms.Cache[room.Id] = room;
            rig.Rooms.Stored[room.Id] = room.ToBsonDocument();

            AddStoredPlayer(rig, "Ann", "secret");
            AddStoredPlayer(rig, "Bob", "hunter22");

            var loop = (GameLoop)typeof(World).GetField("_loop", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(world);
            rig.GameThread = new Thread(() => { while (rig.Pumping) { loop.RunOnce(TimeSpan.FromMilliseconds(5)); } }) { IsBackground = true };
            rig.GameThread.Start();

            rig.Port = FreePort();
            rig.Server = new Server(IPAddress.Loopback, rig.Port, limits);
            new TelnetFrontEnd(world, MUD.Telnet.Host.Program.WelcomeMessage, rig.Log.Add).Attach(rig.Server);
            new Thread(rig.Server.Start) { IsBackground = true }.Start();
            return rig;
        }

        private static void AddStoredPlayer(Rig rig, string name, string password)
        {
            var p = new Player(rig.World, (CommandQueue)typeof(World).GetField("_commandQueue", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(rig.World), rig.Players)
            {
                Id = "p." + name.ToLower(), PlayerName = name, NameKey = name.ToLower(), Password = password, ShortDescription = name, Race = "human",
                CurrentLocationId = "t.start", KnownCommands = new string[0], SelectedTerm = "Default"
            };
            rig.Players.Stored[p.Id] = p.ToBsonDocument();
            rig.Players.Live.Add(p);
        }

        private static TelnetPeer LogIn(Rig rig, string name, string password)
        {
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("is logged on.") || peer.WaitFor("are logged on.") || peer.WaitFor("No one is logged on."), "no welcome: " + peer.Text);
            int mark = peer.Mark;
            peer.Line("connect " + name + " " + password);
            Assert.True(peer.WaitFor("A quiet start room.", mark), "not logged in or no room shown: " + peer.TextSince(mark));
            WaitUntil(() => rig.World.Players.Any(p => p.PlayerName == name));
            return peer;
        }

        private static bool WaitUntil(Func<bool> condition, int milliseconds = 6000)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end) { try { if (condition()) { return true; } } catch (InvalidOperationException) { } Thread.Sleep(15); }
            return condition();
        }

        private static bool Online(Rig rig, string name)
        {
            try { return rig.World.Players.ToList().Any(p => p.PlayerName == name); } catch (InvalidOperationException) { return false; }
        }

        // ---- the connection and the pre-login screen ----

        // TF-01
        [Fact]
        public void Connecting_ShowsTheWelcomeScreen_ThenWhoIsOnline()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."), peer.Text);
            Assert.Contains("Welcome to Planar Realms 0.2", peer.Text);
            Assert.Contains("Use 'connect' to log in to an existing player.", peer.Text);
            Assert.Contains("Use 'quit' to disconnect.", peer.Text);
            Assert.True(peer.Text.IndexOf("Welcome to Planar Realms") < peer.Text.IndexOf("No one is logged on."), "the who line comes after the banner");
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1), "the connection has a core session");
            Assert.Empty(rig.World.Players);
        }

        // TF-02
        [Fact]
        public void Who_BeforeLogin_ListsThePlayersOnline_AndTheConnectScreenSaysTheSame()
        {
            Rig rig = NewRig();
            LogIn(rig, "Ann", "secret");
            TelnetPeer guest = rig.Connect();
            Assert.True(guest.WaitFor("Ann is logged on."), guest.Text);
            LogIn(rig, "Bob", "hunter22");
            int mark = guest.Mark;
            guest.Line("who");
            Assert.True(guest.WaitFor("Ann and Bob are logged on.", mark) || guest.WaitFor("Bob and Ann are logged on.", mark), guest.TextSince(mark));
        }

        // TF-03
        [Fact]
        public void AnUnknownLineBeforeLogin_IsAnsweredWithTheWholeLine_AndTheConnectionStaysOpen()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("dance wildly");
            Assert.True(peer.WaitFor("Command dance wildly was not recognized.", mark), peer.TextSince(mark));
            peer.Line("who");
            Assert.True(peer.WaitFor("No one is logged on.", mark));
            Assert.False(peer.Closed);
        }

        // TF-04
        [Fact]
        public void QuitBeforeLogin_ClosesTheConnection_AndTheSessionIsReleased()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1));
            peer.Line("quit");
            Assert.True(peer.WaitClosed(), "the server closed the connection");
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 0), "the core session was closed too");
        }

        // ---- login ----

        // TF-10
        [Fact]
        public void PromptedLogin_AsksNameThenPassword_HidesThePasswordEcho_AndPutsThePlayerInTheRoom()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("connect");
            Assert.True(peer.WaitFor("Name: ", mark), peer.TextSince(mark));
            peer.Line("Ann");
            Assert.True(peer.WaitFor("Password: ", mark), peer.TextSince(mark));
            Assert.Contains(new byte[] { Iac, Will, OptEcho }, peer.Negotiation, new BytesComparer()); // the server announces it will echo (so the client stops echoing)
            peer.Line("secret");
            Assert.True(peer.WaitFor("A quiet start room.", mark), peer.TextSince(mark));
            Assert.Contains(new byte[] { Iac, Wont, OptEcho }, peer.Negotiation, new BytesComparer()); // and gives echo back after the password
            Assert.DoesNotContain("secret", peer.Text);
            Assert.True(WaitUntil(() => Online(rig, "Ann")));
            Assert.Equal(1, rig.World.Players.Count());
        }

        // TF-11
        [Fact]
        public void LegacyOneLineLogin_WorksButWarnsThatThePasswordWasVisible()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("connect Ann secret");
            Assert.True(peer.WaitFor(LoginSession.LegacyNotice, mark), peer.TextSince(mark));
            Assert.True(peer.WaitFor("A quiet start room.", mark), peer.TextSince(mark));
            Assert.True(WaitUntil(() => Online(rig, "Ann")));
        }

        // TF-12
        [Fact]
        public void AWrongPasswordOrUnknownName_SaysLoginFailed_AndTheSameConnectionCanTryAgain()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("connect Ann wrong");
            Assert.True(peer.WaitFor("Login failed for Ann.", mark), peer.TextSince(mark));
            peer.Line("connect Nobody secret");
            Assert.True(peer.WaitFor("Login failed for Nobody.", mark), peer.TextSince(mark));
            Assert.Empty(rig.World.Players);
            Assert.False(peer.Closed);
            peer.Line("connect Ann secret");
            Assert.True(peer.WaitFor("A quiet start room.", mark), peer.TextSince(mark));
            Assert.True(WaitUntil(() => Online(rig, "Ann")));
        }

        // TF-13
        [Fact]
        public void AnEmptyNameAtThePrompt_Cancels()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("connect");
            Assert.True(peer.WaitFor("Name: ", mark));
            peer.Line("");
            Assert.True(peer.WaitFor("Cancelled.", mark), peer.TextSince(mark));
            peer.Line("who");
            Assert.True(peer.WaitFor("No one is logged on.", mark), "back at the pre-login commands");
        }

        // TF-14
        [Fact]
        public void TooManyFailedLogins_ThrottlesTheAddress_EvenForTheRightPassword_OnANewConnectionToo()
        {
            Rig rig = NewRig(throttle: true); // 3 failures, blocked 5 minutes (core's throttle, shared by every front end)
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            for (int i = 0; i < 3; i++)
            {
                peer.Line("connect Ann wrong" + i);
                Assert.True(WaitUntil(() => peer.TextSince(mark).Split(new[] { "Login failed for Ann." }, StringSplitOptions.None).Length > i + 1), "failure " + i + ": " + peer.TextSince(mark));
            }
            peer.Line("connect Ann secret");
            Assert.True(peer.WaitFor("Too many failed login attempts. Please try again later.", mark), peer.TextSince(mark));
            Assert.True(peer.WaitClosed(), "the throttled connection is closed");
            Assert.False(Online(rig, "Ann"), "the right password did not get in while throttled");

            TelnetPeer again = rig.Connect();
            Assert.True(again.WaitFor("No one is logged on."));
            again.Line("connect Ann secret");
            Assert.True(again.WaitFor("Too many failed login attempts. Please try again later."), again.Text);
            Assert.False(Online(rig, "Ann"));
        }

        // TF-15
        [Fact]
        public void ASuccessfulLogin_ClearsTheFailureCount()
        {
            Rig rig = NewRig(throttle: true);
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("connect Ann bad1"); peer.Line("connect Ann bad2");
            Assert.True(WaitUntil(() => peer.TextSince(mark).Split(new[] { "Login failed for Ann." }, StringSplitOptions.None).Length > 2));
            peer.Line("connect Ann secret");
            Assert.True(peer.WaitFor("A quiet start room.", mark), peer.TextSince(mark));
            Assert.False(rig.World.IsThrottled("127.0.0.1"));
            TelnetPeer other = rig.Connect();
            Assert.True(other.WaitFor("is logged on."));
            other.Line("connect Bob bad1"); other.Line("connect Bob bad2");
            Assert.True(other.WaitFor("Login failed for Bob."));
            other.Line("connect Bob hunter22");
            Assert.True(other.WaitFor("A quiet start room."), "two more failures after the success are still below the limit: " + other.Text);
        }

        // ---- create ----

        // TF-20
        [Fact]
        public void PromptedCreate_AsksNamePasswordAndConfirmation_StoresTheCharacter_AndPlacesItInTheStartRoom()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("create");
            Assert.True(peer.WaitFor("Name: ", mark));
            peer.Line("Cyrus");
            Assert.True(peer.WaitFor("Password: ", mark));
            peer.Line("longpass1");
            Assert.True(peer.WaitFor("Confirm password: ", mark), peer.TextSince(mark));
            peer.Line("longpass1");
            Assert.True(peer.WaitFor("Cyrus enters", mark), peer.TextSince(mark));
            Assert.True(peer.WaitFor("A quiet start room.", mark, 2000), "a new character is shown the room it starts in; the whole answer was: " + peer.TextSince(mark));
            Assert.True(WaitUntil(() => Online(rig, "Cyrus")));
            Player cyrus = rig.World.Players.First(p => p.PlayerName == "Cyrus");
            Assert.Equal("t.start", cyrus.CurrentLocationId);
            Assert.True(rig.Players.Stored.Values.Any(d => d["NameKey"].AsString == "cyrus" && d["Password"].AsString == "longpass1"), "the new character is in the store");
            Assert.DoesNotContain("longpass1", peer.Text);
            TelnetPeer guest = rig.Connect();
            Assert.True(guest.WaitFor("Cyrus is logged on.") || guest.WaitFor("are logged on."), guest.Text);
        }

        // TF-21
        [Fact]
        public void Create_WithMismatchedConfirmation_TakenNameOrBadName_CreatesNothing()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.Line("create"); peer.Line("Dora"); peer.Line("longpass1"); peer.Line("different1");
            Assert.True(peer.WaitFor("The passwords did not match. Type 'create' to try again.", mark), peer.TextSince(mark));
            Assert.False(rig.Players.Stored.Values.Any(d => d["NameKey"].AsString == "dora"));

            mark = peer.Mark;
            peer.Line("create ann whatever1");
            Assert.True(peer.WaitFor("There is already someone by the name of ann.", mark), peer.TextSince(mark));
            Assert.Equal(2, rig.Players.Stored.Count);

            mark = peer.Mark;
            peer.Line("create Zed4 whatever1");
            Assert.True(peer.WaitFor("Names may only contain the letters A-Z (no digits, spaces or symbols).", mark), peer.TextSince(mark));
            peer.Line("create Ed whatever1");
            Assert.True(peer.WaitFor("Names must be 3 to 16 letters long.", mark), peer.TextSince(mark));
            peer.Line("create Admin whatever1");
            Assert.True(peer.WaitFor("The name Admin is reserved. Please choose another.", mark), peer.TextSince(mark));
            Assert.Equal(2, rig.Players.Stored.Count);
            Assert.Empty(rig.World.Players);
            Assert.False(peer.Closed);
        }

        // ---- playing ----

        // TF-30
        [Fact]
        public void TypedLinesAfterLogin_GoToTheGame_AndWhatOthersSayReachesTheOtherSocket()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer bob = LogIn(rig, "Bob", "hunter22");
            int annMark = ann.Mark, bobMark = bob.Mark;
            ann.Line("say hello there");
            Assert.True(bob.WaitFor("Ann says: hello there", bobMark), bob.TextSince(bobMark));
            Assert.True(ann.WaitFor("hello there", annMark), ann.TextSince(annMark));
            Assert.DoesNotContain("Ann says", ann.TextSince(annMark)); // the speaker gets her own wording
            bobMark = bob.Mark;
            ann.Line("who");
            Assert.True(ann.WaitFor("Ann", annMark));
            Assert.DoesNotContain("Command who was not recognized.", ann.TextSince(annMark)); // `who` is now a game command, not the pre-login reply
            Assert.DoesNotContain("hello", bob.TextSince(bobMark));
        }

        // TF-31
        [Fact]
        public void Quit_SaysThanksForPlaying_ClosesTheSocket_AndTheOthersAreTold()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer bob = LogIn(rig, "Bob", "hunter22");
            int bobMark = bob.Mark, annMark = ann.Mark;
            ann.Line("quit");
            Assert.True(ann.WaitFor("Thanks for playing!", annMark), ann.TextSince(annMark));
            Assert.True(ann.WaitClosed(), "the socket is closed after the farewell");
            Assert.True(bob.WaitFor("Ann leaves the game.", bobMark), bob.TextSince(bobMark));
            Assert.True(WaitUntil(() => !Online(rig, "Ann")));
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1), "only Bob's session is left");
        }

        // TF-32
        [Fact]
        public void ClosingTheSocketWithoutQuit_LogsThePlayerOut_AndTheOthersAreTold()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer bob = LogIn(rig, "Bob", "hunter22");
            int bobMark = bob.Mark;
            ann.Dispose();
            Assert.True(bob.WaitFor("Ann leaves the game.", bobMark), bob.TextSince(bobMark));
            Assert.True(WaitUntil(() => !Online(rig, "Ann")));
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1));
            TelnetPeer again = LogIn(rig, "Ann", "secret"); // and the character can come back
            Assert.True(Online(rig, "Ann"));
        }

        // TF-33
        [Fact]
        public void LoggingInASecondTime_TakesTheCharacterOver_TheOldConnectionIsToldAndClosed()
        {
            Rig rig = NewRig();
            TelnetPeer first = LogIn(rig, "Ann", "secret");
            TelnetPeer second = rig.Connect();
            Assert.True(second.WaitFor("Ann is logged on."), second.Text);
            int mark = second.Mark, firstMark = first.Mark;
            second.Line("connect Ann secret");
            Assert.True(second.WaitFor("Reconnecting to your existing session.", mark), second.TextSince(mark));
            Assert.True(second.WaitFor("A quiet start room.", mark), "the take-over shows the room: " + second.TextSince(mark));
            Assert.True(first.WaitFor("You have been logged in from another location.", firstMark), first.TextSince(firstMark));
            Assert.True(first.WaitClosed(), "the old connection is closed");
            Assert.Single(rig.World.Players.Where(p => p.PlayerName == "Ann"));
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1));
            int after = second.Mark;
            second.Line("say still me");
            Assert.True(second.WaitFor("still me", after), "the new connection plays the character");
        }

        // TF-34
        [Fact]
        public void TheTermCommand_SwitchesTheColourCodesOnTheWire()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            int mark = ann.Mark;
            ann.Line("save");
            Assert.True(ann.WaitFor("Saving...", mark), ann.TextSince(mark));
            Assert.DoesNotContain("\u001b[", ann.TextSince(mark)); // a new character's terminal is Default: no escape codes
            Assert.DoesNotContain("%^", ann.TextSince(mark));

            mark = ann.Mark;
            ann.Line("term ansi");
            Assert.True(ann.WaitFor("Terminal type set to ansi.", mark), ann.TextSince(mark));
            mark = ann.Mark;
            ann.Line("save");
            Assert.True(ann.WaitFor("Saving...", mark), ann.TextSince(mark));
            Assert.Contains("\u001b[", ann.TextSince(mark)); // bold yellow
            Assert.DoesNotContain("%^", ann.TextSince(mark));

            mark = ann.Mark;
            ann.Line("term default");
            Assert.True(ann.WaitFor("Terminal type set to default.", mark), ann.TextSince(mark));
            mark = ann.Mark;
            ann.Line("save");
            Assert.True(ann.WaitFor("Saving...", mark));
            Assert.DoesNotContain("\u001b[", ann.TextSince(mark));
        }

        // TF-35
        [Fact]
        public void ChangingThePassword_TurnsTheEchoOffAtEachPrompt_AndBackOn()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            int mark = ann.Mark;
            int negotiations = ann.Negotiation.Length;
            ann.Line("chpwd");
            Assert.True(ann.WaitFor("Current password: ", mark), ann.TextSince(mark));
            ann.Line("secret");
            Assert.True(ann.WaitFor("New password: ", mark), ann.TextSince(mark));
            ann.Line("newsecret1");
            Assert.True(ann.WaitFor("Confirm new password: ", mark), ann.TextSince(mark));
            ann.Line("newsecret1");
            Assert.True(ann.WaitFor("Your password has been changed.", mark), ann.TextSince(mark));
            Assert.DoesNotContain("newsecret1", ann.Text);
            Assert.DoesNotContain("secret", ann.TextSince(mark).Replace("Current password: ", "").Replace("New password: ", "").Replace("Confirm new password: ", "").Replace("newsecret1", ""));
            byte[][] since = ann.Negotiation.Skip(negotiations).ToArray();
            Assert.True(since.Count(n => n.SequenceEqual(new[] { Iac, Will, OptEcho })) >= 1, "echo turned off for the prompts");
            Assert.True(since.Last(n => n.Length == 3 && n[2] == OptEcho).SequenceEqual(new[] { Iac, Wont, OptEcho }), "and the last word is echo back on");
            ann.Dispose();
            Assert.True(WaitUntil(() => !Online(rig, "Ann")));
            TelnetPeer back = rig.Connect();
            Assert.True(back.WaitFor("is logged on.") || back.WaitFor("No one is logged on."));
            back.Line("connect Ann secret");
            Assert.True(back.WaitFor("Login failed for Ann."), "the old password no longer works: " + back.Text);
            back.Line("connect Ann newsecret1");
            Assert.True(back.WaitFor("A quiet start room."), back.Text);
        }

        // ---- the connection limits, on the wire ----

        // TF-40
        [Fact]
        public void AnOverlongLine_IsRefusedWithAMessage_AndTheConnectionClosed_BeforeTheGameSeesIt()
        {
            Rig rig = NewRig(new TelnetLimits { MaxLineLength = 50 });
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer bob = LogIn(rig, "Bob", "hunter22");
            int bobMark = bob.Mark, mark = ann.Mark;
            ann.Line("say " + new string('x', 70));
            Assert.True(ann.WaitFor("Input line too long (maximum 50 bytes). Goodbye.", mark), ann.TextSince(mark));
            Assert.True(ann.WaitClosed());
            Assert.DoesNotContain("xxxxx", bob.TextSince(bobMark));
            Assert.True(WaitUntil(() => !Online(rig, "Ann")), "the cut-off player is logged out");
        }

        // TF-41
        [Fact]
        public void ALineExactlyAtTheLimit_IsAccepted()
        {
            Rig rig = NewRig(new TelnetLimits { MaxLineLength = 50 });
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            int mark = ann.Mark;
            ann.Line("say " + new string('y', 46));
            Assert.True(ann.WaitFor(new string('y', 46), mark), ann.TextSince(mark));
            Assert.False(ann.Closed);
        }

        // TF-42
        [Fact]
        public void TooManyLinesInTheWindow_DisconnectsTheClient()
        {
            Rig rig = NewRig(new TelnetLimits { RateLimitLines = 5, RateLimitWindow = TimeSpan.FromSeconds(30) });
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            for (int i = 0; i < 8; i++) { try { peer.Line("who"); } catch (Exception) { break; } }
            Assert.True(peer.WaitFor("You are sending commands too quickly. Goodbye.", mark), peer.TextSince(mark));
            Assert.True(peer.WaitClosed());
        }

        // TF-43
        [Fact]
        public void TheConnectionCapPerAddress_RefusesTheNextOne_AndAClosedConnectionFreesASlot()
        {
            Rig rig = NewRig(new TelnetLimits { MaxConnectionsPerIp = 2 });
            TelnetPeer a = rig.Connect(); Assert.True(a.WaitFor("No one is logged on."));
            TelnetPeer b = rig.Connect(); Assert.True(b.WaitFor("No one is logged on."));
            TelnetPeer c = rig.Connect();
            Assert.True(c.WaitFor("Too many connections. Please try again later."), c.Text);
            Assert.True(c.WaitClosed());
            Assert.DoesNotContain("Welcome to Planar Realms", c.Text);
            Assert.Equal(2, rig.World.OpenSessionCount);
            a.Line("quit");
            Assert.True(a.WaitClosed());
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 1));
            TelnetPeer d = rig.Connect();
            Assert.True(d.WaitFor("No one is logged on."), "a freed slot can be used again: " + d.Text);
        }

        // TF-44
        [Fact]
        public void TheTotalConnectionCap_RefusesTheNextOne()
        {
            Rig rig = NewRig(new TelnetLimits { MaxTotalConnections = 2, MaxConnectionsPerIp = 5 });
            TelnetPeer a = rig.Connect(); Assert.True(a.WaitFor("No one is logged on."));
            TelnetPeer b = rig.Connect(); Assert.True(b.WaitFor("No one is logged on."));
            TelnetPeer c = rig.Connect();
            Assert.True(c.WaitFor("Too many connections. Please try again later."), c.Text);
            Assert.True(c.WaitClosed());
        }

        // TF-45
        [Fact]
        public void AnIdleConnection_IsCutOffWithAMessage_ButAnActiveOneIsNot()
        {
            var limits = new TelnetLimits { IdleTimeoutPreLogin = TimeSpan.FromSeconds(1), IdleTimeoutLoggedIn = TimeSpan.FromSeconds(1) };
            Rig rig = NewRig(limits);
            TelnetPeer idleGuest = rig.Connect();
            TelnetPeer idleAnn = LogIn(rig, "Ann", "secret");
            TelnetPeer busyBob = LogIn(rig, "Bob", "hunter22");
            DateTime end = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < end && !(idleGuest.Closed && idleAnn.Closed)) { busyBob.Line("score"); Thread.Sleep(300); }
            Assert.True(idleGuest.WaitClosed(1000), "the idle guest was cut off");
            Assert.Contains("You have been idle for too long. Goodbye.", idleGuest.Text);
            Assert.True(idleAnn.WaitClosed(1000), "the idle player was cut off");
            Assert.Contains("You have been idle for too long. Goodbye.", idleAnn.Text);
            Assert.False(busyBob.Closed, "a player who keeps typing stays");
            Assert.True(WaitUntil(() => !Online(rig, "Ann")), "the idle player is logged out of the game");
            Assert.True(Online(rig, "Bob"));
        }

        // ---- the telnet protocol, on the wire ----

        // TF-50
        [Fact]
        public void UnsupportedOptions_AreRefusedOnce_AndNegotiationBytesNeverShowAsText()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            peer.SendRaw(Iac, Do, OptNaws);
            Assert.True(WaitUntil(() => peer.Negotiation.Any(n => n.SequenceEqual(new[] { Iac, Wont, OptNaws }))), "DO NAWS is answered with WONT NAWS");
            peer.SendRaw(Iac, Do, OptNaws);
            peer.SendRaw(Iac, Will, OptUnknown);
            Assert.True(WaitUntil(() => peer.Negotiation.Any(n => n.SequenceEqual(new[] { Iac, Dont, OptUnknown }))), "WILL <unknown> is answered with DONT");
            peer.SendRaw(Iac, Wont, OptUnknown); peer.SendRaw(Iac, Dont, OptNaws);
            int mark = peer.Mark;
            peer.Line("who");
            Assert.True(peer.WaitFor("No one is logged on.", mark));
            Assert.Equal(1, peer.Negotiation.Count(n => n.SequenceEqual(new[] { Iac, Wont, OptNaws })));
            Assert.Equal(1, peer.Negotiation.Count(n => n.SequenceEqual(new[] { Iac, Dont, OptUnknown })));
            Assert.Equal(2, peer.Negotiation.Length); // WONT and DONT from the peer got no answer
            int leak = peer.Text.IndexOf('\u001f');
            Assert.True(leak < 0, "the option byte (31) leaked into the text at " + leak + ": " + (leak < 0 ? "" : BitConverter.ToString(Encoding.ASCII.GetBytes(peer.Text.Substring(Math.Max(0, leak - 6), Math.Min(14, peer.Text.Length - Math.Max(0, leak - 6)))))));
        }

        // TF-51
        [Fact]
        public void WillTerminalType_IsAnsweredWithATerminalTypeRequest()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            peer.SendRaw(Iac, Will, OptTerminalType);
            Assert.True(WaitUntil(() => peer.Negotiation.Any(n => n.SequenceEqual(new byte[] { Iac, Sb, OptTerminalType, 1, Iac, Se }))), string.Join(" | ", peer.Negotiation.Select(n => BitConverter.ToString(n))));
        }

        // TF-52
        [Fact]
        public void EveryLineEnding_EndsALine_AndTheEnginesReplyKeepsTheClientsStyle()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            foreach (string ending in new[] { "\r\n", "\n", "\r", "\r\0" })
            {
                int mark = peer.Mark;
                peer.SendText("who" + ending);
                Assert.True(peer.WaitFor("No one is logged on.", mark), "ending " + BitConverter.ToString(Encoding.ASCII.GetBytes(ending)));
            }
            Assert.Equal(1, peer.Text.Split(new[] { "Command " }, StringSplitOptions.None).Length); // no stray empty lines were taken as commands
            int m = peer.Mark;
            peer.SendRaw(Encoding.ASCII.GetBytes("who\r").Concat(new byte[] { 0 }).ToArray());
            Assert.True(peer.WaitFor("No one is logged on.", m));
        }

        // TF-53
        [Fact]
        public void ControlCharactersAndEscapedFFBytes_AreHandledInTheLine()
        {
            Rig rig = NewRig();
            TelnetPeer peer = rig.Connect();
            Assert.True(peer.WaitFor("No one is logged on."));
            int mark = peer.Mark;
            peer.SendRaw(Encoding.ASCII.GetBytes("wh").Concat(new byte[] { 1 }).Concat(Encoding.ASCII.GetBytes("o\r\n")).ToArray());
            Assert.True(peer.WaitFor("No one is logged on.", mark), "a control character inside the line is dropped: " + peer.TextSince(mark));
            mark = peer.Mark;
            peer.SendRaw(Encoding.ASCII.GetBytes("x").Concat(new byte[] { Iac, Iac }).Concat(Encoding.ASCII.GetBytes("y\r\n")).ToArray());
            Assert.True(peer.WaitFor("Command x", mark) && peer.WaitFor("y was not recognized.", mark), peer.TextSince(mark)); // IAC IAC is a literal 0xFF byte in the text
            Assert.False(peer.Closed);
        }

        // ---- the server going down ----

        // TF-60
        [Fact]
        public void StoppingTheServer_TellsEveryConnection_ClosesThem_AndLogsThePlayersOut()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer guest = rig.Connect();
            Assert.True(guest.WaitFor("is logged on."));
            rig.Server.Stop();
            Assert.True(ann.WaitFor("The server is shutting down and your connection will now be closed."), ann.Text);
            Assert.True(guest.WaitFor("The server is shutting down and your connection will now be closed."), guest.Text);
            Assert.True(ann.WaitClosed()); Assert.True(guest.WaitClosed());
            Assert.True(WaitUntil(() => !Online(rig, "Ann")), "the connection closing logged the player out");
            Assert.True(WaitUntil(() => rig.World.OpenSessionCount == 0));
            TelnetPeer late;
            try { late = new TelnetPeer(rig.Port); Assert.True(late.WaitClosed(2000) || !late.Text.Contains("Welcome"), "no new welcome after the stop"); }
            catch (Exception) { /* connection refused is also a correct answer */ }
        }

        // TF-61
        [Fact]
        public void WhenTheWorldStops_ThePlayerIsToldAndTheSocketClosed()
        {
            Rig rig = NewRig();
            TelnetPeer ann = LogIn(rig, "Ann", "secret");
            TelnetPeer guest = rig.Connect();
            Assert.True(guest.WaitFor("is logged on."));
            rig.World.Stop();
            Assert.True(ann.WaitFor("The server is shutting down."), ann.Text);
            Assert.True(ann.WaitFor("Thanks for playing!"), ann.Text);
            Assert.True(ann.WaitClosed());
            Assert.True(rig.World.OpenSessionCount <= 1);
        }

        private sealed class BytesComparer : IEqualityComparer<byte[]>
        {
            public bool Equals(byte[] x, byte[] y) { return x.SequenceEqual(y); }
            public int GetHashCode(byte[] obj) { return obj.Length; }
        }
    }
}
