using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Skills;
using Xunit;

namespace MUD.Tests
{
    // The fighting style of what a living holds, the attack skill value, and the dual wielder's two attacks (specs/SKILLS.md 3.7, specs/COMBAT.md). No Mongo.
    [Collection("World construction")]
    public class FightingStyleTests
    {
        private class StylePerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public StylePerson(World world, string name) : base(world) { ShortDescription = name; Id = "living.id" + name; Race = "human"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly Room _hall;

        public FightingStyleTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
        }

        private StylePerson Person(string name)
        {
            var living = new StylePerson(_world, name);
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private static Weapon Blade(string name = "a sword", string damage = "slashing") { return new Weapon { ShortDescription = name, Hands = 1, Damage = damage }; }
        private static Weapon TwoHander() { return new Weapon { ShortDescription = "a greatsword", Hands = 2, Damage = "slashing" }; }
        private static Weapon Pike() { return new Weapon { ShortDescription = "a pike", Hands = 2, Polearm = true, Damage = "piercing" }; }
        private static Shield Buckler() { return new Shield { ShortDescription = "a buckler" }; }
        private static Torch Lamp() { return new Torch { ShortDescription = "a torch" }; }

        private static void Hold(Living who, InventoryItem item, Grip grip) { who.HeldItems.Add(new HeldItem(item, grip)); }

        // ---- the style table ----

        public static IEnumerable<object[]> Table()
        {
            yield return new object[] { "nothing held", "unarmed", new System.Func<Living, object>(l => null) };
            yield return new object[] { "only a torch", "unarmed", new System.Func<Living, object>(l => { Hold(l, Lamp(), Grip.Right); return null; }) };
            yield return new object[] { "only a shield", "unarmed", new System.Func<Living, object>(l => { Hold(l, Buckler(), Grip.Left); return null; }) };
            yield return new object[] { "a short sword alone", "single-weapon", new System.Func<Living, object>(l => { Hold(l, Blade(), Grip.Right); return null; }) };
            yield return new object[] { "a short sword and a torch", "single-weapon", new System.Func<Living, object>(l => { Hold(l, Blade(), Grip.Right); Hold(l, Lamp(), Grip.Left); return null; }) };
            yield return new object[] { "a weapon and a shield", "weapon-and-shield", new System.Func<Living, object>(l => { Hold(l, Blade(), Grip.Right); Hold(l, Buckler(), Grip.Left); return null; }) };
            yield return new object[] { "a shield and then a weapon", "weapon-and-shield", new System.Func<Living, object>(l => { Hold(l, Buckler(), Grip.Left); Hold(l, Blade(), Grip.Right); return null; }) };
            yield return new object[] { "a weapon in each hand", "dual-wielding", new System.Func<Living, object>(l => { Hold(l, Blade(), Grip.Right); Hold(l, Blade("a dagger", "piercing"), Grip.Left); return null; }) };
            yield return new object[] { "a two-handed weapon", "two-handed", new System.Func<Living, object>(l => { Hold(l, TwoHander(), Grip.Both); return null; }) };
            yield return new object[] { "a polearm", "polearm", new System.Func<Living, object>(l => { Hold(l, Pike(), Grip.Both); return null; }) };
        }

        [Theory]
        [MemberData(nameof(Table))]
        public void TheStyleComesFromWhatIsHeld(string held, string key, System.Func<Living, object> arrange)
        {
            Living who = Person("ann");
            arrange(who);
            Assert.Equal(key, new HeldFightingStyle(who).Style.Key);
        }

        [Fact]
        public void MainHandIsTheFirstHeldWeaponAndOffHandIsTheSecondOnlyWhenDualWielding()
        {
            Living who = Person("ann");
            Weapon sword = Blade(), dagger = Blade("a dagger", "piercing");
            Hold(who, Lamp(), Grip.Left);
            Hold(who, sword, Grip.Right);
            var single = new HeldFightingStyle(who);
            Assert.Same(sword, single.MainHand);
            Assert.Null(single.OffHand);
            Hold(who, dagger, Grip.Left);
            var dual = new HeldFightingStyle(who);
            Assert.Same(sword, dual.MainHand);
            Assert.Same(dagger, dual.OffHand);
        }

        // ---- attack skill value ----

        [Theory]
        [InlineData(100, 50, 75)]
        [InlineData(101, 50, 75)]    // 151 / 2 = 75.5 rounds down
        [InlineData(0, 1, 0)]
        [InlineData(1, 0, 0)]
        [InlineData(7, 8, 7)]
        [InlineData(0, 0, 0)]
        public void ASingleWeaponAveragesItsDamageSkillWithTheStyleAndRoundsDown(int slashing, int single, int expected)
        {
            Living who = Person("ann");
            who.Skills.Set(Skill.Slashing, slashing);
            who.Skills.Set(Skill.SingleWeapon, single);
            Weapon sword = Blade();
            Hold(who, sword, Grip.Right);
            Assert.Equal(expected, new HeldFightingStyle(who).AttackSkillValue(sword));
        }

        [Fact]
        public void EachStyleReadsItsOwnSkill()
        {
            Living who = Person("ann");
            who.Skills.Set(Skill.Piercing, 100);
            who.Skills.Set(Skill.Polearm, 40);
            who.Skills.Set(Skill.TwoHanded, 900);
            Weapon pike = Pike();
            Hold(who, pike, Grip.Both);
            Assert.Equal(70, new HeldFightingStyle(who).AttackSkillValue(pike));
        }

        [Fact]
        public void UnarmedAveragesZeroForTheInnateWeaponWithTheUnarmedLevel()
        {
            Living who = Person("ann");
            who.Skills.Set(Skill.Unarmed, 101);
            who.Skills.Set(Skill.Blunt, 900);
            Assert.Equal(50, new HeldFightingStyle(who).AttackSkillValue(null));
        }

        [Fact]
        public void TheOffHandCountsTheDualWieldingLevelTwice_AndRoundsDown()
        {
            Living who = Person("ann");
            Weapon sword = Blade(), dagger = Blade("a dagger", "piercing");
            Hold(who, sword, Grip.Right);
            Hold(who, dagger, Grip.Left);
            who.Skills.Set(Skill.Slashing, 100);
            who.Skills.Set(Skill.Piercing, 10);
            who.Skills.Set(Skill.DualWielding, 20);
            var style = new HeldFightingStyle(who);
            Assert.Equal(60, style.AttackSkillValue(sword));    // (100 + 20) / 2
            Assert.Equal(16, style.AttackSkillValue(dagger));   // (10 + 2 x 20) / 3 = 16.67 rounds down
            who.Skills.Set(Skill.DualWielding, 21);
            Assert.Equal(17, style.AttackSkillValue(dagger));   // 52 / 3 = 17.33
        }

        // ---- the round: one attack, or two for a dual wielder ----

        private void Round(params int[] dice)
        {
            _world.Combat.Dice = new FixedDice(dice);
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private (StylePerson ann, StylePerson bob) Fighters()
        {
            StylePerson ann = Person("ann"), bob = Person("bob");
            new AttackCommand(_world).DoCommand(ann, new object[] { "bob" });
            ann.Messages.Clear(); bob.Messages.Clear();
            return (ann, bob);
        }

        [Fact]
        public void ASingleWeaponMakesOneAttack_WithTheOriginalText()
        {
            var (ann, bob) = Fighters();
            Hold(ann, Blade(), Grip.Right);
            Hold(ann, Blade("a dagger", "piercing"), Grip.Left);
            ann.HeldItems.RemoveAt(1);
            Round(0, 0);
            Assert.Equal(new[] { "You miss bob.", "Bob misses you." }, ann.Messages);
        }

        [Fact]
        public void AWeaponAndAShieldMakeOneAttack()
        {
            var (ann, bob) = Fighters();
            Hold(ann, Blade(), Grip.Right);
            Hold(ann, Buckler(), Grip.Left);
            Round(0, 0);
            Assert.Equal(new[] { "You miss bob.", "Bob misses you." }, ann.Messages);
        }

        [Fact]
        public void ADualWielderAttacksWithEachWeapon_MainHandFirst_AndTheTextNamesTheWeapon()
        {
            var (ann, bob) = Fighters();
            Hold(ann, Blade(), Grip.Right);
            Hold(ann, Blade("a dagger", "piercing"), Grip.Left);
            var dice = new FixedDice(0, 0, 0);
            _world.Combat.Dice = dice;
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { method.Invoke(_world, new object[] { null }); }
            Assert.Equal(new[] { "You miss bob with a sword.", "You miss bob with a dagger.", "Bob misses you." }, ann.Messages);
            Assert.Equal(new[] { "Ann misses you with a sword.", "Ann misses you with a dagger.", "You miss ann." }, bob.Messages);
            Assert.Equal(3, dice.Asked.Count);   // two attacks for ann, one for bob
        }

        [Fact]
        public void BothBlowsOfADualWielderAreAppliedBeforeAnyDeathCheck()
        {
            var (ann, bob) = Fighters();
            Hold(ann, Blade(), Grip.Right);
            Hold(ann, Blade("a dagger", "piercing"), Grip.Left);
            // Both of ann's attacks pass the miss roll and hit; no wound library is set, so they wound nothing, and both are told.
            Round(50, 3, 50, 3, 0);
            Assert.Equal(2, ann.Messages.Count(m => m.StartsWith("You hit bob's torso with")));
            Assert.False(bob.Dead);
        }

        [Fact]
        public void TheRoundTextOfTheOtherSideIsNotChangedByTheDualWielder()
        {
            var (ann, bob) = Fighters();
            Hold(ann, Blade(), Grip.Right);
            Hold(ann, Blade("a dagger", "piercing"), Grip.Left);
            Hold(bob, Blade(), Grip.Right);
            Round(0, 0, 0);
            Assert.Contains("Bob misses you.", ann.Messages);
        }
    }
}
