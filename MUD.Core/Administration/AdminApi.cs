using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.Generation.Terrains;
using MUD.Core.Modules;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Skills;
using MUD.Data;

namespace MUD.Core.Administration
{
    /// <summary>Why an Admin call was refused before it did anything. The gRPC layer maps these to status codes.</summary>
    public enum AdminFailure
    {
        /// <summary>The token is empty, unknown or revoked, or its player is gone or retired.</summary>
        Unauthenticated,
        /// <summary>The token is good but the player's current role is too low for the call.</summary>
        Forbidden,
        /// <summary>The game thread did not run the call (the game is stopping, the queue is full, or it took too long).</summary>
        Unavailable
    }

    public sealed class AdminCallException : Exception
    {
        public AdminCallException(AdminFailure failure, string message) : base(message)
        {
            Failure = failure;
        }

        public AdminFailure Failure { get; private set; }
    }

    /// <summary>
    /// The Admin service logic of card P6-1 (owner decisions D27, D30, D31, D34). The web front end calls it through gRPC on frontends.sock
    /// instead of reading and writing the database itself.
    ///
    /// Sessions: WebAuthenticate checks the password, the retirement flag and the shared login throttle, and returns an opaque token. Every
    /// other call names the token. Core re-reads the player's CURRENT role on every call, so a demotion or a retirement takes effect at once;
    /// a retirement or a lowered role also revokes the player's sessions (D31). The session table is in memory and is lost on a restart.
    ///
    /// World change: everything that changes live game objects runs on the single game thread (World.TryRunOnGameThread), including the
    /// token check of that call. Listings read stored documents on the calling thread. Edits are last-write-wins (D30: no revision number)
    /// and audited per field, audit first: if the audit rows cannot be written the edit is refused (specs/WEB_EDITING.md section 15).
    /// Passwords are never logged, audited or returned.
    /// </summary>
    public sealed partial class AdminApi
    {
        public const int DefaultPageSize = 25;
        public const int MaxPageSize = 200;

        private sealed class Actor
        {
            public AdminSession Session;
            public Player Player;
            public AdminRole Role;
        }

        private sealed class Outcome<T>
        {
            public AdminFailure? Failure;
            public string Detail;
            public T Value;
        }

        private readonly IAdminHost _host;
        // The keywords of the commands of the category Learned (what a player's list of known commands may hold).
        private readonly Func<IEnumerable<string>> _learnedCommands;
        // Every command the game has (the world's AllCommands, module commands included once they are registered there); what ListCommands lists.
        private readonly Func<IEnumerable<MUD.Core.Commands.ICommand>> _commands;
        private readonly IPlayerRepository _players;
        private readonly IRoomRepository _rooms;
        private readonly IAuditRepository _audit;
        private readonly AdminSessions _sessions;
        private readonly IClock _clock;
        private readonly Action<string> _log;
        private readonly Func<int, int> _random;
        private readonly IModuleControl _modules;
        private readonly string _contentDirectory;

        public AdminApi(IAdminHost host, IPlayerRepository players, IRoomRepository rooms, IAuditRepository audit,
            AdminSessions sessions, IClock clock, Action<string> log, Func<int, int> random = null, IModuleControl modules = null,
            TerrainLibraryRepositories library = null, StoreLibrary libraryCache = null, string contentDirectory = null, MUD.Core.Repositories.Interfaces.IAreaRepository areas = null, MUD.Core.Repositories.Interfaces.IItemTemplateRepository itemTemplates = null, MUD.Core.Repositories.Interfaces.INpcTemplateRepository npcTemplates = null, MUD.Core.Repositories.Interfaces.ISeedMapRepository seedMaps = null, Func<IEnumerable<string>> learnedCommands = null, Func<IEnumerable<MUD.Core.Commands.ICommand>> commands = null, MUD.Core.Repositories.Interfaces.IWoundTypeRepository woundTypes = null, MUD.Core.Wounds.WoundLibrary woundLibrary = null)
        {
            _woundTypes = woundTypes;
            _woundLibrary = woundLibrary;
            _learnedCommands = learnedCommands ?? (() => new string[0]);
            _commands = commands ?? (() => new MUD.Core.Commands.ICommand[0]);
            _seedMaps = seedMaps;
            _areas = areas;
            _itemTemplates = itemTemplates;
            _npcTemplates = npcTemplates;
            _contentDirectory = contentDirectory;
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _players = players ?? throw new ArgumentNullException(nameof(players));
            _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
            _audit = audit ?? throw new ArgumentNullException(nameof(audit));
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _clock = clock ?? SystemClock.Instance;
            _log = log ?? (_ => { });
            _random = random ?? (max => new Random().Next(max));
            _modules = modules;
            _library = library;
            _libraryCache = libraryCache;
        }

