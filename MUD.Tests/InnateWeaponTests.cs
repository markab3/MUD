using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MUD.Core;
using MUD.Core.Commands;
using MUD.Core.Fighting;
using MUD.Core.GameObjects;
using MUD.Core.Import;
using MUD.Core.NpcTemplates;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // Innate weapons (specs/COMBAT.md "Innate weapons"): the default fist and foot, an NPC template's own weapons, one attack per weapon in a round,
    // a held weapon replacing them, and that they are never items. No Mongo, no live game. The dice are asked in this order for each attack: a roll
    // (0..100) and, for a roll that is not a miss, a body part number (torso = 3).
    [Collection("World construction")]
    public class InnateWeaponTests
    {
        private const int Torso = 3;

        private class InnatePerson : Living
        {
            public readonly List<string> Messages = new List<string>();
            public InnatePerson(World world, string name) : base(world) { ShortDescription = name; Id = "living.id" + name; Race = "human"; Handles = new List<string> { name }; }
            public override void ReceiveMessage(string message) { Messages.Add(message); }
        }

        private readonly World _world;
        private readonly Room _hall;

        public InnateWeaponTests()
        {
            _world = new World(new MongoDB.Driver.MongoClient("mongodb://127.0.0.1:1"), new WorldSettings(), new FakeClock());
            var store = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(store, WoundTypeSeeder.ReadEmbedded(), null);
            _world.WoundTypes = new WoundLibrary(store);
            _hall = new Room(new FakeRoomRepo()) { Id = "t.hall", ShortDescription = "a hall", LongDescription = "A hall." };
        }

        private T Place<T>(T living) where T : Living
        {
            _hall.EnterRoom(living, "x arrives");
            living.CurrentLocation = _hall;
            living.CurrentLocationId = _hall.Id;
            return living;
        }

        private InnatePerson Person(string name) { return Place(new InnatePerson(_world, name)); }

        // Ann attacks the target; one round is run with the given dice (ann's attacks first, then the target's).
        private void Round(Living attacker, string target, params int[] dice)
        {
            new AttackCommand(_world).DoCommand(attacker, new object[] { target });
            foreach (InnatePerson p in _hall.Occupants.OfType<InnatePerson>()) { p.Messages.Clear(); }
            _world.Combat.Dice = new FixedDice(dice);
            MethodInfo heartbeat = typeof(World).GetMethod("doHeartbeat", BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < Combat.HeartbeatsPerRound; i++) { heartbeat.Invoke(_world, new object[] { null }); }
        }

        private static NpcTemplate Wolf()
        {
            return new NpcTemplate
            {
                Id = "t.wolf", Area = "t", Short = "a grey wolf", Long = "A lean grey wolf.", Handles = { "wolf" }, MaxHealth = 400,
                InnateWeapons = new List<InnateWeapon>
                {
                    new InnateWeapon { Name = "bite", Damage = "piercing", WoundBands = { new WoundBand { Part = "any", From = 30, To = 70, Wound = "puncture" }, new WoundBand { Part = "any", From = 71, To = 100, Wound = "deep_stab" } } },
                    new InnateWeapon { Name = "claw", Damage = "slashing", WoundBands = { new WoundBand { Part = "any", From = 30, To = 100, Wound = "scratch" } } },
                },
            };
        }

        // ---- the default: a fist and a foot, defined in one place

        [Fact]
        public void EveryLivingHasAFistAndAFoot_Blunt_AndTheFistIsWeakerThanTheFoot()
        {
            var ann = Person("ann");
            Assert.Equal(new[] { "fist", "foot" }, ann.InnateWeapons.Select(w => w.Name));
            Assert.All(ann.InnateWeapons, w => Assert.Equal("blunt", w.Damage));
            Assert.All(ann.InnateWeapons, w => Assert.Null(w.Check()));
            // The values of specs/COMBAT.md R6: fist miss line 25 (bruise 25-84, contusion 85-100), foot miss line 30 (bruise 30-69, contusion 70-100), penetration 0;
            // neither has a serious or a catastrophic wound.
            Assert.Equal(new[] { 25, 30 }, ann.InnateWeapons.Select(w => w.MissLine));
            Assert.All(ann.InnateWeapons, w => Assert.Equal(0, w.Penetration));
            Assert.Equal(new[] { "25-84 bruise", "85-100 contusion" }, ann.InnateWeapons[0].WoundBands.Select(b => b.From + "-" + b.To + " " + b.Wound));
            Assert.Equal(new[] { "30-69 bruise", "70-100 contusion" }, ann.InnateWeapons[1].WoundBands.Select(b => b.From + "-" + b.To + " " + b.Wound));
            Assert.All(ann.InnateWeapons.SelectMany(w => w.WoundBands), b => Assert.Equal("blunt", _world.WoundTypes.Get(b.Wound).DamageType));
        }

        [Fact]
        public void AnInnateWeaponHasAMissLineAndPenetration_CopiedWithIt_CheckedAndReadAs30And0WhenNotStored()
        {
            var bite = new InnateWeapon { Name = "bite", Damage = "piercing", MissLine = 40, Penetration = 35 };
            InnateWeapon copy = bite.Copy();
            Assert.Equal((40, 35), (copy.MissLine, copy.Penetration));
            Assert.Null(bite.Check());
            bite.MissLine = 101;
            Assert.Equal("an innate weapon's miss line must be from 0 to 100.", bite.Check());
            bite.MissLine = 30; bite.Penetration = -1;
            Assert.Equal("an innate weapon's penetration cannot be negative.", bite.Check());
            var stored = BsonSerializer.Deserialize<InnateWeapon>(new BsonDocument { { "name", "claw" }, { "damage", "slashing" } });
            Assert.Equal((30, 0), (stored.MissLine, stored.Penetration));
        }

        [Fact]
        public void TheDefaultIsOneDefinition_EachLivingGetsItsOwnCopy()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            ann.InnateWeapons.RemoveAt(0);
            Assert.Single(ann.InnateWeapons);
            Assert.Equal(2, bob.InnateWeapons.Count);
            Assert.Equal(2, InnateWeapon.CreateDefaults().Count);
        }

        // ---- an NPC template's own weapons replace the default

        [Fact]
        public void ATemplateWithInnateWeapons_MakesAnNpcWithThemInsteadOfTheDefault()
        {
            NPC wolf = Wolf().ToNpc(_world);
            Assert.Equal(new[] { "bite", "claw" }, wolf.InnateWeapons.Select(w => w.Name));
            Assert.Equal(new[] { "piercing", "slashing" }, wolf.InnateWeapons.Select(w => w.Damage));
            Assert.Equal(new[] { "puncture", "deep_stab" }, wolf.InnateWeapons[0].WoundBands.Select(b => b.Wound));
        }

        [Fact]
        public void TheNpcHoldsACopy_ChangingItLeavesTheTemplateAlone()
        {
            NpcTemplate template = Wolf();
            NPC wolf = template.ToNpc(_world);
            wolf.InnateWeapons[0].Name = "chew";
            wolf.InnateWeapons[0].WoundBands.Clear();
            Assert.Equal("bite", template.InnateWeapons[0].Name);
            Assert.Equal(2, template.InnateWeapons[0].WoundBands.Count);
        }

        [Fact]
        public void ATemplateWithNone_MakesAnNpcWithTheDefaultFistAndFoot()
        {
            NPC rat = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat." }.ToNpc(_world);
            Assert.Equal(new[] { "fist", "foot" }, rat.InnateWeapons.Select(w => w.Name));
            NPC empty = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat.", InnateWeapons = new List<InnateWeapon>() }.ToNpc(_world);
            Assert.Equal(new[] { "fist", "foot" }, empty.InnateWeapons.Select(w => w.Name));
        }

        // ---- one attack per weapon each round, each resolved on its own

        [Fact]
        public void AnUnarmedPlayerAttacksOnceWithTheFistAndOnceWithTheFoot_EachOnItsOwnRollAndPart()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            // Ann: fist roll 50 on the torso (bruise), foot roll 90 on the torso (contusion: 71-100); bob: both attacks miss.
            Round(ann, "bob", 50, Torso, 90, Torso, 0, 0);
            Assert.Equal(new[] { "You inflict a bruise on bob's torso with a fist.", "You inflict a contusion on bob's torso with a foot.", "Bob misses you with a fist.", "Bob misses you with a foot." }, ann.Messages);
            Assert.Equal(new[] { "bruise", "contusion" }, bob.Wounds.Select(w => w.Type));
            Assert.Equal(new[] { 99, 20, 99, 20, 99, 99 }, ((FixedDice)_world.Combat.Dice).Asked);
        }

        [Fact]
        public void AWolfWithABiteAndAClawMakesTwoAttacksAMessageEach()
        {
            var ann = Person("ann");
            NPC wolf = Place(Wolf().ToNpc(_world));
            // Ann's fist and foot miss; the wolf's bite (roll 50: puncture) and claw (roll 50: scratch) both land on the torso.
            Round(ann, "wolf", 0, 0, 50, Torso, 50, Torso);
            Assert.Contains("A grey wolf inflicts a puncture on your torso with a bite.", ann.Messages);
            Assert.Contains("A grey wolf inflicts a scratch on your torso with a claw.", ann.Messages);
            Assert.Equal(new[] { "puncture", "scratch" }, ann.Wounds.Select(w => w.Type));
        }

        [Fact]
        public void ARoundIsFullyResolvedBeforeAnyWoundIsApplied_SoAllBlowsOfBothSidesLand()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            Round(ann, "bob", 50, Torso, 50, Torso, 50, Torso, 50, Torso);
            Assert.Equal(2, ann.Wounds.Count);
            Assert.Equal(2, bob.Wounds.Count);
        }

        // ---- a held weapon replaces them

        [Fact]
        public void AHeldWeaponReplacesTheInnateWeapons_OneAttackWithTheWeapon_AndNoFistOrFoot()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            ann.HeldItems.Add(new HeldItem(new Weapon { ShortDescription = "a sword", Hands = 1, WoundBands = { new WoundBand { Part = "any", From = 30, To = 100, Wound = "gash" } } }, Grip.Right));
            // Ann one attack (the sword); bob two (fist and foot). Five dice values would be asked: ann 2, bob 2 + 2 parts when they hit; bob misses.
            Round(ann, "bob", 50, Torso, 0, 0);
            Assert.Equal(new[] { "You inflict a gash on bob's torso.", "Bob misses you with a fist.", "Bob misses you with a foot." }, ann.Messages);
            Assert.Equal(new[] { 99, 20, 99, 99 }, ((FixedDice)_world.Combat.Dice).Asked);
        }

        [Fact]
        public void HoldingOnlyANonWeaponLeavesTheInnateWeaponsInUse()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            ann.HeldItems.Add(new HeldItem(new Torch { ShortDescription = "a torch" }, Grip.Right));
            Round(ann, "bob", 0, 0, 0, 0);
            Assert.Equal(new[] { "You miss bob with a fist.", "You miss bob with a foot." }, ann.Messages.Take(2));
        }

        [Fact]
        public void ALivingWithNoInnateWeaponsAtAllMakesTheOneWeaponlessAttack()
        {
            var ann = Person("ann");
            var bob = Person("bob");
            ann.InnateWeapons = new List<InnateWeapon>();
            Round(ann, "bob", 100, Torso, 0, 0);
            Assert.Equal("You hit bob's torso, but wound nothing.", ann.Messages[0]);
        }

        // ---- never an item

        [Fact]
        public void InnateWeaponsAreNotInventoryHeldOrWornItems_AreNotWeighed_ListedOrMatched()
        {
            var ann = Person("ann");
            Assert.Empty(ann.Inventory);
            Assert.Empty(ann.HeldItems);
            Assert.Empty(ann.WornItems);
            Assert.Empty(ann.ItemsOnPerson());
            Assert.Equal(0, ann.CarriedWeight);
            Assert.Equal(string.Empty, ann.DescribeBelongings());
            Assert.Empty(ann.MatchObjects("fist"));
            Assert.Empty(ann.MatchObjects("foot"));
            Assert.Empty(ann.MatchObjects("fists"));
            new InventoryCommand().DoCommand(ann, null);
            Assert.Equal("You have nothing.\r\n", ann.Messages.Last());
        }

        [Fact]
        public void TheCommandsThatShowAPerson_NeverMentionTheInnateWeapons()
        {
            // There is no 'score' command in this build: the commands that describe a living are inventory, condition, skills and look (Examine).
            var ann = Person("ann");
            new ConditionCommand().DoCommand(ann, null);
            new SkillsCommand().DoCommand(ann, new object[] { string.Empty });
            string looked = ann.Examine() + ann.DescribeBelongings();
            Assert.DoesNotContain("fist", string.Join(" ", ann.Messages) + looked);
            Assert.DoesNotContain("foot", string.Join(" ", ann.Messages) + looked);
        }

        [Fact]
        public void AWeaponIsStillMatchedAndWeighedAsAnItem_TheInnateOnesAddNothing()
        {
            var ann = Person("ann");
            var sword = new Weapon { ShortDescription = "a sword", Hands = 1, Handles = new List<string> { "sword" } };
            sword.Weight = 40;
            ann.HeldItems.Add(new HeldItem(sword, Grip.Right));
            Assert.Equal(40, ann.CarriedWeight);
            Assert.Single(ann.MatchObjects("sword"));
            Assert.Single(ann.ItemsOnPerson());
        }

        // ---- storage: the NPC template carries them in Mongo, a living does not store them

        [Fact]
        public void TheTemplateRoundTripsThroughItsMongoDocument_AndOmitsTheElementWhenNoneAreSet()
        {
            NpcTemplate wolf = Wolf();
            BsonDocument document = wolf.ToDefinitionDocument();
            Assert.Equal(2, document["innateWeapons"].AsBsonArray.Count);
            NpcTemplate back = BsonSerializer.Deserialize<NpcTemplate>(document);
            Assert.Equal(new[] { "bite", "claw" }, back.InnateWeapons.Select(w => w.Name));
            Assert.Equal(new[] { "puncture", "deep_stab" }, back.InnateWeapons[0].WoundBands.Select(b => b.Wound));
            Assert.Equal(new[] { 30, 71 }, back.InnateWeapons[0].WoundBands.Select(b => b.From));

            BsonDocument plain = new NpcTemplate { Id = "t.rat", Area = "t", Short = "a rat", Long = "A rat." }.ToDefinitionDocument();
            Assert.False(plain.Contains("innateWeapons"));
            Assert.Null(BsonSerializer.Deserialize<NpcTemplate>(plain).InnateWeapons);
        }

        [Fact]
        public void ALivingDoesNotStoreItsInnateWeapons()
        {
            NPC wolf = Wolf().ToNpc(_world);
            Assert.False(wolf.ToBsonDocument().Contains("InnateWeapons"));
            Assert.False(wolf.ToBsonDocument().Contains("innateWeapons"));
        }

        // ---- area YAML: the 'npcs' list, import and export, round trip

        private const string AreaFile = @"
