using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using MongoDB.Bson;
using Xunit;
using Xunit.Abstractions;

namespace MUD.Tests.RealMongo
{
    /// <summary>
    /// The telnet front end as deployed (docs/integration-tests/telnet-front-end.md, cases TF-70 to TF-73): the real telnet host process
    /// (MUD.Telnet.Host.dll, a separate process as in production) listens on a free loopback port, talks to a real core process over frontends.sock
    /// (gRPC), and the core has a real throwaway Mongo. A raw TCP peer plays like a telnet client. What is stored is read back from Mongo.
    /// Run with MUD_REALMONGO=1 dotnet test MUD.Tests --filter Category=RealMongo ; without MUD_REALMONGO=1 every test here is skipped.
    /// </summary>
    [Collection("RealMongo")]
    [Trait("Category", "RealMongo")]
    public class TelnetHostRealMongoTests
    {
        private readonly RealMongoCore _core;
        private readonly ITestOutputHelper _output;

        public TelnetHostRealMongoTests(RealMongoCore core, ITestOutputHelper output) { _core = core; _output = output; }

        private sealed class HostProcess : IDisposable
        {
            public int Port;
            private readonly Process _process;
            public readonly string LogPath;

            public HostProcess(RealMongoCore core)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                Port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                LogPath = Path.Combine(core.Work, "telnet-host.log");
                var start = new ProcessStartInfo("bash") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add($"exec dotnet MUD.Telnet.Host.dll >> \"{LogPath}\" 2>&1 < /dev/null");
                start.Environment["MUD_TELNET_BIND_ADDRESS"] = "127.0.0.1";
                start.Environment["MUD_TELNET_PORT"] = Port.ToString();
                start.Environment["MUD_RUN_DIRECTORY"] = Path.Combine(core.Work, "run");
                start.Environment["MUD_FRONTEND_TOKEN_FILE"] = Path.Combine(core.Work, "run", "token");
                start.Environment["MUD_DEPLOY_ROOT"] = Path.Combine(core.Work, "deploy");   // never the live deploy root (finding CF-F1)
                _process = Process.Start(start);
            }

            public string Log { get { try { using (var s = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var r = new StreamReader(s)) { return r.ReadToEnd(); } } catch (IOException) { return string.Empty; } } }

            // The host retries the core by itself, so a connection made before it is connected is answered later or not at all: try until the welcome comes.
            public TelnetPeer ConnectWhenReady()
            {
                DateTime end = DateTime.UtcNow.AddSeconds(40);
                while (DateTime.UtcNow < end)
                {
                    TelnetPeer peer = null;
                    try
                    {
                        peer = new TelnetPeer(Port);
                        if (peer.WaitFor("logged on.", 0, 3000)) { return peer; }
                    }
                    catch (Exception) { }
                    peer?.Dispose();
                    Thread.Sleep(300);
                }
                throw new InvalidOperationException("the telnet host never showed its welcome screen. Host log: " + Log);
            }

            public void Dispose()
            {
                try { Process.Start("kill", "-TERM " + _process.Id)?.WaitForExit(); } catch (Exception) { }
                try { if (!_process.WaitForExit(5000)) { _process.Kill(); } } catch (Exception) { }
            }
        }