        /// <summary>The session table, for tests and for the host that wants to know how many web users are signed in.</summary>
        public AdminSessions Sessions { get { return _sessions; } }

        // Checks the token against the CURRENT state of the player (D31). A session whose player is gone or retired is ended.
        private Actor Authorize(string token, AdminRole minimum)
        {
            AdminSession session = _sessions.Find(token);
            if (session == null) { throw new AdminCallException(AdminFailure.Unauthenticated, "The session is not valid."); }
            Player player = _players.Get(session.PlayerId);
            if (player == null || player.Retired)
            {
                _sessions.Revoke(session.Token);
                throw new AdminCallException(AdminFailure.Unauthenticated, "The session is not valid.");
            }
            AdminRole role = RoleOf(player);
            if (role < minimum) { throw new AdminCallException(AdminFailure.Forbidden, "The current role does not allow this."); }
            return new Actor { Session = session, Player = player, Role = role };
        }

        // Runs a world-changing call on the game thread, with the token check inside the same hop so the role it acts on is the role at that moment.
        private T Mutate<T>(string token, AdminRole minimum, Func<Actor, T> work)
        {
            Outcome<T> outcome;
            bool ran = _host.TryRunOnGameThread(() =>
            {
                try { return new Outcome<T> { Value = work(Authorize(token, minimum)) }; }
                catch (AdminCallException ex) { return new Outcome<T> { Failure = ex.Failure, Detail = ex.Message }; }
            }, out outcome);
            if (!ran || outcome == null) { throw new AdminCallException(AdminFailure.Unavailable, "The game did not run the call. Try again."); }
            if (outcome.Failure.HasValue) { throw new AdminCallException(outcome.Failure.Value, outcome.Detail); }
            return outcome.Value;
        }

        public static AdminRole RoleOf(Player player)
        {
            if (player.Roles.Admin) { return AdminRole.Admin; }
            if (player.Roles.Creator) { return AdminRole.Creator; }
            return AdminRole.Player;
        }

        private Player FindByNameKey(string nameKey)
        {
            if (string.IsNullOrEmpty(nameKey)) { return null; }
            return _players.Search(p => p.NameKey == nameKey).FirstOrDefault();
        }

        private static string Normalize(string nameKey)
        {
            return PlayerAccounts.Normalize(nameKey);
        }

        private DateTime Now()
        {
            return _clock.Now.ToUniversalTime();
        }

        private static string Text(BsonDocument document, string name)
        {
            BsonValue value;
            return document.TryGetValue(name, out value) && !value.IsBsonNull ? value.ToString() : null;
        }

        private static IEnumerable<string> Words(BsonDocument document, string name)
        {
            BsonValue value;
            if (!document.TryGetValue(name, out value) || !value.IsBsonArray) { return new string[0]; }
            return value.AsBsonArray.Where(v => v.IsString).Select(v => v.AsString).ToList();
        }

        private static int? Number(BsonDocument document, string name)
        {
            BsonValue value;
            return document.TryGetValue(name, out value) && value.IsNumeric ? value.ToInt32() : (int?)null;
        }

        private static bool Flag(BsonDocument document, string name)
        {
            BsonValue value;
            return document.TryGetValue(name, out value) && value.IsBoolean && value.AsBoolean;
        }
    }
}
