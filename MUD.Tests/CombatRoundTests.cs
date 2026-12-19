using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // The combat round (specs/WOUNDS.md sections 6 and 9) with fixed dice. The dice are asked in this order: a roll; and, only when the
    // roll is not a miss, a body part number. Body part numbers (weights head 2, neck 1, torso 4, left arm 3, right arm 3, hands 2,
    // legs 4, feet 2): head 0-1, neck 2, torso 3-6, left arm 7-9, right arm 10-12, hands 13-14, legs 15-18, feet 19-20.
    [Collection("World construction")]
    public class CombatRoundTests
    {
        private const int Head = 0, Neck = 2, Torso = 3, LeftArm = 7, Legs = 15;

        private class CombatRoundPerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public CombatRoundPerson(World world, string name) : base(world) { ShortDescription = name; Id = "living.id" + name; Race = "human"; InnateWeapons = new List<MUD.Core.Fighting.InnateWeapon>(); }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly Room _hall;
        private readonly CombatRoundPerson _ann, _bob;

        public CombatRoundTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            _world.WoundTypes = new WoundLibrary(store);
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
            _ann = Place(new CombatRoundPerson(_world, "ann"));
            _bob = Place(new CombatRoundPerson(_world, "bob"));
            new AttackCommand(_world).DoCommand(_ann, new object[] { "bob" });
            _ann.Messages.Clear(); _bob.Messages.Clear();
        }

        private CombatRoundPerson Place(CombatRoundPerson living)
        {
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private static InventoryItem Sword(params WoundBand[] bands)
        {
            return new Weapon { ShortDescription = "a sword", Hands = 1, WoundBands = bands.ToList() };
        }

        private static WoundBand Band(string part, int from, int to, string wound) { return new WoundBand { Part = part, From = from, To = to, Wound = wound }; }

        private static void Hold(Living who, InventoryItem item) { who.HeldItems.Add(new HeldItem(item, Grip.Right)); }

        private static void Wear(Living who, string name, int armor, params string[] covers)
        {
            who.WornItems.Add(new Armor { ShortDescription = name, Armor = armor, Covers = covers.ToList() });
        }

        // Ann's attack is the first to be asked; Bob's roll is 0 (a miss) unless the test gives the dice more values.
        private void Round(params int[] dice)
        {
            _world.Combat.Dice = new FixedDice(dice);
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { method.Invoke(_world, new object[] { null }); }
        }

        private string[] WoundTypes(Living who) { return who.Wounds.Select(w => w.Type).ToArray(); }

        // ---- the roll: miss, pass ----

        [Fact]
        public void ARollOf29IsAMiss_AndNothingElseIsAsked()
        {
            var dice = new FixedDice(29, 0);
            _world.Combat.Dice = dice;
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(_world, new object[] { null }); }
            Assert.Equal(new[] { "You miss bob.", "Bob misses you." }, _ann.Messages);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { 99, 99 }, dice.Asked);
        }

        [Fact]
        public void ARollOf30IsNotAMiss_AndAsksForABodyPart()
        {
            var dice = new FixedDice(30, Torso, 0);
            _world.Combat.Dice = dice;
            Hold(_ann, Sword(Band("any", 30, 30, "scratch")));
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(_world, new object[] { null }); }
            Assert.Equal(new[] { "scratch" }, WoundTypes(_bob));
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99 }, dice.Asked);
        }

        // ---- armor: a save (specs/COMBAT.md R4), never a step down ----

        [Fact]
        public void AnArmorItemSavesWhenItsDrawIsBelowItsValue_NamingTheItem_AndTheWoundIsNeverChanged()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            Wear(_bob, "a leather vest", 20, "torso");
            var dice = new FixedDice(60, Torso, 19, 0);
            _world.Combat.Dice = dice;
            RunHeartbeats();
            Assert.Equal(new[] { "Your blow at bob's torso is deflected by a leather vest.", "Bob misses you." }, _ann.Messages);
            Assert.Equal(new[] { "Ann's blow at your torso is deflected by a leather vest.", "You miss ann." }, _bob.Messages);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99, 99 }, dice.Asked);

            _ann.Messages.Clear();
            Round(60, Torso, 20, 0);                  // a draw of 20 is not below 20: the full gash, not a scratch
            Assert.Equal(new[] { "gash" }, WoundTypes(_bob));
        }

        [Fact]
        public void EachCoveringItemRollsSeparately_InWornOrder_AndTheFirstSaveStopsTheRest()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            Wear(_bob, "a shirt", 10, "torso");
            Wear(_bob, "a breastplate", 40, "torso", "neck");
            Wear(_bob, "a helm", 90, "head");
            var dice = new FixedDice(60, Torso, 10, 39, 0);   // shirt: 10 is not below 10; breastplate: 39 is below 40, saved
            _world.Combat.Dice = dice;
            RunHeartbeats();
            Assert.Contains("is deflected by a breastplate.", _ann.Messages[0]);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99, 99, 99 }, dice.Asked);   // the helm does not cover the torso and rolled nothing

            var more = new FixedDice(60, Torso, 5, 0);        // the shirt saves first: the breastplate asks no dice
            _world.Combat.Dice = more;
            RunHeartbeats();
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99, 99 }, more.Asked);
            Assert.Contains("is deflected by a shirt.", _ann.Messages[2]);
        }

        [Fact]
        public void PenetrationIsSubtractedFromTheChance_AnItemAtZeroAsksNoDice_AndTheCeilingIs95()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "nasty_slash")));
            ((Weapon)_ann.HeldItems[0].Item).Penetration = 35;
            Wear(_bob, "a jerkin", 30, "torso");               // 30 - 35 = 0: asks no dice
            Wear(_bob, "chainmail", 50, "torso");              // 50 - 35 = 15
            var dice = new FixedDice(60, Torso, 15, 0);        // 15 is not below 15: not saved
            _world.Combat.Dice = dice;
            RunHeartbeats();
            Assert.Equal(new[] { "nasty_slash" }, WoundTypes(_bob));
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99, 99 }, dice.Asked);   // one save draw only: the jerkin asked none

            _bob.Wounds.Clear();
            ((Weapon)_ann.HeldItems[0].Item).Penetration = 0;
            _bob.WornItems.Clear();
            Wear(_bob, "a plate", 200, "head");
            Round(60, Head, 94, 0);                            // chance 95: a draw of 94 saves
            Assert.Empty(_bob.Wounds);
            Round(60, Head, 95, 0);                            // a draw of 95 does not: 5 percent always get through
            Assert.Equal(new[] { "nasty_slash" }, WoundTypes(_bob));
        }

        [Fact]
        public void ASavedBlowAsksForNoSaveWhenNothingWasWounded_AGlancingBlowRollsNoArmor()
        {
            Hold(_ann, Sword(Band("any", 70, 100, "gash")));
            Wear(_bob, "a plate", 90, "torso");
            var dice = new FixedDice(40, Torso, 0);
            _world.Combat.Dice = dice;
            RunHeartbeats();
            Assert.Equal("You hit bob's torso, but wound nothing.", _ann.Messages[0]);
            Assert.Equal(new[] { 99, BodyPart.TotalWeight - 1, 99 }, dice.Asked);
        }

        private void RunHeartbeats()
        {
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { method.Invoke(_world, new object[] { null }); }
        }

        // ---- the bands ----

        [Theory]
        [InlineData(30, "scratch")]
        [InlineData(50, "scratch")]
        [InlineData(51, "gash")]
        [InlineData(70, "gash")]
        [InlineData(71, "nasty_slash")]
        [InlineData(100, "nasty_slash")]
        public void BandEdgesAreInclusiveOnBothEnds(int roll, string expected)
        {
            Hold(_ann, Sword(Band("torso", 30, 50, "scratch"), Band("torso", 51, 70, "gash"), Band("torso", 71, 100, "nasty_slash")));
            Round(roll, Torso, 0);
            Assert.Equal(new[] { expected }, WoundTypes(_bob));
        }

        [Fact]
        public void TheWoundDependsOnTheBodyPartHit()
        {
            Hold(_ann, Sword(Band("torso", 30, 100, "scratch"), Band("head", 30, 100, "gash"), Band("any", 30, 100, "nasty_slash")));
            Round(60, Torso, 0);
            Assert.Equal(new[] { "scratch" }, WoundTypes(_bob));
            Round(60, Head, 0);
            Assert.Equal(new[] { "scratch", "gash" }, WoundTypes(_bob));
            Round(60, LeftArm, 0);                    // no band names the left arm: the 'any' band is the first that matches
            Assert.Equal(new[] { "scratch", "gash", "nasty_slash" }, WoundTypes(_bob));
        }

        [Fact]
        public void ABandForAnotherPartDoesNotApply_SoThereIsNoWound()
        {
            Hold(_ann, Sword(Band("torso", 30, 100, "gash")));
            Round(60, Neck, 0);
            Assert.Empty(_bob.Wounds);
            Assert.Equal("You hit bob's neck, but wound nothing.", _ann.Messages[0]);
        }

        [Fact]
        public void NoWeaponHeld_TheHitLandsAndNothingIsInflicted()
        {
            Round(100, Torso, 0);
            Assert.Empty(_bob.Wounds);
            Assert.Equal(new[] { "You hit bob's torso, but wound nothing.", "Bob misses you." }, _ann.Messages);
            Assert.Equal(new[] { "Ann hits your torso, but wounds nothing.", "You miss ann." }, _bob.Messages);
        }

        [Fact]
        public void NoMatchingBand_TheHitLandsAndNothingIsInflicted()
        {
            Hold(_ann, Sword(Band("any", 51, 100, "gash")));
            Round(40, Legs, 0);
            Assert.Empty(_bob.Wounds);
            Assert.Equal("You hit bob's legs, but wound nothing.", _ann.Messages[0]);
        }

        [Fact]
        public void OnlyTheFirstWeaponIsUsed_AnItemWithoutBandsIsNotAWeapon()
        {
            Hold(_ann, new InventoryItem { ShortDescription = "a lantern" });
            Hold(_ann, Sword(Band("any", 0, 100, "scratch")));
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            Round(60, Torso, 0);
            Assert.Equal(new[] { "scratch" }, WoundTypes(_bob));
        }

        [Fact]
        public void OnlyAWeaponIsAWeapon_AShieldAndATorchWithBandsAreSkipped()
        {
            Hold(_ann, new Shield { ShortDescription = "a shield", WoundBands = { Band("any", 0, 100, "gash") } });
            Hold(_ann, new Torch { ShortDescription = "a torch", WoundBands = { Band("any", 0, 100, "gash") } });
            Round(60, Torso, 0);
            Assert.Empty(_bob.Wounds);
            Hold(_ann, Sword(Band("any", 0, 100, "scratch")));
            Round(60, Torso, 0);
            Assert.Equal(new[] { "scratch" }, WoundTypes(_bob));
        }

        [Fact]
        public void OnlyWornArmorProtects_ClothingAndPlainItemsNeverCount()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            _bob.WornItems.Add(new Clothing { ShortDescription = "a robe", Covers = { "torso" }, Armor = 90 });
            _bob.WornItems.Add(new InventoryItem { ShortDescription = "a rag", Properties = new ItemProperties { Wearable = true, Covers = { "torso" }, Armor = 90 } });
            Round(30, Torso, 0);
            Assert.Equal(new[] { "gash" }, WoundTypes(_bob));
        }

        // ---- the round ----

        [Fact]
        public void BothFightersAttackInOneRound_AndTheWoundsAreAppliedAfterBothAreResolved()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            Hold(_bob, Sword(Band("any", 0, 100, "scratch")));
            Round(60, Torso, 60, Legs);
            Assert.Equal(new[] { "gash" }, WoundTypes(_bob));
            Assert.Equal(new[] { "scratch" }, WoundTypes(_ann));
            Assert.Equal(new[] { "You inflict a gash on bob's torso.", "Bob inflicts a scratch on your legs." }, _ann.Messages);
            Assert.Equal(new[] { "Ann inflicts a gash on your torso.", "You inflict a scratch on ann's legs." }, _bob.Messages);
        }

        [Fact]
        public void EachSidesWoundsAreItsOwn_ANastySlashAndAScratchInOneRound()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "nasty_slash")));
            Hold(_bob, Sword(Band("any", 0, 100, "scratch")));
            Round(60, Torso, 60, Torso);
            Assert.Equal(1000 - 300, _bob.Health);
            Assert.Equal(1000 - 10, _ann.Health);
        }

        [Fact]
        public void TheRoomHearsTheBlows_ButNotTheFightersThemselves()
        {
            var cy = Place(new CombatRoundPerson(_world, "cy"));
            cy.Messages.Clear();
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            Round(60, Torso, 10);
            Assert.Equal(new[] { "Ann inflicts a gash on bob's torso.", "Bob misses ann." }, cy.Messages);
        }

        [Fact]
        public void ABlowNeverSubtractsFromHealthItself_OnlyTheWoundDoes()
        {
            Hold(_ann, Sword(Band("any", 0, 100, "scratch")));
            Round(100, Torso, 0);
            Assert.Equal(1000 - 10, _bob.Health);
            Assert.Equal(1000, _ann.Health);
        }

        [Fact]
        public void NoRoundHappensBeforeTheThirdHeartbeat()
        {
            _world.Combat.Dice = new FixedDice(60, Torso);
            Hold(_ann, Sword(Band("any", 0, 100, "gash")));
            MethodInfo method = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound - 1; i++) { method.Invoke(_world, new object[] { null }); }
            Assert.Empty(_bob.Wounds);
            Assert.Empty(_ann.Messages);
        }

        // ---- body parts ----

        [Fact]
        public void TheEightBodyPartsHaveTheWeightsOfTheSpec_AndPickFollowsTheRunsOfTheNumber()
        {
            Assert.Equal(new[] { "head", "neck", "torso", "left arm", "right arm", "hands", "legs", "feet" }, BodyPart.All.Select(p => p.Name));
            Assert.Equal(new[] { 2, 1, 4, 3, 3, 2, 4, 2 }, BodyPart.All.Select(p => p.Weight));
            var expected = new[] { "head", "head", "neck", "torso", "torso", "torso", "torso", "left arm", "left arm", "left arm", "right arm", "right arm", "right arm",
                "hands", "hands", "legs", "legs", "legs", "legs", "feet", "feet" };
            for (int n = 0; n < expected.Length; n++) { Assert.Equal(expected[n], BodyPart.Pick(new FixedDice(n)).Name); }
        }
    }
}
