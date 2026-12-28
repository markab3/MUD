using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.CoreApi;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-28 #1: the game loop and runtime state, seen the way a player and the operator see them. A real World with its real
    // GameLoop is driven from the session API (OpenSession, SubmitLine, CloseSession) with a fake clock; the persistence worker is the real
    // PersistenceWorker writing through the real RepositoryPersistWriter into in-memory snapshot repositories. No Mongo, no network.
    // Cases are listed in docs/integration-tests/game-loop-and-runtime-state.md (ids GL-nn). The unit level checks of the loop itself are in
    // GameLoopTests; this class adds the typed, multi-step flows.
    [Collection("World construction")] // World registers BSON class maps; constructing it in parallel races
    public class GameLoopRuntimeIntegrationTests : IDisposable
    {
        private class HeartbeatCountingPlayer : Player
        {
            public int Beats;
            public bool ThrowOnBeat;
            public HeartbeatCountingPlayer(World world, CommandQueue queue, IPlayerRepository repo) : base(world, queue, repo) { }
            public override void DoHeartbeat()
            {
                Beats++;
                if (ThrowOnBeat) { throw new InvalidOperationException("heartbeat failure for the test"); }
                base.DoHeartbeat();
            }
        }

        private class Fixture
        {
            public readonly FakeClock Clock = new FakeClock();
            public readonly World World;
            public readonly SyncPlayerRepo Players = new SyncPlayerRepo();
            public readonly SyncRoomRepo Rooms = new SyncRoomRepo();
            public readonly Room Hall;
            public readonly string SpoolDirectory = Path.Combine(Path.GetTempPath(), "mud-gl-spool-" + Guid.NewGuid().ToString("N"));
            public PersistenceWorker Worker;

            public Fixture()
            {
                World = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings { StartRoomKey = "t.hall", SpoolDirectory = SpoolDirectory }, Clock);
                var services = new ServiceCollection()
                    .AddSingleton<IPlayerRepository>(Players)
                    .AddSingleton<IRoomRepository>(Rooms)
                    .BuildServiceProvider();
                typeof(World).GetField("_serviceProvider", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(World, services);
                Hall = new Room(Rooms) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall.", Area = "t" };
                Rooms.Cache[Hall.Id] = Hall;
                Rooms.Stored[Hall.Id] = Hall.ToBsonDocument();
                // A new player's last save time starts at the wall clock (Entity._lastSave), so the fake clock starts there too.
                Clock.Advance(DateTime.Now - Clock.Now);
            }

            public GameLoop Loop
            {
                get { return (GameLoop)typeof(World).GetField("_loop", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World); }
            }

            public CommandQueue WorldQueue
            {
                get { return (CommandQueue)typeof(World).GetField("_commandQueue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World); }
            }

            // One game thread pass: queued items, then a tick if one is due.
            public int Pump() { return Loop.RunOnce(TimeSpan.Zero); }

            // Moves game time forward in tick sized steps, one pass per step, so every tick (and heartbeat) in between runs, as the live loop does.
            public void Run(TimeSpan span)
            {
                TimeSpan step = GameLoop.TickInterval;
                for (TimeSpan done = TimeSpan.Zero; done < span; done += step) { Clock.Advance(step); Pump(); }
            }

            // The real persistence worker over the in-memory snapshot repositories, applied by hand (deterministic).
            public void UseRealWorker()
            {
                var byCollection = new Dictionary<string, ISnapshotRepository> { { Players.CollectionName, Players }, { Rooms.CollectionName, Rooms } };
                Worker = new PersistenceWorker(new RepositoryPersistWriter(name => byCollection.TryGetValue(name, out ISnapshotRepository r) ? r : null), Clock, action => World.Post(action), null, message => { });
                Players.Sink = Worker;
                Rooms.Sink = Worker;
            }

            public T LogIn<T>(string name, FakeSink sink, Func<World, CommandQueue, IPlayerRepository, T> make, out SessionId id) where T : Player
            {
                id = World.OpenSession("test", "key-" + name, sink);
                T player = make(World, WorldQueue, Players);
                player.Id = "p." + name.ToLower();
                player.PlayerName = name;
                player.NameKey = name.ToLower();
                player.ShortDescription = name;
                player.Race = "elf";
                player.Password = "x";
                player.KnownCommands = new string[0];
                player.CurrentLocation = Hall;
                player.CurrentLocationId = Hall.Id;
                World.AttachPlayer(player, id);
                player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
                World.AddPlayer(player);
                Players.Stored[player.Id] = player.ToBsonDocument();
                Players.Live.Add(player);
                sink.Events.Clear(); sink.Sent.Clear();
                return player;
            }

            public HeartbeatCountingPlayer LogIn(string name, FakeSink sink, out SessionId id)
            {
                return LogIn(name, sink, (w, q, r) => new HeartbeatCountingPlayer(w, q, r), out id);
            }
        }

        private readonly List<Action> _cleanup = new List<Action>();

        private Fixture NewFixture()
        {
            var f = new Fixture();
            _cleanup.Add(() => { try { if (Directory.Exists(f.SpoolDirectory)) { Directory.Delete(f.SpoolDirectory, true); } } catch (Exception) { } });
            return f;
        }

        public void Dispose() { foreach (Action a in _cleanup) { a(); } }

        private static List<string> Sent(FakeSink sink) { lock (sink.Events) { return sink.Sent.ToList(); } }

        // GL-01
        [Fact]
        public void ATypedLine_IsOnlyHandledByTheGameThreadPass_NotByTheCaller()
        {
            var f = NewFixture();
            var sink = new FakeSink();
            f.LogIn("Ann", sink, out SessionId id);

            f.World.SubmitLine(id, "say hello");
            Assert.Empty(Sent(sink)); // queued by the socket side, nothing ran

            Assert.Equal(1, f.Pump());
            Assert.Contains(Sent(sink), s => s.Contains("hello"));
        }

        // GL-02
        [Fact]
        public void LinesRunInTheOrderTyped_AndADisconnectDoesNotOvertakeThem()
        {
            var f = NewFixture();
            var posted = new List<PersistRequest>();
            f.Players.Sink = new RecordingPersistSink(posted);
            var bobSink = new FakeSink();
            var ann = f.LogIn("Ann", new FakeSink(), out SessionId id);
            f.LogIn("Bob", bobSink, out SessionId bobId);
            posted.Clear();

            f.World.SubmitLine(id, "say one");
            f.World.SubmitLine(id, "say two");
            f.World.SubmitLine(id, "say three");
            f.World.CloseSession(id, SessionEndReason.ClientClosed);
            Assert.Empty(Sent(bobSink));

            f.Pump();

            // Bob heard all three, in order: the logout did not run before them (a logged out player's lines are ignored).
            List<string> heard = Sent(bobSink);
            int one = heard.FindIndex(s => s.Contains("one")), two = heard.FindIndex(s => s.Contains("two")), three = heard.FindIndex(s => s.Contains("three"));
            Assert.True(one >= 0 && one < two && two < three, "Bob heard: " + string.Join(" | ", heard));
            Assert.DoesNotContain(ann, f.World.Players);
            Assert.Single(posted);
        }

        // GL-03
        [Fact]
        public void TheHeartbeatFiresOncePerTwentyTicks_AndNotBefore()
        {
            var f = NewFixture();
            f.LogIn("Ann", new FakeSink(), out SessionId id);
            var ann = f.World.Players.OfType<HeartbeatCountingPlayer>().Single();

            f.Run(TimeSpan.FromMilliseconds(1900));
            Assert.Equal(0, ann.Beats);
            f.Run(TimeSpan.FromMilliseconds(100));
            Assert.Equal(1, ann.Beats);
            f.Run(TimeSpan.FromSeconds(8));
            Assert.Equal(5, ann.Beats); // 10 s of game time: 5 beats of 2 s
        }

        // GL-04
        [Fact]
        public void AfterALongStall_TheLoopSkipsTheMissedTicks_AndBeatsOnceAtMost()
        {
            var f = NewFixture();
            f.LogIn("Ann", new FakeSink(), out SessionId id);
            var ann = f.World.Players.OfType<HeartbeatCountingPlayer>().Single();

            f.Clock.Advance(TimeSpan.FromHours(1));
            f.Pump();
            f.Pump();
            f.Pump();

            Assert.True(ann.Beats <= 1, "a catch-up burst of " + ann.Beats + " heartbeats ran after the stall");
            Assert.True(f.Loop.TickCount <= 2, "ticks run after a one hour stall with three passes: " + f.Loop.TickCount);
        }

        // GL-05
        [Fact]
        public void ATimedSkillModifier_LastsExactlyItsBeats_AsGameTimePasses()
        {
            var f = NewFixture();
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);
            ann.AddSkillModifier("test", MUD.Core.Skills.Skill.Dodging, 5, 3);

            f.Run(TimeSpan.FromSeconds(4)); // two beats
            Assert.Single(ann.SkillModifiers);
            Assert.Equal(1, ann.SkillModifiers[0].Remaining);
            f.Run(TimeSpan.FromSeconds(2)); // the third
            Assert.Empty(ann.SkillModifiers);
        }

        // GL-06
        [Fact]
        public void TheAutosave_PostsASnapshotEveryTenMinutes_NotBefore_AndOnlyForLoggedInPlayers()
        {
            var f = NewFixture();
            var posted = new List<PersistRequest>();
            f.Players.Sink = new RecordingPersistSink(posted);
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);
            var linkdead = f.LogIn("Bob", new FakeSink(), out SessionId bobId);
            linkdead.ConnectionStatus = PlayerConnectionStatuses.Offline;
            posted.Clear();

            f.Run(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(50));
            Assert.Empty(posted);

            f.Run(TimeSpan.FromSeconds(12));
            Assert.Equal(new[] { "p.ann" }, posted.Select(r => r.Id).ToArray());
            Assert.False(posted[0].Final);
            Assert.Equal(PersistKind.SetFields, posted[0].Kind);
            Assert.Equal("player save", posted[0].Reason);
            Assert.Contains(Sent(sink), s => s.Contains("Saving..."));

            f.Run(TimeSpan.FromMinutes(5));
            Assert.Single(posted.Where(r => r.Id == "p.ann")); // not again until another ten minutes
            f.Run(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(5));
            Assert.Equal(2, posted.Count(r => r.Id == "p.ann"));
            Assert.DoesNotContain(posted, r => r.Id == "p.bob");
        }

        // GL-07
        [Fact]
        public void AutosaveThroughTheRealWorker_StoresTheChangedFieldsOfThePlayer()
        {
            var f = NewFixture();
            f.UseRealWorker();
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);

            ann.Stance = MUD.Core.Fighting.Stance.Parry;
            Assert.False(f.Players.Stored["p.ann"].Contains("stance")); // not stored yet
            f.Run(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(5));
            f.Worker.Pump();
            f.Pump(); // the completion callback comes back on the game thread

            Assert.True(f.Players.Stored["p.ann"].Contains("stance"), "stored player: " + f.Players.Stored["p.ann"]);
            Assert.Contains(Sent(sink), s => s.Contains("Saved."));
        }

        // GL-08
        [Fact]
        public void ASearchTakesThreeGameSeconds_AndCommandsTypedMeanwhileWaitInOrder()
        {
            var f = NewFixture();
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);

            f.World.SubmitLine(id, "search");
            f.Pump();
            Assert.Contains(Sent(sink), s => s.Contains("You begin your search."));
            f.World.SubmitLine(id, "say first");
            f.World.SubmitLine(id, "say second");
            f.Pump();
            Assert.Equal(2, Sent(sink).Count(s => s.Contains("Command queued.")));
            Assert.DoesNotContain(Sent(sink), s => s.Contains("first"));

            f.Run(TimeSpan.FromSeconds(3) + TimeSpan.FromMilliseconds(300));
            List<string> sent = Sent(sink);
            int finished = sent.FindIndex(s => s.Contains("You finish your search."));
            int first = sent.FindIndex(s => s.Contains("first")), second = sent.FindIndex(s => s.Contains("second"));
            Assert.True(finished >= 0, string.Join(" | ", sent));
            Assert.True(finished < first && first < second, string.Join(" | ", sent));
        }

        // GL-09
        [Fact]
        public void ACommandOrAHeartbeatThatThrows_DoesNotStopTheLoopOrOtherPlayers()
        {
            var f = NewFixture();
            var annSink = new FakeSink(); var bobSink = new FakeSink();
            var ann = f.LogIn("Ann", annSink, out SessionId annId);
            var bob = f.LogIn("Bob", bobSink, out SessionId bobId);
            ann.ThrowOnBeat = true;

            f.World.Post(() => { throw new InvalidOperationException("world event failure for the test"); });
            f.World.SubmitLine(bobId, "say still here");
            f.Pump();
            Assert.Contains(Sent(bobSink), s => s.Contains("still here"));

            f.Run(TimeSpan.FromSeconds(4));
            Assert.Equal(2, ann.Beats);
            Assert.Equal(2, bob.Beats); // Bob's beats ran although Ann's threw
        }

        // GL-10
        [Fact]
        public void TypingQuit_SaysFarewell_PostsTheFinalSnapshot_RemovesThePlayer_AndLaterLinesAreIgnored()
        {
            var f = NewFixture();
            var posted = new List<PersistRequest>();
            f.Players.Sink = new RecordingPersistSink(posted);
            var annSink = new FakeSink(); var bobSink = new FakeSink();
            var ann = f.LogIn("Ann", annSink, out SessionId annId);
            var bob = f.LogIn("Bob", bobSink, out SessionId bobId);
            posted.Clear();

            f.World.SubmitLine(annId, "quit");
            f.World.SubmitLine(annId, "say after the end");
            f.Pump();

            Assert.Contains(Sent(annSink), s => s.Contains("Thanks for playing!"));
            Assert.DoesNotContain(Sent(annSink), s => s.Contains("after the end"));
            Assert.DoesNotContain(Sent(bobSink), s => s.Contains("after the end"));
            Assert.Equal(PlayerConnectionStatuses.Offline, ann.ConnectionStatus);
            Assert.DoesNotContain(ann, f.World.Players);
            Assert.DoesNotContain(ann, f.Hall.Occupants.OfType<Player>());
            PersistRequest final = Assert.Single(posted);
            Assert.Equal("p.ann", final.Id);
            Assert.True(final.Final);
            Assert.Equal(new[] { SessionEndReason.Quit }, annSink.Ended.ToArray());
            Assert.Equal(1, annSink.Events.Count(e => e.StartsWith("close:")));
        }

        // GL-11
        [Fact]
        public void LoginIsRefusedWhileTheFinalSaveIsQueued_AndAllowedOnceTheWorkerHasWrittenIt()
        {
            var f = NewFixture();
            f.UseRealWorker();
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);
            ann.Stance = MUD.Core.Fighting.Stance.Block;

            f.World.CloseSession(id, SessionEndReason.ClientClosed);
            f.Pump();
            Assert.True(f.World.IsFinalSavePending("p.ann"));
            Assert.False(f.Players.Stored["p.ann"].Contains("stance")); // nothing written until the worker runs

            f.Worker.Pump();
            f.Pump();
            Assert.False(f.World.IsFinalSavePending("p.ann"));
            Assert.True(f.Players.Stored["p.ann"].Contains("stance"), "stored player: " + f.Players.Stored["p.ann"]);
        }

        // GL-12
        [Fact]
        public void ADisconnectedPlayer_IsLoggedOutOnTheGameThread_AndSavedOnce()
        {
            var f = NewFixture();
            var posted = new List<PersistRequest>();
            f.Players.Sink = new RecordingPersistSink(posted);
            var sink = new FakeSink();
            var ann = f.LogIn("Ann", sink, out SessionId id);
            posted.Clear();

            f.World.CloseSession(id, SessionEndReason.ClientClosed);
            f.World.CloseSession(id, SessionEndReason.ClientClosed); // the front end may report it twice
            Assert.Empty(posted); // nothing happens on the caller's thread
            f.Pump();

            Assert.Single(posted);
            Assert.True(posted[0].Final);
            Assert.DoesNotContain(ann, f.World.Players);
            Assert.Equal(0, f.World.OpenSessionCount);
        }

        // GL-13
        [Fact]
        public void WorkPostedFromAnotherThread_RunsOnTheGameThread_NotOnTheCallersThread()
        {
            var f = NewFixture();
            int caller = Thread.CurrentThread.ManagedThreadId;
            int ranOn = -1;
            var done = new ManualResetEventSlim(false);
            var poster = new Thread(() => { f.World.Post(() => { ranOn = Thread.CurrentThread.ManagedThreadId; done.Set(); }); });
            poster.Start(); poster.Join();
            Assert.False(done.IsSet); // posting never runs the work

            f.Pump();
            Assert.True(done.IsSet);
            Assert.Equal(caller, ranOn); // this test thread is the game thread here
            Assert.NotEqual(poster.ManagedThreadId, ranOn);
        }

        // GL-14
        [Fact]
        public void ShuttingDown_LogsEveryoneOut_WritesTheFinalSnapshots_AndStartReturns()
        {
            var f = NewFixture();
            var annSink = new FakeSink(); var bobSink = new FakeSink();
            var ann = f.LogIn("Ann", annSink, out SessionId annId);
            var bob = f.LogIn("Bob", bobSink, out SessionId bobId);
            ann.Stance = MUD.Core.Fighting.Stance.Parry;
            bob.Stance = MUD.Core.Fighting.Stance.Block;
            f.World.ShutdownTimeout = TimeSpan.FromSeconds(10);

            var gameThread = new Thread(() => f.World.Start()) { Name = "game (test)" };
            gameThread.Start();
            try
            {
                Assert.True(f.World.TryRunOnGameThread(() => 1, out int one) && one == 1, "the game thread did not start");
                f.World.Stop(); // asks the game thread, waits for it
                Assert.True(gameThread.Join(TimeSpan.FromSeconds(30)), "Start did not return after Stop");
            }
            finally
            {
                f.Loop.Stop();
                gameThread.Join(TimeSpan.FromSeconds(5));
            }

            Assert.True(f.Players.Stored["p.ann"].Contains("stance"), "Ann stored: " + f.Players.Stored["p.ann"]);
            Assert.True(f.Players.Stored["p.bob"].Contains("stance"), "Bob stored: " + f.Players.Stored["p.bob"]);
            Assert.Contains(Sent(annSink), s => s.Contains("The server is shutting down."));
            Assert.Contains(Sent(annSink), s => s.Contains("Thanks for playing!"));
            Assert.Equal(new[] { SessionEndReason.WorldStopping }, annSink.Ended.ToArray());
            Assert.Equal(new[] { SessionEndReason.WorldStopping }, bobSink.Ended.ToArray());
            Assert.Empty(f.World.Players);
            Assert.True(f.World.IsStopping);
            Assert.False(f.World.Post(() => { }), "work was accepted after the game stopped");
            Assert.Empty(Directory.Exists(f.SpoolDirectory) ? Directory.GetFiles(f.SpoolDirectory) : new string[0]); // all written, nothing spooled
        }

        private class RecordingPersistSink : IPersistSink
        {
            private readonly List<PersistRequest> _posted;
            public RecordingPersistSink(List<PersistRequest> posted) { _posted = posted; }
            public void Post(PersistRequest request) { _posted.Add(request); }
        }
    }
}
