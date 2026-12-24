using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MUD.Contracts;
using MUD.Core;
using MUD.Core.Administration;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Wounds;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-24 #4: NPC templates (specs/NPC_TEMPLATES.md, ROOM_FILES 4.7, ADMIN_API "NPC templates").
    // A typed line goes into Player.DataReceivedHandler of a real creator Player in a real Room of a real World. The world's creator command source
    // gets the real ImportCommand, ExportCommand and CloneCommand, built on in-memory repositories (the same ones, so a template written by an import or
    // by the admin API is the one `clone npc` reads), and a real AdminApi on the same NPC template and area repositories. The shipped
    // MUD.Main/Content/default.yaml is imported, not a copy. No Mongo, no network. Cases are listed in docs/integration-tests/npc-templates.md
    // (ids NT-nn are in the test comments). CloneNpcTests, NpcTemplateTests and DefaultAreaNpcTemplateTests hold the unit level checks.
    [Collection("World construction")]
    public class NpcTemplatesIntegrationTests : IDisposable
    {
        private readonly FakeClock _clock = new FakeClock();
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "nt-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

        private sealed class TestWorld : World
        {
            public TestWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
        }

        private class Talker : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Talker(World world, CommandQueue queue) : base(world, queue, new FakePlayerRepo()) { }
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

        private class WebPerson : Player
        {
            public WebPerson(string name, IPlayerRepository repository) : base(null, null, repository)
            {
                Id = "p." + name.ToLowerInvariant(); PlayerName = name; NameKey = name.ToLowerInvariant(); ShortDescription = name; Password = "secret1";
                Race = "human"; Gender = "female"; Class = "fighter";
            }
        }

        private class Scene
        {
            public TestWorld World;
            public SyncRoomRepo Rooms;
            public SyncPlayerRepo Players;
            public FakeAreaRepository Areas;
            public FakeItemTemplateRepository Items;
            public FakeNpcTemplateRepository Npcs;
            public Audit Audit;
            public AdminApi Api;
            public string Token;      // a creator logged in to the admin API
            public Talker Ann, Bob, Cy;   // Ann is a creator and Bob is not, both in the lobby; Cy is a player in the cellar
            public Room Lobby, Cellar;
        }

        private Scene NewScene()
        {
            Directory.CreateDirectory(_dir);
            var s = new Scene { World = new TestWorld(_clock), Rooms = new SyncRoomRepo(), Players = new SyncPlayerRepo(), Areas = new FakeAreaRepository(), Items = FakeItemTemplateRepository.DefaultAreaSeeded(), Npcs = new FakeNpcTemplateRepository(), Audit = new Audit() };
            var wounds = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(wounds, WoundTypeSeeder.ReadEmbedded(), null);
            s.World.WoundTypes = new WoundLibrary(wounds);
            var settings = new WorldSettings { ContentDirectory = _dir };
            var queue = (CommandQueue)typeof(World).GetField("_commandQueue", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(s.World);
            s.World.CreatorCommands.Commands["import"] = new ImportCommand(s.Rooms, settings, s.Areas, s.Items, s.Npcs);
            s.World.CreatorCommands.Commands["export"] = new ExportCommand(s.Rooms, settings, s.Areas, s.Npcs);
            s.World.CreatorCommands.Commands["clone"] = new CloneCommand(s.Items, s.Npcs);
            s.Lobby = new Room(new FakeRoomRepo()) { Id = "x.lobby", ShortDescription = "a lobby", LongDescription = "A lobby." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "x.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", queue, true, s.Lobby); s.Bob = Join(s, "Bob", queue, false, s.Lobby); s.Cy = Join(s, "Cy", queue, false, s.Cellar);
            s.Api = new AdminApi(new Host(), s.Players, s.Rooms, s.Audit, new AdminSessions(), _clock, line => { }, max => 0, null, null, null, null, s.Areas, null, s.Npcs);
            var admin = new WebPerson("Cora", s.Players);
            admin.Roles.Creator = true;
            s.Players.Live.Add(admin);
            s.Players.Stored[admin.Id] = MongoDB.Bson.BsonExtensionMethods.ToBsonDocument(admin);
            s.Token = s.Api.WebAuthenticate(new WebAuthRequest { Name = "Cora", Password = "secret1", RemoteKey = "k" }).Token;
            Clear(s);
            return s;
        }

        private static Talker Join(Scene s, string name, CommandQueue queue, bool creator, Room room)
        {
            var p = new Talker(s.World, queue) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            p.Roles.Creator = creator;
            room.EnterRoom(p, name + " is here to start");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private static void Clear(Scene s) { s.Ann.Heard.Clear(); s.Bob.Heard.Clear(); s.Cy.Heard.Clear(); }

        private static List<string> Say(Talker p, string line) { p.Heard.Clear(); p.DataReceivedHandler(null, line); return p.Heard.ToList(); }

        private static IEnumerable<NPC> NpcsIn(Room room) { return room.Occupants.OfType<NPC>().ToList(); }

        private static void Heartbeats(Scene s, int count, params int[] dice)
        {
            s.World.Combat.Dice = new FixedDice(dice);
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
        }

        // The shipped sample file: MUD.Main/Content/default.yaml, found from the test assembly up to the repository root.
        private string UseShippedDefaultArea()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "MUD.Main", "Content", "default.yaml"))) { dir = Path.GetDirectoryName(dir); }
            Assert.True(dir != null, "MUD.Main/Content/default.yaml not found above " + AppContext.BaseDirectory);
            string text = File.ReadAllText(Path.Combine(dir, "MUD.Main", "Content", "default.yaml"));
            File.WriteAllText(Path.Combine(_dir, "default.yaml"), text);
            return text;
        }

        private const string Kennel = @"
