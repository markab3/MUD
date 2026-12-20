using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using MUD.CoreApi;
using MUD.Data;
using MUD.Core.GameObjects;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Sessions
{
    /// <summary>
    /// The online players' sessions and the steps that put a player on a session or take one off: login, account creation, duplicate-login
    /// take-over, attach, retire and the final save. World holds the one instance and forwards to it (ICoreApi stays on World). The session
    /// map and the pending-final-save set are touched only on the game thread (specs/GAME_LOOP.md section 3); the callers on World run
    /// these on the game thread exactly as before. The player list itself (World.Players) stays on World.
    /// </summary>
    public sealed class PlayerSessions
    {
        private readonly World _world;
        private readonly SessionRegistry _registry;
        // Read at call time: World's provider is replaced after construction by tests.
        private readonly Func<IServiceProvider> _serviceProvider;
        private readonly WorldSettings _settings;
        private readonly Dictionary<SessionId, Player> _sessions = new Dictionary<SessionId, Player>();
        private readonly HashSet<string> _finalSavesPending = new HashSet<string>();

        public PlayerSessions(World world, SessionRegistry registry, Func<IServiceProvider> serviceProvider, WorldSettings settings)
        {
            _world = world;
            _registry = registry;
            _serviceProvider = serviceProvider;
            _settings = settings;
        }

        /// <summary>The player ids whose logout save is queued but not yet written (best effort from any thread, as DescribeUnsaved reads it).</summary>
        public IEnumerable<string> PendingFinalSaveIds { get { return _finalSavesPending; } }

        /// <summary>The player logged in on the session, if any (game thread).</summary>
        public bool TryGetPlayer(SessionId session, out Player player)
        {
            return _sessions.TryGetValue(session, out player);
        }

        /// <summary>True while the key has had too many failed logins.</summary>
        public bool IsThrottled(string remoteKey)
        {
            LoginThrottle throttle = _world.LoginThrottle;
            return throttle != null && throttle.IsBlocked(remoteKey ?? string.Empty);
        }

        /// <summary>Counts a failed login against the key, or clears its failure count after a success.</summary>
        public void RecordLoginOutcome(string remoteKey, bool success)
        {
            LoginThrottle throttle = _world.LoginThrottle;
            if (throttle == null) { return; }
            if (success) { throttle.RecordSuccess(remoteKey ?? string.Empty); }
            else { throttle.RecordFailure(remoteKey ?? string.Empty); }
        }

        /// <summary>Records that a player's final save is queued; their account cannot log in until it completes.</summary>
        public void BeginFinalSave(Player player, PersistRequest request)
        {
            string id = player.Id;
            _finalSavesPending.Add(id);
            var snapshots = _serviceProvider() != null ? _serviceProvider().GetService<IPlayerRepository>() as ISnapshotRepository : null;
            Action<bool> previous = request.OnCompleted;
            request.OnCompleted = persisted =>
            {
                if (previous != null) { previous(persisted); }
                _finalSavesPending.Remove(id);
                // The saved snapshot is now the truth; drop the stale live object so a re-login reloads it.
                if (snapshots != null) { snapshots.Evict(id); }
            };
        }

        /// <summary>True while a logout save for this player id has been queued but not yet written.</summary>
        public bool IsFinalSavePending(string playerId)
        {
            return _finalSavesPending != null && _finalSavesPending.Contains(playerId);
        }

        /// <summary>
        /// Called by Player.Quit: the session no longer maps to a player, so a later Disconnected item for it
        /// does not run the logout a second time.
        /// </summary>
        public void RetireConnection(SessionId session)
        {
            if (!session.IsEmpty && _sessions != null) { _sessions.Remove(session); }
        }

        public void AddPlayer(Player newPlayer)
        {
            if (newPlayer == null) { return; }
            if (!newPlayer.SessionId.IsEmpty) { _sessions[newPlayer.SessionId] = newPlayer; }
            _world.Players.Add(newPlayer);
            foreach (var currentPlayer in _world.Players)
            {
                currentPlayer.ReceiveMessage(String.Format("[%^Green%^{0} enters Planar Realms%^Reset%^]", newPlayer.PlayerName));
            }
            if (newPlayer.CurrentLocation != null)
            {
                newPlayer.CurrentLocation.EnterRoom(newPlayer, string.Format("{0} enters the game.", newPlayer.PlayerName));
            }
            newPlayer.DataReceivedHandler(null, "look");
        }

        public void RemovePlayer(Player player)
        {
            if (_world.Players.Remove(player))
            {
                _world.Combat.EndFightsOf(player);
                if (player.CurrentLocation != null)
                {
                    player.CurrentLocation.ExitRoom(player, string.Format("{0} leaves the game.", player.PlayerName));
                }
                foreach (var currentPlayer in _world.Players)
                {
                    currentPlayer.ReceiveMessage(String.Format("[%^Green%^{0} left Planar Realms%^Reset%^]", player.PlayerName));
                }
            }
        }

        /// <summary>
        /// Duplicate login: moves a live player to a new session (game thread). The old session is told why and
        /// closed WITHOUT Quit, and its session mapping is removed first so its later Disconnected item finds no
        /// player and cannot quit or save-and-remove it. The player stays in the world. An unknown new session id
        /// does nothing.
        /// </summary>
        public void TakeOverSession(Player player, SessionId newSession)
        {
            SessionConnection newConnection;
            if (!_registry.TryGet(newSession, out newConnection)) { return; }
            SessionId oldSession = player.SessionId;
            IFrontEndSink oldSink = player.OutputSink;
            bool replacing = oldSink != null && oldSession != newSession;
            if (replacing)
            {
                _sessions.Remove(oldSession);
                oldSink.Output(oldSession, OutputChannel.System, "You have been logged in from another location.", false);
            }
            player.ClearPromptHandler();
            AttachPlayer(player, newConnection);
            player.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            _sessions[newSession] = player;
            if (replacing)
            {
                oldSink.Close(oldSession, string.Empty, true);
                oldSink.SessionEnded(oldSession, SessionEndReason.TakenOver);
            }

            player.ReceiveMessage("Reconnecting to your existing session.");
            player.DataReceivedHandler(null, "look");
        }

        /// <summary>
        /// Attaches a player to an open session (game thread). The player's sink is the session's own sink behind the terminal conversion
        /// that used to be done in the player (the player's selected terminal is read when each message is sent).
        /// </summary>
        public bool AttachPlayer(Player player, SessionId session)
        {
            SessionConnection connection;
            if (player == null || !_registry.TryGet(session, out connection)) { return false; }
            AttachPlayer(player, connection);
            return true;
        }

        private void AttachPlayer(Player player, SessionConnection connection)
        {
            player.Attach(connection.Id, connection, connection.RemoteKey);
            connection.Player = player;
        }

        /// <summary>
        /// Logs the session in (game thread). Returns the outcome; the retired and still-saving explanations are also
        /// sent to the session's sink, as before.
        /// </summary>
        public LoginResult DoLogin(string userName, string password, SessionId session)
        {
            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password)) { return LoginResult.BadCredentials; }
            SessionConnection client;
            if (!_registry.TryGet(session, out client)) { return LoginResult.BadCredentials; }

            var foundPlayer = GetPlayerAccounts().Authenticate(userName, password);

            if (foundPlayer != null && PlayerAccounts.IsRetired(foundPlayer))
            {
                // Only reached with the right password. A retired character cannot be played (specs/WEB_EDITING.md 15).
                client.Send(PlayerAccounts.RetiredMessage);
                return LoginResult.Retired;
            }

            if (foundPlayer != null && IsFinalSavePending(foundPlayer.Id))
            {
                // The previous session's logout save is still queued; logging in now could load stale data.
                client.Send("Your previous session is still being saved, try again in a moment.");
                return LoginResult.TryAgainLater;
            }

            if (foundPlayer != null && _world.Players.Contains(foundPlayer))
            {
                // The account already has a live player: the new connection takes it over.
                TakeOverSession(foundPlayer, session);
                return LoginResult.AlreadyOnline;
            }

            if (foundPlayer != null)
            {
                AttachPlayer(foundPlayer, client);
                foundPlayer.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
                MoveToDefaultRoomIfLocationMissing(foundPlayer);
                AddPlayer(foundPlayer);
                return LoginResult.Success;
            }
            return LoginResult.BadCredentials;
        }

        // A character whose saved room no longer exists (deleted on the website while they were away) wakes up in the
        // default room. Does nothing when the room exists, or when the default room does not exist either.
        public void MoveToDefaultRoomIfLocationMissing(Player player)
        {
            if (player.CurrentLocation != null) { return; }
            string startKey = _settings != null ? _settings.StartRoomKey : null;
            if (string.IsNullOrWhiteSpace(startKey) || _world.GetRoom(startKey) == null) { return; }
            player.CurrentLocation = null;
            player.CurrentLocationId = startKey;
            player.ReceiveMessage(World.LostLocationMessage);
        }

        /// <summary>
        /// Creates a character and logs the session in as it (game thread). A name that is not allowed and a failed
        /// save are explained to the session's sink here; a taken name is only returned as NameTaken, for the front
        /// end to word.
        /// </summary>
        public LoginResult DoCreateUser(string userName, string password, SessionId session)
        {
            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password)) { return LoginResult.BadCredentials; }
            SessionConnection connectingClient;
            if (!_registry.TryGet(session, out connectingClient)) { return LoginResult.BadCredentials; }

            var accounts = GetPlayerAccounts();
            userName = PlayerAccounts.Clean(userName);

            string nameProblem = PlayerAccounts.ValidateName(userName);
            if (nameProblem != null)
            {
                connectingClient.Send(nameProblem);
                return LoginResult.BadCredentials;
            }

            if (accounts.FindByName(userName) == null)
            {
                Player newPlayer = _serviceProvider().GetService<Player>();

                newPlayer.PlayerName = userName;
                newPlayer.NameKey = PlayerAccounts.Normalize(userName);
                newPlayer.ShortDescription = userName;
                newPlayer.Password = password;
                newPlayer.Race = "human";
                newPlayer.CurrentLocationId = _settings.StartRoomKey;
                newPlayer.SelectedTerm = "Default"; // Or just do the subnegotiation to get a value for this...
                newPlayer.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
                AttachPlayer(newPlayer, connectingClient);

                // The unique index decides under concurrent creates: a duplicate-key error on save means the name is taken.
                var saved = accounts.TrySave(newPlayer);
                if (saved == PlayerSaveResult.NameTaken) { return LoginResult.NameTaken; }
                if (saved != PlayerSaveResult.Saved)
                {
                    connectingClient.Send("Unable to create your character right now. Please try again later.\r\n");
                    return LoginResult.TryAgainLater;
                }

                AddPlayer(newPlayer);
                return LoginResult.Success;
            }
            return LoginResult.NameTaken;
        }

        // Creates the unique NameKey index. Never throws:
        // a problem is logged and startup continues (without the index if it cannot be created).
        public void PreparePlayerAccounts()
        {
            GetPlayerAccounts().Initialize();
        }

        private PlayerAccounts GetPlayerAccounts()
        {
            return new PlayerAccounts(_serviceProvider().GetService<IPlayerRepository>(), Console.WriteLine);
        }
    }
}