        private static bool WaitFor(Func<bool> condition, int milliseconds = 8000)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end) { if (condition()) { return true; } Thread.Sleep(50); }
            return condition();
        }

        private static string Send(TelnetPeer peer, string line, string expect, int milliseconds = 8000)
        {
            int mark = peer.Mark;
            peer.Line(line);
            Assert.True(peer.WaitFor(expect, mark, milliseconds), "after '" + (line.StartsWith("connect ") || line.Contains("pass") ? "<line>" : line) + "' wanted '" + expect + "' but got: " + peer.TextSince(mark));
            return peer.TextSince(mark);
        }

        // TF-70: create a character, play, quit, come back (real telnet host, real core, real Mongo)
        [RealMongoFact]
        public void TF70_ACharacterCreatedOverTelnet_IsStoredInMongo_CanPlayAndQuit_AndLogInAgain()
        {
            _core.RestartCore(importOnStartup: true, environment: new Dictionary<string, string> { { "MUD_LOGIN_MAX_FAILURES", "3" } });
            using (var host = new HostProcess(_core))
            {
                TelnetPeer tess = host.ConnectWhenReady();
                Assert.Contains("Welcome to Planar Realms", tess.Text);
                Send(tess, "create", "Name: ");
                Send(tess, "Tess", "Password: ");
                Send(tess, "tess-secret-1", "Confirm password: ");
                string entered = Send(tess, "tess-secret-1", "Tess");   // the room shows after the entry
                _output.WriteLine(entered);
                Assert.DoesNotContain("tess-secret-1", tess.Text);
                Assert.True(WaitFor(() => _core.Player("Tess") != null), "the new character is stored in Mongo");
                BsonDocument stored = _core.Player("Tess");
                _output.WriteLine(stored.ToJson());
                Assert.Equal("Tess", stored["PlayerName"].AsString);
                Assert.True(stored.Contains("Password") && stored["Password"].AsString.Length > 0);
                Assert.Equal("Default", stored["SelectedTerm"].AsString);

                Send(tess, "say hello from telnet", "hello from telnet");
                Send(tess, "score", "Score for Tess");
                string farewell = Send(tess, "quit", "Thanks for playing!");
                _output.WriteLine("---- what the player saw ----\n" + tess.Text);
                Assert.True(tess.WaitClosed(), "the host closed the socket after the farewell");

                // A guest sees nobody, and the character comes back with the prompted login.
                TelnetPeer back = host.ConnectWhenReady();
                Send(back, "connect", "Name: ");
                Send(back, "Tess", "Password: ");
                string again = Send(back, "tess-secret-1", "Tess");
                Assert.DoesNotContain("Login failed", again);
                TelnetPeer guest = host.ConnectWhenReady();
                Assert.Contains("Tess is logged on.", guest.Text);
                Send(guest, "who", "Tess is logged on.");
                Send(back, "quit", "Thanks for playing!");
                Assert.True(back.WaitClosed());
                Assert.True(WaitFor(() => { var g = host.ConnectWhenReady(); bool none = g.WaitFor("No one is logged on.", 0, 1500); g.Dispose(); return none; }, 15000), "after the quit nobody is online");
                guest.Dispose();
            }
        }

        // TF-71: the login throttle of core, reached through the telnet host
        [RealMongoFact]
        public void TF71_FailedLoginsOverTelnet_AreThrottledByCore_AcrossConnections()
        {
            _core.RestartCore(importOnStartup: true, environment: new Dictionary<string, string> { { "MUD_LOGIN_MAX_FAILURES", "3" } });
            _core.SeedPlayer("Thr", "right-password-1", "default.hall");
            using (var host = new HostProcess(_core))
            {
                TelnetPeer peer = host.ConnectWhenReady();
                for (int i = 0; i < 3; i++) { Send(peer, "connect Thr wrong" + i, "Login failed for Thr."); }
                string refused = Send(peer, "connect Thr right-password-1", "Too many failed login attempts. Please try again later.");
                Assert.True(peer.WaitClosed());
                TelnetPeer other = host.ConnectWhenReady();
                Send(other, "connect Thr right-password-1", "Too many failed login attempts. Please try again later.");
                Assert.True(other.WaitClosed());
            }
        }

        // TF-72: the core restarts under a connected player
        [RealMongoFact]
        public void TF72_WhenCoreStops_TheConnectedPlayerIsToldToReconnect_TheHostSurvives_AndThePlayerCanLogInAgain()
        {
            _core.RestartCore(importOnStartup: true);
            _core.SeedPlayer("Rex", "right-password-1", "default.hall");
            using (var host = new HostProcess(_core))
            {
                TelnetPeer rex = host.ConnectWhenReady();
                Send(rex, "connect Rex right-password-1", "Rex");
                Send(rex, "look", "hall");
                Send(rex, "say before the restart", "before the restart");
                TelnetPeer guest = host.ConnectWhenReady();

                _core.StopCore();   // SIGTERM, a graceful stop
                Assert.True(rex.WaitFor("The world is restarting. Please reconnect in a moment.", 0, 15000), rex.Text);
                Assert.True(rex.WaitClosed(15000), "the connection is closed");
                Assert.True(guest.WaitFor("The world is restarting. Please reconnect in a moment.", 0, 15000) || guest.WaitClosed(1000), "the guest session also ended: " + guest.Text);

                _core.StartCore(importOnStartup: false);
                Assert.True(File.Exists(Path.Combine(_core.Work, "run", "frontends.sock")));
                TelnetPeer back = host.ConnectWhenReady();   // the host reconnects to the new core by itself
                string text = Send(back, "connect Rex right-password-1", "Rex");
                Assert.DoesNotContain("Login failed", text);
                Send(back, "look", "hall");
                Send(back, "quit", "Thanks for playing!");
                Assert.Contains("TELNET HOST STARTED", host.Log);
            }
        }
    }
}
