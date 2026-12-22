using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.NpcTemplates;
using MUD.Core.Skills;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Integration pass 2026-12-22 #3: the stance command and what a stance does in a fight (specs/COMBAT.md R2, R3; specs/NPC_TEMPLATES.md "stance").
    // A typed line goes into Player.DataReceivedHandler of real Players in a real Room of a real World, with a second player in the room and a third
    // elsewhere to check who hears what; fights run through the world's heartbeat with fixed dice. Cases are listed in docs/integration-tests/stances.md
    // (ids ST-nn are in the test comments). No Mongo, no network. CombatResolutionTests holds the unit level checks of Stance.Defence and the command;
    // these are the typed, multi player, multi round flows.
    [Collection("World construction")]
    public class StanceIntegrationTests
    {
        private readonly FakeClock _clock = new FakeClock();

        private class FighterPlayer : Player
        {
            public readonly List<string> Heard = new List<string>();
            public readonly FakePlayerRepo Repo;
            public FighterPlayer(World world, FakePlayerRepo repo) : base(world, new CommandQueue(new FakeClock()), repo) { Repo = repo; }
            public override void ReceiveMessage(string message) { Heard.Add(message); }
        }

        private class Scene
        {
            public World World;
            public Room Hall, Cellar;
            public FighterPlayer Ann, Bob, Cy;
        }

        private FighterPlayer Join(Scene s, string name, Room room)
        {
            var p = new FighterPlayer(s.World, new FakePlayerRepo()) { Id = "p." + name.ToLower(), PlayerName = name, ShortDescription = name, Race = "elf", KnownCommands = new string[0] };
            room.EnterRoom(p, name + " arrives");
            p.CurrentLocation = room; p.CurrentLocationId = room.Id;
            p.ConnectionStatus = PlayerConnectionStatuses.LoggedIn;
            s.World.Players.Add(p);
            return p;
        }

        private Scene NewScene()
        {
            var world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), _clock);
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            world.WoundTypes = new WoundLibrary(store);
            var s = new Scene { World = world };
            s.Hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            s.Cellar = new Room(new FakeRoomRepo()) { Id = "t.cellar", ShortDescription = "a cellar", LongDescription = "A cellar." };
            s.Ann = Join(s, "Ann", s.Hall); s.Bob = Join(s, "Bob", s.Hall); s.Cy = Join(s, "Cy", s.Cellar);
            foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); }
            return s;
        }

        private static void Type(FighterPlayer p, string line) { p.DataReceivedHandler(null, line); }

        private static void ClearAll(Scene s) { foreach (var p in new[] { s.Ann, s.Bob, s.Cy }) { p.Heard.Clear(); } }

        private static T Named<T>(T item, string name) where T : InventoryItem
        {
            item.Id = "i." + name.Replace(' ', '-') + Guid.NewGuid().ToString("N").Substring(0, 4);
            item.ShortDescription = name; item.LongDescription = "A " + name + ".";
            item.Handles = new List<string> { name.Split(' ').Last() };
            item.Plurals = new List<string>();
            item.Weight = 10;
            return item;
        }

        private static WoundBand Band(int from, int to, string wound) { return new WoundBand { Part = "any", From = from, To = to, Wound = wound }; }

        // The slashing weapon of specs/COMBAT.md R7 example A: miss line 25, bands scratch 25-54, gash 55-84.
        private static Weapon Sabre()
        {
            var w = Named(new Weapon(), "sharp sabre");
            w.Hands = 1; w.Damage = "slashing"; w.MissLine = 25; w.Penetration = 10;
            w.WoundBands = new List<WoundBand> { Band(25, 54, "scratch"), Band(55, 84, "gash"), Band(85, 97, "nasty_slash"), Band(98, 100, "savage_slash") };
            return w;
        }

        private static Weapon Sword() { var w = Named(new Weapon(), "plain sword"); w.Hands = 1; return w; }

        private static Shield Buckler(int scaling) { var sh = Named(new Shield(), "tower shield"); sh.Scaling = scaling; return sh; }

        private static Torch Brand() { return Named(new Torch(), "pine torch"); }

        // Ann (attacker): sabre wielded by typing, attack skill 40 (slashing 500, single weapon 300). Bob (defender): dodging 300, parrying 700, shields 600.
        private void Duel(Scene s)
        {
            s.Ann.Skills.Set(Skill.Slashing, 500); s.Ann.Skills.Set(Skill.SingleWeapon, 300);
            s.Bob.Skills.Set(Skill.Dodging, 300); s.Bob.Skills.Set(Skill.Parrying, 700); s.Bob.Skills.Set(Skill.Shields, 600);
            s.Ann.Inventory.Add(Sabre());
            Type(s.Ann, "wield sabre");
            Type(s.Ann, "attack bob");
            ClearAll(s);
        }

        // One round (three heartbeats). Ann's draws first: the roll, then the body part when the roll was not a miss. Then Bob's attacks: one draw each,
        // 0 so that they miss (Bob has no skills in attack): bobAttacks is 2 while Bob has only the default innate weapons (fist and foot), 1 with a weapon in hand.
        private FixedDice Round(Scene s, int annRoll, int bobAttacks, bool annHits)
        {
            var draws = new List<int> { annRoll };
            if (annHits) { draws.Add(3); }
            for (int i = 0; i < bobAttacks; i++) { draws.Add(0); }
            var dice = new FixedDice(draws.ToArray());
            s.World.Combat.Dice = dice;
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { beat.Invoke(s.World, new object[] { null }); }
            return dice;
        }

        private static string[] Wounds(Living who) { return who.Wounds.Select(w => w.Type).ToArray(); }

        // ST-01
        [Fact]
        public void Stance_WithNoWord_ShowsDodgeByDefault_TheRoomHearsNothing_AndNothingIsSaved()
        {
            var s = NewScene();
            Type(s.Ann, "stance");
            Assert.Equal("Your stance is dodge.", s.Ann.Heard.Single());
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"));
        }

        // ST-02
        [Fact]
        public void Stance_SetsEachWord_ToldToTheActorOnly_AndTheStanceCommandThenShowsIt()
        {
            var s = NewScene();
            foreach (var word in new[] { "parry", "block", "dodge" })
            {
                s.Ann.Heard.Clear();
                Type(s.Ann, "stance " + word);
                Type(s.Ann, "stance");
                Assert.Equal(new[] { "You take a " + word + " stance.", "Your stance is " + word + "." }, s.Ann.Heard.ToArray());
                Assert.Equal(word, s.Ann.Stance.Name);
            }
            Assert.Empty(s.Bob.Heard); Assert.Empty(s.Cy.Heard);
            Assert.Equal("dodge", s.Bob.Stance.Name);
        }

        // ST-03
        [Fact]
        public void Stance_TheSameStanceTwice_SaysTheSameSentenceTwice()
        {
            var s = NewScene();
            Type(s.Ann, "stance block"); Type(s.Ann, "stance block");
            Assert.Equal(new[] { "You take a block stance.", "You take a block stance." }, s.Ann.Heard.ToArray());
            Assert.Equal("block", s.Ann.Stance.Name);
        }

        // ST-04
        [Theory]
        [InlineData("stance run")]
        [InlineData("stance parry now")]
        [InlineData("stance dodge,parry")]
        [InlineData("stance 1")]
        public void Stance_AWordThatIsNotAStance_GetsTheSyntax_AndKeepsTheStance(string line)
        {
            var s = NewScene();
            Type(s.Ann, "stance parry"); s.Ann.Heard.Clear();
            Type(s.Ann, line);
            Assert.Equal("Syntax: stance <dodge|parry|block>", s.Ann.Heard.Single());
            Assert.Equal("parry", s.Ann.Stance.Name);
            Assert.Empty(s.Bob.Heard);
        }

        // ST-05
        [Theory]
        [InlineData("Stance block")]
        [InlineData("STANCE Block")]
        [InlineData("stance BLOCK")]
        [InlineData("stance   block  ")]
        public void Stance_KeywordAndWordInAnyCase_AndExtraSpaces_Work(string line)
        {
            var s = NewScene();
            Type(s.Ann, line);
            Assert.Equal("You take a block stance.", s.Ann.Heard.Single());
            Assert.Equal("block", s.Ann.Stance.Name);
        }

        // ST-06
        [Fact]
        public void Stance_IsStoredWithThePlayer_ExceptDodge_AndSurvivesSaveAndLoad()
        {
            var s = NewScene();
            Type(s.Ann, "save");
            Assert.False(s.Ann.Repo.Docs["p.ann"].Contains("stance"), "dodge should not be stored");
            Type(s.Ann, "stance block");
            Type(s.Ann, "save");
            Assert.Equal("block", s.Ann.Repo.Docs["p.ann"]["stance"].AsString);
            var loaded = BsonSerializer.Deserialize<Player>(s.Ann.Repo.Docs["p.ann"]);
            Assert.Equal("block", loaded.Stance.Name);
        }

        // ST-06b: finding ST-F1. A save is a field-level $set of the fields present in the snapshot (Player.SavedFields, Repository.UpdateFields); a dodge
        // stance is omitted from the snapshot, so a stored "block" or "parry" is never removed: the stance comes back after the next login.
        [Fact(Skip = "Finding ST-F1: going back to dodge does not clear the stored stance (field-level $set never unsets the omitted field); see docs/integration-tests/stances.md")]
        public void Stance_GoingBackToDodge_ReplacesTheStoredStance_ThroughTheFieldLevelSave()
        {
            var s = NewScene();
            Type(s.Ann, "stance block");
            Type(s.Ann, "save");
            Type(s.Ann, "stance dodge");
            Type(s.Ann, "save");
            var stored = s.Ann.Repo.Docs["p.ann"];
            Assert.True(!stored.Contains("stance") || stored["stance"].AsString == "dodge", "the stored stance is still " + (stored.Contains("stance") ? stored["stance"].AsString : "absent"));
        }

        // ST-07
        [Fact]
        public void Stance_ASetStanceIsNotSavedByTheCommandItself()
        {
            var s = NewScene();
            Type(s.Ann, "stance parry");
            Assert.False(s.Ann.Repo.Docs.ContainsKey("p.ann"));
        }

        // ST-08
        [Fact]
        public void Fight_ParryWithNoWeaponHeld_DefendsAsDodge_AndTheStoredStanceIsKept()
        {
            var s = NewScene(); Duel(s);
            Type(s.Bob, "stance parry");
            Assert.Equal("You take a parry stance.", s.Bob.Heard.Single());
            // dodging 300 = defence 30, parrying 700 would be 70. Roll 50 + offence 40 - 30 = 60: a gash (55-84). With a real parry it would be 20: a miss.
            Round(s, 50, 2, true);
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
            Type(s.Bob, "stance");
            Assert.Equal("Your stance is parry.", s.Bob.Heard.Last());
        }

        // ST-09
        [Fact]
        public void Fight_WieldingAWeaponMidFight_TurnsTheParryOnAtOnce_AndLoweringItTurnsItOffAgain()
        {
            var s = NewScene(); Duel(s);
            var sword = Sword(); s.Bob.Inventory.Add(sword);
            Type(s.Bob, "stance parry"); Type(s.Bob, "wield sword");
            Round(s, 50, 1, false);                                    // parry 70: 50 + 40 - 70 = 20, below the miss line 25
            Assert.Empty(s.Bob.Wounds);
            Assert.Contains(s.Ann.Heard, m => m.StartsWith("You miss"));
            Type(s.Bob, "lower sword");
            Round(s, 50, 2, true);                                     // no weapon held: dodge 30, 60 is a gash
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
            Type(s.Bob, "wield sword");
            s.Ann.Heard.Clear();
            Round(s, 50, 1, false);                                    // the parry is back at once
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
            Assert.Contains(s.Ann.Heard, m => m.StartsWith("You miss"));
            Assert.Equal("parry", s.Bob.Stance.Name);
        }

        // ST-10
        [Fact]
        public void Fight_BlockNeedsAShield_ATorchOrAWeaponDoesNotCount_AShieldScalesTheDefence()
        {
            var s = NewScene(); Duel(s);
            s.Bob.Inventory.Add(Brand()); s.Bob.Inventory.Add(Sword()); s.Bob.Inventory.Add(Buckler(120));
            Type(s.Bob, "stance block");
            Type(s.Bob, "wield torch");
            Round(s, 50, 1, true);                                     // a torch is not a shield: dodge 30, 60 is a gash
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
            Type(s.Bob, "lower torch"); Type(s.Bob, "wield sword");
            Round(s, 50, 1, true);                                     // a weapon is not a shield either: another gash
            Assert.Equal(new[] { "gash", "gash" }, Wounds(s.Bob));
            Type(s.Bob, "lower sword"); Type(s.Bob, "wield shield");
            s.Ann.Heard.Clear();
            Round(s, 50, 1, false);                                    // shields 600 x 120 / 1000 = 72: 50 + 40 - 72 = 18, a miss
            Assert.Equal(2, s.Bob.Wounds.Count);
            Assert.Contains(s.Ann.Heard, m => m.StartsWith("You miss"));
        }

        // ST-11
        [Fact]
        public void Fight_DodgeStance_IgnoresHeldItems_AndTheOtherStancesWithTheirItemsStillBeatIt()
        {
            var s = NewScene(); Duel(s);
            s.Bob.Inventory.Add(Buckler(120)); Type(s.Bob, "wield shield");
            Round(s, 50, 1, true);                                     // default stance dodge: the shield is held but not used: 60 is a gash
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
            Type(s.Bob, "stance block");
            Round(s, 50, 1, false);                                    // now the shield counts: 72, a miss
            Assert.Single(s.Bob.Wounds);
            Type(s.Bob, "stance dodge");
            Round(s, 50, 1, true);                                     // and back
            Assert.Equal(2, s.Bob.Wounds.Count);
        }

        // ST-12
        [Fact]
        public void Fight_AnInnateWeaponIsNotAHeldWeapon_SoParryFallsBackWhileTheDefenderFightsWithFists()
        {
            var s = NewScene(); Duel(s);
            Assert.NotEmpty(s.Bob.InnateWeapons);
            Type(s.Bob, "stance parry");
            Round(s, 50, s.Bob.InnateWeapons.Count, true);
            Assert.Equal(new[] { "gash" }, Wounds(s.Bob));
        }

        // ST-13
        [Fact]
        public void Npc_ClonedFromATemplateWithAStance_StartsInIt_ButHoldsNothing_SoItDefendsAsDodge()
        {
            var s = NewScene();
            s.Ann.Skills.Set(Skill.Slashing, 500); s.Ann.Skills.Set(Skill.SingleWeapon, 300);
            s.Ann.Inventory.Add(Sabre()); Type(s.Ann, "wield sabre");
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.knight", Area = "t", Short = "a grey knight", Long = "A grey knight.", Handles = { "knight" }, Adjectives = { "grey" }, Version = 1, Stance = "block" };
            var clone = new CloneCommand(id => null, id => id == "t.knight" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.knight"));
            var knight = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            Assert.Equal("block", knight.Stance.Name);
            knight.Skills.Set(Skill.Shields, 900); knight.Skills.Set(Skill.Dodging, 300);
            Type(s.Ann, "attack knight");
            ClearAll(s);
            // fists and feet of the NPC: two attacks, 0 draws so that they miss. Block with no shield held falls back to dodge 30: a hit at 50 + 40 - 30.
            var draws = new FixedDice(50, 3, 0, 0, 0);
            s.World.Combat.Dice = draws;
            MethodInfo beat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { beat.Invoke(s.World, new object[] { null }); }
            Assert.Equal(new[] { "gash" }, Wounds(knight));
            Assert.Equal("block", knight.Stance.Name);
        }

        // ST-14
        [Fact]
        public void Npc_WithNoStanceInItsTemplate_StartsInDodge_AndAnExplicitDodgeReadsAsNotSet()
        {
            var s = NewScene();
            s.Ann.Roles.Creator = true;
            var template = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat.", Handles = { "rat" }, Version = 1, Stance = "dodge" };
            var clone = new CloneCommand(id => null, id => id == "t.rat" ? template : null);
            clone.DoCommand(s.Ann, clone.ParseCommand(s.Ann, "clone npc t.rat"));
            var rat = Assert.IsType<NPC>(Assert.Single(s.Hall.Occupants.Where(o => !(o is Player))));
            Assert.Equal("dodge", rat.Stance.Name);
            Assert.False(rat.ShouldSerializeStoredStance());
        }
    }
}