area:
  schema_version: 1
  prefix: t
  name: Test
rooms:
  - key: hall
    short: a hall
    long: |
      A plain hall.
npcs:
  - key: wolf
    short: a grey wolf
    long: |-
      A lean grey wolf.
    handles: [wolf]
    maxHealth: 400
    strength: 12
    innateWeapons:
      - name: bite
        damage: piercing
        woundBands:
          - { part: any, from: 30, to: 70, wound: puncture }
          - { part: torso, from: 71, to: 100, wound: deep_stab }
      - name: claw
        damage: slashing
        woundBands:
          - { part: any, from: 30, to: 100, wound: scratch }
  - key: rat
    short: a rat
    long: A rat.
";

        [Fact]
        public void TheParserReadsTheNpcsList_WithTheInnateWeapons()
        {
            AreaParseResult parsed = AreaParser.Parse(AreaFile);
            Assert.Empty(parsed.Errors);
            Assert.Equal(new[] { "t.wolf", "t.rat" }, parsed.Area.Npcs.Select(n => n.Id));
            NpcTemplate wolf = parsed.Area.Npcs[0];
            Assert.Equal((400, 12, "t"), (wolf.MaxHealth, wolf.Strength, wolf.Area));
            Assert.Equal(new[] { "bite", "claw" }, wolf.InnateWeapons.Select(w => w.Name));
            Assert.Equal(("torso", 71, 100, "deep_stab"), (wolf.InnateWeapons[0].WoundBands[1].Part, wolf.InnateWeapons[0].WoundBands[1].From, wolf.InnateWeapons[0].WoundBands[1].To, wolf.InnateWeapons[0].WoundBands[1].Wound));
            Assert.Null(parsed.Area.Npcs[1].InnateWeapons);
        }

        [Theory]
        [InlineData("        damage: piercing", "        damage: sonic", "damage must be one of")]
        [InlineData("      - name: claw", "      - name: \"\"", "needs a name")]
        [InlineData("{ part: any, from: 30, to: 100, wound: scratch }", "{ part: any, from: 90, to: 30, wound: scratch }", "cannot be above")]
        [InlineData("{ part: any, from: 30, to: 100, wound: scratch }", "{ part: elbow, from: 30, to: 100, wound: scratch }", "body part")]
        [InlineData("    strength: 12", "    strength: 300", "strength must be between")]
        [InlineData("    maxHealth: 400", "    maxHealth: 400\n    luck: 3", "unknown key 'luck'")]
        public void ABadNpcOrInnateWeapon_IsAParseError_NothingIsImported(string find, string replace, string expected)
        {
            AreaParseResult parsed = AreaParser.Parse(AreaFile.Replace(find, replace));
            Assert.Null(parsed.Area);
            Assert.Contains(parsed.Errors, e => e.Contains(expected));
        }

        [Fact]
        public void ImportingWritesTheTemplates_ReImportingChangesNothing_AndAnEditRaisesTheVersion()
        {
            var npcs = new FakeNpcTemplateRepository();
            var importer = new AreaImporter(new FakeStore(), null, null, npcs);
            ImportResult first = importer.Import(AreaFile);
            Assert.True(first.Success, string.Join("; ", first.Errors));
            Assert.Equal(new[] { ImportAction.Insert, ImportAction.Insert }, first.NpcPlan.Select(p => p.Action));
            Assert.Equal(1, npcs.Items["t.wolf"].Version);
            Assert.Equal(new[] { "bite", "claw" }, npcs.Items["t.wolf"].InnateWeapons.Select(w => w.Name));
            Assert.Equal("import", npcs.Items["t.wolf"].UpdatedBy);

            Assert.All(importer.Import(AreaFile).NpcPlan, p => Assert.Equal(ImportAction.Unchanged, p.Action));
            Assert.Equal(1, npcs.Items["t.wolf"].Version);

            ImportResult edited = importer.Import(AreaFile.Replace("name: claw", "name: scratch"));
            Assert.Equal(new[] { ImportAction.Update, ImportAction.Unchanged }, edited.NpcPlan.Select(p => p.Action));
            Assert.Equal(2, npcs.Items["t.wolf"].Version);
            Assert.Equal("scratch", npcs.Items["t.wolf"].InnateWeapons[1].Name);
        }

        [Fact]
        public void ADryRunWritesNoTemplate_AndAFileWithNpcsAndNoLibraryIsAnError()
        {
            var npcs = new FakeNpcTemplateRepository();
            Assert.True(new AreaImporter(new FakeStore(), null, null, npcs).Import(AreaFile, dryRun: true).Success);
            Assert.Empty(npcs.Items);
            ImportResult none = new AreaImporter(new FakeStore()).Import(AreaFile);
            Assert.Contains(none.Errors, e => e.Contains("NPC template library is not available"));
        }

        [Fact]
        public void ADuplicateNpcKeyIsAnError()
        {
            ImportResult result = new AreaImporter(new FakeStore(), null, null, new FakeNpcTemplateRepository()).Import(AreaFile.Replace("  - key: rat", "  - key: wolf"));
            Assert.Contains(result.Errors, e => e.Contains("Duplicate NPC template key 't.wolf'"));
        }

        [Fact]
        public void ExportWritesTheNpcsList_AndImportingTheExportRebuildsTheSameTemplates()
        {
            var store = new FakeStore();
            var npcs = new FakeNpcTemplateRepository();
            Assert.True(new AreaImporter(store, null, null, npcs).Import(AreaFile).Success);

            AreaExportResult exported = new AreaExporter(store, null, npcs).ExportArea("t");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("npcs:", exported.Yaml);
            Assert.Contains("innateWeapons:", exported.Yaml);

            // The exported file into a fresh library gives the same definitions (the version and the stamp aside).
            var again = new FakeNpcTemplateRepository();
            Assert.True(new AreaImporter(new FakeStore(), null, null, again).Import(exported.Yaml).Success);
            foreach (string id in new[] { "t.wolf", "t.rat" })
            {
                BsonDocument a = npcs.Items[id].ToDefinitionDocument(), b = again.Items[id].ToDefinitionDocument();
                a.Remove("_id"); b.Remove("_id");
                Assert.Equal(a, b);
            }

            // And the export of the rebuilt library is the same text.
            Assert.Equal(exported.Yaml, new AreaExporter(store, null, again).ExportArea("t").Yaml);
        }

        [Fact]
        public void AnExportWithoutALibraryWritesNoNpcs()
        {
            var store = new FakeStore();
            Assert.True(new AreaImporter(store, null, null, new FakeNpcTemplateRepository()).Import(AreaFile).Success);
            Assert.DoesNotContain("npcs:", new AreaExporter(store).ExportArea("t").Yaml);
        }
    }
}
