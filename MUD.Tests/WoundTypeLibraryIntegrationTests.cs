using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Administration;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Wounds;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-30 #3: the wound type library (specs/WOUNDS.md sections 2, 7.1, 8, 11c, 11d; specs/ADMIN_API.md "Wound types").
    // A creator edits the library through the real AdminApi (list, create, update, delete, audit, roles) and the same library object is the one
    // the real World's `wound`, `condition`, `status` and the heartbeat read, so every case asserts what a player sees in the game after the admin
    // call, with no restart. The seeder and the one-time backfill are run against the same store. Fake repositories, fake clock, no Mongo, no network.
    // Cases are listed in docs/integration-tests/wound-type-library.md (ids WL-nn are in the test comments).
    // WoundTypeAdminTests, WoundDamageTypeTests and WoundsIntegrationTests hold the unit level checks and the wound command flows.
    [Collection("World construction")]
    public class WoundTypeLibraryIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class LibraryWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public LibraryWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class Witness : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Witness(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Host : IAdminHost
        {
            public string StartRoomKey { get { return "t.start"; } }
            public bool TryRunOnGameThread<T>(Func<T> work, out T result) { result = work(); return true; }
            public bool IsThrottled(string remoteKey) { return false; }
            public void RecordLoginOutcome(string remoteKey, bool success) { }
            public bool IsOnline(Player player) { return false; }
        }

        private class Audit : IAuditRepository
        {
            public List<AuditRecord> Rows = new List<AuditRecord>();
            public void Insert(IReadOnlyList<AuditRecord> rows) { Rows.AddRange(rows); }
            public void SetOutcome(IReadOnlyList<string> ids, bool applied) { foreach (var r in Rows.Where(r => ids.Contains(r.Id))) { r.Applied = applied; r.Rejected = !applied; } }
            public AuditPage Query(string entity, string entityId, int page, int pageSize) { return new AuditPage { Items = Rows, Total = Rows.Count }; }
        }

        private class AdminPerson : Player
        {
            public AdminPerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        // The game (Hall with Ann a creator and Bob) and the admin API over the SAME wound library and store.
        private class Scene
        {
            public LibraryWorld World; public FakeWoundTypeRepository Store; public WoundLibrary Library;
            public FakeItemTemplateRepository Items = new FakeItemTemplateRepository();
            public Audit Audit = new Audit();
            public SyncPlayerRepo Admins = new SyncPlayerRepo();
            public AdminApi Api;
            public Room Hall;
            public Witness Ann, Bob;
        }

        private Scene NewScene()
        {
            var s = new Scene { World = new LibraryWorld(_clock), Store = new FakeWoundTypeRepository() };
            WoundTypeSeeder.Run(s.Store, WoundTypeSeeder.ReadEmbedded(), null);
            s.Library = new WoundLibrary(s.Store);
            s.World.WoundTypes = s.Library;
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.World.Rooms[s.Hall.Id] = s.Hall;
            s.Ann = Join(s, "Ann"); s.Bob = Join(s, "Bob");
            s.Ann.Roles.Creator = true;
            s.Api = new AdminApi(new Host(), s.Admins, new SyncRoomRepo(), s.Audit, new AdminSessions(), new FakeClock(), m => { }, max => 0, null, null, null, null, null,
                s.Items, null, null, null, null, s.Store, s.Library);
            Clear(s);
            return s;
        }

        private Witness Join(Scene s, string name)
        {
            var p = new Witness(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            s.Hall.EnterRoom(p, name + " arrives");
            p.CurrentLocation = s.Hall; p.CurrentLocationId = s.Hall.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private string Login(Scene s, string name, bool creator)
        {
            var person = new AdminPerson(name, s.Admins);
            person.Roles.Creator = creator;
            s.Admins.Live.Add(person);
            s.Admins.Stored[person.Id] = person.ToBsonDocument();
            return s.Api.WebAuthenticate(new WebAuthRequest { Name = name, Password = "secret1", RemoteKey = "k" }).Token;
        }

        private static void Clear(Scene s) { s.Ann.Heard.Clear(); s.Bob.Heard.Clear(); }
        private static string Say(Witness p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return string.Join("|", p.Heard); }

        private static void Beats(Scene s, int count)
        {
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
        }

        private static SaveWoundTypeRequest Save(string token, WoundTypeRecord record) { return new SaveWoundTypeRequest { Token = token, WoundType = record }; }

        // Every shipped type, from the tables of specs/WOUNDS.md sections 2, 11c and 11d: id, damage type, health, fatigue, alacrity, duration, per heartbeat.
        private static readonly (string Id, string Damage, int Health, int Fatigue, int Alacrity, int Duration, string Bleed)[] Spec =
        {
            ("scratch", "slashing", -10, 0, 0, 15, null), ("gash", "slashing", -100, -50, 0, 45, null),
            ("nasty_slash", "slashing", -300, 0, 0, 20, "blood_loss"), ("savage_slash", "slashing", -800, 0, 0, 20, "blood_loss"),
            ("prick", "piercing", -15, 0, 0, 10, null), ("puncture", "piercing", -100, -40, 0, 40, null),
            ("deep_stab", "piercing", -350, 0, 0, 20, "blood_loss"), ("impalement", "piercing", -850, 0, 0, 25, "blood_loss"),
            ("chip", "cleaving", -20, 0, 0, 10, null), ("chop", "cleaving", -120, -60, 0, 45, null),
            ("deep_chop", "cleaving", -400, 0, 0, 20, "blood_loss"), ("cleave", "cleaving", -900, 0, 0, 20, "blood_loss"),
            ("bruise", "blunt", -12, 0, 0, 12, null), ("contusion", "blunt", -80, -80, -20, 50, null),
            ("crushed_ribs", "blunt", -300, -100, -50, 20, "internal_injury"), ("pulverized", "blunt", -800, -200, -100, 20, "internal_injury"),
            ("singe", "fire", -15, 0, 0, 10, null), ("burn", "fire", -100, -40, 0, 40, null),
            ("deep_burn", "fire", -350, 0, 0, 20, "scorching"), ("immolation", "fire", -850, 0, 0, 25, "scorching"),
            ("blood_loss", "bleeding", -30, -40, 0, 15, null), ("internal_injury", "blunt", -35, -50, -10, 15, null),
            ("scorching", "fire", -30, -40, 0, 15, null),
        };

        private static int Floor(int value) { return Math.Max(0, 1000 + value); }

        // WL-01
        [Fact]
        public void TheSeededLibrary_HoldsTheTwentyThreeShippedTypes_WithTheNumbersOfTheSpecTables()
        {
            var s = NewScene();
            Assert.Equal(Spec.Length, s.Store.Items.Count);
            Assert.Equal(23, s.Store.Items.Count);
            foreach (var row in Spec)
            {
                WoundType t = s.Library.Get(row.Id);
                Assert.True(t != null, "missing wound type " + row.Id);
                Assert.Equal((row.Damage, row.Health, row.Fatigue, row.Alacrity, row.Duration, row.Bleed ?? string.Empty),
                    (t.DamageType, (int)t.Health, (int)t.Fatigue, (int)t.Alacrity, t.Duration, t.PerHeartbeat ?? string.Empty));
                Assert.Equal(1, t.Version);
            }
            // every per-heartbeat wound names a type of the library (no dangling bleed)
            Assert.All(s.Store.Items.Values.Where(t => !string.IsNullOrEmpty(t.PerHeartbeat)), t => Assert.NotNull(s.Library.Get(t.PerHeartbeat)));
            // the five damage types have four tiers each (section 11c, 11d): the secondaries are not tiers
            var secondaries = new[] { "blood_loss", "internal_injury", "scorching" };
            var tiered = Spec.Where(r => !secondaries.Contains(r.Id)).GroupBy(r => r.Damage).ToDictionary(g => g.Key, g => g.Count());
            Assert.Equal(new[] { "blunt", "cleaving", "fire", "piercing", "slashing" }, tiered.Keys.OrderBy(k => k).ToArray());
            Assert.All(tiered.Values, c => Assert.Equal(4, c));
        }

        // WL-02
        [Fact]
        public void EveryShippedType_CanBeInflictedByIdAndByName_AndTheVitalsFollowTheTable()
        {
            var s = NewScene();
            foreach (var row in Spec)
            {
                var victim = Join(s, "V" + row.Id.Replace("_", ""));
                Clear(s);
                string name = s.Library.Get(row.Id).Name;
                Assert.Contains("You give " + victim.PlayerName, Say(s.Ann, "wound " + victim.PlayerName + " " + row.Id));
                Assert.Contains("You give " + victim.PlayerName, Say(s.Ann, "wound " + victim.PlayerName + " " + name.ToUpperInvariant()));
                Assert.Equal(2, victim.Wounds.Count);
                var status = Say(victim, "status");
                Assert.Contains("Health: " + Floor(2 * row.Health) + "/1000", status);
                Assert.Contains("Stamina: " + Floor(2 * row.Fatigue) + "/1000", status);
                Assert.Contains("Alacrity: " + Floor(2 * row.Alacrity) + "/1000", status);
            }
        }

        // WL-03
        [Fact]
        public void AnAdminEditOfTheNumbers_ReachesTheNextWoundAndTheOnesAlreadyOnPlayers_WithNoRestart()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            Say(s.Ann, "wound bob gash");
            Assert.Contains("Health: 900/1000", Say(s.Bob, "status"));

            var edited = s.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "gash" }).WoundType;
            edited.Health = -250; edited.Fatigue = -75; edited.Alacrity = -5;
            var reply = s.Api.UpdateWoundType(Save(token, edited));

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.WoundType.Version);
            var status = Say(s.Bob, "status");                      // the wound already on Bob (WOUNDS 7.2: a wound stores only type and remaining)
            Assert.Contains("Health: 750/1000", status); Assert.Contains("Stamina: 925/1000", status); Assert.Contains("Alacrity: 995/1000", status);
            Say(s.Ann, "wound bob gash");                           // and the next one
            Assert.Contains("Health: 500/1000", Say(s.Bob, "status"));
            Assert.Equal(2, s.Bob.Wounds.Count);
        }

        // WL-04
        [Fact]
        public void AnAdminEditOfTheTexts_IsWhatTheActorTheTargetTheRoomAndTheHealingHear()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            var dan = Join(s, "Dan"); dan.Heard.Clear();
            var edited = s.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "scratch" }).WoundType;
            edited.InflictedActor = "You nick {target}."; edited.InflictedTarget = "Ouch!"; edited.InflictedRoom = "{target} winces."; edited.Healed = "The nick closes."; edited.Duration = 2;
            Assert.Equal(AdminResult.Ok, s.Api.UpdateWoundType(Save(token, edited)).Result);
            Clear(s); dan.Heard.Clear();

            Say(s.Ann, "wound bob scratch");
            Assert.Equal(new[] { "You give Bob a scratch." }, s.Ann.Heard.ToArray());   // the wound command tells the creator its own sentence (WOUNDS 11b); inflictedActor is the attacker text of combat
            Assert.Equal(new[] { "Ouch!" }, s.Bob.Heard.ToArray());
            Assert.Equal(new[] { "Bob winces." }, dan.Heard.ToArray());
            s.Bob.Heard.Clear();
            Beats(s, 1);
            Assert.Single(s.Bob.Wounds);
            Beats(s, 1);
            Assert.Empty(s.Bob.Wounds);
            Assert.Equal(new[] { "The nick closes." }, s.Bob.Heard.ToArray());
        }

        // WL-05
        [Fact]
        public void ANewTypeCreatedByTheAdmin_CanBeWoundedByIdOrName_AndItsBleedStacksOnTheHeartbeat()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            Assert.Equal("There is no wound type 'deep gouge'.", Say(s.Ann, "wound bob deep gouge"));

            var reply = s.Api.CreateWoundType(Save(token, new WoundTypeRecord
            {
                Id = "deep_gouge", Name = "deep gouge", DamageType = "blunt", Health = -60, Fatigue = -10, Duration = 6, PerHeartbeat = "scratch",
                InflictedActor = "You gouge {target} hard.", InflictedTarget = "That hurt.", InflictedRoom = "{target} flinches.", Healed = "The bruise fades."
            }));
            Assert.Equal((AdminResult.Ok, 1), (reply.Result, reply.WoundType.Version));

            Assert.Equal("You give Bob a deep gouge.", Say(s.Ann, "wound bob Deep Gouge"));
            Assert.Contains("Health: 940/1000", Say(s.Bob, "status"));
            Beats(s, 1);                                            // the heartbeat adds the per-heartbeat wound once
            Assert.Equal(new[] { "deep_gouge", "scratch" }, s.Bob.Wounds.Select(w => w.Type).OrderBy(t => t).ToArray());
            Beats(s, 2);
            Assert.Equal(3, s.Bob.Wounds.Count(w => w.Type == "scratch"));
            Assert.Contains("Health: 910/1000", Say(s.Bob, "status"));   // 60 + 3 scratches x 10
            // by id too
            Assert.Equal("You give Bob a deep gouge.", Say(s.Ann, "wound bob deep_gouge"));
        }

        // WL-06
        [Fact]
        public void BrokenRulesAreRefusedWithTheFieldsNamed_AndTheGameLibraryIsUnchanged()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            int before = s.Store.Items.Count;
            var reply = s.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "Bad Id", Name = "", Health = 40000, Duration = 0 }));
            Assert.Equal(AdminResult.Invalid, reply.Result);
            Assert.Equal(new[] { "Id", "Name", "DamageType", "Health", "Duration" }, reply.Errors.Select(e => e.Field).ToArray());
            Assert.Equal(AdminResult.Invalid, s.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "x", Name = "x", DamageType = "blunt", Duration = 5, PerHeartbeat = "x" })).Result);
            Assert.Equal(AdminResult.AlreadyExists, s.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "gash", Name = "gash", DamageType = "slashing", Duration = 5 })).Result);
            Assert.Equal(before, s.Store.Items.Count);
            Assert.Empty(s.Audit.Rows);
            Assert.Equal("There is no wound type 'bad id'.", Say(s.Ann, "wound bob bad id"));
            Say(s.Ann, "wound bob gash");
            Assert.Contains("Health: 900/1000", Say(s.Bob, "status"));   // gash still the shipped -100
        }

        // WL-07
        [Fact]
        public void DeletingAnUnusedType_RemovesItFromTheGame_AndAWoundOfItAlreadyOnAPlayerGoesQuietlyOnTheNextHeartbeat()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            Assert.Equal(AdminResult.Ok, s.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "nick", Name = "nick", DamageType = "slashing", Health = -40, Duration = 30 })).Result);
            Say(s.Ann, "wound bob nick");
            Assert.Contains("Health: 960/1000", Say(s.Bob, "status"));
            s.Bob.Heard.Clear();

            var reply = s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "nick" });

            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal("There is no wound type 'nick'.", Say(s.Ann, "wound bob nick"));
            Assert.Equal("You have no wounds.", Say(s.Bob, "condition"));        // the wound is still on Bob but its type is gone: not listed (WOUNDS 5)
            Assert.Contains("Health: 1000/1000", Say(s.Bob, "status"));
            s.Bob.Heard.Clear();
            Beats(s, 1);
            Assert.Empty(s.Bob.Wounds);
            Assert.Empty(s.Bob.Heard);
            Assert.Null(s.Library.Get("nick"));
        }

        // WL-08
        [Fact]
        public void ATypeAnotherTypeBleedsIntoOrAnItemTemplateBandNames_CannotBeDeleted_UntilTheUserIsGone()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            var reply = s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "blood_loss" });
            Assert.Equal(AdminResult.Refused, reply.Result);
            Assert.StartsWith("This wound type is still used by: wound type ", reply.Message);
            Assert.Contains("wound type nasty_slash", reply.Message); Assert.Contains("wound type deep_stab", reply.Message);
            Assert.EndsWith("Nothing was changed.", reply.Message);

            var sword = new ItemTemplate { Id = "t.sword", Area = "t", Short = "a sword", Long = "l" };
            sword.WoundBands.Add(new MUD.Core.Fighting.WoundBand { Part = "torso", From = 30, To = 50, Wound = "singe" });
            s.Items.Items["t.sword"] = sword;
            var refused = s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "singe" });
            Assert.Equal((AdminResult.Refused, "This wound type is still used by: item template t.sword. Nothing was changed."), (refused.Result, refused.Message));
            Assert.NotNull(s.Library.Get("singe"));
            Assert.Contains("You give Bob", Say(s.Ann, "wound bob singe"));       // still works in the game

            s.Items.Items.Remove("t.sword");
            Assert.Equal(AdminResult.Ok, s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "singe" }).Result);
            Assert.Equal("There is no wound type 'singe'.", Say(s.Ann, "wound bob singe"));
            Assert.Empty(s.Audit.Rows.Where(r => r.EntityId == "blood_loss"));
        }

        // WL-09
        [Fact]
        public void APlayerWithNoRoleAndAnUnknownToken_CannotTouchTheLibrary_AndTheGameIsUnchanged()
        {
            var s = NewScene();
            string pat = Login(s, "Pat", creator: false);
            var edited = new WoundTypeRecord { Id = "gash", Name = "gash", DamageType = "slashing", Health = -999, Duration = 45 };
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => s.Api.UpdateWoundType(Save(pat, edited))).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = pat, Id = "scratch" })).Failure);
            Assert.Equal(AdminFailure.Forbidden, Assert.Throws<AdminCallException>(() => s.Api.ListWoundTypes(new TokenRequest { Token = pat })).Failure);
            Assert.Equal(AdminFailure.Unauthenticated, Assert.Throws<AdminCallException>(() => s.Api.CreateWoundType(Save("nope", edited))).Failure);
            Assert.Empty(s.Audit.Rows);
            Say(s.Ann, "wound bob gash");
            Assert.Contains("Health: 900/1000", Say(s.Bob, "status"));
            Assert.Contains("scratch", s.Api.ListWoundTypes(new TokenRequest { Token = Login(s, "Cora", creator: true) }).WoundTypes.Select(t => t.Id));
        }

        // WL-10
        [Fact]
        public void EveryWriteIsAudited_WithTheActor_AndTheListShowsTheLibraryById()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            s.Api.CreateWoundType(Save(token, new WoundTypeRecord { Id = "nick", Name = "nick", DamageType = "slashing", Health = -40, Duration = 30 }));
            var edited = s.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "nick" }).WoundType;
            edited.Health = -45;
            s.Api.UpdateWoundType(Save(token, edited));
            Assert.Equal(AdminResult.NoChange, s.Api.UpdateWoundType(Save(token, edited)).Result);
            s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "nick" });

            var rows = s.Audit.Rows.Where(r => r.Entity == "wound_type" && r.EntityId == "nick").ToList();
            Assert.Equal(new[] { "*create*", "health", "version", "*delete*" }, rows.Select(r => r.Field).ToArray());
            Assert.All(rows, r => Assert.Equal(("Cora", true), (r.ActorName, r.Applied)));
            var ids = s.Api.ListWoundTypes(new TokenRequest { Token = token }).WoundTypes.Select(t => t.Id).ToList();
            Assert.Equal(23, ids.Count);
            Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal).ToList(), ids);
            Assert.DoesNotContain("nick", ids);
        }

        // WL-11
        [Fact]
        public void ARestart_ReinsertsADeletedShippedType_KeepsAnEditedOne_AndTheBackfillSetsOnlyTheMissingDamageType()
        {
            var s = NewScene();
            string token = Login(s, "Cora", creator: true);
            var gash = s.Api.GetWoundType(new WoundTypeIdRequest { Token = token, Id = "gash" }).WoundType;
            gash.Health = -250;
            s.Api.UpdateWoundType(Save(token, gash));
            Assert.Equal(AdminResult.Ok, s.Api.DeleteWoundType(new WoundTypeIdRequest { Token = token, Id = "chip" }).Result);
            Assert.Equal(22, s.Store.Items.Count);

            // a record stored before the damage type existed
            var legacy = s.Store.Items["gash"];
            legacy.DamageType = string.Empty;

            string json = WoundTypeSeeder.ReadEmbedded();
            Assert.Equal(1, WoundTypeSeeder.Run(s.Store, json, null));       // only chip comes back
            Assert.Equal(1, WoundDamageTypeBackfill.Run(s.Store, json, null));
            Assert.Equal(0, WoundDamageTypeBackfill.Run(s.Store, json, null));   // idempotent
            s.Library.Refresh();

            Assert.Equal(23, s.Store.Items.Count);
            Assert.Equal(-20, s.Library.Get("chip").Health);
            var back = s.Library.Get("gash");
            Assert.Equal(("slashing", -250, 2), (back.DamageType, (int)back.Health, back.Version));   // damage type set, the edit and the version stay
            Assert.Equal("startup", back.UpdatedBy);
            Say(s.Ann, "wound bob gash");
            Assert.Contains("Health: 750/1000", Say(s.Bob, "status"));
        }
    }
}
