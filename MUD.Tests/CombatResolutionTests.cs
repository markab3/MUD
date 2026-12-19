using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // The combat resolution of specs/COMBAT.md R1 to R10 with fixed dice: the net roll (roll + offence - defence), stances and their fallback, shield scaling,
    // the per-weapon miss line, glancing blows, armor saves with penetration, the offhand attack, innate weapons and the stored fields. Dice are asked in
    // this order for each attack: Next(99) roll, Next(20) body part, then one Next(99) per armor item that can save.
    [Collection("World construction")]
    public class CombatResolutionTests
    {
        private const int Head = 0, Torso = 3;

        private class Fighter : Living
        {
            public readonly List<string> Messages = new List<string>();
            public Fighter(World world, string name) : base(world) { ShortDescription = name; Id = "living.id" + name; Race = "human"; InnateWeapons = new List<InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly Room _hall;
        private readonly Fighter _ann, _bob;

        public CombatResolutionTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            _world.WoundTypes = new WoundLibrary(store);
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            _ann = Place(new Fighter(_world, "ann"));
            _bob = Place(new Fighter(_world, "bob"));
            new AttackCommand(_world).DoCommand(_ann, new object[] { "bob" });
            _ann.Messages.Clear(); _bob.Messages.Clear();
        }

        private Fighter Place(Fighter living)
        {
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private static WoundBand Band(int from, int to, string wound) { return new WoundBand { Part = "any", From = from, To = to, Wound = wound }; }

        private static Weapon Sabre(string name, string damage, int missLine, int penetration, params WoundBand[] bands)
        {
            return new Weapon { ShortDescription = name, Hands = 1, Damage = damage, MissLine = missLine, Penetration = penetration, WoundBands = bands.ToList() };
        }

        private static Weapon SlashingRow(string name = "a sabre")
        {
            return Sabre(name, "slashing", 25, 10, Band(25, 54, "scratch"), Band(55, 84, "gash"), Band(85, 97, "nasty_slash"), Band(98, 100, "savage_slash"));
        }

        private static Weapon PiercingRow(string name = "a rapier")
        {
            return Sabre(name, "piercing", 40, 35, Band(55, 69, "puncture"), Band(70, 89, "deep_stab"), Band(90, 100, "impalement"));
        }

        private static void Hold(Living who, InventoryItem item, Grip grip = Grip.Right) { who.HeldItems.Add(new HeldItem(item, grip)); }

        private static void Wear(Living who, string name, int armor, params string[] covers)
        {
            who.WornItems.Add(new Armor { ShortDescription = name, Armor = armor, Covers = covers.ToList() });
        }

        private FixedDice Round(params int[] values)
        {
            var dice = new FixedDice(values);
            _world.Combat.Dice = dice;
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { method.Invoke(_world, new object[] { null }); }
            return dice;
        }

        private string[] Wounds(Living who) { return who.Wounds.Select(w => w.Type).ToArray(); }

        // ---- R1: the net roll ----

        [Fact]
        public void TheNetRollIsTheRollPlusOffenceMinusDefence_AndBelowTheMissLineIsAMiss()
        {
            _ann.Skills.Set(Skill.Slashing, 500); _ann.Skills.Set(Skill.SingleWeapon, 300);   // value 400, offence 40
            _bob.Skills.Set(Skill.Dodging, 300);                                              // defence 30
            Hold(_ann, SlashingRow());
            var dice = Round(14, 0);                                   // net 14 + 40 - 30 = 24: below the miss line 25
            Assert.Equal("You miss bob.", _ann.Messages[0]);
            Assert.Equal(new[] { 99, 99 }, dice.Asked);

            _ann.Messages.Clear();
            Round(15, Torso, 0);                                       // net 25: not a miss, and the slashing band 25-54 is a scratch
            Assert.Equal(new[] { "scratch" }, Wounds(_bob));
        }

        [Fact]
        public void AnOffenceOrDefenceThatIsNotAMultipleOfTenRoundsDown()
        {
            _ann.Skills.Set(Skill.Slashing, 509); _ann.Skills.Set(Skill.SingleWeapon, 300);   // (509 + 300) / 2 = 404, offence 40
            _bob.Skills.Set(Skill.Dodging, 309);                                              // defence 30
            Hold(_ann, SlashingRow());
            Round(15, Torso, 0);
            Assert.Equal(new[] { "scratch" }, Wounds(_bob));            // 15 + 40 - 30 = 25
        }

        [Fact]
        public void ANetRollAbove100CountsAs100_SoItFallsInTheTopBand_AndABluntWeaponNeverExceedsCrushedRibs()
        {
            _ann.Skills.Set(Skill.Blunt, 900); _ann.Skills.Set(Skill.SingleWeapon, 800);      // value 850, offence 85
            _bob.Skills.Set(Skill.Dodging, 100);                                              // defence 10
            Hold(_ann, Sabre("a mace", "blunt", 15, 15, Band(15, 59, "bruise"), Band(60, 89, "contusion"), Band(90, 100, "crushed_ribs")));
            var dice = Round(90, 4, 0);                                // net 90 + 85 - 10 = 165
            Assert.Equal(new[] { "crushed_ribs" }, Wounds(_bob));
            Assert.Equal(new[] { 99, 20, 99 }, dice.Asked);
        }

        [Fact]
        public void ANetRollInAGapIsAGlancingBlow_NoWoundAndNoArmorRoll()
        {
            _ann.Skills.Set(Skill.Piercing, 500); _ann.Skills.Set(Skill.SingleWeapon, 300);
            _bob.Skills.Set(Skill.Dodging, 200);
            Hold(_ann, PiercingRow());
            Wear(_bob, "a jerkin", 90, "head");
            var dice = Round(20, Head, 0);                             // net 20 + 40 - 20 = 40: not below the miss line 40, and no band holds 40
            Assert.Equal("You hit bob's head, but wound nothing.", _ann.Messages[0]);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { 99, 20, 99 }, dice.Asked);
        }

        [Fact]
        public void ANetRollBelowTheMissLineAsksNoBodyPart()
        {
            _ann.Skills.Set(Skill.Piercing, 500); _ann.Skills.Set(Skill.SingleWeapon, 300);
            _bob.Skills.Set(Skill.Dodging, 200);
            Hold(_ann, PiercingRow());
            var dice = Round(10, 0);                                   // net 30 is below 40
            Assert.Equal("You miss bob.", _ann.Messages[0]);
            Assert.Equal(new[] { 99, 99 }, dice.Asked);
        }

        // ---- R7 examples A and B: a tower shield and a plate save ----

        private void TowerShieldScene()
        {
            _ann.Skills.Set(Skill.Slashing, 500); _ann.Skills.Set(Skill.SingleWeapon, 300);
            Hold(_ann, SlashingRow());
            _bob.Skills.Set(Skill.Shields, 600); _bob.Skills.Set(Skill.Dodging, 300);
            _bob.Stance = Stance.Block;
            Hold(_bob, new Shield { ShortDescription = "a tower shield", Scaling = 120 }, Grip.Left);
            Wear(_bob, "a plate cuirass", 70, "torso");
        }

        [Fact]
        public void ExampleA_ABlockingTowerShieldTurnsASavageSlashIntoAGash_AndThePlateSavesAt60Percent()
        {
            TowerShieldScene();
            var dice = Round(88, 4, 41, 0);                            // net 88 + 40 - 72 = 56: gash; plate 70 - 10 = 60, draw 41 saves
            Assert.Equal("Your blow at bob's torso is deflected by a plate cuirass.", _ann.Messages[0]);
            Assert.Equal("Ann's blow at your torso is deflected by a plate cuirass.", _bob.Messages[0]);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { 99, 20, 99, 99 }, dice.Asked);
        }

        [Fact]
        public void ExampleB_TheSameBlowWithADrawOf83IsAGash_NotAScratch()
        {
            TowerShieldScene();
            Round(88, 4, 83, 0);
            Assert.Equal(new[] { "gash" }, Wounds(_bob));
        }

        [Fact]
        public void WithoutTheShieldTheDefenderDodges_AndTheSameRollIsASavageSlash()
        {
            TowerShieldScene();
            _bob.Stance = Stance.Dodge;
            Round(88, 4, 83, 0);                                       // net 88 + 40 - 30 = 98
            Assert.Equal(new[] { "savage_slash" }, Wounds(_bob));
        }

        // ---- R2, R3: stances ----

        [Fact]
        public void ABlockWithNoHeldShieldFallsBackToDodge_ATorchOrWeaponIsNotAShield_AndTheStoredStanceIsKept()
        {
            _bob.Skills.Set(Skill.Dodging, 300); _bob.Skills.Set(Skill.Shields, 900); _bob.Skills.Set(Skill.Parrying, 700);
            _bob.Stance = Stance.Block;
            Hold(_bob, new Torch { ShortDescription = "a torch" });
            Assert.Equal(30, _bob.Stance.Defence(_bob));
            Hold(_bob, new Weapon { ShortDescription = "a sword", Hands = 1 }, Grip.Left);
            Assert.Equal(30, _bob.Stance.Defence(_bob));
            Assert.Same(Stance.Block, _bob.Stance);
        }

        [Fact]
        public void AParryNeedsAHeldWeapon_AnInnateWeaponDoesNotCount_AndEitherDualWieldedWeaponWorks()
        {
            _bob.Skills.Set(Skill.Dodging, 300); _bob.Skills.Set(Skill.Parrying, 700);
            _bob.InnateWeapons = InnateWeapon.CreateDefaults();
            _bob.Stance = Stance.Parry;
            Assert.Equal(30, _bob.Stance.Defence(_bob));
            Hold(_bob, new Weapon { ShortDescription = "a sword", Hands = 1 });
            Assert.Equal(70, _bob.Stance.Defence(_bob));
        }

        [Fact]
        public void TheStanceIsCheckedAtEachAttack_SoLoweringTheShieldChangesTheDefenceAtOnce()
        {
            _bob.Skills.Set(Skill.Shields, 600); _bob.Skills.Set(Skill.Dodging, 100);
            _bob.Stance = Stance.Block;
            var shield = new Shield { ShortDescription = "a shield", Scaling = 100 };
            Hold(_bob, shield);
            Assert.Equal(60, _bob.Stance.Defence(_bob));
            _bob.HeldItems.Clear();
            Assert.Equal(10, _bob.Stance.Defence(_bob));
        }

        [Fact]
        public void BlockIsTheShieldsSkillTimesTheScalingOverOneThousand_RoundedOnceAtTheEnd()
        {
            _bob.Stance = Stance.Block;
            Hold(_bob, new Shield { ShortDescription = "a small shield", Scaling = 80 });
            _bob.Skills.Set(Skill.Shields, 305);
            Assert.Equal(24, _bob.Stance.Defence(_bob));
            _bob.HeldItems.Clear();
            Hold(_bob, new Shield { ShortDescription = "a tower shield", Scaling = 120 });
            _bob.Skills.Set(Skill.Shields, 395);
            Assert.Equal(47, _bob.Stance.Defence(_bob));
        }

        [Fact]
        public void ShieldScalingDoesNotChangeDodgeOrParry_AndTheFirstHeldShieldCounts()
        {
            _bob.Skills.Set(Skill.Dodging, 400); _bob.Skills.Set(Skill.Shields, 1000);
            Hold(_bob, new Shield { ShortDescription = "first", Scaling = 50 });
            Hold(_bob, new Shield { ShortDescription = "second", Scaling = 120 }, Grip.Left);
            Assert.Equal(40, _bob.Stance.Defence(_bob));               // the default stance is dodge
            _bob.Stance = Stance.Block;
            Assert.Equal(50, _bob.Stance.Defence(_bob));
        }

        [Fact]
        public void TheStanceCommand_ShowsAndSetsTheStance_AndAnUnknownWordGetsTheSyntax()
        {
            var command = new StanceCommand();
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance"));
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance Parry"));
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance"));
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance block"));
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance block"));
            command.DoCommand(_ann, command.ParseCommand(_ann, "stance run"));
            Assert.Equal(new[]
            {
                "Your stance is dodge.", "You take a parry stance.", "Your stance is parry.", "You take a block stance.", "You take a block stance.", "Syntax: stance <dodge|parry|block>",
            }, _ann.Messages);
            Assert.Same(Stance.Block, _ann.Stance);
            Assert.Empty(_bob.Messages);
        }

        [Fact]
        public void TheStanceIsStoredOnTheLivingOnlyWhenItIsNotDodge_AndAnUnknownStoredWordReadsDodge()
        {
            Assert.False(_ann.ShouldSerializeStoredStance());
            _ann.Stance = Stance.Parry;
            Assert.True(_ann.ShouldSerializeStoredStance());
            Assert.Equal("parry", _ann.StoredStance);
            _ann.StoredStance = "nonsense";
            Assert.Same(Stance.Dodge, _ann.Stance);
            Assert.False(_ann.ShouldSerializeStoredStance());
        }

        // ---- R5: per-weapon miss line and penetration; R7 C ----

        [Fact]
        public void ExampleC_PenetrationBeatsThinArmor_AndEachItemRollsItsOwnSave()
        {
            _ann.Skills.Set(Skill.Piercing, 500); _ann.Skills.Set(Skill.SingleWeapon, 300);
            Hold(_ann, PiercingRow());
            _bob.Skills.Set(Skill.Dodging, 200);
            Wear(_bob, "a leather jerkin", 30, "torso");
            Wear(_bob, "chainmail", 50, "torso");
            var dice = Round(60, 5, 70, 0);                            // net 60 + 40 - 20 = 80: deep stab; jerkin 0 asks nothing, chainmail 15, draw 70 fails
            Assert.Equal(new[] { "deep_stab" }, Wounds(_bob));
            Assert.Equal(new[] { 99, 20, 99, 99 }, dice.Asked);
        }

        [Fact]
        public void AWeaponThatIsNotAWeaponKindStoresNoMissLineOrPenetration()
        {
            ItemProperties properties = new ItemProperties { MissLine = 10, Penetration = 5, Scaling = 70 };
            ItemProperties armor = new Armor().Owned(properties), weapon = new Weapon().Owned(properties), shield = new Shield().Owned(properties);
            Assert.Equal((30, 0, 100), (armor.MissLine, armor.Penetration, armor.Scaling));
            Assert.Equal((10, 5, 100), (weapon.MissLine, weapon.Penetration, weapon.Scaling));
            Assert.Equal((30, 0, 70), (shield.MissLine, shield.Penetration, shield.Scaling));
        }

        // ---- R9: the offhand attack ----

        [Fact]
        public void ExampleOfR9_TheOffHandCountsTheDualWieldingSkillTwice_AndTheDefenceIsTheSameNumberForBothBlows()
        {
            _ann.Skills.Set(Skill.Slashing, 500); _ann.Skills.Set(Skill.Piercing, 400); _ann.Skills.Set(Skill.DualWielding, 600);
            Hold(_ann, SlashingRow("a sabre"));
            Hold(_ann, PiercingRow("a stiletto"), Grip.Left);
            _bob.Skills.Set(Skill.Dodging, 300);
            var dice = Round(50, Torso, 20, Head, 0);                  // main: 50 + 55 - 30 = 75, a gash; offhand: 20 + 53 - 30 = 43, a glancing blow; bob's roll 0 misses
            Assert.Equal(new[] { "You inflict a gash on bob's torso with a sabre.", "You hit bob's head with a stiletto, but wound nothing." }, _ann.Messages.Take(2));
            Assert.Equal(new[] { "gash" }, Wounds(_bob));
            Assert.Equal(new[] { 99, 20, 99, 20, 99 }, dice.Asked);
        }

        // ---- R1, R6: an unarmed fighter attacks with every innate weapon, using the innate weapon's damage skill and the unarmed skill ----

        [Fact]
        public void AnInnateAttackUsesTheInnateDamageSkillAndTheUnarmedSkill_AndEveryInnateWeaponAttacksEachRound()
        {
            _ann.InnateWeapons = InnateWeapon.CreateDefaults();
            _ann.Skills.Set(Skill.Blunt, 500); _ann.Skills.Set(Skill.Unarmed, 300);           // value 400, offence 40
            var dice = Round(0, Torso, 0, Torso, 0);                   // fist: net 40 is not below 25, bruise; foot: net 40 is not below 30, bruise (30-69)
            Assert.Equal(new[] { "bruise", "bruise" }, Wounds(_bob));
            Assert.Equal(new[] { "You inflict a bruise on bob's torso with a fist.", "You inflict a bruise on bob's torso with a foot." }, _ann.Messages.Take(2));
            Assert.Equal(new[] { 99, 20, 99, 20, 99 }, dice.Asked);
        }

        // ---- R8: stored fields ----

        [Fact]
        public void TheWeaponAndShieldFieldsAreStoredFlatAndOnlyWhenNotTheDefault()
        {
            BsonDocument plain = new Weapon { Hands = 1 }.ToBsonDocument();
            Assert.False(plain.Contains("missLine")); Assert.False(plain.Contains("penetration")); Assert.False(plain.Contains("scaling"));
            BsonDocument sword = Sabre("a sword", "slashing", 25, 10).ToBsonDocument();
            Assert.Equal((25, 10), (sword["missLine"].AsInt32, sword["penetration"].AsInt32));
            BsonDocument shield = new Shield { Scaling = 80 }.ToBsonDocument();
            Assert.Equal(80, shield["scaling"].AsInt32);
            Assert.False(new Shield().ToBsonDocument().Contains("scaling"));
            Assert.False(new Armor { Armor = 5 }.ToBsonDocument().Contains("missLine"));

            var back = BsonSerializer.Deserialize<Weapon>(sword);
            Assert.Equal((25, 10), (back.MissLine, back.Penetration));
            var bare = BsonSerializer.Deserialize<Weapon>(plain);
            Assert.Equal((30, 0), (bare.MissLine, bare.Penetration));
            Assert.Equal(100, (BsonSerializer.Deserialize<Shield>(new Shield().ToBsonDocument())).Scaling);
        }

        [Theory]
        [InlineData(-1, 0, 100, "miss line must be from 0 to 100.")]
        [InlineData(101, 0, 100, "miss line must be from 0 to 100.")]
        [InlineData(30, -1, 100, "penetration cannot be negative.")]
        [InlineData(30, 0, -1, "scaling cannot be negative.")]
        public void TheNewFieldsHaveRules(int missLine, int penetration, int scaling, string sentence)
        {
            Assert.Equal(sentence, new ItemProperties { MissLine = missLine, Penetration = penetration, Scaling = scaling }.Check());
            Assert.Null(new ItemProperties { MissLine = 0, Penetration = 500, Scaling = 0 }.Check());
        }
    }
}