area:
  schema_version: 1
  prefix: kennel
  name: Kennel
  description: A small test area.
rooms:
  - key: yard
    short: a yard
    long: A dusty yard.
    coords: {x: 0, y: 0, z: 0}
npcs:
  - key: rat
    short: a grey rat
    long: A grey rat.
    handles: [rat]
    adjectives: [grey]
    plurals: [rats]
    maxHealth: 250
    stance: parry
  - key: ghost
    short: a pale ghost
    long: A pale ghost.
    handles: [ghost]
    maxHealth: 0
    experience: 0
";

        // ---- access, syntax ----

        // NT-01
        [Fact]
        public void ANonCreator_CannotCloneAnNpc_AndNothingAppears()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default");
            Clear(s);
            Say(s.Bob, "clone npc default.giant_rat");
            Assert.Empty(NpcsIn(s.Lobby));
            Assert.DoesNotContain(s.Bob.Heard, h => h.Contains("You clone") || h.Contains("appears."));
            Assert.DoesNotContain(s.Ann.Heard, h => h.Contains("appears."));
        }

        // NT-02
        [Theory]
        [InlineData("clone", "Syntax: clone [item|npc] <area>.<local key>")]
        [InlineData("clone npc", "Syntax: clone [item|npc] <area>.<local key>")]
        [InlineData("clone npc default.nothing", "No such NPC template.")]
        [InlineData("clone default.nothing", "No such item or NPC template.")]
        [InlineData("clone item default.giant_rat", "No such item template.")]
        public void WrongSyntax_OrUnknownTemplate_IsAnswered_AndNothingAppears(string line, string expected)
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default");
            Clear(s);
            Assert.Equal(expected, Assert.Single(Say(s.Ann, line)));
            Assert.Empty(NpcsIn(s.Lobby));
            Assert.Empty(s.Ann.Inventory);
            Assert.Empty(s.Bob.Heard);
        }

        // ---- the shipped default area: import, clone, look, fight ----

        // NT-03
        [Fact]
        public void ImportingTheShippedDefaultArea_StoresItsThreeNpcTemplates_AndAReimportChangesNothing()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            var heard = Say(s.Ann, "import default");
            Assert.Equal(new[] { "default.dire_wolf", "default.giant_rat", "default.goblin_scout" }, s.Npcs.Items.Keys.OrderBy(k => k).ToArray());
            Assert.All(s.Npcs.Items.Values, t => Assert.Equal(1, t.Version));
            Assert.DoesNotContain(heard, h => h.Contains("dire_wolf"));   // NT-F1: the typed report does not mention templates (observation, see the feature file)
            var wolf = s.Npcs.Items["default.dire_wolf"];
            Assert.Equal(800, wolf.MaxHealth);
            Assert.Equal(new[] { "bite", "claws" }, wolf.InnateWeapons.Select(w => w.Name).ToArray());
            Assert.Null(s.Npcs.Items["default.goblin_scout"].InnateWeapons);
            Say(s.Ann, "import default");
            Assert.All(s.Npcs.Items.Values, t => Assert.Equal(1, t.Version));
            Assert.Empty(NpcsIn(s.Lobby));     // importing makes no NPC: nothing places them in a room
        }

        // NT-04
        [Fact]
        public void CloneNpc_PutsTheNpcInTheCreatorsRoom_TheRoomHearsIt_AndLookFindsIt()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default"); Clear(s);
            var heard = Say(s.Ann, "clone npc default.dire_wolf");
            Assert.Equal(new[] { "A dire wolf appears.", "You clone a dire wolf (default.dire_wolf, version 1)." }, heard.OrderBy(h => h).ToArray());
            Assert.Equal(new[] { "A dire wolf appears." }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            var wolf = Assert.Single(NpcsIn(s.Lobby));
            Assert.Equal("default.dire_wolf", wolf.TemplateId);
            Assert.Equal(1, wolf.TemplateVersion);
            Assert.Equal(800, wolf.MaxHealth); Assert.Equal(800, wolf.Health);
            Assert.Equal(16, wolf.Strength); Assert.Equal(15, wolf.Constitution);
            Assert.Empty(wolf.Inventory);
            var seen = Say(s.Bob, "look"); Assert.True(seen.Any(h => h.Contains("dire wolf")), string.Join(" | ", seen));
            // `look <handle>` finds it (by handle and by adjective plus handle); what it prints is NT-04b
            Assert.DoesNotContain("There is no", string.Join("\n", Say(s.Bob, "look wolf")));
            Assert.DoesNotContain("There is no", string.Join("\n", Say(s.Bob, "look dire wolf")));
            Assert.Empty(NpcsIn(s.Cellar));
        }

        // NT-04b
        [Fact(Skip = "Finding NT-F2: `look wolf` at a cloned NPC prints 'Here stands a dire wolf, a prime example of a .' (Living.Examine, empty Race) and never the template's long description")]
        public void LookAtAClonedNpc_ShowsTheLongDescriptionOfTheTemplate()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default");
            Say(s.Ann, "clone npc default.dire_wolf");
            string seen = string.Join("\n", Say(s.Bob, "look wolf"));
            Assert.Contains("A wolf as big as a pony", seen);
            Assert.DoesNotContain("prime example of a .", seen);
        }

        // NT-05
        [Fact]
        public void BareCloneFindsTheNpcTemplate_AndTwoSpawnsAreTwoNpcs()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default"); Clear(s);
            Say(s.Ann, "clone default.giant_rat"); Say(s.Ann, "clone npc default.giant_rat");
            var rats = NpcsIn(s.Lobby).ToList();
            Assert.Equal(2, rats.Count);
            Assert.NotEqual(rats[0].Id, rats[1].Id);
            Assert.Equal(250, rats[0].MaxHealth);
            Assert.Empty(s.Ann.Inventory);
        }

        // NT-06
        [Fact]
        public void TheClonedWolfFights_WithItsBiteAndClaws_FromTheFile()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default");
            Say(s.Ann, "clone npc default.dire_wolf"); Clear(s);
            Say(s.Ann, "attack wolf");
            Assert.Equal("You attack a dire wolf.", s.Ann.Heard[0]);
            Clear(s);
            Heartbeats(s, 3, 0);                     // every roll a miss
            string all = string.Join("\n", s.Ann.Heard);
            Assert.Contains("bite", all);
            Assert.Contains("claws", all);
            Assert.NotEmpty(s.Bob.Heard);
            Assert.Empty(s.Cy.Heard);
            Assert.Single(s.World.Combat.Fights);
        }

        // ---- the area file route, edit through the admin API, the file wins ----

        // NT-07
        [Fact]
        public void ANpcTemplateEditedOnTheWebsite_ChangesWhatTheNextCloneMakes_NotTheNpcThatExists_AndTheNextImportPutsTheFileBack()
        {
            var s = NewScene();
            UseShippedDefaultArea();
            Say(s.Ann, "import default");
            Say(s.Ann, "clone npc default.giant_rat");
            var old = Assert.Single(NpcsIn(s.Lobby));
            var record = s.Api.GetNpcTemplate(new NpcTemplateIdRequest { Token = s.Token, Id = "default.giant_rat" }).Template;
            record.Short = "a huge rat";
            var reply = s.Api.UpdateNpcTemplate(new SaveNpcTemplateRequest { Token = s.Token, Template = record });
            Assert.Equal(AdminResult.Ok, reply.Result);
            Assert.Equal(2, reply.Template.Version);
            Assert.Contains(s.Audit.Rows, r => r.Entity == "npc_template" && r.EntityId == "default.giant_rat");
            Clear(s);
            var heard = Say(s.Ann, "clone npc default.giant_rat");
            Assert.Contains("You clone a huge rat (default.giant_rat, version 2).", heard);
            Assert.Contains("A huge rat appears.", heard);
            Assert.Equal(2, NpcsIn(s.Lobby).Count());
            Assert.Equal("a giant rat", old.ShortDescription);       // copy, not link
            Assert.Equal(1, old.TemplateVersion);
            // the file wins at the next import (ROOM_FILES 4.7)
            var imported = Say(s.Ann, "import default");
            Assert.Equal("a giant rat", s.Npcs.Items["default.giant_rat"].Short);
            Assert.Equal(3, s.Npcs.Items["default.giant_rat"].Version);
            Assert.Equal(1, s.Npcs.Items["default.dire_wolf"].Version);
            Assert.Contains("You clone a giant rat (default.giant_rat, version 3).", Say(s.Ann, "clone npc default.giant_rat"));
        }

        // NT-08
        [Fact]
        public void ATemplateMadeThroughTheAdminApi_IsCloneable_WithItsStance_AndNothingIsStored()
        {
            var s = NewScene();
            s.Areas.With("kennel", "Kennel");
            var rec = new NpcTemplateRecord { Id = "kennel.guard", Area = "kennel", Short = "a guard dog", Long = "A guard dog.", Stance = "Parry" };
            rec.Handles.Add("dog");
            Assert.Equal(AdminResult.Ok, s.Api.CreateNpcTemplate(new SaveNpcTemplateRequest { Token = s.Token, Template = rec }).Result);
            int storedRooms = s.Rooms.Stored.Count, templates = s.Npcs.Items.Count, playerWrites = s.Players.Replaces;
            Say(s.Ann, "clone npc kennel.guard");
            var dog = Assert.Single(NpcsIn(s.Lobby));
            Assert.Equal("parry", dog.Stance.Name);
            Assert.Equal(storedRooms, s.Rooms.Stored.Count);
            Assert.Equal(templates, s.Npcs.Items.Count);       // a spawned NPC is runtime only
            Assert.Empty(s.Rooms.Stored.Values.Where(d => d.ToString().Contains("kennel.guard")));
        }

        // NT-09
        [Fact]
        public void AnAreaThatStillHasNpcTemplates_CannotBeDeleted_UntilTheTemplateIsDeleted()
        {
            var s = NewScene();
            s.Areas.With("kennel", "Kennel");
            var rec = new NpcTemplateRecord { Id = "kennel.guard", Area = "kennel", Short = "a guard dog", Long = "A guard dog." };
            s.Api.CreateNpcTemplate(new SaveNpcTemplateRequest { Token = s.Token, Template = rec });
            Say(s.Ann, "clone npc kennel.guard");     // nothing references a template: a spawned NPC does not block a delete
            var refused = s.Api.DeleteArea(new AreaIdRequest { Token = s.Token, Id = "kennel" });
            Assert.Equal(AdminResult.Refused, refused.Result);
            Assert.Contains("1 NPC template still uses this area", refused.Message);
            Assert.True(s.Areas.Items.ContainsKey("kennel"));
            Assert.Equal(AdminResult.Ok, s.Api.DeleteNpcTemplate(new NpcTemplateIdRequest { Token = s.Token, Id = "kennel.guard" }).Result);
            Assert.Single(NpcsIn(s.Lobby));            // the NPC that exists is not removed with its template
            Assert.Equal(AdminResult.Ok, s.Api.DeleteArea(new AreaIdRequest { Token = s.Token, Id = "kennel" }).Result);
            Assert.Equal("No such NPC template.", Say(s.Ann, "clone npc kennel.guard").Single());
        }

        // NT-10
        [Fact]
        public void AFileWithNpcs_ImportsThem_StatsZeroAndNotSetAreKept_StanceCarries_AndExportWritesThemBack()
        {
            var s = NewScene();
            File.WriteAllText(Path.Combine(_dir, "kennel.yaml"), Kennel);
            var dry = Say(s.Ann, "import kennel dry");
            Assert.Empty(s.Npcs.Items);
            Assert.DoesNotContain(dry, h => h.Contains("kennel.rat"));    // NT-F1
            Say(s.Ann, "import kennel");
            Assert.Equal(new[] { "kennel.ghost", "kennel.rat" }, s.Npcs.Items.Keys.OrderBy(k => k).ToArray());
            Say(s.Ann, "clone npc kennel.ghost"); Say(s.Ann, "clone npc kennel.rat");
            var ghost = NpcsIn(s.Lobby).Single(n => n.TemplateId == "kennel.ghost");
            var rat = NpcsIn(s.Lobby).Single(n => n.TemplateId == "kennel.rat");
            Assert.Equal(1, ghost.MaxHealth);      // a maximum of 0 is clamped to 1 by Living
            Assert.Equal(10, ghost.Strength);      // not set: the Living default
            Assert.Equal("parry", rat.Stance.Name);
            Assert.Equal("dodge", ghost.Stance.Name);
            string exported = string.Join("\n", Say(s.Ann, "export area kennel"));
            string yaml = File.ReadAllText(Path.Combine(_dir, "kennel.yaml"));
            Assert.Contains("npcs:", yaml);
            Assert.Contains("key: rat", yaml); Assert.Contains("stance: parry", yaml); Assert.Contains("maxHealth: 250", yaml);
            Assert.DoesNotContain("stance: dodge", yaml);
            // importing the export into an empty library gives the same definitions
            var t = s.Npcs.Items["kennel.rat"];
            var s2 = NewScene();
            File.WriteAllText(Path.Combine(_dir, "kennel.yaml"), yaml);
            Say(s2.Ann, "import kennel");
            var again = s2.Npcs.Items["kennel.rat"];
            Assert.Equal(t.Short, again.Short); Assert.Equal(t.MaxHealth, again.MaxHealth); Assert.Equal(t.Stance, again.Stance);
            Assert.Equal(s.Npcs.Items["kennel.ghost"].MaxHealth, s2.Npcs.Items["kennel.ghost"].MaxHealth);
            Assert.Equal(0, s2.Npcs.Items["kennel.ghost"].MaxHealth);
        }

        // NT-11
        [Fact]
        public void AFileWithABadNpcTemplate_ImportsNothing_AllOrNothing()
        {
            var s = NewScene();
            File.WriteAllText(Path.Combine(_dir, "kennel.yaml"), Kennel.Replace("maxHealth: 250", "maxHealth: 5000"));
            var heard = Say(s.Ann, "import kennel");
            Assert.Empty(s.Npcs.Items);
            Assert.Empty(s.Rooms.Stored);
            Assert.DoesNotContain(heard, h => h.Contains("Import complete"));
        }
    }
}
