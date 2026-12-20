using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    /// <summary>Card P6-1: the Admin service logic. No database: fake repositories, a fake audit store and a host that runs work inline.</summary>
    [Collection("World construction")] // Room and Player serialisation uses the process-wide BSON class maps
    public partial class AdminApiTests
    {
        private class FakeHost : IAdminHost
        {
            public bool GameThreadAvailable = true;
            public string StartRoomKey { get; set; } = "t.start";
            public HashSet<string> Throttled = new HashSet<string>();
            public List<KeyValuePair<string, bool>> Outcomes = new List<KeyValuePair<string, bool>>();
            public HashSet<Player> Online = new HashSet<Player>();

            public bool TryRunOnGameThread<T>(Func<T> work, out T result)
            {
                if (!GameThreadAvailable) { result = default(T); return false; }
                result = work();
                return true;
            }

            public bool IsThrottled(string remoteKey) { return Throttled.Contains(remoteKey); }
            public void RecordLoginOutcome(string remoteKey, bool success) { Outcomes.Add(new KeyValuePair<string, bool>(remoteKey, success)); }
            public bool IsOnline(Player player) { return Online.Contains(player); }
        }

        private class FakeAudit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public Dictionary<string, bool> Outcomes = new Dictionary<string, bool>();
            public bool FailInsert;

            public void Insert(IReadOnlyList<AuditRecord> rows)
            {
                if (FailInsert) { throw new InvalidOperationException("audit down"); }
                Rows.AddRange(rows);
            }

            public void SetOutcome(IReadOnlyList<string> ids, bool applied)
            {
                foreach (string id in ids)
                {
                    Outcomes[id] = applied;
                    AuditRecord row = Rows.FirstOrDefault(r => r.Id == id);
                    if (row != null) { row.Applied = applied; row.Rejected = !applied; }
                }
            }

            public AuditPage Query(string entity, string entityId, int page, int pageSize)
            {
                List<AuditRecord> matching = Rows.Where(r => (string.IsNullOrEmpty(entity) || r.Entity == entity) && (string.IsNullOrEmpty(entityId) || r.EntityId == entityId)).ToList();
                return new AuditPage { Items = matching.Skip((page - 1) * pageSize).Take(pageSize).ToList(), Total = matching.Count };
            }
        }


        // Stands in for the supervisor: it records what was queued and changes nothing by itself.
        private class FakeModules : IModuleControl
        {
            public List<ModuleStatus> Statuses = new List<ModuleStatus>();
            public List<string> Starts = new List<string>();
            public List<string> Stops = new List<string>();
            public List<string> Restarts = new List<string>();
            public bool Running = true;

            public FakeModules Add(string name, ModuleState state, bool required = false, string problem = null, string detail = "", string version = "1.0")
            {
                Statuses.Add(new ModuleStatus { Name = name, State = state, Required = required, Problem = problem, Detail = detail, Version = version });
                return this;
            }

            public List<string> Prepared = new List<string>();
            public List<string> Begun = new List<string>();
            public List<string> Cancelled = new List<string>();
            public HandOverPlanInfo Plan = new HandOverPlanInfo { Result = HandOverPlanResult.Ready, OldVersion = "1.0", NewVersion = "2.0" };
            public Action OnPrepare;
            public Action OnBegin;

            public HandOverPlanInfo PrepareHandOver(string name) { if (!Running) { return null; } Prepared.Add(name); OnPrepare?.Invoke(); return Plan; }
            public string BeginHandOver(string name) { if (!Running) { return null; } Begun.Add(name); OnBegin?.Invoke(); return "queued"; }
            public void CancelHandOver(string name) { Cancelled.Add(name); }

            public IReadOnlyList<ModuleStatus> GetStatuses() { return Running ? Statuses : null; }
            public Dictionary<string, ModuleLog> Logs = new Dictionary<string, ModuleLog>();
            public ModuleLog GetLog(string name) { return Running && Logs.TryGetValue(name, out ModuleLog log) ? log : null; }
            public string RequestStart(string name) { if (!Running) { return null; } Starts.Add(name); return "queued"; }
            public string RequestStop(string name) { if (!Running) { return null; } Stops.Add(name); return "queued"; }
            public string RequestRestart(string name) { if (!Running) { return null; } Restarts.Add(name); return "queued"; }
        }

        private class AdminApiPerson : Player
        {
            public List<string> Messages = new List<string>();
            public int Quits;

            public AdminApiPerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant();
                PlayerName = name;
                NameKey = name.ToLowerInvariant();
                ShortDescription = name;
                Password = "secret1";
                Race = "human";
                Gender = "female";
                Class = "fighter";
            }

            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private class Fixture
        {
            public FakeHost Host = new FakeHost();
            public FakeAudit Audit = new FakeAudit();
            public SyncPlayerRepo Players = new SyncPlayerRepo();
            public SyncRoomRepo Rooms = new SyncRoomRepo();
            public AdminSessions Sessions = new AdminSessions();
            public List<string> Log = new List<string>();
            public FakeModules Modules = new FakeModules();
            public AdminApi Api;

            public Fixture()
            {
                Api = new AdminApi(Host, Players, Rooms, Audit, Sessions, new FakeClock(), Log.Add, max => 0, Modules, learnedCommands: () => new[] { "whistle", "hide" });
                AddRoom("t.start", "t.hall");
                AddRoom("t.hall", "t.start");
            }

            public AdminApiPerson AddPlayer(string name, bool creator = false, bool admin = false, bool retired = false)
            {
                var person = new AdminApiPerson(name, Players) { Retired = retired };
                person.Roles.Creator = creator || admin;
                person.Roles.Admin = admin;
                Players.Live.Add(person);
                Players.Stored[person.Id] = person.ToBsonDocument();
                return person;
            }

            public Room AddRoom(string key, params string[] exitsTo)
            {
                var room = new Room(Rooms)
                {
                    Id = key,
                    ShortDescription = "room " + key,
                    LongDescription = "long " + key,
                    Area = key.Substring(0, key.IndexOf('.')),
                    Exits = exitsTo.Select((to, i) => new Exit { Name = "exit" + new string('a', i + 1), DestinationId = to }).ToList()
                };
                Rooms.Cache[key] = room;
                Rooms.Stored[key] = room.ToBsonDocument();
                return room;
            }

            public string Login(string name, string password = "secret1")
            {
                WebAuthReply reply = Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = password, RemoteKey = "1.2.3.4" });
                Assert.Equal(AuthResult.AuthOk, reply.Result);
                return reply.Token;
            }

            public static RoomEditRequest Edit(string token, string key, string shortText = "a new short", string longText = "a new long", string area = "t", params string[] exits)
            {
                var request = new RoomEditRequest { Token = token, Key = key, ShortDescription = shortText, LongDescription = longText, Area = area };
                for (int i = 0; i + 1 < exits.Length; i += 2) { request.Exits.Add(new RoomExit { Name = exits[i], To = exits[i + 1] }); }
                return request;
            }
        }

        private static AdminCallException Refused(Action call)
        {
            return Assert.Throws<AdminCallException>(call);
        }
    }
}
