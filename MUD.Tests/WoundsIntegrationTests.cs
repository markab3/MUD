using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.GameObjects;
using MUD.Core.NpcTemplates;
using MUD.Core.Wounds;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-23 #2: wounds and conditions (the `wound` creator command, `condition`, derived vitals in `status` and `score`,
    // stacking, the bleed, healing on the heartbeat, death by the wound clock, `raise`, NPCs that carry wounds; specs/WOUNDS.md).
    // A typed line goes into Player.DataReceivedHandler of real Players in real Rooms of a real World with the shipped wound library
    // (wound-types.json through the real seeder); the wound clock is the world's own heartbeat. Cases are listed in
    // docs/integration-tests/wounds-and-conditions.md (ids WC-nn are in the test comments). No Mongo, no network.
    // WoundsTests, DeathTests and WoundTypeAdminTests hold the unit level checks.
    [Collection("World construction")]
    public class WoundsIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private sealed class WoundWorld : World
        {
            public readonly Dictionary<string, Room> Rooms = new Dictionary<string, Room>();
            public WoundWorld(IClock clock) : base(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), clock) { }
            public override Room GetRoom(string roomId) { Room r; return roomId != null && Rooms.TryGetValue(roomId, out r) ? r : null; }
        }

        private class Witness : Player
        {
            public readonly List<string> Heard = new List<string>();
            public Witness(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public WoundWorld World; public FakeWoundTypeRepository Store;
            public Room Hall, Cellar;
            public Witness Ann, Bob, Cy;
        }

        private Witness Join(Scene s, string name, Room room)
        {
            var p = new Witness(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        // Hall --north--> Cellar. Ann (a creator) and Bob in the hall, Cy in the cellar.
        private Scene NewScene()
        {
            var world = new WoundWorld(_clock);
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            world.WoundTypes = new WoundLibrary(store);
            var s = new Scene { World = world, Store = store };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            world.Rooms[s.Hall.Id] = s.Hall; world.Rooms[s.Cellar.Id] = s.Cellar;
            s.Hall.Exits.Add(new Exit { Name = "north", DestinationId = "t.cellar" });
            s.Cellar.Exits.Add(new Exit { Name = "south", DestinationId = "t.hall" });
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            s.Ann.Roles.Creator = true;
            ClearAll(s);
            return s;
        }

        private static void Type(Witness p, string line) { p.DataReceivedHandler(null, line); }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private static void Beats(Scene s, int count)
        {
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < count; i++) { beat.Invoke(s.World, new object[] { null }); }
        }

        private static string Say(Witness p, string line) { p.Heard.Clear(); Type(p, line); return string.Join("|", p.Heard); }

        private static string Status(Witness p) { return Say(p, "status"); }

        private static NPC MakeRat(Scene s)
        {
            var template = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat.", Handles = { "rat" }, Version = 1 };
            var clone = new CloneCommand(id => null, id => id == "t.rat" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.rat"));
            return Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
        }

        // WC-01
        [Fact]
        public void Condition_WithNoWounds_SaysSo_AndStatusShowsFullVitals()
        {
            var s = NewScene();
            Assert.Equal("You have no wounds.", Say(s.Bob, "condition"));
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            Assert.Contains("Stamina: 1000/1000", Status(s.Bob));
            Assert.Contains("Alacrity: 1000/1000", Status(s.Bob));
        }

        // WC-02
        [Fact]
        public void Wound_OnYourself_TellsYou_ListsInCondition_AndLowersTheVitals()
        {
            var s = NewScene();
            Type(s.Ann, "wound me gash");
            Assert.Equal(new[] { "You give Ann a gash.", "You are gashed!" }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "Ann is gashed." }, s.Bob.Heard.ToArray()); Assert.Empty(s.Cy.Heard);   // the rest of the room hears the room text
            Assert.Equal("Your condition:\r\n  gash: 1 minute 30 seconds left", Say(s.Ann, "condition"));
            var status = Status(s.Ann);
            Assert.Contains("Health: 900/1000", status);
            Assert.Contains("Stamina: 950/1000", status);
            Assert.Contains("Alacrity: 1000/1000", status);
        }

        // WC-03
        [Fact]
        public void Wound_OnSomeoneInTheRoom_BystandersHearTheRoomText_AndAnotherRoomHearsNothing()
        {
            var s = NewScene();
            var dan = Join(s, "Dan", s.Hall); ClearAll(s); dan.Heard.Clear();
            Type(s.Ann, "wound bob gash");
            Assert.Equal(new[] { "You give Bob a gash." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "You are gashed!" }, s.Bob.Heard.ToArray());
            Assert.Equal(new[] { "Bob is gashed." }, dan.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Single(s.Bob.Wounds);
            Assert.Empty(s.Ann.Wounds);
        }

        // WC-04
        [Fact]
        public void Wound_OnAnOnlinePlayerInAnotherRoom_ByName_OnlyThatPlayerIsTold()
        {
            var s = NewScene();
            Type(s.Ann, "wound cy scratch");
            Assert.Equal(new[] { "You give Cy a scratch." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "You are scratched." }, s.Cy.Heard.ToArray());
            Assert.Empty(s.Bob.Heard);
            Assert.Single(s.Cy.Wounds);
        }

        // WC-05
        [Fact]
        public void Wound_TypeByIdOrByNameAnyCase_SeveralWords()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob nasty slash");
            Type(s.Ann, "wound bob nasty_slash");
            Type(s.Ann, "Wound Bob NASTY SLASH");
            Assert.Equal(3, s.Bob.Wounds.Count);
            Assert.All(s.Bob.Wounds, w => Assert.Equal("nasty_slash", w.Type));
            Assert.Equal(3, s.Ann.Heard.Count(m => m == "You give Bob a nasty slash."));
        }

        // WC-06
        [Fact]
        public void Wound_BadInput_GetsTheSyntax_OrAnUnknownLivingOrType_AndNothingIsWounded()
        {
            var s = NewScene();
            Assert.Equal("Syntax: wound <living> <wound type>", Say(s.Ann, "wound"));
            Assert.Equal("Syntax: wound <living> <wound type>", Say(s.Ann, "wound bob"));
            Assert.Equal("There is no wound type 'foo bar'.", Say(s.Ann, "wound bob foo bar"));
            Assert.Equal("You cannot find 'zed'.", Say(s.Ann, "wound zed gash"));
            Assert.Empty(s.Bob.Wounds); Assert.Empty(s.Ann.Wounds); Assert.Empty(s.Cy.Wounds);
            Assert.Empty(s.Bob.Heard);
        }

        // WC-07
        [Fact]
        public void Wound_ByANonCreator_DoesNotRun_AndTheTargetIsNotWounded()
        {
            var s = NewScene();
            Type(s.Bob, "wound ann gash");
            Assert.Empty(s.Ann.Wounds);
            Assert.Empty(s.Ann.Heard);
            Assert.Empty(s.Bob.Wounds);
            Type(s.Bob, "raise ann");
            Assert.Empty(s.Ann.Heard);
        }

        // WC-08
        [Fact]
        public void Wounds_Stack_AndTheVitalsFollow_NeverBelowZero()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound bob scratch");
            var status = Status(s.Bob);
            Assert.Contains("Health: 790/1000", status);
            Assert.Contains("Stamina: 900/1000", status);
            Assert.Equal("Your condition:\r\n  gash: 1 minute 30 seconds left\r\n  gash: 1 minute 30 seconds left\r\n  scratch: 30 seconds left", Say(s.Bob, "condition"));
            for (int i = 0; i < 9; i++) { Type(s.Ann, "wound bob gash"); }
            Assert.Contains("Health: 0/1000", Status(s.Bob));
            Assert.Contains("Stamina: 450/1000", Status(s.Bob));
        }

        // WC-09
        [Fact]
        public void Heartbeats_CountDownTheTimeLeft_AndAWoundHealsWithItsMessage()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob scratch"); ClearAll(s);
            Beats(s, 1);
            Assert.Equal("Your condition:\r\n  scratch: 28 seconds left", Say(s.Bob, "condition"));
            Beats(s, 13);
            Assert.Equal("Your condition:\r\n  scratch: 2 seconds left", Say(s.Bob, "condition"));
            Assert.Contains("Health: 990/1000", Status(s.Bob));
            s.Bob.Heard.Clear();
            Beats(s, 1);
            Assert.Equal(new[] { "Your scratch heals." }, s.Bob.Heard.ToArray());
            Assert.Empty(s.Bob.Wounds);
            Assert.Equal("You have no wounds.", Say(s.Bob, "condition"));
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            Assert.Empty(s.Ann.Heard);
        }

        // WC-10
        [Fact]
        public void NastySlash_BleedsABloodLossEveryHeartbeat_PeaksAndThenHealsAway()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob nasty slash"); ClearAll(s);
            Beats(s, 1);
            var status = Status(s.Bob);
            Assert.Contains("Health: 670/1000", status);
            Assert.Contains("Stamina: 960/1000", status);
            Assert.Equal("Your condition:\r\n  nasty slash: 38 seconds left\r\n  blood loss: 30 seconds left", Say(s.Bob, "condition"));
            Beats(s, 1);
            Assert.Contains("Health: 640/1000", Status(s.Bob));
            Assert.Contains("Stamina: 920/1000", Status(s.Bob));
            Beats(s, 13);                                   // heartbeat 15: 15 blood losses at once
            Assert.Equal(16, s.Bob.Wounds.Count);
            Assert.Contains("Health: 250/1000", Status(s.Bob));
            Assert.Contains("Stamina: 400/1000", Status(s.Bob));
            Beats(s, 4);                                    // heartbeat 19: the slash has its last heartbeat to come
            Assert.Contains("Health: 250/1000", Status(s.Bob));
            s.Bob.Heard.Clear();
            Beats(s, 1);                                    // heartbeat 20: the slash closes
            Assert.Equal(new[] { "Your nasty slash closes." }, s.Bob.Heard.ToArray());
            Assert.Equal(15, s.Bob.Wounds.Count);
            Assert.Contains("Health: 550/1000", Status(s.Bob));
            Assert.False(s.Bob.Dead);
            Beats(s, 15);                                   // heartbeat 35: the last blood loss ends
            Assert.Empty(s.Bob.Wounds);
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            Assert.Equal("You have no wounds.", Say(s.Bob, "condition"));
        }

        // WC-11
        [Fact]
        public void Wounds_AreNotShown_ByScoreOrLook()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound ann gash");
            var look = Say(s.Ann, "look bob");
            Assert.DoesNotContain("gash", look);
            var score = Say(s.Ann, "score");
            Assert.DoesNotContain("gash", score);
            Assert.DoesNotContain("wound", score.ToLowerInvariant());
            Assert.Contains("Health", score);
            Assert.DoesNotContain("gash", Say(s.Ann, "look"));
        }

        // WC-12
        [Fact]
        public void AWoundWhoseTypeIsGone_IsLeftOutOfCondition_AndRemovedOnTheNextHeartbeatInSilence()
        {
            var s = NewScene();
            s.Bob.Wounds.Add(new Wound { Type = "ghost", Remaining = 10 });
            Assert.Equal("You have no wounds.", Say(s.Bob, "condition"));
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            s.Bob.Heard.Clear();
            Beats(s, 1);
            Assert.Empty(s.Bob.Wounds);
            Assert.Empty(s.Bob.Heard);
        }

        // WC-13
        [Fact]
        public void Death_ByTheWoundClock_AtZeroHealth_OnTheNextHeartbeat_NotBefore()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob savage slash"); Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound bob gash");
            Assert.Contains("Health: 0/1000", Status(s.Bob));
            Assert.False(s.Bob.Dead);                       // death is decided by the clock or a round, not by the wound command
            ClearAll(s);
            Beats(s, 1);
            Assert.True(s.Bob.Dead);
            Assert.Equal(new[] { "You have died." }, s.Bob.Heard.ToArray());
            Assert.Equal(new[] { "Bob dies." }, s.Ann.Heard.ToArray());
            Assert.Empty(s.Cy.Heard);
            Assert.Contains(s.Hall.Items, i => i.ShortDescription == "corpse");
            Assert.Contains("Bob (dead)", Say(s.Ann, "look"));
            s.Bob.Heard.Clear();
            Beats(s, 3);
            Assert.DoesNotContain("You have died.", s.Bob.Heard);   // a dead living is never checked again
            Assert.Single(s.Hall.Items, i => i.ShortDescription == "corpse");
        }

        // WC-14
        [Fact]
        public void ADeadPlayer_StaysDeadWhenTheWoundsHeal_UntilRaised()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob savage slash"); Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound bob gash");
            Beats(s, 1);
            Assert.True(s.Bob.Dead);
            Beats(s, 46);                                   // gash 45, savage slash 20 plus 15 of blood loss: all gone
            Assert.Empty(s.Bob.Wounds);
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            Assert.True(s.Bob.Dead);
            Assert.Contains("Bob (dead)", Say(s.Ann, "look"));
        }

        // WC-15
        [Fact]
        public void Raise_ClearsTheDeadFlagAndAllWounds_AndTellsBothSides()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob savage slash"); Type(s.Ann, "wound bob gash"); Type(s.Ann, "wound bob gash");
            Beats(s, 2);
            Assert.True(s.Bob.Dead); Assert.NotEmpty(s.Bob.Wounds);
            ClearAll(s);
            Type(s.Ann, "raise bob");
            Assert.Equal(new[] { "You raise Bob." }, s.Ann.Heard.ToArray());
            Assert.Equal(new[] { "You are raised." }, s.Bob.Heard.ToArray());
            Assert.False(s.Bob.Dead);
            Assert.Empty(s.Bob.Wounds);
            Assert.Contains("Health: 1000/1000", Status(s.Bob));
            Assert.DoesNotContain("(dead)", Say(s.Ann, "look"));
            Beats(s, 5);
            Assert.False(s.Bob.Dead);                       // it does not die again at once
            Assert.Equal("Bob is not dead.", Say(s.Ann, "raise bob"));
        }

        // WC-16
        [Fact]
        public void Raise_BadInput_IsRefused()
        {
            var s = NewScene();
            Assert.Equal("Syntax: raise <player>", Say(s.Ann, "raise"));
            Assert.Equal("You cannot find 'zed'.", Say(s.Ann, "raise zed"));
            Assert.Equal("Bob is not dead.", Say(s.Ann, "raise bob"));
            Assert.Equal("Bob is not dead.", Say(s.Ann, "raise BOB"));
            Assert.Empty(s.Bob.Heard);
        }

        // WC-17
        [Fact]
        public void AWoundedNpc_IsAgedByTheWorld_HealsAndIsNoLongerTracked()
        {
            var s = NewScene();
            var rat = MakeRat(s);
            Assert.Equal(0, s.World.WoundedNpcs.Count);
            Say(s.Ann, "wound rat gash");
            Assert.Equal("You give a rat a gash.", s.Ann.Heard.Single());
            Assert.Equal(1, s.World.WoundedNpcs.Count);
            Assert.Equal(900, rat.Health);
            Assert.Equal(50, rat.MaxStamina - rat.Stamina);
            Beats(s, 44);
            Assert.Single(rat.Wounds);
            Assert.Equal(1, s.World.WoundedNpcs.Count);
            Beats(s, 1);
            Assert.Empty(rat.Wounds);
            Assert.Equal(0, s.World.WoundedNpcs.Count);
            Assert.Equal(rat.MaxHealth, rat.Health);
            Assert.False(rat.Dead);
        }

        // WC-18
        [Fact]
        public void AnNpc_DiesOfItsWounds_OnTheWorldsHeartbeat_LeavesTheRoom_AndALeavesACorpse()
        {
            var s = NewScene();
            var rat = MakeRat(s);
            Type(s.Ann, "wound rat savage slash"); Type(s.Ann, "wound rat gash"); Type(s.Ann, "wound rat gash");
            Assert.Equal(0, rat.Health);
            Assert.False(rat.Dead);
            ClearAll(s);
            Beats(s, 1);
            Assert.True(rat.Dead);
            Assert.Contains("A rat dies.", s.Ann.Heard);
            Assert.DoesNotContain(s.Hall.Occupants, o => ReferenceEquals(o, rat));
            Assert.Contains(s.Hall.Items, i => i.ShortDescription == "corpse");
            Assert.Equal("There is no rat here to attack.", Say(s.Ann, "attack rat"));
        }

        // WC-19
        [Fact]
        public void ALibraryEdit_ChangesTheWoundsAlreadyOnALiving()
        {
            var s = NewScene();
            Type(s.Ann, "wound bob gash");
            Assert.Contains("Health: 900/1000", Status(s.Bob));
            var old = s.Store.Get("gash");
            var edited = new WoundType { Id = old.Id, Name = old.Name, DamageType = old.DamageType, Health = -250, Fatigue = old.Fatigue, Alacrity = old.Alacrity, Duration = old.Duration, Messages = old.Messages, Version = old.Version + 1 };
            s.Store.Replace(edited, "test");                 // what the Admin API UpdateWoundType does to the store...
            Assert.Contains("Health: 900/1000", Status(s.Bob));   // ...nothing changes until the library is refreshed
            s.World.WoundTypes.Refresh();                    // ...and then the library refresh
            Assert.Contains("Health: 750/1000", Status(s.Bob));
        }
    }
}
