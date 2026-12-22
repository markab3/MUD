using System;
using System.IO;
using System.Linq;
using MUD.Core.Import;
using MUD.Core.NpcTemplates;
using MUD.Core.Wounds;
using Xunit;

namespace MUD.Tests
{
    // The NPC templates of the shipped default area file (MUD.Main/Content/default.yaml, specs/NPC_TEMPLATES.md "The default area's templates").
    public class DefaultAreaNpcTemplateTests
    {
        private static string SamplePath()
        {
            for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "MUD.Main", "Content", "default.yaml");
                if (File.Exists(candidate)) { return candidate; }
            }
            throw new FileNotFoundException("default.yaml not found");
        }

        private static FakeNpcTemplateRepository ImportSample(out ImportResult result)
        {
            var npcs = new FakeNpcTemplateRepository();
            result = new AreaImporter(new FakeStore(), null, FakeItemTemplateRepository.DefaultAreaSeeded(), npcs).Import(File.ReadAllText(SamplePath()));
            return npcs;
        }

        [Fact]
        public void TheThreeTemplatesAreImportedOnceAtVersion1_AndAReimportChangesNothing()
        {
            var npcs = ImportSample(out var first);
            Assert.True(first.Success, string.Join("; ", first.Errors));
            Assert.Equal(new[] { "default.dire_wolf", "default.giant_rat", "default.goblin_scout" }, npcs.List("default").Select(t => t.Id));
            Assert.All(npcs.List("default"), t => Assert.Equal(1, t.Version));

            var second = new AreaImporter(new FakeStore(), null, FakeItemTemplateRepository.DefaultAreaSeeded(), npcs).Import(File.ReadAllText(SamplePath()));
            Assert.True(second.Success, string.Join("; ", second.Errors));
            Assert.All(second.NpcPlan, p => Assert.Equal(ImportAction.Unchanged, p.Action));
            Assert.Equal(3, npcs.List("default").Count);
            Assert.All(npcs.List("default"), t => Assert.Equal(1, t.Version));
        }

        [Fact]
        public void TheTemplatesAreValid_AndTheirInnateWeaponsAreValidWithKnownWoundTypes()
        {
            var npcs = ImportSample(out _);
            var wounds = new FakeWoundTypeRepository();
            WoundTypeSeeder.Run(wounds, WoundTypeSeeder.ReadEmbedded(), null);
            var library = new WoundLibrary(wounds);
            foreach (var t in npcs.List("default"))
            {
                Assert.Null(ItemTemplateIdProblem(t));
                Assert.Null(MUD.Data.RoomRules.CheckShort(t.Short));
                Assert.Null(MUD.Data.RoomRules.CheckLong(t.Long));
                foreach (var w in t.InnateWeapons ?? new System.Collections.Generic.List<MUD.Core.Fighting.InnateWeapon>())
                {
                    Assert.Null(w.Check());
                    foreach (var b in w.WoundBands) { Assert.Equal(w.Damage, library.Get(b.Wound).DamageType); }
                }
            }
        }

        private static string ItemTemplateIdProblem(NpcTemplate t) { return NpcTemplateRules.CheckId(t.Id, "default"); }

        [Fact]
        public void TheWolfBitesToSeriousWounds_TheRatOnlyTheLowestTiers_TheScoutKeepsTheDefaultFists()
        {
            var npcs = ImportSample(out _);
            var wolf = npcs.Get("default.dire_wolf");
            Assert.Equal(new[] { "bite", "claws" }, wolf.InnateWeapons.Select(w => w.Name));
            Assert.Equal(new[] { "piercing", "slashing" }, wolf.InnateWeapons.Select(w => w.Damage));
            Assert.Contains(wolf.InnateWeapons[0].WoundBands, b => b.Wound == "deep_stab");
            Assert.DoesNotContain(wolf.InnateWeapons[0].WoundBands, b => b.Wound == "impalement");
            Assert.Equal((35, 20), (wolf.InnateWeapons[0].MissLine, wolf.InnateWeapons[0].Penetration));

            var rat = npcs.Get("default.giant_rat");
            Assert.Equal(new[] { "prick", "puncture" }, rat.InnateWeapons.Single().WoundBands.Select(b => b.Wound));

            var scout = npcs.Get("default.goblin_scout");
            Assert.Null(scout.InnateWeapons);
            Assert.Null(scout.Stance);
        }

        [Fact]
        public void TheDefaultFileRoundTripsThroughTheExporter_WithMissLineAndPenetration()
        {
            var npcs = ImportSample(out _);
            var rooms = new FakeStore();
            new AreaImporter(rooms, null, FakeItemTemplateRepository.DefaultAreaSeeded(), new FakeNpcTemplateRepository()).Import(File.ReadAllText(SamplePath()));
            var exported = new AreaExporter(rooms, null, npcs, FakeItemTemplateRepository.DefaultAreaSeeded()).ExportArea("default");
            Assert.True(exported.Success, string.Join("; ", exported.Errors));
            Assert.Contains("missLine: 35", exported.Yaml);
            Assert.Contains("penetration: 20", exported.Yaml);

            var again = new FakeNpcTemplateRepository();
            var result = new AreaImporter(new FakeStore(), null, FakeItemTemplateRepository.DefaultAreaSeeded(), again).Import(exported.Yaml);
            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal(npcs.List("default").Select(t => t.Id), again.List("default").Select(t => t.Id));
            var wolf = again.Get("default.dire_wolf");
            Assert.Equal((35, 20), (wolf.InnateWeapons[0].MissLine, wolf.InnateWeapons[0].Penetration));
            Assert.Equal(npcs.Get("default.giant_rat").InnateWeapons[0].WoundBands.Count, again.Get("default.giant_rat").InnateWeapons[0].WoundBands.Count);
        }
    }
}
